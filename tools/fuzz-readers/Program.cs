// Fuzz des lecteurs de fichiers.
//
// Prend les fichiers de référence de la suite de tests (images, sons, modèles, ZIP, RPF7 imbriqués, RPF9, TTPF, AWC, RBF, PSO…), en abîme
// quelques octets au hasard, puis les traite comme le fait l'application : ouverture des conteneurs (récursive), aperçu, puis chaque export.
//
// Sont signalés (une fois chacun, avec le fichier et le tour pour le rejouer) :
//   - une exception imprévue : tout sauf InvalidData, NotSupported, EndOfStream, FileNotFound, UnauthorizedAccess ;
//   - un cas de plus de 3 s, ou qui alloue plus de 400 Mio ;
//   - un blocage (plus de 15 s) : l'outil s'arrête.
// Un dépassement de pile ou une mémoire épuisée font tomber l'outil : le dernier cas lancé est dans current.txt (dossier temporaire).
//
// Usage : dotnet run -c Release --project tools/fuzz-readers -- [--rounds 300] [--from 0] [--to 9999] [--only motif]
//   --rounds : mutations par fichier de référence (les tours sont reproductibles : même numéro, même fichier abîmé).
//   --only   : ne traite que les fichiers de référence dont le nom contient ce motif (ex. gltf, ttpf, rpf7).
// Code de sortie : 0 aucun constat, 1 au moins un constat, 3 blocage.
//
// Les graines sont synthétiques : l'outil prouve la robustesse des lecteurs face à des fichiers abîmés, pas leur conformité avec le jeu.
using System.Diagnostics;
using GtaAll.BuiltIn;
using GtaAll.Core.Resources;
using static Rpf7Synth;

int rounds = 300, first = 0, last = 1_000_000;
string? only = null;
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--rounds": rounds = int.Parse(args[++i]); break;
        case "--from": first = int.Parse(args[++i]); break;
        case "--to": last = int.Parse(args[++i]); break;
        case "--only": only = args[++i]; break;
        default: Console.Error.WriteLine($"Option inconnue : {args[i]} (voir l'en-tête de Program.cs)"); return 2;
    }
}

var registry = new ResourceRegistry();
BuiltInModules.RegisterAll(registry);
var seeds = CollectSeeds();
var work = Path.Combine(Path.GetTempPath(), "fuzz-readers-" + Environment.ProcessId);
var current = Path.Combine(Path.GetTempPath(), "fuzz-readers-current.txt");
var findings = new Dictionary<string, string>();
int round = 0;
var watch = new Stopwatch();
Console.WriteLine($"{seeds.Count} fichiers de référence, {rounds} tours chacun (graines {first} à {Math.Min(last, seeds.Count - 1)}).");

for (int s = first; s < Math.Min(seeds.Count, last + 1); s++)
{
    var seed = seeds[s];
    if (only != null && !seed.Name.Contains(only, StringComparison.OrdinalIgnoreCase)) continue;
    for (round = 0; round < rounds; round++)
    {
        Directory.CreateDirectory(work);
        File.WriteAllBytes(Path.Combine(work, seed.Name), Mutate(seed.Bytes, new Random(s * 100_003 + round)));
        File.WriteAllText(current, $"graine {s} {seed.Name} tour {round}");
        var thread = new Thread(() => RunCase(seed.Name, round), 16 << 20) { IsBackground = true };
        watch.Restart();
        thread.Start();
        if (!thread.Join(15_000))
        {
            Report($"BLOCAGE {seed.Name}", $"{seed.Name} tour {round} : plus de 15 s");
            return 3;
        }
        if (watch.ElapsedMilliseconds > 3000) Report($"LENT {seed.Name}", $"{seed.Name} tour {round} : {watch.ElapsedMilliseconds} ms");
    }
}
try { Directory.Delete(work, true); Directory.Delete(work + "c", true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
Console.WriteLine(findings.Count == 0 ? "Aucun constat." : $"{findings.Count} constat(s).");
return findings.Count == 0 ? 0 : 1;

void Report(string key, string detail)
{
    if (findings.TryAdd(key, detail)) Console.WriteLine($"* {key}\n    {detail}");
}

List<(string Name, byte[] Bytes)> CollectSeeds()
{
    var list = new List<(string, byte[])>();
    var tree = Tree.Build();
    var skipped = new[] { ".py", ".md", ".json", ".pcm", ".rgba" };
    foreach (var path in Directory.EnumerateFiles(tree.Root, "*", SearchOption.AllDirectories).Concat(Directory.EnumerateFiles(T.Data)))
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length is > 0 and < 2_000_000 && !skipped.Contains(Path.GetExtension(path))) list.Add((Path.GetFileName(path), bytes));
    }

    // RPF7 : un fichier stocké, un Deflate, une ressource, puis deux archives imbriquées (lues en place).
    var deeper = Rpf7(new Entry("d.txt", "tout au fond"u8.ToArray()));
    var inner = Rpf7(new Entry("c.txt", "dedans"u8.ToArray()), new Entry("deeper.rpf", deeper));
    list.Add(("synth-rpf7.rpf", Rpf7(
        new Entry("a.txt", "bonjour"u8.ToArray()),
        new Entry("b.bin", Enumerable.Range(0, 3000).Select(i => (byte)(i % 11)).ToArray(), Kind.Deflate),
        new Entry("r.ydr", Enumerable.Range(0, 700).Select(i => (byte)i).ToArray(), Kind.Resource),
        new Entry("inner.rpf", inner))));
    return list.GroupBy(x => x.Item1).Select(g => g.First()).OrderBy(x => x.Item1, StringComparer.Ordinal).ToList();
}

