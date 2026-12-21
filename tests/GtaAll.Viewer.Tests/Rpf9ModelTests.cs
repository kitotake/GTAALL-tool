using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using GtaAll.Archives;
using GtaAll.Core.Formats;
using GtaAll.Core.Media;
using GtaAll.Core.Resources;
using GtaAll.Models;
using static T;

static class Rpf9ModelTests
{
    public static void Run()
    {
        TestPageReassembly();
        TestStaticDrawableDecoder();
    }

    private static void TestPageReassembly()
    {
        var exact = new byte[64];
        BinaryPrimitives.WriteUInt64LittleEndian(exact.AsSpan(8, 8), 0x50000040);
        byte[] graphics = { 9, 8, 7 };
        CheckPageStreams(new[] { exact, graphics }, exact, graphics, "page système exactement à la limite du page-map", testContainer: true);
        CheckPageStreams(new[] { exact }, exact, Array.Empty<byte>(), "ressource sans page graphique");

        var continuationRoot = new byte[64];
        BinaryPrimitives.WriteUInt64LittleEndian(continuationRoot.AsSpan(8, 8), 0x50000040);
        BinaryPrimitives.WriteUInt64LittleEndian(continuationRoot.AsSpan(16, 8), 0x50000040);
        byte[] continuation = { 1, 2, 3, 4 };
        CheckPageStreams(new[] { continuationRoot, continuation, graphics },
            continuationRoot.Concat(continuation).ToArray(), graphics,
            "deux pointeurs 4-alignés gardent le flux de continuation dans la page système");

        var splitRoot = new byte[32];
        BinaryPrimitives.WriteUInt64LittleEndian(splitRoot.AsSpan(8, 8), 0x50000030);
        byte[] splitTail = Enumerable.Range(1, 32).Select(x => (byte)x).ToArray();
        CheckPageStreams(new[] { splitRoot, splitTail, graphics },
            splitRoot.Concat(splitTail).ToArray(), graphics,
            "page-map situé au milieu d'un flux, page système répartie sur deux flux zlib");

        var onePointer = new byte[64];
        BinaryPrimitives.WriteUInt64LittleEndian(onePointer.AsSpan(8, 8), 0x50000040);
        CheckPageStreams(new[] { onePointer, continuation, graphics }, onePointer,
            continuation.Concat(graphics).ToArray(),
            "un seul pointeur vers une continuation ne suffit pas au seuil documenté");

        var invalidMap = new byte[64];
        BinaryPrimitives.WriteUInt64LittleEndian(invalidMap.AsSpan(8, 8), 0x60000040);
        CheckInvalidPages(new[] { invalidMap }, "pointeur de page-map graphique refusé");
        var shortSystem = new byte[64];
        BinaryPrimitives.WriteUInt64LittleEndian(shortSystem.AsSpan(8, 8), 0x50000100);
        CheckInvalidPages(new[] { shortSystem }, "flux système arrêté avant l'offset de page-map");
        CheckCorruptCompressedStream(truncated: false);
        CheckCorruptCompressedStream(truncated: true);
    }

