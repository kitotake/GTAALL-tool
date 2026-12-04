using System.Text;
using GtaAll.BuiltIn;
using GtaAll.Core.Formats;
using GtaAll.Core.Modules;
using GtaAll.Core.Resources;
using GtaAll.Core.Settings;
using GtaAll.Core.Sources;
using GtaAll.Presentation;
using static T;

// ===== Module d'exemple : fichiers « .note » (texte « clé=valeur ») =====================================================
// Il vit hors des projets livrés et n'utilise que Core (+ Presentation pour son visualiseur) : c'est le squelette d'un nouveau module.

/// <summary>1. Un nouveau type de contenu d'aperçu : le noyau et l'explorateur n'en savent rien.</summary>
/// <summary>Identifiant fictif : ce module d'exemple n'appartient pas au catalogue du produit.</summary>
static class ExampleId { public static readonly ModuleId Value = (ModuleId)1000; }

sealed record NoteContent(IReadOnlyDictionary<string, string> Fields, IReadOnlyList<PropertyEntry> Properties) : PreviewContent(Properties)
{
    public override long EstimatedBytes => 512 + Fields.Sum(f => (long)(f.Key.Length + f.Value.Length) * 2);
}

/// <summary>2. Son ViewModel de visualiseur (la vue WPF correspondante est un simple DataTemplate).</summary>
sealed class NoteViewModel { public NoteViewModel(NoteContent c) { Rows = c.Fields.Select(f => $"{f.Key} → {f.Value}").ToList(); } public IReadOnlyList<string> Rows { get; } }

/// <summary>3. Le gestionnaire : reconnaît, affiche, convertit.</summary>
sealed class NoteHandler : IResourceHandler
{
    public ModuleId Module => ExampleId.Value;   // un vrai module ajoute son identifiant à ModuleId (à la fin)
    public string Name => "Notes";
    public bool CanHandle(ResourceItem item, ReadOnlySpan<byte> head) => item.Extension == ".note";

    private static Dictionary<string, string> Parse(Stream s)
    {
        var d = new Dictionary<string, string>();
        foreach (var line in Encoding.UTF8.GetString(StreamUtil.ReadAll(s, 1 << 20)).Split('\n', StringSplitOptions.RemoveEmptyEntries))
            if (line.IndexOf('=') is > 0 and var i) d[line[..i].Trim()] = line[(i + 1)..].Trim();
        return d;
    }

    public PreviewContent Preview(PreviewRequest r) { var f = Parse(r.Content); return new NoteContent(f, new[] { new PropertyEntry("Champs", f.Count.ToString()) }); }
    public IReadOnlyList<ExportFormat> ExportFormats(ResourceItem item) => new[] { new ExportFormat("json", "JSON", "json") };
    public void Export(ExportRequest r)
    {
        var f = Parse(r.Content);
        r.Destination.Write(Encoding.UTF8.GetBytes("{" + string.Join(",", f.Select(k => $"\"{k.Key}\":\"{k.Value}\"")) + "}"));
    }
}

/// <summary>4. Le module : déclare ses types et ses gestionnaires. Rien d'autre à modifier dans le logiciel (sinon l'enregistrer dans BuiltInModules.Create).</summary>
sealed class NoteModule : IResourceModule
{
    public ModuleId Id => ExampleId.Value;
    public IReadOnlyCollection<string> Extensions => new[] { ".note" };
    public IReadOnlyList<ResourceTypeInfo> KnownTypes => new[] { new ResourceTypeInfo(".note", "Note", ResourceCategory.Data) };
    public IReadOnlyList<IResourceHandler> Handlers => new IResourceHandler[] { new NoteHandler() };
    public SourceClassification Classify(string path, string extension) => new(SourceType.Structured, "Note");
    public InspectionResult? Inspect(SourceFile file) => null;
}

static class ExtensibilityTests
{
    public static void Run() => PumpContext.Run(Body);

