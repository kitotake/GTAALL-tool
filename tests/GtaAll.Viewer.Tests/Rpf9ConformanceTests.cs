using GtaAll.Archives;
using GtaAll.Core.Formats;
using GtaAll.Core.IO;
using GtaAll.Core.Settings;
using GtaAll.Rage.Resources;
using static T;

/// <summary>
/// Conformité RPF9 sur archive réelle (fiche P9-10). Tous les autres tests RPF9 sont synthétiques : ils prouvent la cohérence du code avec
/// lui-même, pas avec les fichiers du jeu. Ici, si GTAALL_SAMPLES_DIR désigne un dossier contenant un .rpf RPF9, le plus petit est examiné
/// (en-tête, index, tailles décompressées, découpage des ressources en pages) et un rapport dit explicitement « vérifié sur fichier réel » ou
/// « non vérifié ». Le dépôt contient deux découpeurs de pages RAGE (Rpf9RageResourceSource et GtaAll.Rage.RageResourceSplitter) fondés sur des
/// heuristiques différentes : le rapport les compare ressource par ressource, et le découpage n'est « vérifié » que s'ils concordent. Les écarts sont consignés dans le rapport, ils ne font pas échouer la suite ; rien n'est écrit dans le dossier des sources.
/// Variables : GTAALL_SAMPLES_DIR (dossier d'échantillons), GTAALL_SAMPLES_MAX_MB (taille maximale examinée, 512 par défaut),
/// GTAALL_REPORT_DIR (dossier du rapport, dossier temporaire par défaut).
/// </summary>
static class Rpf9ConformanceTests
{
    internal sealed record Report(bool ContainerVerified, bool PagesVerified, IReadOnlyList<string> Lines)
    {
        public string Text => string.Join(Environment.NewLine, Lines);
    }

    /// <summary>Répartit au plus <paramref name="max"/> éléments sur toute la liste (début, milieu et fin comptent autant).</summary>
    static IEnumerable<T> Spread<T>(IReadOnlyList<T> list, int max)
    {
        if (list.Count <= max) { foreach (var item in list) yield return item; yield break; }
        double step = (double)list.Count / max;
        for (int k = 0; k < max; k++) yield return list[(int)(k * step)];
    }