    private static void TestStaticDrawableDecoder()
    {
        try
        {
            var pages = SyntheticDrawable();
            var (mesh, format, zUp) = ModelFormats.ReadRageResource(pages);
            Check(format.Contains(".#dr", StringComparison.Ordinal) && zUp,
                "GTA VI : le suffixe .#dr est reconnu et l'axe vertical RAGE est Z");
            Check(mesh.VertexCount == 3 && mesh.TriangleCount == 1 && mesh.Parts.Count == 1,
                "GTA VI : le maillage float + meshlet est converti en MeshData, triangle dégénéré supprimé");
            Check(Math.Abs(mesh.SurfaceArea() - 0.5) < 1e-6,
                "GTA VI : positions float et remappage meshlet produisent la géométrie attendue");

            for (uint axis = 0; axis <= 2; axis++)
            {
                var (axisMesh, _, _) = ModelFormats.ReadRageResource(SyntheticDrawable(quantized: true, axisMode: axis));
                bool bounds = axisMesh.Min.Zip(new[] { 0f, 0f, 0f }).All(v => Math.Abs(v.First - v.Second) < 1e-5)
                    && axisMesh.Max.Zip(new[] { 1f, 1f, 0f }).All(v => Math.Abs(v.First - v.Second) < 1e-5);
                Check(axisMesh.VertexCount == 3 && axisMesh.TriangleCount == 1 && bounds,
                    $"GTA VI : positions quantifiées et ordre d'axes documenté {axis} produisent les mêmes bornes");
            }

            var reversePages = SyntheticDrawable(quantized: true, reverseWinding: true);
            var reverseMesh = ModelFormats.ReadRageResource(reversePages).Mesh;
            int[] reverse = reverseMesh.Indices;
            double faceZ = FaceNormalZ(reverseMesh, reverse[0], reverse[1], reverse[2]);
            Check(reverseMesh.HasNormals && faceZ > 0,
                "GTA VI : winding meshlet inversé réorienté selon les normales décodées");

            var archivePath = WriteResourceArchive(pages);
            try
            {
                var entry = new Rpf9Entry
                {
                    Offset = 0,
                    EndOffset = new FileInfo(archivePath).Length,
                    InflatedSize = pages.SystemPage.Length + pages.GraphicsPage.Length,
                    StreamCount = 2,
                    Kind = EntryKind.RageObj
                };
                var index = new Rpf9Index
                {
                    ArchivePath = archivePath,
                    ArchiveLength = new FileInfo(archivePath).Length,
                    Entries = new List<Rpf9Entry> { entry }
                };
                using var container = new Rpf9Container(archivePath, index);
                var item = container.GetChildren("").Single();
                var registry = new ResourceRegistry();
                registry.Register(new ModelsModule());
                var preview = registry.LoadPreview(container, item, null, default);
                Check(preview is ModelContent { Mesh.TriangleCount: 1, ZUp: true },
                    "Parcours intégré : élément RPF9 -> IRageResourcePageSource -> ModelHandler -> ModelContent");
            }
            finally { try { File.Delete(archivePath); } catch (IOException) { } }

            var unsupported = SyntheticDrawable("#dd");
            bool rejected = false;
            try { ModelFormats.ReadRageResource(unsupported); }
            catch (NotSupportedException ex) { rejected = ex.Message.Contains(".#dr", StringComparison.Ordinal) && ex.Message.Contains(".#ft", StringComparison.Ordinal); }
            Check(rejected, "GTA VI : un type de ressource non pris en charge est refusé avec les types gérés précisés");

            var badIndexGraphics = pages.GraphicsPage.ToArray();
            BinaryPrimitives.WriteUInt16LittleEndian(badIndexGraphics.AsSpan(0x200 + 0x24 + 4), 3);
            Check(Throws<InvalidDataException>(() => ModelFormats.ReadRageResource(new RageResourcePages(pages.SystemPage.ToArray(), badIndexGraphics))),
                "GTA VI : remappage meshlet vers un sommet hors limites refusé");

            var badAxisGraphics = SyntheticDrawable(quantized: true).GraphicsPage.ToArray();
            BinaryPrimitives.WriteUInt32LittleEndian(badAxisGraphics.AsSpan(0x100 + 0x6C), 3);
            Check(Throws<NotSupportedException>(() => ModelFormats.ReadRageResource(new RageResourcePages(SyntheticDrawable(quantized: true).SystemPage.ToArray(), badAxisGraphics))),
                "GTA VI : valeur d'axe inconnue refusée explicitement");

            var badPositionGraphics = pages.GraphicsPage.ToArray();
            WriteFloat(badPositionGraphics, 0x100 + 0x60, float.NaN);
            Check(Throws<InvalidDataException>(() => ModelFormats.ReadRageResource(new RageResourcePages(pages.SystemPage.ToArray(), badPositionGraphics))),
                "GTA VI : position non finie refusée par MeshData");

            var shortVertexSystem = pages.SystemPage.ToArray();
            BinaryPrimitives.WriteUInt32LittleEndian(shortVertexSystem.AsSpan(0x200 + 8), 8);
            Check(Throws<InvalidDataException>(() => ModelFormats.ReadRageResource(new RageResourcePages(shortVertexSystem, pages.GraphicsPage.ToArray()))),
                "GTA VI : descriptor de mesh blob trop court refusé");

            var shortIndexSystem = pages.SystemPage.ToArray();
            BinaryPrimitives.WriteUInt32LittleEndian(shortIndexSystem.AsSpan(0x240 + 8), 6);
            Check(Throws<InvalidDataException>(() => ModelFormats.ReadRageResource(new RageResourcePages(shortIndexSystem, pages.GraphicsPage.ToArray()))),
                "GTA VI : tampon meshlet tronqué selon sa taille de descriptor refusé");

            var badFormatGraphics = pages.GraphicsPage.ToArray();
            BinaryPrimitives.WriteUInt32LittleEndian(badFormatGraphics.AsSpan(0x100), 0x3055);
            Check(Throws<NotSupportedException>(() => ModelFormats.ReadRageResource(new RageResourcePages(pages.SystemPage.ToArray(), badFormatGraphics))),
                "GTA VI : format de flux de sommets inconnu refusé explicitement");
        }
        catch (Exception ex) { Check(false, $"GTA VI : décodeur synthétique a échoué ({ex.GetType().Name}: {ex.Message})"); }
    }

