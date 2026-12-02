using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using GtaAll.Core.Modules;
using GtaAll.Core.Resources;
using GtaAll.Core.Settings;
using GtaAll.Core.Sources;

namespace GtaAll.Core.Formats;

/// <summary>Texte et données : texte brut, XML et JSON mis en forme ; RBF en arbre de jetons, PSO en enveloppe (sections, somme de contrôle, blocs) avec vue hexadécimale.</summary>
public sealed class StructuredDataModule : IResourceModule
{
    private static readonly string[] TextExt = { ".txt", ".log", ".ini", ".cfg", ".conf", ".json", ".md", ".csv", ".lua", ".yml", ".yaml", ".html", ".htm", ".meta", ".xml" };
    private static readonly IResourceHandler[] HandlerList = { new TextHandler(TextExt), new StructuredBinaryHandler() };

    public ModuleId Id => ModuleId.Structured;
    public string DisplayName => "Texte et données";
    public IReadOnlyCollection<string> Extensions { get; } = TextExt.Concat(new[] { ".pso", ".rbf" }).ToArray();
    public IReadOnlyList<ResourceTypeInfo> KnownTypes { get; } = TextExt
        .Select(e => new ResourceTypeInfo(e, e == ".txt" ? "Texte" : e[1..].ToUpperInvariant(), ResourceCategory.Text))
        .Concat(new[] { new ResourceTypeInfo(".pso", "PSO", ResourceCategory.Data), new ResourceTypeInfo(".rbf", "RBF", ResourceCategory.Data) })
        .ToArray();
    public IReadOnlyList<IResourceHandler> Handlers => HandlerList;

    public SourceClassification Classify(string path, string extension) => new(SourceType.Structured, "Texte et données : aperçu disponible");
    public InspectionResult? Inspect(SourceFile file) => StructuredInspector.Inspect(file.Path, ByteReader.Head(file.Path, 4096), file.Size);
}

/// <summary>Aperçu de texte : encodage détecté, XML et JSON indentés quand ils sont valides, contenu brut sinon. Limité à 1 Mo.</summary>
public sealed class TextHandler : IResourceHandler
{
    private readonly HashSet<string> _ext;
    public TextHandler(IEnumerable<string> extensions) => _ext = new HashSet<string>(extensions, StringComparer.OrdinalIgnoreCase);
    public ModuleId Module => ModuleId.Structured;
    public string Name => "Texte";
    public bool CanHandle(ResourceItem item, ReadOnlySpan<byte> head) => _ext.Contains(item.Extension);

    public PreviewContent Preview(PreviewRequest r)
    {
        var data = StreamUtil.ReadHead(r.Content, ResourceRegistry.MaxTextBytes + 1);
        bool truncated = data.Length > ResourceRegistry.MaxTextBytes;
        if (truncated) data = data.AsSpan(0, ResourceRegistry.MaxTextBytes).ToArray();
        var text = StreamUtil.DecodeText(data, out var enc);
        var props = new List<PropertyEntry> { new("Encodage", enc) };
        string syntax = "texte";
        var ext = r.Item.Extension;
        string? note = null;
        if (!truncated && ext is ".xml" or ".meta" && TryPrettyXml(text, out var xml, out note)) { text = xml!; syntax = "xml"; props.Add(new("Mise en forme", "XML indenté")); }
        else if (!truncated && ext == ".json" && TryPrettyJson(data, out var json, out note)) { text = json!; syntax = "json"; props.Add(new("Mise en forme", "JSON indenté")); }
        else if (ext is ".xml" or ".meta") syntax = "xml";
        else if (ext == ".json") syntax = "json";
        if (note != null) props.Add(new("Remarque", note));
        props.Add(new("Lignes", text.Count(c => c == '\n') + 1 + (truncated ? "+" : "")));
        if (truncated) props.Add(new("Troncature", "1 Mo affiché sur " + StreamUtil.FormatSize(r.Content.Length)));
        return new TextContent(text, syntax, truncated, props);
    }

    private static bool TryPrettyXml(string text, out string? pretty, out string? note)
    {
        pretty = null; note = null;
        try
        {
            // DTD interdites : pas d'entités externes ni d'expansion malveillante
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using var sr = new StringReader(text.TrimStart('\uFEFF'));
            using var xr = XmlReader.Create(sr, settings);
            var doc = XDocument.Load(xr);
            var sb = new StringBuilder();
            using (var xw = XmlWriter.Create(sb, new XmlWriterSettings { Indent = true, OmitXmlDeclaration = doc.Declaration == null }))
                doc.Save(xw);
            pretty = sb.ToString();
            return true;
        }
        catch (XmlException ex) { note = "XML non valide, affiché tel quel : " + ex.Message; return false; }
    }

    private static bool TryPrettyJson(byte[] data, out string? pretty, out string? note)
    {
        pretty = null; note = null;
        try
        {
            var span = data.AsSpan();
            if (span.Length >= 3 && span[0] == 0xEF && span[1] == 0xBB && span[2] == 0xBF) span = span[3..];
            using var doc = JsonDocument.Parse(span.ToArray(), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            pretty = JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            return true;
        }
        catch (JsonException ex) { note = "JSON non valide, affiché tel quel : " + ex.Message; return false; }
    }

    public IReadOnlyList<ExportFormat> ExportFormats(ResourceItem item) => Array.Empty<ExportFormat>();
    public void Export(ExportRequest r) => throw new NotSupportedException("Seul l'export brut est disponible pour le texte.");
}

/// <summary>
/// PSO / RBF : formats binaires RAGE. RBF : arbre de jetons du profil observé (<see cref="RbfParser"/>), sinon vue hexadécimale avec la raison du refus.
/// PSO : vue hexadécimale accompagnée de l'enveloppe décrite par <see cref="PsoAnalyzer"/> (sections, somme de contrôle, table de blocs).
/// Dans les deux cas seule la structure est lue : le sens des champs n'est pas connu. Export brut uniquement.
/// </summary>
public sealed class StructuredBinaryHandler : IResourceHandler
{
    private const int MaxListedBlocks = 64;
    public ModuleId Module => ModuleId.Structured;
    public string Name => "Données binaires (PSO, RBF)";
    public bool CanHandle(ResourceItem item, ReadOnlySpan<byte> head) =>
        item.Extension is ".pso" or ".rbf" || head.StartsWith("PSIN"u8) || head.StartsWith("RBF0"u8);