    internal static Report Examine(string path, bool realSample, Rpf9Index? prebuiltIndex = null, int maxEntries = 200, int maxResources = 25, CancellationToken ct = default)
    {
        var lines = new List<string>();
        var deviations = new List<string>();
        long length = new FileInfo(path).Length;
        lines.Add($"Archive : {Path.GetFileName(path)} ({length:N0} octets)");

        // 1. en-tête
        Rpf9Header? header = null;
        try
        {
            var head = new byte[Rpf9Header.Size];
            using (var file = File.OpenRead(path)) file.ReadExactly(head);
            header = Rpf9Header.Parse(head, length);
            lines.Add($"En-tête : lisible ; toc_end 0x{header.TocEnd:X} ; compteur d'entrées annoncé {header.EntryCountHint:N0} ; key_id 0x{header.KeyId:X}");
            if (header.TocEnd < Rpf9Header.Size || header.TocEnd > length)
                deviations.Add($"toc_end 0x{header.TocEnd:X} hors du fichier ({length:N0} octets) : en-tête incohérent");
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
        {
            deviations.Add($"en-tête illisible : {ex.Message}");
        }

        // 2. index
        Rpf9Index? index = null;
        if (header != null && deviations.Count == 0)
        {
            index = prebuiltIndex ?? Rpf9Indexer.Build(path, null, ct);
            lines.Add($"Index : {index.Entries.Count:N0} entrée(s), {index.StreamCount:N0} flux zlib, {index.CoveredBytes:N0} octets couverts");
            if (index.Entries.Count > 0)
                lines.Add("Types : " + string.Join(", ", index.Entries.GroupBy(e => e.Kind).OrderByDescending(g => g.Count()).Select(g => $"{g.Key} {g.Count():N0}")));
            lines.Add($"Jointures de flux par règle : 1 = {index.JoinsByRule[0]:N0}, 2 = {index.JoinsByRule[1]:N0}, 3 = {index.JoinsByRule[2]:N0} (heuristique : taux d'erreur à juger sur ce rapport)");
            lines.Add($"Noms internes relevés : {index.Entries.Count(e => e.InternalName != null):N0} sur {index.Entries.Count(e => e.Kind is EntryKind.Resource or EntryKind.RageObj):N0} ressource(s)");
            if (header.EntryCountHint != index.Entries.Count)
                lines.Add($"Écart annoncé par la description tierce : compteur d'entrées de l'en-tête {header.EntryCountHint:N0} ≠ entrées repérées {index.Entries.Count:N0}");
            foreach (var warning in index.Warnings) lines.Add("Avertissement de l'indexeur : " + warning);
            if (index.Entries.Count == 0) deviations.Add("aucune entrée repérée");
        }

        // 3. tailles : chaque entrée échantillonnée est relue flux par flux ; le lecteur refuse un nombre de flux ou une taille différents de l'index
        int examined = 0, withExtra = 0, withPageMap = 0, withNotes = 0, readOk = 0, readBad = 0, agreeing = 0;
        var pageNotes = new List<string>();
        var divergences = new List<string>();
        if (index != null && index.Entries.Count > 0)
        {
            var reported = new HashSet<long>();
            void Reject(Rpf9Entry entry, Exception ex)
            {
                if (reported.Add(entry.Offset)) deviations.Add($"entrée 0x{entry.Offset:X} ({entry.Kind}) : {ex.GetType().Name} — {ex.Message}");
            }

            var readable = index.Entries.Where(e => e.StreamCount > 0).ToList();
            foreach (var entry in Spread(readable, maxEntries))
            {
                ct.ThrowIfCancellationRequested();
                try { Rpf9EntryStreams.Read(path, entry, ct); readOk++; }
                catch (Exception ex) when (ex is not OperationCanceledException) { readBad++; Reject(entry, ex); }
            }
            lines.Add($"Tailles : {readOk + readBad:N0} entrée(s) relue(s) flux par flux, {readOk:N0} cohérente(s) avec l'index (nombre de flux et taille décompressée), {readBad:N0} écart(s)");

            // 4. pages des ressources RAGE
            var resources = readable.Where(e => e.Kind is EntryKind.Resource or EntryKind.RageObj).ToList();
            foreach (var entry in Spread(resources, maxResources))
            {
                ct.ThrowIfCancellationRequested();
                IReadOnlyList<byte[]> streams;
                try { streams = Rpf9EntryStreams.Read(path, entry, ct); }
                catch (Exception ex) when (ex is not OperationCanceledException) { Reject(entry, ex); continue; }
                var pages = RageResourceSplitter.Split(streams);
                examined++;
                if (CompareWithRepositorySource(path, entry, streams, pages) is { } divergence) divergences.Add(divergence);
                else agreeing++;
                if (pages.SystemStreamCount > 1) withExtra++;
                if (pages.PageMapOffset != null) withPageMap++;
                if (pages.Notes.Count > 0)
                {
                    withNotes++;
                    foreach (var note in pages.Notes.Take(2)) pageNotes.Add($"0x{entry.Offset:X} : {note}");
                }
            }
            lines.Add($"Ressources RAGE examinées : {examined:N0} sur {resources.Count:N0} ; avec flux système supplémentaire : {withExtra:N0} ; carte de pages repérée : {withPageMap:N0}/{examined:N0} ; avec incohérences : {withNotes:N0}");
            lines.Add($"Concordance avec Rpf9RageResourceSource (autre découpeur du dépôt) : {agreeing:N0}/{examined:N0} identiques ; {divergences.Count:N0} divergence(s)");
            foreach (var divergence in divergences.Take(5)) lines.Add("Divergence de découpage : " + divergence);
            foreach (var note in pageNotes.Take(8)) lines.Add("Incohérence de pages : " + note);
        }
        foreach (var deviation in deviations.Take(10)) lines.Add("ÉCART : " + deviation);
        if (deviations.Count > 10) lines.Add($"ÉCART : … et {deviations.Count - 10:N0} autre(s)");

        // 5. verdict, dans les mots demandés par la fiche
        bool container = header != null && deviations.Count == 0 && index is { Entries.Count: > 0 };
        bool pagesOk = container && examined > 0 && withNotes == 0 && withPageMap == examined && divergences.Count == 0;
        string pagesReason = examined == 0 ? "aucune ressource RAGE exploitable dans l'échantillon"
            : withNotes > 0 ? $"{withNotes:N0} ressource(s) sur {examined:N0} avec incohérences"
            : divergences.Count > 0 ? $"{divergences.Count:N0} ressource(s) sur {examined:N0} où Rpf9RageResourceSource découpe autrement (deux heuristiques en désaccord : aucune n'est confirmée)"
            : $"carte de pages non repérée dans {examined - withPageMap:N0} ressource(s) sur {examined:N0}";
        if (realSample)
        {
            lines.Add(container ? "Conformité (en-tête, index, tailles) : vérifié sur fichier réel"
                : $"Conformité (en-tête, index, tailles) : non vérifié — {deviations.Count:N0} écart(s)");
            lines.Add(pagesOk ? $"Découpage en pages RAGE : vérifié sur fichier réel ({examined:N0} ressource(s))"
                : $"Découpage en pages RAGE : non vérifié — {(container ? pagesReason : "conformité du conteneur non établie")}");
            lines.Add("Statut de la spécification : description tierce, non confirmée par le code du jeu ; ce rapport ne vaut que pour ce fichier.");
        }
        else
        {
            lines.Add(container ? "Cohérence interne (fichier synthétique) : OK — ne prouve rien sur les archives du jeu"
                : $"Cohérence interne (fichier synthétique) : {deviations.Count:N0} écart(s)");
            lines.Add(pagesOk ? $"Découpage en pages (fichier synthétique) : OK sur {examined:N0} ressource(s)" : $"Découpage en pages (fichier synthétique) : écarts — {(container ? pagesReason : "conteneur incohérent")}");
        }
        return new Report(container, pagesOk, lines);
    }

    /// <summary>
    /// Découpe la même ressource avec Rpf9RageResourceSource (le découpeur du dépôt) et compare à <paramref name="mine"/>. Renvoie null si les deux
    /// concordent, sinon une description de l'écart : tailles des deux pages de chaque côté, et nombre d'incohérences de pointeurs sous chacun des
    /// deux découpages (le découpage qui laisse le moins de pointeurs hors page est le plus plausible).
    /// </summary>
    internal static string? CompareWithRepositorySource(string path, Rpf9Entry entry, IReadOnlyList<byte[]> streams, GtaAll.Rage.Resources.RageResourcePages mine)
    {
        try
        {
            var theirs = new Rpf9RageResourceSource(path, entry).ReadPages(default);
            if (theirs.SystemPage.Length == mine.SystemPage.Length && theirs.GraphicsPage.Length == mine.GraphicsPage.Length) return null;
            long accumulated = 0;
            int systemStreams = 0;
            while (systemStreams < streams.Count && accumulated < theirs.SystemPage.Length) accumulated += streams[systemStreams++].Length;
            string theirNotes = accumulated == theirs.SystemPage.Length
                ? $"{RageResourceSplitter.Split(streams, systemStreams).Notes.Count} incohérence(s) de pointeurs"
                : "frontière de page système hors des frontières de flux";
            return $"0x{entry.Offset:X} : système/graphique chez Rpf9RageResourceSource {theirs.SystemPage.Length:X}/{theirs.GraphicsPage.Length:X} ({theirNotes}) ; "
                 + $"chez RageResourceSplitter {mine.SystemPage.Length:X}/{mine.GraphicsPage.Length:X} ({mine.Notes.Count} incohérence(s) de pointeurs, {mine.SystemStreamCount} flux système)";
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or InvalidOperationException)
        {
            return $"0x{entry.Offset:X} : Rpf9RageResourceSource refuse la ressource ({ex.GetType().Name} : {ex.Message}) ; RageResourceSplitter la découpe en {mine.SystemPage.Length:X}/{mine.GraphicsPage.Length:X}";
        }
    }

    /// <summary>Plus petit .rpf RPF9 (signature 9FPR) d'au plus <paramref name="maxBytes"/> octets sous <paramref name="directory"/>, ou null.</summary>
    internal static string? FindSmallestRpf9(string directory, long maxBytes, int maxCandidates = 500)
    {
        string? best = null;
        long bestLength = long.MaxValue;
        int seen = 0;
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive };
        foreach (var file in Directory.EnumerateFiles(directory, "*.rpf", options))
        {
            if (++seen > maxCandidates) break;
            long length;
            try { length = new FileInfo(file).Length; }
            catch (IOException) { continue; }
            if (length > maxBytes || length >= bestLength || length < Rpf9Header.Size) continue;
            try
            {
                var magic = new byte[4];
                using var stream = File.OpenRead(file);
                if (stream.Read(magic, 0, 4) != 4 || !Rpf9Header.HasMagic(magic)) continue;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            best = file;
            bestLength = length;
        }
        return best;
    }

    /// <summary>Écrit le rapport hors du dossier des sources (dossier temporaire si le dossier demandé est dans les sources).</summary>
    internal static string WriteReport(Report report, string archivePath, string sourceDirectory, string? requestedDirectory)
    {
        string outputDirectory = string.IsNullOrWhiteSpace(requestedDirectory) ? Path.GetTempPath() : requestedDirectory;
        try { SafeFileAccess.EnsureOutputOutsideSources(sourceDirectory, outputDirectory); }
        catch (InvalidOperationException) { outputDirectory = Path.GetTempPath(); }
        Directory.CreateDirectory(outputDirectory);
        string file = Path.Combine(outputDirectory, $"gtaall_rpf9_conformite_{Path.GetFileNameWithoutExtension(archivePath)}.txt");
        File.WriteAllText(file, report.Text + Environment.NewLine);
        return file;
    }

    public static void Run()
    {
        // ---------------- le code du rapport, sur archives synthétiques ----------------
        var dir = TempDir("rpf9conf");
        byte[] s0 = RageResourceTests.Head(0x40, 0x00, (0x08, 0x50000020), (0x18, 0x50000048), (0x20, 0x60000010), (0x28, 0x50000050));  // deux pointeurs vers le flux 1 : les deux découpeurs l'absorbent
        byte[] s1 = RageResourceTests.Make(0x30, 0xA0, (0x08, 0x60000020));
        byte[] s2 = RageResourceTests.Make(0x30, 0x10);
        byte[] b0 = RageResourceTests.Head(0x30, 0x00, (0x08, 0x50000010));
        byte[] b1 = RageResourceTests.Make(0x20, 0x90);
        string good = RageResourceTests.Archive(Path.Combine(dir, "good.rpf"), new[] { (new[] { s0, s1, s2 }, true), (new[] { b0, b1 }, true), (new[] { "texte\n"u8.ToArray() }, false) });

        var ok = Examine(good, realSample: false);
        Check(ok.ContainerVerified && ok.PagesVerified && ok.Lines.Any(l => l.StartsWith("Ressources RAGE examinées : 2 sur 2")) && ok.Lines.Any(l => l.Contains("Cohérence interne (fichier synthétique) : OK")),
            "RPF9 conformité (code du rapport) : archive cohérente -> conteneur et pages cohérents, formulation « fichier synthétique »");
        var okReal = Examine(good, realSample: true);
        Check(okReal.Lines.Any(l => l == "Conformité (en-tête, index, tailles) : vérifié sur fichier réel") && okReal.Lines.Any(l => l.StartsWith("Découpage en pages RAGE : vérifié sur fichier réel (2 ressource(s))"))
              && okReal.Lines.Any(l => l.StartsWith("Statut de la spécification : description tierce") && l.EndsWith("ne vaut que pour ce fichier.")), "RPF9 conformité : sur un fichier déclaré réel, le rapport emploie les mots « vérifié sur fichier réel » et précise que la spécification reste tierce");
        Check(ok.Lines.Any(l => l.StartsWith("Tailles : 3 entrée(s) relue(s)") && l.EndsWith("0 écart(s)")) && ok.Lines.Any(l => l.StartsWith("Jointures de flux par règle")) && ok.Lines.Any(l => l.StartsWith("Écart annoncé par la description tierce")),
            "RPF9 conformité : le rapport donne tailles, jointures et l'écart du compteur d'entrées de l'en-tête");

        Check(ok.Lines.Any(l => l.StartsWith("Concordance avec Rpf9RageResourceSource") && l.Contains("2/2 identiques") && l.Contains("0 divergence(s)")) && !ok.Lines.Any(l => l.StartsWith("Divergence de découpage")),
            "RPF9 conformité : les deux découpeurs du dépôt concordent sur l'archive saine, le rapport le dit");

        // un seul pointeur vers le flux suivant : le seuil de Rpf9RageResourceSource est de deux, celui de RageResourceSplitter d'un -> désaccord à arbitrer
        string split = RageResourceTests.Archive(Path.Combine(dir, "split.rpf"), new[] { (new[] { RageResourceTests.Head(0x40, 0x00, (0x08, 0x50000020), (0x18, 0x50000048)), s1, s2 }, true) });
        var splitReport = Examine(split, realSample: true);
        Check(splitReport.ContainerVerified && !splitReport.PagesVerified && splitReport.Lines.Any(l => l.StartsWith("Divergence de découpage : 0x") && l.Contains("chez Rpf9RageResourceSource 40/60") && l.Contains("chez RageResourceSplitter 70/30"))
              && splitReport.Lines.Any(l => l.StartsWith("Découpage en pages RAGE : non vérifié — 1 ressource(s) sur 1 où Rpf9RageResourceSource découpe autrement")),
            "RPF9 conformité : désaccord entre les deux découpeurs -> consigné avec les deux découpages, et le découpage reste « non vérifié »");
        string refused = RageResourceTests.Archive(Path.Combine(dir, "refused.rpf"), new[] { (new[] { RageResourceTests.Head(0x40, 0x00, (0x08, 0x70000000)), s1 }, true) });
        var refusedReport = Examine(refused, realSample: true);
        Check(!refusedReport.PagesVerified && refusedReport.Lines.Any(l => l.StartsWith("Divergence de découpage : 0x") && l.Contains("Rpf9RageResourceSource refuse la ressource (InvalidDataException")),
            "RPF9 conformité : une ressource refusée par Rpf9RageResourceSource (carte de pages invalide) est signalée comme divergence, sans exception");

        var stale = Rpf9Indexer.Build(good, null, default, findRawAwc: false);
        stale.Entries[0].InflatedSize += 1;
        var staleReport = Examine(good, realSample: true, stale);
        Check(!staleReport.ContainerVerified && !staleReport.PagesVerified && staleReport.Lines.Any(l => l.StartsWith("ÉCART : entrée 0x") && l.Contains("index obsolète"))
              && staleReport.Lines.Any(l => l.StartsWith("Conformité (en-tête, index, tailles) : non vérifié — 1 écart(s)")),
            "RPF9 conformité : une taille différente de l'index est consignée comme écart et rend le verdict « non vérifié »");

        var truncated = Path.Combine(dir, "truncated.rpf");
        var truncatedBytes = new byte[0x80];
        Rpf9Header.Magic.CopyTo(truncatedBytes, 0);
        BitConverter.GetBytes(0x1000u).CopyTo(truncatedBytes, 4);
        File.WriteAllBytes(truncated, truncatedBytes);
        var truncatedReport = Examine(truncated, realSample: true);
        Check(!truncatedReport.ContainerVerified && truncatedReport.Lines.Any(l => l.StartsWith("ÉCART : toc_end 0x1000 hors du fichier")) && truncatedReport.Lines.Any(l => l.Contains("non vérifié")),
            "RPF9 conformité : en-tête incohérent consigné, aucune exception, « non vérifié »");
        var notRpf = Path.Combine(dir, "not.rpf");
        File.WriteAllBytes(notRpf, new byte[100]);
        Check(Examine(notRpf, realSample: true).Lines.Any(l => l.StartsWith("ÉCART : en-tête illisible")), "RPF9 conformité : fichier qui n'est pas un RPF9 -> écart « en-tête illisible », aucune exception");

        string badPointer = RageResourceTests.Archive(Path.Combine(dir, "badpointer.rpf"), new[] { (new[] { RageResourceTests.Head(0x40, 0x00, (0x08, 0x50000020), (0x18, 0x50001000)) }, true) });
        var badPointerReport = Examine(badPointer, realSample: true);
        Check(badPointerReport.ContainerVerified && !badPointerReport.PagesVerified && badPointerReport.Lines.Any(l => l.StartsWith("Incohérence de pages : "))
              && badPointerReport.Lines.Any(l => l.StartsWith("Découpage en pages RAGE : non vérifié — 1 ressource(s) sur 1 avec incohérences")),
            "RPF9 conformité : pointeur système hors page -> conteneur cohérent mais découpage « non vérifié » avec la raison");
        string textOnly = RageResourceTests.Archive(Path.Combine(dir, "textonly.rpf"), new[] { (new[] { "seulement du texte\n"u8.ToArray() }, false) });
        var textOnlyReport = Examine(textOnly, realSample: true);
        Check(textOnlyReport.ContainerVerified && !textOnlyReport.PagesVerified && textOnlyReport.Lines.Any(l => l.Contains("aucune ressource RAGE exploitable")),
            "RPF9 conformité : sans ressource RAGE, le découpage reste « non vérifié » (jamais « vérifié » par défaut)");

        // ---------------- choix et rapport ----------------
        var samples = Path.Combine(dir, "samples");
        Directory.CreateDirectory(Path.Combine(samples, "a"));
        Directory.CreateDirectory(Path.Combine(samples, "b"));
        Directory.CreateDirectory(Path.Combine(samples, "c"));
        File.WriteAllBytes(Path.Combine(samples, "a", "big.rpf"), File.ReadAllBytes(good).Concat(new byte[30_000]).ToArray());
        File.Copy(good, Path.Combine(samples, "b", "UPPER.RPF"));
        File.WriteAllBytes(Path.Combine(samples, "c", "notrpf9.rpf"), new byte[500]);
        File.WriteAllText(Path.Combine(samples, "c", "readme.txt"), "pas une archive");
        var smallest = FindSmallestRpf9(samples, 10_000_000);
        Check(smallest != null && smallest.EndsWith("UPPER.RPF") && FindSmallestRpf9(samples, 100) == null,
            "RPF9 conformité : le plus petit .rpf RPF9 est choisi (extension insensible à la casse, fichiers sans signature ignorés), null si rien ne tient dans la limite");
        var report = Examine(good, realSample: true);
        var reportDir = Path.Combine(dir, "reports");
        var written = WriteReport(report, good, samples, reportDir);
        Check(File.Exists(written) && Path.GetDirectoryName(written) == reportDir && File.ReadAllText(written).Contains("vérifié sur fichier réel"), "RPF9 conformité : rapport écrit dans le dossier demandé");
        var fallback = WriteReport(report, good, samples, Path.Combine(samples, "reports"));
        Check(File.Exists(fallback) && !PathUtil.IsInside(fallback, samples) && !Directory.Exists(Path.Combine(samples, "reports")), "RPF9 conformité : un dossier de rapport placé dans les sources est refusé, le rapport va ailleurs");

        // ---------------- l'archive réelle, si l'utilisateur en fournit une ----------------
        string? samplesDirectory = Environment.GetEnvironmentVariable("GTAALL_SAMPLES_DIR");
        if (string.IsNullOrWhiteSpace(samplesDirectory))
            Console.WriteLine("SKIP RPF9 conformité sur fichier réel : non vérifié (GTAALL_SAMPLES_DIR absent). Aucune affirmation sur les archives du jeu.");
        else if (!Directory.Exists(samplesDirectory))
            Console.WriteLine($"SKIP RPF9 conformité sur fichier réel : non vérifié (dossier introuvable : {samplesDirectory}).");
        else
        {
            long maxMegabytes = long.TryParse(Environment.GetEnvironmentVariable("GTAALL_SAMPLES_MAX_MB"), out var mb) && mb > 0 ? mb : 512;
            string? sample = FindSmallestRpf9(samplesDirectory, maxMegabytes << 20);
            if (sample == null)
                Console.WriteLine($"SKIP RPF9 conformité sur fichier réel : non vérifié (aucun .rpf RPF9 de {maxMegabytes:N0} Mio ou moins sous {samplesDirectory}).");
            else
            {
                var real = Examine(sample, realSample: true);
                foreach (var line in real.Lines) Console.WriteLine("  [échantillon réel] " + line);
                Console.WriteLine("  [échantillon réel] rapport écrit : " + WriteReport(real, sample, samplesDirectory, Environment.GetEnvironmentVariable("GTAALL_REPORT_DIR")));
            }
        }

        try { Directory.Delete(dir, true); } catch (IOException) { }
    }
}
