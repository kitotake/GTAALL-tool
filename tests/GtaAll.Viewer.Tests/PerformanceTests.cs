using System.Diagnostics;
using GtaAll.BuiltIn;
using GtaAll.Core.Media;
using GtaAll.Core.Resources;
using GtaAll.Imaging;
using GtaAll.Presentation;
using static T;

/// <summary>Mesures réelles (affichées) avec des seuils très larges : elles détectent une régression d'ordre de grandeur, pas une variation de machine.</summary>
static class PerformanceTests
{
    public static void Run()
    {
        // ---- cache : grande image décodée une fois, relue instantanément ----
        {
            const int N = 3000;
            var px = new byte[N * N * 4];
            for (int y = 0; y < N; y++) for (int x = 0; x < N; x++) { int o = (y * N + x) * 4; px[o] = (byte)(x >> 4); px[o + 1] = (byte)(y >> 4); px[o + 2] = (byte)((x ^ y) >> 5); px[o + 3] = 255; }
            var dir = TempDir("perfimg"); var file = Path.Combine(dir, "big.png");
            File.WriteAllBytes(file, ImageFiles.PngBytes(px, N, N));
            var reg = new ResourceRegistry(); BuiltInModules.RegisterAll(reg);
            using var c = new FolderContainer(dir); var item = c.GetChildren("")[0]; reg.Classify(item);
            var cache = new ResourceCache(256L << 20);
            var sw = Stopwatch.StartNew(); var first = reg.LoadPreview(c, item, cache, default); var cold = sw.Elapsed.TotalMilliseconds;
            sw.Restart(); var second = reg.LoadPreview(c, item, cache, default); var warm = sw.Elapsed.TotalMilliseconds;
            Console.WriteLine($"   [mesure] PNG {N}×{N} ({new FileInfo(file).Length / 1024} Ko) : décodage {cold:0} ms, depuis le cache {warm:0.000} ms");
            Check(first is ImageContent && ReferenceEquals(first, second) && warm < cold / 20 + 1, "cache : relecture d'une grande image au moins 20× plus rapide que le décodage");
            Check(cache.Stats.Bytes >= (long)N * N * 4 && cache.Stats.Entries == 1, "cache : l'image décodée (36 Mo) est comptée au budget");
            var small = new ResourceCache(8L << 20);
            reg.LoadPreview(c, item, small, default);
            Check(small.Stats.Entries == 0, "cache : une image plus grosse que le budget n'est pas mémorisée (pas de dépassement mémoire)");
        }

        // ---- gros dossier : 30 000 fichiers ----
        PumpContext.Run(async () =>
        {
            var dir = TempDir("perfdir");
            var sub = Path.Combine(dir, "gros"); Directory.CreateDirectory(sub);
            const int N = 30_000;
            for (int i = 0; i < N; i++) File.WriteAllBytes(Path.Combine(sub, $"tex_{i:D5}{(i % 3 == 0 ? ".dds" : i % 3 == 1 ? ".png" : ".wav")}"), Array.Empty<byte>());
            var env = new Env(); var ex = new ExplorerViewModel(env.Services);
            var sw = Stopwatch.StartNew();
            await ex.OpenPathAsync(dir);
            await PumpContext.Until(() => ex.Items.Count > 0 && !ex.IsListLoading);
            await ex.OpenItemAsync(ex.Items.First(i => i.Name == "gros"));
            await PumpContext.Until(() => ex.Current?.Name == "gros" && !ex.IsListLoading && ex.Items.Count == N, 60000);
            var load = sw.Elapsed.TotalMilliseconds;
            Check(ex.Items.Count == N, $"gros dossier : {N:N0} fichiers listés");

            sw.Restart(); ex.SearchText = "tex_1234"; await PumpContext.Until(() => ex.Items.Count == 10); var search = sw.Elapsed.TotalMilliseconds;
            sw.Restart(); ex.SearchText = ""; ex.SelectedFilter = ex.Filters.First(f => f.Label == "Audio"); await PumpContext.Until(() => ex.Items.Count == N / 3, 20000); var filter = sw.Elapsed.TotalMilliseconds;
            ex.SelectedFilter = FilterOption.All; await PumpContext.Until(() => ex.Items.Count == N, 20000);
            sw.Restart(); ex.SortBy("Size"); ex.SortBy("Name"); var sort = sw.Elapsed.TotalMilliseconds;
            Console.WriteLine($"   [mesure] {N:N0} fichiers : liste {load:0} ms, recherche (avec attente de 180 ms) {search:0} ms, filtre {filter:0} ms, 2 tris {sort:0} ms");
            Check(load < 15000 && search < 3000 && filter < 3000 && sort < 3000, "gros dossier : listage, recherche, filtre et tri restent fluides (seuils larges)");
            Check(ex.Items.Select(i => i.Name).SequenceEqual(ex.Items.Select(i => i.Name).OrderBy(n => n, NaturalComparer.Instance)), "gros dossier : tri par nom correct");

            // recherche récursive depuis la racine : annulable, plafonnée
            ex.GoUpCommand.Execute(null); await PumpContext.Until(() => ex.Current?.Name == Path.GetFileName(dir) && !ex.IsListLoading);
            ex.SearchSubfolders = true; sw.Restart(); ex.SearchText = "tex_2";
            await PumpContext.Until(() => ex.Items.Count == 10_000 && !ex.IsBusy && !ex.IsListLoading, 30000); var rec = sw.Elapsed.TotalMilliseconds;
            Console.WriteLine($"   [mesure] recherche récursive « tex_2 » : {ex.Items.Count:N0} résultats en {rec:0} ms");
            Check(ex.Items.Count == 10_000 && rec < 15000, "recherche récursive dans 30 000 fichiers : 10 000 résultats (plafond de 20 000 non atteint)");
            ex.Dispose();
        }, 180);
    }
}
