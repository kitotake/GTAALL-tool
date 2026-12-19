using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using GtaAll.Core.Formats;
using GtaAll.Core.Resources;

/// <summary>Petites archives RPF7 synthétiques et aides communes à <c>Rpf7LimitsTests</c> et <c>Rpf7NestedTests</c>.</summary>
static class Rpf7Synth
{
    public enum Kind { Stored, Deflate, Resource }

    public sealed record Entry(string Name, byte[] Data, Kind Kind = Kind.Stored)
    {
        /// <summary>Secteur imposé (relatif à l'archive) ; la charge utile n'est alors pas écrite.</summary>
        public uint? Sector { get; init; }
    }

    public static byte[] Deflate(byte[] data)
    {
        using var buffer = new MemoryStream();
        using (var deflate = new DeflateStream(buffer, CompressionLevel.Optimal, true)) deflate.Write(data);
        return buffer.ToArray();
    }

    /// <summary>Ressource dont la taille est dans son propre en-tête de 16 octets (sentinelle 0xFFFFFF dans l'index).</summary>
    public static byte[] Resource(byte[] payload)
    {
        var data = new byte[16 + payload.Length];
        payload.CopyTo(data, 16);
        int size = data.Length;
        data[7] = (byte)size; data[14] = (byte)(size >> 8); data[5] = (byte)(size >> 16); data[2] = (byte)(size >> 24);
        return data;
    }

    public static byte[] Image(uint[] records, byte[] names, List<(long Offset, byte[] Data)> body)
    {
        int count = records.Length / 4;
        long indexEnd = 16 + count * 16L + names.Length;
        var image = new byte[Math.Max(indexEnd, body.Count == 0 ? 0 : body.Max(b => b.Offset + b.Data.Length))];
        Rpf7Header.Magic.CopyTo(image, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(4), (uint)count);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(8), (uint)names.Length);
        for (int i = 0; i < records.Length; i++) BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(16 + i * 4), records[i]);
        names.CopyTo(image, 16 + count * 16);
        foreach (var (offset, data) in body) data.CopyTo(image, offset);
        return image;
    }

    public static uint Name(MemoryStream names, string name)
    {
        uint offset = (uint)names.Length;
        names.Write(Encoding.UTF8.GetBytes(name));
        names.WriteByte(0);
        return offset;
    }

    /// <summary>Archive à un seul niveau : la racine et ses fichiers.</summary>
    public static byte[] Rpf7(params Entry[] files)
    {
        var names = new MemoryStream();
        names.WriteByte(0);
        var offsets = files.Select(f => Name(names, f.Name)).ToArray();
        var records = new uint[(files.Length + 1) * 4];
        records[1] = 0x7FFFFF00; records[2] = 1; records[3] = (uint)files.Length;
        long next = (16 + records.Length * 4L + names.Length + 511) / 512;
        var body = new List<(long, byte[])>();
        for (int i = 0; i < files.Length; i++)
        {
            var f = files[i];
            var data = f.Kind switch { Kind.Deflate => Deflate(f.Data), Kind.Resource => Resource(f.Data), _ => f.Data };
            uint packed = f.Kind switch { Kind.Deflate => (uint)data.Length, Kind.Resource => 0xFFFFFF, _ => 0 };
            uint sector = f.Sector ?? (uint)next;
            if (f.Sector == null) { body.Add((next * 512, data)); next += Math.Max(1, (data.Length + 511) / 512); }
            int r = (i + 1) * 4;
            records[r] = offsets[i] | (packed << 16);
            records[r + 1] = ((packed >> 16) & 0xFF) | (sector << 8) | (f.Kind == Kind.Resource ? 0x80000000 : 0);
            records[r + 2] = f.Kind == Kind.Resource ? 0 : (uint)f.Data.Length;
        }
        return Image(records, names.ToArray(), body);
    }

    /// <summary>Chaîne de <paramref name="depth"/> dossiers, puis <paramref name="files"/> fichiers vides dans le dernier.</summary>
    public static byte[] Deep(int depth, int nameLength, int files)
    {
        var names = new MemoryStream();
        names.WriteByte(0);
        uint dir = Name(names, new string('d', nameLength));
        var fileNames = Enumerable.Range(0, files).Select(i => Name(names, $"f{i}")).ToArray();
        var records = new uint[(depth + 1 + files) * 4];
        for (int i = 0; i <= depth; i++)
        {
            records[i * 4] = i == 0 ? 0 : dir;
            records[i * 4 + 1] = 0x7FFFFF00;
            records[i * 4 + 2] = (uint)(i + 1);
            records[i * 4 + 3] = (uint)(i == depth ? files : 1);
        }
        for (int i = 0; i < files; i++) records[(depth + 1 + i) * 4] = fileNames[i];
        return Image(records, names.ToArray(), new());
    }

    public static string Save(string dir, string name, byte[] data)
    {
        var path = Path.Combine(dir, name);
        File.WriteAllBytes(path, data);
        return path;
    }

    public static ResourceItem Item(IResourceContainer container, string name) => container.GetChildren("").Single(i => i.Name == name);

    public static byte[] Read(IResourceContainer container, string name)
    {
        using var stream = container.OpenRead(Item(container, name));
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    public static bool Same(byte[] a, byte[] b) => a.AsSpan().SequenceEqual(b);

    public static bool Refused<TEx>(Action action, out string message) where TEx : Exception
    {
        try { action(); message = ""; return false; }
        catch (TEx ex) { message = ex.Message; return true; }
    }

    public static string Listing(IResourceContainer container) =>
        string.Join("|", container.EnumerateFiles("").Select(i => $"{i.Path};{i.Size};{i.PackedSize};{i.Detail};{i.Unavailable}").Order());
}