    static async Task Body()
    {
        var env = new Env();
        env.Services.Registry.Register(new NoteModule());   // ← la seule ligne d'intégration côté application
        var dir = TempDir("notes");
        File.WriteAllText(Path.Combine(dir, "a.note"), "titre=Bonjour\nauteur=Moi\n");
        File.WriteAllBytes(Path.Combine(dir, "x.png"), Bytes("png_rgb8.png"));

        var factory = PreviewViewModelFactory.CreateDefault(env.Services);
        factory.Register<NoteContent>(c => new NoteViewModel(c));   // ← et son visualiseur
        var host = new PreviewHostViewModel(env.Services, factory);

        var ex = new ExplorerViewModel(env.Services);
        await ex.OpenPathAsync(dir);
        await PumpContext.Until(() => ex.Items.Count == 2 && !ex.IsListLoading);
        var note = ex.Items.First(i => i.Name == "a.note");
        Check(note.TypeLabel == "Note" && note.Category == ResourceCategory.Data, "module d'exemple : le nouveau type est classé par l'explorateur, sans modifier le noyau");

        ex.SelectedFilter = ex.Filters.First(f => f.Label == "Texte et données");
        Check(await PumpContext.Until(() => ex.Items.Count == 1 && ex.Items[0].Name == "a.note"), "module d'exemple : les filtres existants s'appliquent à son type");
        ex.SelectedFilter = FilterOption.All;

        await host.ShowAsync(ex.CurrentContainer!, note.Item);
        Check(host.Viewer is NoteViewModel { Rows: var rows } && rows.Contains("titre → Bonjour") && host.Properties.Any(p => p.Name == "Champs" && p.Value == "2"),
              "module d'exemple : son contenu s'affiche avec son propre visualiseur et ses propriétés");

        var fmts = env.Services.Registry.ExportFormats(note.Item).Select(f => f.Id).ToArray();
        Check(fmts.SequenceEqual(new[] { "raw", "json" }), "module d'exemple : sa conversion apparaît dans les formats d'export");
        var outDir = TempDir("notes_out");
        var res = env.Services.Exporter.Run(ex.CurrentContainer!, new[] { note.Item }, new BatchExportOptions(outDir, new Dictionary<ResourceCategory, string> { [ResourceCategory.Data] = "json" }), null, default);
        Check(res.Succeeded == 1 && File.ReadAllText(Path.Combine(outDir, "a.json")) == "{\"titre\":\"Bonjour\",\"auteur\":\"Moi\"}", "module d'exemple : export en lot converti par son gestionnaire");

        // sans le module, le type retombe sur le comportement générique (texte brut)
        var plain = new Env(); var ex2 = new ExplorerViewModel(plain.Services); var host2 = new PreviewHostViewModel(plain.Services);
        await ex2.OpenPathAsync(dir); await PumpContext.Until(() => ex2.Items.Count == 2 && !ex2.IsListLoading);
        var item2 = ex2.Items.First(i => i.Name == "a.note");
        await host2.ShowAsync(ex2.CurrentContainer!, item2.Item);
        Check(item2.TypeLabel == "NOTE" && host2.Viewer is TextViewerViewModel, "sans le module : repli sur l'aperçu texte, rien ne casse");

        // un module peut être désactivé à chaud
        bool enabled = true; var reg3 = new ResourceRegistry(id => id != ExampleId.Value || enabled); BuiltInModules.RegisterAll(reg3); reg3.Register(new NoteModule());
        var probe = new ResourceItem("b.note", "b.note", false); reg3.Classify(probe);
        Check(probe.TypeLabel == "Note", "module activé : reconnu");
        enabled = false; var probe2 = new ResourceItem("b.note", "b.note", false); reg3.Classify(probe2);
        Check(probe2.TypeLabel == "NOTE" && reg3.FindHandler(probe2, default) == null, "module désactivé à chaud : ignoré immédiatement");

        // la composition réelle accepte les modules livrés dans le registre de reconnaissance de fichiers (aucun conflit d'extension)
        var formats = new ModuleRegistry(); var regAll = new ResourceRegistry();
        BuiltInModules.RegisterAll(regAll, formats);
        Check(formats.ForExtension(".dds") is { Id: ModuleId.Images } && formats.ForExtension(".ttpf") is { Id: ModuleId.Ttpf } && formats.ForExtension(".zip") is { Id: ModuleId.Zip } && formats.ForExtension(".opus") is { Id: ModuleId.Audio },
              "composition : .dds → Images, .ttpf → Textures, .zip → ZIP, .opus → Audio (pas de conflit d'extension)");
        host.Dispose(); host2.Dispose(); ex.Dispose(); ex2.Dispose();
    }
}
