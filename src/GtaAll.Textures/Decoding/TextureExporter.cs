using GtaAll.Imaging;
using GtaAll.Core.Formats;
using GtaAll.Core.IO;

namespace GtaAll.Textures.Decoding;

/// <summary>Avancement d'un export en lot.</summary>
public sealed record ExportProgress(int Done, int Total, int Exported, int Failed);

/// <summary>Bilan d'un export en lot. <see cref="Skipped"/> : textures écartées sans essai car non décodables.</summary>
public sealed record ExportResult(int Exported, int Failed, int Skipped, bool Cancelled, string OutputDir, IReadOnlyDictionary<string, int> Reasons);

/// <summary>Export de textures TTPF en PNG (+ DDS) vers un dossier de travail. Lecture seule sur la source.</summary>
public static class TextureExporter
{
    /// <summary>Nom de fichier (sans extension) d'une texture : hash, format, taille.</summary>
    public static string FileName(TtpfTexture t) => $"{t.Hash:X16}_{t.FormatName}_{t.Width}x{t.Height}".Replace(' ', '_');

    /// <summary>
    /// Décode la mip 0 de chaque ligne et écrit <c>nom.png</c> (et <c>nom.dds</c> si <paramref name="dds"/>) dans <paramref name="outDir"/>.
    /// Refuse un dossier de sortie situé dans le dossier de la source. Les textures non décodables sont comptées, pas essayées.
    /// L'annulation n'est pas une erreur : le bilan indique <see cref="ExportResult.Cancelled"/> et garde ce qui est déjà écrit.
    /// <paramref name="allSlices"/> : pour un cube ou un tableau, un PNG par face/tranche (<c>nom_s0.png</c>…) et un seul DDS cubemap ou
    /// tableau qui les contient toutes ; sinon, seule la première tranche est exportée. Un volume 3D est toujours exporté en entier
    /// (un PNG par plan de profondeur, un DDS Texture3D).
    /// </summary>
    public static ExportResult ExportAll(string ttpfPath, TtpfStore st, IEnumerable<TextureRow> rows, string outDir, bool dds,
                                         IProgress<ExportProgress>? progress = null, CancellationToken ct = default, bool allSlices = false)
    {
        var sourceDir = Path.GetDirectoryName(Path.GetFullPath(ttpfPath))!;
        SafeFileAccess.EnsureOutputOutsideSources(sourceDir, outDir);
        Directory.CreateDirectory(outDir);

        var list = rows.ToList();
        var reasons = new Dictionary<string, int>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cache = new TtpfChunkCache();
        int done = 0, ok = 0, fail = 0, skipped = 0;
        bool cancelled = false;

        using var fs = SafeFileAccess.OpenRead(ttpfPath);
        foreach (var r in list)
        {
            if (ct.IsCancellationRequested) { cancelled = true; break; }
            if (!r.Decodable)
            {
                skipped++; done++;
                reasons[r.State] = reasons.GetValueOrDefault(r.State) + 1;
            }
            else
            {
                int n = allSlices || TtpfImages.IsVolume(r.Texture) ? TtpfImages.SliceCount(r.Texture) : 1;   // un volume est toujours exporté en entier
                var imgs = new List<DecodedTexture>(n);
                string? why = null;
                for (int sl = 0; sl < n; sl++)
                {
                    var img = TtpfImages.DecodeMip(fs, st, r.Texture, 0, out var problem, cache, sl);
                    if (img == null) { why = (n > 1 ? $"tranche {sl} : " : "") + (problem ?? "raison inconnue"); break; }
                    imgs.Add(img);
                }
                if (why != null)
                {
                    fail++;
                    reasons[why] = reasons.GetValueOrDefault(why) + 1;
                }
                else
                {
                    var name = FileName(r.Texture);
                    if (!used.Add(name)) { name += "_" + r.Index; used.Add(name); } // deux textures de même hash/format/taille
                    for (int sl = 0; sl < imgs.Count; sl++)
                    {
                        var png = ImageFiles.PngBytes(imgs[sl].Rgba, imgs[sl].Width, imgs[sl].Height);
                        File.WriteAllBytes(Path.Combine(outDir, (imgs.Count > 1 ? $"{name}_s{sl}" : name) + ".png"), png);
                    }
                    if (dds)
                    {
                        var all = new byte[imgs.Sum(i => i.RawElements.Length)];
                        int at = 0;
                        foreach (var i in imgs) { i.RawElements.CopyTo(all, at); at += i.RawElements.Length; }
                        File.WriteAllBytes(Path.Combine(outDir, name + ".dds"), TtpfImages.IsVolume(r.Texture)
                            ? ImageFiles.DdsBytesVolume(imgs[0].Width, imgs[0].Height, imgs.Count, r.Texture.DxgiFormat, all)
                            : ImageFiles.DdsBytes(imgs[0].Width, imgs[0].Height, r.Texture.DxgiFormat, all, imgs.Count, TtpfImages.IsCube(r.Texture)));
                    }
                    ok++;
                }
                done++;
            }
            progress?.Report(new ExportProgress(done, list.Count, ok, fail));
        }
        return new ExportResult(ok, fail, skipped, cancelled, outDir, reasons);
    }
}
