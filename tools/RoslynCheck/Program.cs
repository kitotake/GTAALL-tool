using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

var app = args[0]; var libs = args[1];
XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
var trees = new List<SyntaxTree>();
var opt = new CSharpParseOptions(LanguageVersion.Latest);
trees.Add(CSharpSyntaxTree.ParseText("global using System; global using System.IO; global using System.Linq; global using System.Collections.Generic; global using System.Threading; global using System.Threading.Tasks; global using System.Net.Http;", opt, "usings.cs"));
int files = 0;
foreach (var f in Directory.GetFiles(app, "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains("/obj/") && !f.Contains("/bin/")))
{ trees.Add(CSharpSyntaxTree.ParseText(File.ReadAllText(f), opt, f)); files++; }
// classes partielles générées par XAML : champs x:Name + InitializeComponent
foreach (var xaml in Directory.GetFiles(app, "*.xaml", SearchOption.AllDirectories).Where(f => !f.Contains("/obj/")))
{
    var doc = XDocument.Load(xaml); var cls = (string)doc.Root.Attribute(X + "Class"); if (cls == null) continue;
    int dot = cls.LastIndexOf('.'); string ns = cls[..dot], name = cls[(dot + 1)..];
    var sb = new StringBuilder($"namespace {ns} {{ public partial class {name} {{ public void InitializeComponent() {{}}\n");
    foreach (var el in doc.Descendants().Where(e => e.Attribute(X + "Name") != null))
        sb.AppendLine($"  internal {el.Name.LocalName} {(string)el.Attribute(X + "Name")};");
    sb.AppendLine("} }");
    trees.Add(CSharpSyntaxTree.ParseText(sb.ToString(), opt, xaml + ".g.cs"));
}
var refs = new List<MetadataReference>();
var rt = Path.GetDirectoryName(typeof(object).Assembly.Location);
foreach (var dll in Directory.GetFiles(rt, "*.dll")) { try { System.Reflection.AssemblyName.GetAssemblyName(dll); refs.Add(MetadataReference.CreateFromFile(dll)); } catch { } }
foreach (var dll in Directory.GetFiles(libs, "*.dll")) { try { System.Reflection.AssemblyName.GetAssemblyName(dll); refs.Add(MetadataReference.CreateFromFile(dll)); } catch { } }
var comp = CSharpCompilation.Create("AppCheck", trees, refs, new CSharpCompilationOptions(OutputKind.WindowsApplication, nullableContextOptions: NullableContextOptions.Enable));
var diags = comp.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
Console.WriteLine($"{files} fichiers C# ; {diags.Count} erreurs brutes (la plupart : types WPF non résolus, attendu)");
// syntaxe : jamais acceptable
var syntax = diags.Where(d => d.Id.StartsWith("CS1") && d.Id is not ("CS1061" or "CS1503" or "CS1929" or "CS1501" or "CS1955")).ToList();
foreach (var d in syntax) Console.WriteLine("SYNTAXE/AUTRE " + d);
// noms WPF attendus
var wpfWords = new Regex(@"(Window|Control|Grid|Button|TextBox|TextBlock|CheckBox|ComboBox|DataGrid|ListBox|TreeView|Slider|Image|Border|Brush|Brushes|Dispatcher|Application|Visibility|Thickness|Point|Rect|Pen|Drawing|FrameworkElement|DependencyProperty|UIElement|RoutedEventArgs|MouseButtonEventArgs|MouseEventArgs|MouseWheelEventArgs|KeyEventArgs|DragEventArgs|DragDropEffects|DataFormats|Key\b|Keyboard|ModifierKeys|Cursors|Convert|IValueConverter|BitmapSource|BitmapDecoder|PixelFormats|FormatConvertedBitmap|MessageBox|ContextMenu|MenuItem|Geometry|TextWrapping|SystemParameters|SystemColors|SystemEvents|UserPreference|Win32|NAudio|WaveOutEvent|IWaveProvider|WaveFormat|DataGridRow|DataGridSortingEventArgs|SelectionChangedEventArgs|SizeChangedEventArgs|DispatcherTimer|ScrollViewer|ListSortDirection|OpenFolderDialog|OpenFileDialog|SaveFileDialog|Cursor|Mouse\b|DrawingContext|FileFormatException|BitmapCreateOptions|BitmapCacheOption|Process)");
// Erreurs portant sur NOTRE code : on retire celles dont le message mentionne un nom WPF
var mine = diags.Where(d => d.Id is "CS1061" or "CS1503" or "CS0103" or "CS0117" or "CS0029" or "CS0266" or "CS1929" or "CS7036" or "CS1501" or "CS0121" or "CS0165" or "CS0136" or "CS0128" or "CS0111" or "CS0102" or "CS0246" or "CS0234").Where(d => !wpfWords.IsMatch(d.GetMessage())).ToList();
foreach (var d in mine) Console.WriteLine("A VÉRIFIER " + d.Location.GetLineSpan().Path.Replace(app, "") + ":" + (d.Location.GetLineSpan().StartLinePosition.Line + 1) + " " + d.Id + " " + d.GetMessage());
Console.WriteLine($"{mine.Count} diagnostic(s) à examiner hors noms WPF.");