byte[] Mutate(byte[] original, Random rng)
{
    var data = (byte[])original.Clone();
    uint[] extremes = { 0, 1, 2, 0x10, 0x7F, 0xFF, 0x100, 0xFFFF, 0x10000, 0x00FFFFFF, 0x7FFFFFFF, 0x80000000, 0xFFFFFFF0, 0xFFFFFFFF, (uint)original.Length, (uint)original.Length - 1 };
    int operations = 1 + rng.Next(6);
    for (int k = 0; k < operations && data.Length >= 8; k++)
    {
        int at = rng.Next(2) == 0 ? rng.Next(Math.Min(data.Length, 256)) : rng.Next(data.Length);   // la moitié des coups vise les en-têtes
        switch (rng.Next(6))
        {
            case 0: data[at] ^= (byte)(1 << rng.Next(8)); break;
            case 1: data[at] = (byte)rng.Next(256); break;
            case 2: BitConverter.GetBytes(extremes[rng.Next(extremes.Length)]).CopyTo(data, Math.Min(at, data.Length - 4)); break;
            case 3: BitConverter.GetBytes((ushort)extremes[rng.Next(extremes.Length)]).CopyTo(data, Math.Min(at, data.Length - 2)); break;
            case 4: if (rng.Next(3) == 0) data = data.AsSpan(0, Math.Max(1, at)).ToArray(); break;
            default:
                var chunk = data.AsSpan(at, Math.Min(rng.Next(1, 64), data.Length - at)).ToArray();
                chunk.CopyTo(data, rng.Next(data.Length - chunk.Length + 1));
                break;
        }
    }
    return data;
}

void RunCase(string name, int caseRound)
{
    long before = GC.GetAllocatedBytesForCurrentThread();
    var folder = new FolderContainer(work);
    var item = folder.GetChildren("").First(i => i.Name == name);
    registry.Classify(item);
    Guard(name, caseRound, () => Visit(folder, item, 0, caseRound));
    long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
    if (allocated > 400L << 20) Report($"MEMOIRE {name}", $"{name} tour {caseRound} : {allocated >> 20} Mio alloués");
}

// Un conteneur est ouvert puis parcouru (jusqu'à 3 niveaux d'archives imbriquées) ; tout le reste a droit à son aperçu et à ses exports.
void Visit(IResourceContainer parent, ResourceItem item, int depth, int caseRound)
{
    if (depth < 3 && registry.FindContainerProvider(item) is { } provider)
    {
        using var container = provider.Open(parent, item, new ContainerOpenContext(Path.Combine(work + "c", caseRound + "-" + depth)));
        foreach (var child in container.EnumerateFiles("").Take(24))
        {
            registry.Classify(child);
            if (child.Unavailable == null) Guard(item.Name, caseRound, () => Visit(container, child, depth + 1, caseRound));
        }
        return;
    }
    using var content = StreamUtil.EnsureSeekable(parent.OpenRead(item), ResourceRegistry.MaxPreviewBuffer);
    var head = StreamUtil.ReadHead(content, ResourceRegistry.HeadSize);
    if (registry.FindHandler(item, head) is not { } handler) return;
    handler.Preview(new PreviewRequest(item, content, default, SiblingFiles.CreateReader(parent, item)));
    foreach (var format in handler.ExportFormats(item))
    {
        content.Position = 0;
        handler.Export(new ExportRequest(item, content, format, new MemoryStream(), default, SiblingFiles.CreateReader(parent, item)));
    }
}

void Guard(string name, int caseRound, Action action)
{
    try { action(); }
    catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or EndOfStreamException or FileNotFoundException or UnauthorizedAccessException) { }
    catch (Exception ex) when (ex.GetType().Name == "AwcNotMusicException") { }
    catch (Exception ex)
    {
        var frame = ex.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("GtaAll."))?.Trim() ?? ex.StackTrace?.Split('\n').FirstOrDefault()?.Trim();
        Report($"{ex.GetType().Name} {frame?.Split(" in ")[0]}", $"{name} tour {caseRound} : {ex.Message.Split('\n')[0]}");
    }
}
