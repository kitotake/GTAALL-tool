using System.Diagnostics;
using GtaAll.Core.Media;
using GtaAll.Models;
using static T;

/// <summary>
/// Robustesse du décodeur de drawables GTA VI face à des pages corrompues : une ressource RAGE vient d'une archive, donc de données qu'on ne
/// contrôle pas. Chaque ressource synthétique valide (positions flottantes ou quantifiées, trois ordres d'axes, winding inversé, fragment) est
/// corrompue au hasard, par octets modifiés, valeurs extrêmes dans les champs, ou pages tronquées. Seules issues acceptables : une lecture réussie ou
/// InvalidDataException / NotSupportedException, en moins de 10 s. Toute autre exception (ArgumentOutOfRange, Overflow, IndexOutOfRange...) est un défaut.
/// </summary>
static class Gta6DrawableFuzzTests
{
    static bool Expected(Exception ex) => ex is InvalidDataException or NotSupportedException;

    static readonly uint[] Extremes = { 0, 1, 2, 3, 0x7F, 0x80, 0xFF, 0xFFFF, 0x10000, 0x7FFFFFFF, 0x80000000, 0xFFFFFFFF };

    public static void Run()
    {
        var bases = new (string Label, RageResourcePages Pages)[]
        {
            ("flottant", Rpf9ModelTests.SyntheticDrawable()),
            ("quantifié, axes 0", Rpf9ModelTests.SyntheticDrawable(quantized: true, axisMode: 0)),
            ("quantifié, axes 1", Rpf9ModelTests.SyntheticDrawable(quantized: true, axisMode: 1)),
            ("quantifié, winding inversé", Rpf9ModelTests.SyntheticDrawable(quantized: true, reverseWinding: true)),
            ("fragment", Rpf9ModelTests.SyntheticDrawable(".#ft")),
        };
        // 160 tours par ressource de base par défaut (800 cas) ; GTAALL_FUZZ_ROUNDS=4000 en fait 20 000 pour chercher les défauts rares.
        int rounds = int.TryParse(Environment.GetEnvironmentVariable("GTAALL_FUZZ_ROUNDS"), out var requested) && requested > 0 ? requested : 160;
        var rng = new Random(2026);
        int total = 0, readable = 0, refused = 0, timeouts = 0;
        var unexpected = new List<string>();
        foreach (var (label, pages) in bases)
        {
            byte[] system0 = pages.SystemPage.ToArray(), graphics0 = pages.GraphicsPage.ToArray();
            for (int i = 0; i < rounds; i++)
            {
                byte[] system = (byte[])system0.Clone(), graphics = (byte[])graphics0.Clone();
                string how;
                switch (i % 7)
                {
                    case 0: Scatter(rng, system, 1 + rng.Next(6)); how = "octets de la page système"; break;
                    case 1: Scatter(rng, graphics, 1 + rng.Next(6)); how = "octets de la page graphique"; break;
                    case 2: Scatter(rng, system, 1 + rng.Next(4)); Scatter(rng, graphics, 1 + rng.Next(4)); how = "octets des deux pages"; break;
                    case 3: system = system[..rng.Next(0, system.Length)]; how = "page système tronquée"; break;
                    case 4: graphics = graphics[..rng.Next(0, graphics.Length)]; how = "page graphique tronquée"; break;
                    case 5: Extreme(rng, system, 0x80, 0x400); how = "valeur extrême dans un champ système"; break;
                    default: Extreme(rng, graphics, 0, Math.Min(graphics.Length, 0x300)); how = "valeur extrême dans un champ graphique"; break;
                }
                total++;
                var task = Task.Run(() =>
                {
                    try { var (mesh, _, _) = ModelFormats.ReadRageResource(new RageResourcePages(system, graphics)); return (true, (string?)null, mesh.VertexCount); }
                    catch (Exception ex) when (Expected(ex)) { return (false, null, 0); }
                    catch (Exception ex) { return (false, $"{ex.GetType().Name} : {ex.Message}", 0); }
                });
                if (!task.Wait(TimeSpan.FromSeconds(10))) { timeouts++; unexpected.Add($"[{label}, {how}, #{i}] blocage"); continue; }
                var (ok, problem, _) = task.Result;
                if (problem != null) { if (unexpected.Count < 8) unexpected.Add($"[{label}, {how}, #{i}] {problem}"); }
                else if (ok) readable++;
                else refused++;
            }
        }
        Console.WriteLine($"  [INFO] fuzz GTA VI : {total} ressources corrompues, {readable} encore lues, {refused} refusées proprement, {unexpected.Count} anomalie(s)");
        foreach (var line in unexpected.Take(8)) Console.WriteLine("  [ANOMALIE] " + line);
        Check(unexpected.Count == 0 && timeouts == 0 && readable + refused == total && refused > 0 && readable > 0,
            $"GTA VI fuzz : {total} ressources corrompues (octets, valeurs extrêmes, pages tronquées) -> lecture ou erreur prévue (InvalidDataException, NotSupportedException), aucune exception imprévue, aucun blocage");
    }

    static void Scatter(Random rng, byte[] page, int count)
    {
        if (page.Length == 0) return;
        for (int k = 0; k < count; k++) page[rng.Next(page.Length)] = (byte)rng.Next(256);
    }

    /// <summary>Écrit une valeur extrême sur 16, 32 ou 8 bits à un décalage aligné de la zone des descripteurs.</summary>
    static void Extreme(Random rng, byte[] page, int from, int to)
    {
        if (page.Length < 8 || to - from < 8) return;
        int at = from + rng.Next(0, (Math.Min(to, page.Length) - from - 4) / 4) * 4;
        if (at < 0 || at + 4 > page.Length) return;
        uint value = Extremes[rng.Next(Extremes.Length)];
        switch (rng.Next(3))
        {
            case 0: page[at] = (byte)value; break;
            case 1: System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(page.AsSpan(at, 2), (ushort)value); break;
            default: System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(at, 4), value); break;
        }
    }
}
