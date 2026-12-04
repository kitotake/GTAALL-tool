using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using GtaAll.Core.Appearance;
using GtaAll.Presentation;
using static T;

/// <summary>
/// Garde-fou de l'interface WPF, exécutable sur toute plateforme : WPF ne se compile pas ici, mais les fichiers XAML sont du XML.
/// Vérifie que chaque liaison pointe vers une vraie propriété du ViewModel (réflexion), que chaque ressource et chaque gestionnaire d'événement existe,
/// et que les convertisseurs référencés sont déclarés. Une faute de frappe dans un nom de propriété est sinon silencieuse dans WPF (la valeur reste vide).
/// </summary>
static class XamlTests
{
    static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    sealed record View(string File, string CodeBehind, Type? RootContext, bool CheckBindings);

    public static void Run()
    {
        var root = FindRepoRoot();
        if (root == null) { Console.WriteLine("SKIP XAML : dépôt introuvable depuis " + AppContext.BaseDirectory); return; }
        var app = Path.Combine(root, "src", "GtaAll.App");

        var pres = typeof(MainViewModel).Assembly;
        var types = pres.GetTypes().Concat(typeof(GtaAll.Core.Resources.ResourceItem).Assembly.GetTypes()).Where(t => t.IsPublic || t.IsNestedPublic)
            .GroupBy(t => t.Name).ToDictionary(g => g.Key, g => g.First());

        var views = new[]
        {
            new View("MainWindow.xaml", "MainWindow.xaml.cs", typeof(MainViewModel), true),
            new View("Views/ImageViewerView.xaml", "Views/ImageViewerView.xaml.cs", typeof(ImageViewerViewModel), true),
            new View("Views/AudioPlayerView.xaml", "Views/AudioPlayerView.xaml.cs", typeof(AudioPlayerViewModel), true),
            new View("Views/ModelViewerView.xaml", "Views/ModelViewerView.xaml.cs", typeof(ModelViewerViewModel), true),
            new View("Views/TextViewerView.xaml", "Views/TextViewerView.xaml.cs", typeof(TextViewerViewModel), true),
            new View("Views/HexViewerView.xaml", "Views/HexViewerView.xaml.cs", typeof(HexViewerViewModel), true),
            new View("Views/InfoView.xaml", "Views/InfoView.xaml.cs", typeof(InfoViewModel), true),
            new View("Views/BatchExportWindow.xaml", "Views/BatchExportWindow.xaml.cs", typeof(GtaAll.Presentation.Export.BatchExportViewModel), true),
            new View("SettingsWindow.xaml", "SettingsWindow.xaml.cs", null, false),
            new View("WelcomeWindow.xaml", "WelcomeWindow.xaml.cs", null, false),
            new View("Themes/Viewer.xaml", "", null, false),
            new View("Themes/Controls.xaml", "", null, false),
            new View("App.xaml", "App.xaml.cs", null, false),
        };

        // clés de ressources connues : dictionnaires fusionnés + brosses fournies à l'exécution par le gestionnaire de thème
        var globalKeys = new HashSet<string>(AppearanceResolver.RequiredBrushKeys);
        foreach (var f in new[] { "Themes/Controls.xaml", "Themes/Viewer.xaml" })
            foreach (var k in XDocument.Load(Path.Combine(app, f)).Descendants().Select(e => (string?)e.Attribute(X + "Key")).Where(k => k != null)) globalKeys.Add(k!);
        var converters = File.ReadAllText(Path.Combine(app, "Converters", "Converters.cs"));

        int problems = 0, bindings = 0, refs = 0, handlers = 0;
        void Fail(string msg) { problems++; Console.WriteLine("   XAML : " + msg); }

        foreach (var v in views)
        {
            var path = Path.Combine(app, v.File);
            if (!File.Exists(path)) { Fail($"{v.File} introuvable"); continue; }
            var doc = XDocument.Load(path, LoadOptions.SetLineInfo);   // lève si le XML est mal formé
            var code = v.CodeBehind.Length > 0 && File.Exists(Path.Combine(app, v.CodeBehind)) ? File.ReadAllText(Path.Combine(app, v.CodeBehind)) : "";
            var keys = new HashSet<string>(globalKeys);
            foreach (var k in doc.Descendants().Select(e => (string?)e.Attribute(X + "Key")).Where(k => k != null)) keys.Add(k!);

            // convertisseurs et classes référencés
            foreach (var el in doc.Descendants().Where(e => e.Name.NamespaceName.StartsWith("clr-namespace:GtaAll.App.Converters")))
                if (!Regex.IsMatch(converters, @"class\s+" + el.Name.LocalName + @"\b")) Fail($"{v.File} : convertisseur « {el.Name.LocalName} » introuvable");

            foreach (var el in doc.Descendants())
            {
                foreach (var at in el.Attributes())
                {
                    var val = at.Value;
                    // ressources
                    foreach (Match m in Regex.Matches(val, @"\{(Static|Dynamic)Resource\s+([^\s}]+)\s*\}"))
                    {
                        refs++;
                        var key = m.Groups[2].Value;
                        if (!keys.Contains(key)) Fail($"{v.File}:{Line(at)} : ressource « {key} » introuvable");
                    }
                    // gestionnaires d'événements
                    if (IsHandlerAttribute(el, at))
                    {
                        handlers++;
                        if (!Regex.IsMatch(code, @"\bvoid\s+" + Regex.Escape(val) + @"\s*\(")) Fail($"{v.File}:{Line(at)} : gestionnaire « {val} » absent de {v.CodeBehind}");
                    }
                }
            }

            // liaisons
            if (v.CheckBindings && v.RootContext != null) bindings += CheckBindings(doc.Root!, v.RootContext, types, v.File, Fail);
        }

        Check(problems == 0, $"XAML : {views.Length} fichiers, {bindings} liaisons, {refs} références de ressources, {handlers} gestionnaires — tous résolus");
    }

