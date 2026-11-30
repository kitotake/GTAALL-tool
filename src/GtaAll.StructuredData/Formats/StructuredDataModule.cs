using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using GtaAll.Core.Modules;
using GtaAll.Core.Resources;
using GtaAll.Core.Settings;
using GtaAll.Core.Sources;

namespace GtaAll.Core.Formats;

/// <summary>Texte et données : texte brut, XML et JSON mis en forme, PSO/RBF reconnus par signature (vue hexadécimale).</summary>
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

/// <summary>PSO / RBF : formats binaires RAGE reconnus par signature ; vue hexadécimale et champs d'en-tête.</summary>
public sealed class StructuredBinaryHandler : IResourceHandler
{
    public ModuleId Module => ModuleId.Structured;
    public string Name => "Données binaires (PSO, RBF)";
    public bool CanHandle(ResourceItem item, ReadOnlySpan<byte> head) =>
        item.Extension is ".pso" or ".rbf" || head.StartsWith("PSIN"u8) || head.StartsWith("RBF0"u8);

    public PreviewContent Preview(PreviewRequest r)
    {
        var head = StreamUtil.ReadHead(r.Content, ResourceRegistry.HeadSize);
        var res = StructuredInspector.Inspect(r.Item.Name, head, r.Content.Length);
        var props = res.Fields.Select(f => new PropertyEntry(f.Name, f.Value)).ToList();
        props.AddRange(res.Notes.Select(n => new PropertyEntry("Note", n)));
        var bytes = StreamUtil.ReadHead(r.Content, ResourceRegistry.MaxHexBytes);
        return new HexContent(bytes, r.Content.Length, props);
    }

    public IReadOnlyList<ExportFormat> ExportFormats(ResourceItem item) => Array.Empty<ExportFormat>();
    public void Export(ExportRequest r) => throw new NotSupportedException("Seul l'export brut est disponible pour ce format.");
}
