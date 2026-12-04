using System.Text.Json;

/// <summary>Aides communes des tests : compteur d'échecs, fichiers de référence, dossiers temporaires.</summary>
static class T
{
    public static int Fails;
    public static int Passed;
    public static void Check(bool ok, string name)
    {
        Console.WriteLine($"{(ok ? "OK  " : "FAIL")} {name}");
        if (ok) Passed++; else Fails++;
    }

    public static readonly string Data = Path.Combine(AppContext.BaseDirectory, "TestData");
    public static byte[] Bytes(string name) => File.ReadAllBytes(Path.Combine(Data, name));
    public static string Sha1(byte[] b) => Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(b)).ToLowerInvariant();

    public sealed record ImageEntry(int w, int h, string sha1);
    public sealed record AudioEntry(int sr, int ch, int frames, string? @ref);
    public sealed record Manifest(Dictionary<string, ImageEntry> images, Dictionary<string, AudioEntry> audio);
    public sealed record ModelEntry(int tris, double[] bmin, double[] bmax, double area, double? volume, int[]? color);
    public static readonly Dictionary<string, ModelEntry> MM = JsonSerializer.Deserialize<Dictionary<string, ModelEntry>>(File.ReadAllText(Path.Combine(Data, "model_manifest.json")))!;
    public static readonly Manifest M = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(Path.Combine(Data, "manifest.json")))!;

    public static string TempDir(string name)
    {
        var d = Path.Combine(Path.GetTempPath(), "gtaall_viewer_" + name + "_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(d);
        return d;
    }

    public static short[] Shorts(byte[] raw) { var o = new short[raw.Length / 2]; Buffer.BlockCopy(raw, 0, o, 0, raw.Length); return o; }
}