    internal static RageResourcePages SyntheticDrawable(string suffix = ".#dr", bool quantized = false, uint axisMode = 2, bool reverseWinding = false)
    {
        var system = new byte[0x500];
        BinaryPrimitives.WriteUInt64LittleEndian(system.AsSpan(8, 8), 0x50000040);
        const int record = 0x80, vertexDescriptor = 0x200, indexDescriptor = 0x240, holder = 0x300;
        BinaryPrimitives.WriteUInt64LittleEndian(system.AsSpan(record + 8, 8), 0x50000200);
        BinaryPrimitives.WriteUInt64LittleEndian(system.AsSpan(record + 0x40, 8), 0x50000300);
        BinaryPrimitives.WriteUInt64LittleEndian(system.AsSpan(holder, 8), 0x50000240);
        int vertexSize = quantized ? 0xA8 : 0x90;
        WriteDescriptor(system, vertexDescriptor, (uint)(vertexSize / 4), 0x1601, 0x60000100);
        WriteDescriptor(system, indexDescriptor, 11, 0x1380, 0x60000200);
        Encoding.ASCII.GetBytes("synthetic" + suffix + "\0").CopyTo(system, 0x400);

        var graphics = new byte[0x300];
        var vertices = graphics.AsSpan(0x100, vertexSize);
        if (quantized)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(vertices, 0x4042);
            BinaryPrimitives.WriteUInt32LittleEndian(vertices[4..], 0x4C26);
            BinaryPrimitives.WriteUInt32LittleEndian(vertices[8..], 0x4C21);
            WriteFloat(vertices, 0x60, -1);
            WriteFloat(vertices, 0x64, -2);
            WriteFloat(vertices, 0x68, 0);
            BinaryPrimitives.WriteUInt32LittleEndian(vertices[0x6C..], axisMode);
            WriteFloat(vertices, 0x70, 1f / 256);
            WriteFloat(vertices, 0x74, 1f / 256);
            WriteFloat(vertices, 0x78, 1f / 65535);
            ulong[][] rawByAxis =
            {
                new[] { (1UL << 16) | (2UL << 32), (1UL << 16) | (2UL << 32) | (65535UL << 48), (1UL << 16) | (3UL << 32) },
                new[] { (1UL << 16) | (2UL << 32), (1UL << 16) | (3UL << 32), (1UL << 16) | (2UL << 32) | (65535UL << 48) },
                new[] { (1UL << 16) | (2UL << 32), (2UL << 16) | (2UL << 32), (1UL << 16) | (3UL << 32) }
            };
            ulong[] points = rawByAxis[axisMode <= 2 ? axisMode : 2];
            for (int i = 0; i < points.Length; i++)
                BinaryPrimitives.WriteUInt64LittleEndian(vertices[(0x80 + i * 8)..], points[i]);
            uint normal = 512u | (512u << 10);
            for (int i = 0; i < 3; i++)
                BinaryPrimitives.WriteUInt32LittleEndian(vertices[(0x98 + i * 4)..], normal);
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(vertices, 0x3063);
            BinaryPrimitives.WriteUInt32LittleEndian(vertices[4..], 0x4226);
            float[] points = { 0, 0, 0, 1, 0, 0, 0, 1, 0 };
            for (int i = 0; i < points.Length; i++)
                WriteFloat(vertices, 0x60 + i * 4, points[i]);
        }

