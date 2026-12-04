using System.Buffers.Binary;
using System.Text;
using GtaAll.Core.Media;

namespace GtaAll.Models;

/// <summary>STL binaire et ASCII (détection par la taille, pas par le mot « solid », que des fichiers binaires utilisent aussi). Les sommets identiques sont soudés.</summary>
internal static class StlFormat
{
    public static ParseResult Parse(byte[] data)
    {
        bool binary = false; uint n = 0;
        if (data.Length >= 84)
        {
            n = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(80, 4));
            if (84L + 50L * n == data.Length) binary = true;
        }
        if (!binary)
        {
            var head = Encoding.ASCII.GetString(data, 0, Math.Min(data.Length, 4096));
            bool asciiLike = head.TrimStart().StartsWith("solid", StringComparison.OrdinalIgnoreCase) && (head.Contains("facet") || head.Contains("vertex") || head.Contains("endsolid"));
            if (asciiLike) return ParseAscii(data);
            if (data.Length >= 84 && 84L + 50L * n < data.Length) binary = true;   // octets en trop à la fin : fréquent
            else if (data.Length >= 84) throw new InvalidDataException($"STL binaire tronqué : l'en-tête annonce {n:N0} triangles ({84L + 50L * n:N0} octets) mais le fichier fait {data.Length:N0} octets.");
            else throw new InvalidDataException("Fichier STL non reconnu (ni ASCII « solid », ni binaire).");
        }
        if (n == 0) throw new InvalidDataException("STL sans triangle.");
        if (n > MeshLimits.MaxTriangles) throw new NotSupportedException($"Trop de triangles ({n:N0}, maximum {MeshLimits.MaxTriangles:N0}).");

        var welder = new Welder((int)Math.Min(n * 3, 1 << 22));
        var idx = new int[n * 3];
        for (int t = 0; t < n; t++)
        {
            int off = 84 + t * 50 + 12;   // on saute la normale : elle est recalculée, celle du fichier est souvent fausse
            for (int k = 0; k < 3; k++)
            {
                float x = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(off + k * 12, 4)), y = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(off + k * 12 + 4, 4)), z = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(off + k * 12 + 8, 4));
                idx[t * 3 + k] = welder.Add(x, y, z);
            }
        }
        return new ParseResult(new MeshData(welder.ToArray(), idx), "STL binaire", ZUp: true);
    }

    private static ParseResult ParseAscii(byte[] data)
    {
        var welder = new Welder(1 << 12); var idx = new List<int>();
        var lr = new LineReader(data); string name = "";
        while (lr.Next(out var line))
        {
            var rest = line;
            if (!LineReader.Token(ref rest, out var cmd)) continue;
            if (cmd.SequenceEqual("vertex"u8))
            {
                var c = new float[3];
                for (int k = 0; k < 3; k++)
                    if (!LineReader.Token(ref rest, out var t) || !LineReader.ParseFloat(t, out c[k])) throw new InvalidDataException($"STL ASCII ligne {lr.LineNumber} : coordonnée invalide.");
                idx.Add(welder.Add(c[0], c[1], c[2]));
                if (idx.Count / 3 > MeshLimits.MaxTriangles) throw new NotSupportedException($"Trop de triangles (maximum {MeshLimits.MaxTriangles:N0}).");
            }
            else if (cmd.SequenceEqual("solid"u8) && name.Length == 0) name = Encoding.ASCII.GetString(LineReader.Trim(rest));
        }
        if (idx.Count == 0) throw new InvalidDataException("STL ASCII sans sommet.");
        if (idx.Count % 3 != 0) throw new InvalidDataException("STL ASCII : le nombre de sommets n'est pas un multiple de 3.");
        return new ParseResult(new MeshData(welder.ToArray(), idx.ToArray(), name: name), "STL ASCII", ZUp: true);
    }

    public static void Write(MeshData m, Stream dst)
    {
        uint n = (uint)m.TriangleCount;
        var header = new byte[80]; Encoding.ASCII.GetBytes("GTAALL-tool").CopyTo(header, 0);
        dst.Write(header);
        Span<byte> u = stackalloc byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(u, n); dst.Write(u);
        var rec = new byte[50];
        for (int t = 0; t < m.Indices.Length; t += 3)
        {
            int a = m.Indices[t] * 3, b = m.Indices[t + 1] * 3, c = m.Indices[t + 2] * 3;
            double ux = m.Positions[b] - m.Positions[a], uy = m.Positions[b + 1] - m.Positions[a + 1], uz = m.Positions[b + 2] - m.Positions[a + 2];
            double vx = m.Positions[c] - m.Positions[a], vy = m.Positions[c + 1] - m.Positions[a + 1], vz = m.Positions[c + 2] - m.Positions[a + 2];
            double nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx, len = Math.Sqrt(nx * nx + ny * ny + nz * nz);
            if (len > 1e-30) { nx /= len; ny /= len; nz /= len; } else { nx = ny = nz = 0; }
            BinaryPrimitives.WriteSingleLittleEndian(rec.AsSpan(0), (float)nx); BinaryPrimitives.WriteSingleLittleEndian(rec.AsSpan(4), (float)ny); BinaryPrimitives.WriteSingleLittleEndian(rec.AsSpan(8), (float)nz);
            int o = 12;
            foreach (var p in new[] { a, b, c })
                for (int k = 0; k < 3; k++) { BinaryPrimitives.WriteSingleLittleEndian(rec.AsSpan(o), m.Positions[p + k]); o += 4; }
            rec[48] = rec[49] = 0;
            dst.Write(rec);
        }
    }
}

/// <summary>Soude les sommets de positions identiques (comparaison exacte des bits ; -0 et +0 sont confondus).</summary>
internal sealed class Welder
{
    private readonly Dictionary<(int, int, int), int> _map;
    private readonly List<float> _pos = new();
    public Welder(int capacity) => _map = new Dictionary<(int, int, int), int>(capacity);

    public int Add(float x, float y, float z)
    {
        x += 0f; y += 0f; z += 0f;   // -0 devient +0
        var key = (BitConverter.SingleToInt32Bits(x), BitConverter.SingleToInt32Bits(y), BitConverter.SingleToInt32Bits(z));
        if (_map.TryGetValue(key, out int i)) return i;
        i = _pos.Count / 3; _map[key] = i; _pos.Add(x); _pos.Add(y); _pos.Add(z);
        return i;
    }

    public float[] ToArray() => _pos.ToArray();
}
