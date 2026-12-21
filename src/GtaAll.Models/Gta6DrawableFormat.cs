using System.Buffers.Binary;
using System.Text;
using GtaAll.Core.Media;

namespace GtaAll.Models;

/// <summary>Lit le sous-ensemble statique documenté des drawables et fragments RAGE de GTA VI.</summary>
internal static class Gta6DrawableFormat
{
    private const int GeometrySize = 0xA0;
    private const int MaxResourcePageBytes = 512 << 20;

    public static ParseResult Parse(RageResourcePages pages, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var system = pages.SystemPage.Span;
        var graphics = pages.GraphicsPage.Span;
        if (system.Length > MaxResourcePageBytes || graphics.Length > MaxResourcePageBytes)
            throw new NotSupportedException("Pages RAGE trop volumineuses pour le décodeur de maillages statiques.");

        string? resourceName = FindResourceName(system);
        if (resourceName == null)
            throw new NotSupportedException("Ressource RAGE sans nom `.#dr` ou `.#ft` reconnu; le type n'est pas pris en charge.");

        var positions = new List<float>();
        var normals = new List<float>();
        var indices = new List<int>();
        var parts = new List<MeshPart>();
        var decoded = new HashSet<(int VertexDescriptor, int IndexDescriptor)>();
        bool allHaveNormals = true;
        // Corrections appliquées à la lecture, comptées pour être dites à l'utilisateur plutôt que faites en silence (fiche M-10).
        int flipped = 0, degenerate = 0, withoutNormals = 0;
        var axisModes = new SortedSet<uint>();

        for (int record = 0; record <= system.Length - GeometrySize; record += 8)
        {
            if ((record & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
            ulong vertexPointer = ReadU64(system, record + 0x08);
            if (!TrySystemOffset(vertexPointer, system.Length, out int vertexDescriptor)) continue;
            if (!TryDescriptor(system, graphics, vertexPointer, 0x1601, out var vertexBuffer)) continue;

            ulong holderPointer = ReadU64(system, record + 0x40);
            if (!TrySystemOffset(holderPointer, system.Length, out int holderOffset) || holderOffset > system.Length - 8) continue;
            ulong indexPointer = ReadU64(system, holderOffset);
            if (!TryDescriptor(system, graphics, indexPointer, 0x1380, out var indexBuffer)) continue;
            if (!decoded.Add((vertexDescriptor, indexBuffer.DescriptorOffset))) continue;

            var geometry = DecodeGeometry(vertexBuffer.Data, indexBuffer.Data, ct);
            if ((long)(positions.Count / 3) + geometry.Positions.Length / 3 > MeshLimits.MaxVertices)
                throw new NotSupportedException($"Trop de sommets dans le drawable (maximum {MeshLimits.MaxVertices:N0}).");
            if ((long)indices.Count / 3 + geometry.Indices.Length / 3 > MeshLimits.MaxTriangles)
                throw new NotSupportedException($"Trop de triangles dans le drawable (maximum {MeshLimits.MaxTriangles:N0}).");

            int vertexBase = positions.Count / 3;
            int indexStart = indices.Count;
            positions.AddRange(geometry.Positions);
            foreach (int index in geometry.Indices) indices.Add(checked(vertexBase + index));
            flipped += geometry.Flipped;
            degenerate += geometry.Degenerate;
            if (geometry.Axis is { } axisMode) axisModes.Add(axisMode);
            if (geometry.Normals == null) { allHaveNormals = false; withoutNormals++; }
            else normals.AddRange(geometry.Normals);
            parts.Add(new MeshPart($"Géométrie {parts.Count + 1}", indexStart, geometry.Indices.Length));
        }

        if (parts.Count == 0)
            throw new NotSupportedException($"Ressource {resourceName} : aucune paire de tampons géométriques 0x1601/0x1380 reconnue.");

        var mesh = new MeshData(positions.ToArray(), indices.ToArray(), allHaveNormals ? normals.ToArray() : null, parts, resourceName);
        string corrections = $" Corrections appliquées à la lecture : {flipped:N0} triangle(s) sur {mesh.TriangleCount:N0} retourné(s) d'après les normales décodées";
        if (degenerate > 0) corrections += $" ; {degenerate:N0} triangle(s) dégénéré(s) ignoré(s)";
        if (axisModes.Count > 0) corrections += $" ; positions quantifiées : composantes permutées selon le mode d'axes {string.Join(", ", axisModes)} (2 : a b c, 1 : b c a, 0 : c b a)";
        if (withoutNormals > 0) corrections += $" ; {withoutNormals:N0} géométrie(s) sans normales décodées, ordre des triangles d'origine conservé";
        return new ParseResult(mesh, $"GTA VI RAGE {resourceName}", true,
            "Aperçu statique : géométries repérées via les enregistrements documentés; ordre, transformations et LOD du drawable non reconstitués. Textures, matériaux, skinning et animations non décodés."
            + corrections + ".");
    }

    private static string? FindResourceName(ReadOnlySpan<byte> system)
    {
        for (int i = 0; i + 4 <= system.Length; i++)
        {
            bool drawable = EqualsAsciiIgnoreCase(system.Slice(i, 4), ".#dr"u8);
            bool fragment = EqualsAsciiIgnoreCase(system.Slice(i, 4), ".#ft"u8);
            if (!drawable && !fragment) continue;

            int start = i;
            while (start > 0 && IsNameByte(system[start - 1])) start--;
            if (start == i) return system.Slice(i, 4).ToString();
            return Encoding.ASCII.GetString(system[start..(i + 4)]);
        }
        return null;
    }

    private static bool IsNameByte(byte value) =>
        value >= 'a' && value <= 'z'
        || value >= 'A' && value <= 'Z'
        || value >= '0' && value <= '9'
        || value == '_' || value == '-';

    private static bool EqualsAsciiIgnoreCase(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)
    {
        if (left.Length != right.Length) return false;
        for (int i = 0; i < left.Length; i++)
        {
            byte a = left[i], b = right[i];
            if (a >= 'A' && a <= 'Z') a = (byte)(a + ('a' - 'A'));
            if (b >= 'A' && b <= 'Z') b = (byte)(b + ('a' - 'A'));
            if (a != b) return false;
        }
        return true;
    }

    private static Geometry DecodeGeometry(ReadOnlySpan<byte> vertexData, ReadOnlySpan<byte> indexData, CancellationToken ct)
    {
        if (vertexData.Length < 0x80) throw new InvalidDataException("Mesh blob RAGE trop court pour la table de flux.");
        var offsets = new int[23];
        var formats = new byte[23];
        for (int slot = 0; slot < offsets.Length; slot++)
        {
            uint value = ReadU32(vertexData, slot * 4);
            if (value == 0) { offsets[slot] = -1; continue; }
            offsets[slot] = checked((int)((value >> 8) * 2));
            formats[slot] = (byte)value;
            if (offsets[slot] > vertexData.Length)
                throw new InvalidDataException($"Flux de sommet RAGE {slot} hors du tampon.");
        }

        int positionOffset = offsets[0];
        int positionStride;
        bool quantized;
        if (positionOffset == 0x80 && formats[0] == 0x42) { positionStride = 8; quantized = true; }
        else if (positionOffset == 0x60 && formats[0] == 0x63) { positionStride = 12; quantized = false; }
        else throw new NotSupportedException($"Format de positions RAGE non pris en charge (format 0x{formats[0]:X2}, offset 0x{positionOffset:X}).");

        int nextOffset = vertexData.Length;
        foreach (int offset in offsets)
            if (offset > positionOffset && offset < nextOffset) nextOffset = offset;
        int positionBytes = nextOffset - positionOffset;
        if (positionBytes <= 0 || positionBytes % positionStride != 0)
            throw new InvalidDataException("Taille de flux de positions RAGE incohérente.");
        int vertexCount = positionBytes / positionStride;
        if (vertexCount < 3 || vertexCount > MeshLimits.MaxVertices)
            throw new NotSupportedException($"Nombre de sommets RAGE non pris en charge ({vertexCount:N0}).");

        var positions = new float[vertexCount * 3];
        if (quantized) DecodeQuantizedPositions(vertexData, vertexCount, positions, ct);
        else DecodeFloatPositions(vertexData, positionOffset, vertexCount, positions, ct);

        float[]? normals = DecodeNormals(vertexData, offsets, formats, vertexCount, quantized, ct);
        int[] indices = DecodeMeshletIndices(indexData, vertexCount, out int degenerate, ct);
        int flipped = normals != null ? OrientTriangles(positions, normals, indices, ct) : 0;
        return new Geometry(positions, normals, indices, flipped, degenerate, quantized ? ReadU32(vertexData, 0x6C) : null);
    }

    private static void DecodeQuantizedPositions(ReadOnlySpan<byte> data, int vertexCount, float[] destination, CancellationToken ct)
    {
        if (data.Length < 0x7C) throw new InvalidDataException("En-tête de positions quantifiées RAGE tronqué.");
        float bx = ReadF32(data, 0x60), by = ReadF32(data, 0x64), bz = ReadF32(data, 0x68);
        uint axis = ReadU32(data, 0x6C);
        float sx = ReadF32(data, 0x70), sy = ReadF32(data, 0x74), sz = ReadF32(data, 0x78);
        if (axis > 2) throw new NotSupportedException($"Ordre d'axes RAGE inconnu ({axis}).");

        for (int i = 0; i < vertexCount; i++)
        {
            if ((i & 0x3FFF) == 0) ct.ThrowIfCancellationRequested();
            ulong q = ReadU64(data, 0x80 + i * 8);
            float a = ((q >> 16) & 0xFFFF) * 256f * sx + bx;
            float b = ((q >> 32) & 0xFFFF) * 256f * sy + by;
            float c = (q >> 48) * sz + bz;
            SetAxes(destination, i, a, b, c, axis);
        }
    }

    private static void DecodeFloatPositions(ReadOnlySpan<byte> data, int offset, int vertexCount, float[] destination, CancellationToken ct)
    {
        for (int i = 0; i < vertexCount; i++)
        {
            if ((i & 0x3FFF) == 0) ct.ThrowIfCancellationRequested();
            int at = offset + i * 12;
            destination[i * 3] = ReadF32(data, at);
            destination[i * 3 + 1] = ReadF32(data, at + 4);
            destination[i * 3 + 2] = ReadF32(data, at + 8);
        }
    }

    private static float[]? DecodeNormals(ReadOnlySpan<byte> data, int[] offsets, byte[] formats, int vertexCount, bool quantized, CancellationToken ct)
    {
        int offset = offsets[2];
        if (offset < 0) return null;
        int nextOffset = data.Length;
        foreach (int candidate in offsets)
            if (candidate > offset && candidate < nextOffset) nextOffset = candidate;
        var normals = new float[vertexCount * 3];
        if (formats[2] == 0x21)
        {
            if ((long)offset + (long)vertexCount * 4 > nextOffset) throw new InvalidDataException("Flux de normales RAGE tronqué ou chevauchant le flux suivant.");
            uint axis = quantized ? ReadU32(data, 0x6C) : 2;
            if (axis > 2) throw new NotSupportedException($"Ordre d'axes RAGE inconnu ({axis}).");
            for (int i = 0; i < vertexCount; i++)
            {
                if ((i & 0x3FFF) == 0) ct.ThrowIfCancellationRequested();
                uint packed = ReadU32(data, offset + i * 4);
                float x = (packed & 1023) / 1023f * 2f - 1f;
                float y = ((packed >> 10) & 1023) / 1023f * 2f - 1f;
                float z = 1f - Math.Abs(x) - Math.Abs(y);
                if (z < 0)
                {
                    float oldX = x;
                    x = (1f - Math.Abs(y)) * Sign(oldX);
                    y = (1f - Math.Abs(oldX)) * Sign(y);
                }
                float length = MathF.Sqrt(x * x + y * y + z * z);
                if (length > 1e-20f) { x /= length; y /= length; z /= length; }
                SetAxes(normals, i, x, y, z, axis);
            }
            return normals;
        }
        if (formats[2] == 0x63)
        {
            if ((long)offset + (long)vertexCount * 12 > nextOffset) throw new InvalidDataException("Flux de normales flottantes RAGE tronqué ou chevauchant le flux suivant.");
            for (int i = 0; i < vertexCount; i++)
            {
                if ((i & 0x3FFF) == 0) ct.ThrowIfCancellationRequested();
                int at = offset + i * 12;
                normals[i * 3] = ReadF32(data, at);
                normals[i * 3 + 1] = ReadF32(data, at + 4);
                normals[i * 3 + 2] = ReadF32(data, at + 8);
            }
            return normals;
        }
        throw new NotSupportedException($"Format de normales RAGE non pris en charge (0x{formats[2]:X2}).");
    }

    private static float Sign(float value) => value < 0 ? -1 : 1;

    /// <summary>Retourne les triangles dont le sens contredit les normales décodées ; renvoie leur nombre, pour le dire à l'utilisateur.</summary>
    private static int OrientTriangles(float[] positions, float[] normals, int[] indices, CancellationToken ct)
    {
        int flipped = 0;
        for (int i = 0; i < indices.Length; i += 3)
        {
            if ((i & 0x3FFF) == 0) ct.ThrowIfCancellationRequested();
            int ia = indices[i], ib = indices[i + 1], ic = indices[i + 2];
            int a = ia * 3, b = ib * 3, c = ic * 3;
            double ux = positions[b] - positions[a], uy = positions[b + 1] - positions[a + 1], uz = positions[b + 2] - positions[a + 2];
            double vx = positions[c] - positions[a], vy = positions[c + 1] - positions[a + 1], vz = positions[c + 2] - positions[a + 2];
            double nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
            double expectedX = normals[a] + normals[b] + normals[c];
            double expectedY = normals[a + 1] + normals[b + 1] + normals[c + 1];
            double expectedZ = normals[a + 2] + normals[b + 2] + normals[c + 2];
            if (nx * expectedX + ny * expectedY + nz * expectedZ < 0)
            {
                (indices[i + 1], indices[i + 2]) = (indices[i + 2], indices[i + 1]);
                flipped++;
            }
        }
        return flipped;
    }

    private static void SetAxes(float[] destination, int vertex, float a, float b, float c, uint axis)
    {
        int at = vertex * 3;
        switch (axis)
        {
            case 2: destination[at] = a; destination[at + 1] = b; destination[at + 2] = c; break;
            case 1: destination[at] = b; destination[at + 1] = c; destination[at + 2] = a; break;
            case 0: destination[at] = c; destination[at + 1] = b; destination[at + 2] = a; break;
        }
    }

    private static int[] DecodeMeshletIndices(ReadOnlySpan<byte> data, int vertexCount, out int degenerate, CancellationToken ct)
    {
        degenerate = 0;
        if (data.Length < 12) throw new InvalidDataException("Tampon d'indices meshlet RAGE tronqué.");
        int meshletCount = ReadU16(data, 0);
        int triangleCount = ReadU16(data, 4);
        int remapCount = ReadU16(data, 8);
        if (meshletCount == 0 || triangleCount == 0 || remapCount == 0)
            throw new InvalidDataException("Tampon d'indices meshlet RAGE vide.");

        long triangleDataOffsetLong = 0x0C + (long)meshletCount * 16;
        long remapDataOffsetLong = triangleDataOffsetLong + (long)triangleCount * 4;
        long required = remapDataOffsetLong + (long)remapCount * 2;
        if (required > data.Length) throw new InvalidDataException("Tampon meshlet RAGE tronqué selon ses compteurs.");
        int triangleDataOffset = (int)triangleDataOffsetLong;
        int remapDataOffset = (int)remapDataOffsetLong;

        var remapStarts = new int[meshletCount];
        var triangleStarts = new int[meshletCount];
        for (int i = 0; i < meshletCount; i++)
        {
            if ((i & 0x3FF) == 0) ct.ThrowIfCancellationRequested();
            int descriptor = 0x0C + i * 16;
            remapStarts[i] = ReadU16(data, descriptor + 4);
            triangleStarts[i] = ReadU16(data, descriptor + 6);
            if (remapStarts[i] > remapCount || triangleStarts[i] > triangleCount)
                throw new InvalidDataException("Descripteur meshlet RAGE hors limites.");
            if (i > 0 && (remapStarts[i] < remapStarts[i - 1] || triangleStarts[i] < triangleStarts[i - 1]))
                throw new InvalidDataException("Descripteurs meshlet RAGE non ordonnés.");
        }

        var output = new List<int>(triangleCount * 3);
        for (int i = 0; i < triangleCount; i++)
        {
            if ((i & 0x3FF) == 0) ct.ThrowIfCancellationRequested();
            uint packed = ReadU32(data, triangleDataOffset + i * 4);
            uint meshlet = packed >> 21;
            if (meshlet >= meshletCount) throw new InvalidDataException("Numéro de meshlet RAGE hors limites.");
            int m = (int)meshlet;
            int endTriangle = m + 1 < meshletCount ? triangleStarts[m + 1] : triangleCount;
            if (i < triangleStarts[m] || i >= endTriangle)
                throw new InvalidDataException("Table des triangles meshlet RAGE incohérente.");

            int remapEnd = m + 1 < meshletCount ? remapStarts[m + 1] : remapCount;
            int a = Resolve((int)(packed & 0x7F), remapStarts[m], remapEnd, data, remapDataOffset, vertexCount);
            int b = Resolve((int)((packed >> 7) & 0x7F), remapStarts[m], remapEnd, data, remapDataOffset, vertexCount);
            int c = Resolve((int)((packed >> 14) & 0x7F), remapStarts[m], remapEnd, data, remapDataOffset, vertexCount);
            if (a == b || b == c || a == c) { degenerate++; continue; }
            output.Add(a); output.Add(b); output.Add(c);
        }
        if (output.Count == 0) throw new InvalidDataException("Le tampon meshlet RAGE ne contient aucun triangle non dégénéré.");
        return output.ToArray();
    }

    private static int Resolve(int local, int remapStart, int remapEnd, ReadOnlySpan<byte> data, int remapDataOffset, int vertexCount)
    {
        int remapIndex = remapStart + local;
        if (remapIndex < remapStart || remapIndex >= remapEnd)
            throw new InvalidDataException("Indice local hors de la table de remappage meshlet RAGE.");
        int vertex = ReadU16(data, remapDataOffset + remapIndex * 2);
        if ((uint)vertex >= (uint)vertexCount)
            throw new InvalidDataException("Indice de sommet meshlet RAGE hors limites.");
        return vertex;
    }

    private static bool TryDescriptor(ReadOnlySpan<byte> system, ReadOnlySpan<byte> graphics, ulong pointer, uint expectedFlags, out BufferDescriptor descriptor)
    {
        descriptor = default;
        if (!TrySystemOffset(pointer, system.Length, out int offset) || offset > system.Length - 0x20) return false;
        if (ReadU32(system, offset + 0x10) != expectedFlags) return false;
        ulong graphicsPointer = ReadU64(system, offset + 0x18);
        if ((graphicsPointer >> 32) != 0 || (graphicsPointer & 0xF0000000UL) != 0x60000000UL) return false;
        int graphicsOffset = (int)(graphicsPointer & 0x0FFFFFFFUL);
        long byteLength = (long)ReadU32(system, offset + 8) * 4;
        if (byteLength <= 0 || byteLength > int.MaxValue || graphicsOffset > graphics.Length - byteLength) return false;
        descriptor = new BufferDescriptor(offset, graphics.Slice(graphicsOffset, (int)byteLength));
        return true;
    }

    private static bool TrySystemOffset(ulong pointer, int pageLength, out int offset)
    {
        offset = 0;
        if ((pointer >> 32) != 0 || (pointer & 0xF0000000UL) != 0x50000000UL) return false;
        ulong raw = pointer & 0x0FFFFFFFUL;
        if (raw > (ulong)pageLength) return false;
        offset = (int)raw;
        return true;
    }

    private static ushort ReadU16(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(offset, 2));
    private static uint ReadU32(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));
    private static ulong ReadU64(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(offset, 8));
    private static float ReadF32(ReadOnlySpan<byte> data, int offset) => BitConverter.Int32BitsToSingle(unchecked((int)ReadU32(data, offset)));

    private readonly ref struct BufferDescriptor
    {
        public BufferDescriptor(int descriptorOffset, ReadOnlySpan<byte> data)
        {
            DescriptorOffset = descriptorOffset;
            Data = data;
        }

        public int DescriptorOffset { get; }
        public ReadOnlySpan<byte> Data { get; }
    }

    private sealed record Geometry(float[] Positions, float[]? Normals, int[] Indices, int Flipped, int Degenerate, uint? Axis);
}