        var meshlets = graphics.AsSpan(0x200, 44);
        BinaryPrimitives.WriteUInt16LittleEndian(meshlets, 1);
        BinaryPrimitives.WriteUInt16LittleEndian(meshlets[4..], 2);
        BinaryPrimitives.WriteUInt16LittleEndian(meshlets[8..], 3);
        BinaryPrimitives.WriteUInt16LittleEndian(meshlets[(0x0C + 4)..], 0);
        BinaryPrimitives.WriteUInt16LittleEndian(meshlets[(0x0C + 6)..], 0);
        int triangleOffset = 0x0C + 16;
        BinaryPrimitives.WriteUInt32LittleEndian(meshlets[triangleOffset..], reverseWinding ? (2u << 7) | (1u << 14) : (1u << 7) | (2u << 14));
        BinaryPrimitives.WriteUInt32LittleEndian(meshlets[(triangleOffset + 4)..], 2u << 14);
        int remapOffset = triangleOffset + 8;
        BinaryPrimitives.WriteUInt16LittleEndian(meshlets[remapOffset..], 0);
        BinaryPrimitives.WriteUInt16LittleEndian(meshlets[(remapOffset + 2)..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(meshlets[(remapOffset + 4)..], 2);
        return new RageResourcePages(system, graphics);
    }

    private static void CheckPageStreams(byte[][] streams, byte[] expectedSystem, byte[] expectedGraphics, string label, bool testContainer = false)
    {
        string path = WriteArchive(streams, out var entry);
        try
        {
            var source = new Rpf9RageResourceSource(path, entry);
            var pages = source.ReadPages(default);
            Check(pages.SystemPage.Span.SequenceEqual(expectedSystem) && pages.GraphicsPage.Span.SequenceEqual(expectedGraphics),
                $"RPF9 RAGE : {label}");
            if (testContainer)
            {
                using var container = new Rpf9Container(path, new Rpf9Index
                {
                    ArchivePath = path,
                    ArchiveLength = new FileInfo(path).Length,
                    Entries = new List<Rpf9Entry> { entry }
                });
                using var raw = container.OpenRead(container.GetChildren("").Single());
                var flattened = new byte[(int)raw.Length];
                raw.ReadExactly(flattened);
                Check(flattened.AsSpan().SequenceEqual(expectedSystem.Concat(expectedGraphics).ToArray()),
                    "RPF9 RAGE : Rpf9Container.OpenRead conserve les pages concaténées pour l'export brut");
            }
        }
        catch (Exception ex) { Check(false, $"RPF9 RAGE : {label} ({ex.GetType().Name}: {ex.Message})"); }
        finally { try { File.Delete(path); } catch (IOException) { } }
    }

    private static void CheckInvalidPages(byte[][] streams, string label)
    {
        string path = WriteArchive(streams, out var entry);
        try
        {
            var source = new Rpf9RageResourceSource(path, entry);
            Check(Throws<InvalidDataException>(() => source.ReadPages(default)), $"RPF9 RAGE : {label}");
        }
        finally { try { File.Delete(path); } catch (IOException) { } }
    }

    private static void CheckCorruptCompressedStream(bool truncated)
    {
        string path = Path.Combine(Path.GetTempPath(), $"gtaall-corrupt-{Guid.NewGuid():N}.rpf");
        try
        {
            byte[] compressed;
            using (var buffer = new MemoryStream())
            {
                using (var zlib = new ZLibStream(buffer, CompressionLevel.SmallestSize, leaveOpen: true))
                    zlib.Write(new byte[64]);
                compressed = buffer.ToArray();
            }
            if (truncated) compressed = compressed[..^2];
            else compressed[^1] ^= 0xFF;
            File.WriteAllBytes(path, compressed);
            var entry = new Rpf9Entry
            {
                Offset = 0,
                EndOffset = compressed.Length,
                InflatedSize = 64,
                StreamCount = 1,
                Kind = EntryKind.RageObj
            };
            var source = new Rpf9RageResourceSource(path, entry);
            Check(Throws<InvalidDataException>(() => source.ReadPages(default)),
                truncated ? "RPF9 RAGE : zlib tronqué refusé" : "RPF9 RAGE : checksum zlib corrompu refusé");
        }
        finally { try { File.Delete(path); } catch (IOException) { } }
    }

    private static string WriteResourceArchive(RageResourcePages pages) =>
        WriteArchive(new[] { pages.SystemPage.ToArray(), pages.GraphicsPage.ToArray() }, out _);

    private static string WriteArchive(byte[][] streams, out Rpf9Entry entry)
    {
        string path = Path.Combine(Path.GetTempPath(), $"gtaall-pages-{Guid.NewGuid():N}.rpf");
        using (var file = File.Create(path))
            foreach (byte[] stream in streams) WriteStream(file, stream);
        entry = new Rpf9Entry
        {
            Offset = 0,
            EndOffset = new FileInfo(path).Length,
            InflatedSize = streams.Sum(s => (long)s.Length),
            StreamCount = streams.Length,
            Kind = EntryKind.RageObj
        };
        return path;
    }

    private static double FaceNormalZ(MeshData mesh, int ia, int ib, int ic)
    {
        int a = ia * 3, b = ib * 3, c = ic * 3;
        double ux = mesh.Positions[b] - mesh.Positions[a], uy = mesh.Positions[b + 1] - mesh.Positions[a + 1];
        double vx = mesh.Positions[c] - mesh.Positions[a], vy = mesh.Positions[c + 1] - mesh.Positions[a + 1];
        return ux * vy - uy * vx;
    }

    private static bool Throws<TException>(Action action) where TException : Exception
    {
        try { action(); return false; }
        catch (TException) { return true; }
        catch { return false; }
    }

    private static void WriteFloat(Span<byte> destination, int offset, float value) =>
        BinaryPrimitives.WriteInt32LittleEndian(destination[offset..], BitConverter.SingleToInt32Bits(value));

    private static void WriteDescriptor(Span<byte> system, int offset, uint sizeDwords, uint flags, ulong graphicsPointer)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(system[(offset + 8)..], sizeDwords);
        BinaryPrimitives.WriteUInt32LittleEndian(system[(offset + 0x10)..], flags);
        BinaryPrimitives.WriteUInt64LittleEndian(system[(offset + 0x18)..], graphicsPointer);
    }

    private static void WriteStream(Stream output, byte[] data)
    {
        using (var zlib = new ZLibStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
            zlib.Write(data);
        while (output.Position % 16 != 0) output.WriteByte(0);
    }

}