    public PreviewContent Preview(PreviewRequest r)
    {
        var head = StreamUtil.ReadHead(r.Content, ResourceRegistry.HeadSize);
        var res = StructuredInspector.Inspect(r.Item.Name, head, r.Content.Length);
        long length = r.Content.Length;

        if (RbfParser.HasHeader(head))
        {
            var props = res.Fields.Select(f => new PropertyEntry(f.Name, f.Value)).ToList();
            if (length > RbfParser.MaxBytes)
                props.Add(new("Arbre", $"non lu : fichier de {StreamUtil.FormatSize(length)}, au-delà de {RbfParser.MaxBytes >> 20} Mo"));
            else
                try
                {
                    var doc = RbfParser.Parse(StreamUtil.ReadAll(r.Content, RbfParser.MaxBytes));
                    var text = RbfTextFormatter.Format(doc, ResourceRegistry.MaxTextBytes, out bool cut);
                    props.Add(new("Nœuds", doc.TreeNodes.ToString("N0")));
                    props.Add(new("Noms de descripteurs", doc.Descriptors.Count.ToString("N0")));
                    props.Add(new("Profondeur maximale", doc.MaxDepth.ToString()));
                    props.Add(new("Note", "Seule la structure est lue : les types et le sens des champs ne sont pas connus. Export brut uniquement."));
                    return new TextContent(text, "arbre RBF", cut, props);
                }
                catch (InvalidDataException ex) { props.Add(new("Arbre", ex.Message)); }
            return new HexContent(StreamUtil.ReadHead(r.Content, ResourceRegistry.MaxHexBytes), length, props);
        }

        if (PsoAnalyzer.HasMagic(head) && length <= PsoAnalyzer.MaxBytes)
        {
            var info = PsoAnalyzer.Analyze(StreamUtil.ReadAll(r.Content, PsoAnalyzer.MaxBytes))!;
            var props = res.Fields.Select(f => new PropertyEntry(f.Name, f.Value)).ToList();
            AddPsoRows(props, info);
            r.Content.Position = 0;
            return new HexContent(StreamUtil.ReadHead(r.Content, ResourceRegistry.MaxHexBytes), length, props);
        }

        var other = res.Fields.Select(f => new PropertyEntry(f.Name, f.Value)).ToList();
        other.AddRange(res.Notes.Select(n => new PropertyEntry("Note", n)));
        return new HexContent(StreamUtil.ReadHead(r.Content, ResourceRegistry.MaxHexBytes), length, other);
    }

    private static void AddPsoRows(List<PropertyEntry> props, PsoInfo info)
    {
        if (info.IsFragment)
        {
            props.Add(new("Fragment", $"la section PSIN annonce {info.DeclaredFirstSection:N0} octets, {info.Available:N0} disponibles : probablement une page d'une ressource plus grande"));
        }
        else if (info.Sections.Count == 7)
        {
            props.Add(new("Sections", string.Join(", ", info.Sections.Select(x => x.Tag))));
            foreach (var sec in info.Sections) props.Add(new($"Section {sec.Tag}", $"décalage 0x{sec.Offset:X}, {sec.Length:N0} octets"));
            if (info.IsComplete)
            {
                props.Add(new("Somme de contrôle", info.ChecksumValid == true
                    ? $"valide (0x{info.StoredChecksum:X8})"
                    : $"NON VALIDE : stockée 0x{info.StoredChecksum:X8}, calculée 0x{info.ComputedChecksum:X8}"));
                props.Add(new("Étiquette de plateforme", $"0x{info.PlatformTag:X8}"));
            }
            else props.Add(new("Pied CHKS", "longueur totale incohérente avec le fichier : somme de contrôle non vérifiée"));
        }
        else props.Add(new("Sections", "les sept sections attendues ne pavent pas exactement le fichier : structure non reconnue"));

        if (info.Blocks.Count > 0)
        {
            props.Add(new("Blocs", $"{info.Blocks.Count:N0} (charge utile {info.LogicalPayload:N0} octets)"));
            foreach (var b in info.Blocks.Take(MaxListedBlocks)) props.Add(new($"Bloc {b.Index}", $"type 0x{b.Type:X8} · {b.Size:N0} octets · charge utile à 0x{b.PayloadOffset:X}"));
            if (info.Blocks.Count > MaxListedBlocks) props.Add(new("Blocs", $"… {info.Blocks.Count - MaxListedBlocks:N0} autre(s) non listé(s)"));
        }
        else if (info.BlocksReason != null) props.Add(new("Blocs", "non décrits : " + info.BlocksReason));
        props.Add(new("Note", "Seule l'enveloppe est décrite : le schéma et les objets contenus ne sont pas analysés. Export brut uniquement."));
    }

    public IReadOnlyList<ExportFormat> ExportFormats(ResourceItem item) => Array.Empty<ExportFormat>();
    public void Export(ExportRequest r) => throw new NotSupportedException("Seul l'export brut est disponible pour ce format.");
}