    static int Line(XAttribute a) => a is System.Xml.IXmlLineInfo li ? li.LineNumber : 0;

    static bool IsHandlerAttribute(XElement el, XAttribute at)
    {
        if (at.Name.NamespaceName.Length > 0) return false;
        var n = at.Name.LocalName;
        if (el.Name.LocalName == "EventSetter" && n == "Handler") return true;
        return n is "Click" or "Drop" or "DragOver" or "PreviewKeyDown" or "KeyDown" or "SelectionChanged" or "Sorting" or "SizeChanged"
            or "PreviewMouseWheel" or "PreviewMouseLeftButtonDown" or "PreviewMouseMove" or "PreviewMouseLeftButtonUp" or "MouseDoubleClick"
            or "Loaded" or "Closing" && !at.Value.StartsWith("{");
    }

    // ---- liaisons ---------------------------------------------------------------------------

    static int CheckBindings(XElement el, Type? ctx, Dictionary<string, Type> types, string file, Action<string> fail)
    {
        int n = 0;
        // contexte propre à cet élément
        var name = el.Name.LocalName;
        if (name is "DataTemplate" or "HierarchicalDataTemplate" && (string?)el.Attribute("DataType") is { } dt)
        {
            var tn = Regex.Match(dt, @"x:Type\s+(?:\w+:)?(\w+)").Groups[1].Value;
            ctx = types.TryGetValue(tn, out var t) ? t : null;
            if (ctx == null) fail($"{file} : type « {tn} » du DataTemplate introuvable");
        }

        // type d'élément d'une collection liée (pour les gabarits d'éléments, colonnes et styles de lignes)
        Type? itemType = null;
        if ((string?)el.Attribute("ItemsSource") is { } src && ParseBinding(src) is { } pb && pb.Path != null && ctx != null)
            itemType = ElementTypeOf(Resolve(ctx, pb.Path));

        foreach (var at in el.Attributes())
        {
            if (ParseBinding(at.Value) is not { } b || b.Path == null || ctx == null) continue;
            n++;
            var t = Resolve(ctx, b.Path);
            if (t == null) fail($"{file}:{Line(at)} : liaison « {b.Path} » introuvable sur {ctx.Name}  (élément <{el.Name.LocalName}>, attribut {at.Name.LocalName})");
        }
        if ((string?)el.Attribute("DisplayMemberPath") is { } dmp && itemType != null && Resolve(itemType, dmp) == null)
            fail($"{file} : DisplayMemberPath « {dmp} » introuvable sur {itemType.Name}");
        // DisplayMemberPath sur une liste dont les éléments sont du type du contexte
        foreach (var child in el.Elements())
        {
            var cn = child.Name.LocalName;
            Type? childCtx = ctx;
            if (itemType != null && (cn.EndsWith(".ItemTemplate") || cn.EndsWith(".ItemContainerStyle") || cn is "DataGrid.Columns" or "DataGrid.RowStyle")) childCtx = itemType;
            // les gabarits de ControlTemplate (liaisons TemplatedParent) et les menus contextuels (autre racine) ne sont pas vérifiés
            if (cn.EndsWith(".ContextMenu") || cn == "ControlTemplate") continue;
            n += CheckBindings(child, childCtx, types, file, fail);
        }
        return n;
    }

    sealed record Bind(string? Path);

    static Bind? ParseBinding(string v)
    {
        var m = Regex.Match(v, @"^\{Binding\s*(.*)\}$", RegexOptions.Singleline);
        if (!m.Success) return null;
        var body = m.Groups[1].Value.Trim();
        if (body.Contains("ElementName=") || body.Contains("RelativeSource=") || body.Contains("Source=")) return new Bind(null);
        var parts = body.Split(',').Select(p => p.Trim()).ToList();
        string? path = null;
        foreach (var p in parts)
        {
            if (p.StartsWith("Path=")) path = p[5..];
            else if (!p.Contains('=') && p.Length > 0 && path == null) path = p;
        }
        if (string.IsNullOrEmpty(path) || path.StartsWith("(") || path.StartsWith("/") || path == ".") return new Bind(null);
        return new Bind(path);
    }

    /// <summary>Résout « A.B.C » sur un type ; null si un segment n'existe pas.</summary>
    static Type? Resolve(Type? type, string path)
    {
        var cur = type;
        foreach (var seg in path.Split('.'))
        {
            if (cur == null) return null;
            var s = Regex.Replace(seg, @"\[.*\]", "");
            if (s.Length == 0) continue;
            var prop = cur.GetProperty(s, BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.FlattenHierarchy);
            if (prop == null && (cur.GetInterfaces().Append(cur).Any(i => i.Name.StartsWith("ICollection") || i.Name.StartsWith("IReadOnlyCollection")) && s == "Count")) { cur = typeof(int); continue; }
            if (prop == null && cur == typeof(string) && s == "Length") { cur = typeof(int); continue; }
            if (prop == null) return null;
            cur = prop.PropertyType;
        }
        return cur;
    }

    static Type? ElementTypeOf(Type? t)
    {
        if (t == null) return null;
        var e = t.GetInterfaces().Append(t).FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>));
        return e?.GetGenericArguments()[0];
    }

    static string? FindRepoRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "GtaAllTool.sln")) || Directory.Exists(Path.Combine(d.FullName, "src", "GtaAll.App"))) return d.FullName;
        return null;
    }
}
