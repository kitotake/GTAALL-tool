using GtaAll.Imaging;
using System.IO.Compression;
using System.Text;
using GtaAll.Core.Formats;
using GtaAll.Core.Search;
using GtaAll.Core.Appearance;
using GtaAll.Core.Settings;
using GtaAll.Core.Modules;
using GtaAll.Core.Resources;
using GtaAll.Textures.Decoding;
using GtaAll.Textures.Decoding.BcPack;
using GtaAll.Core.Sources;

// Composition : Core ne connaît aucun module, le registre est rempli ici (comme le fait l'application).
foreach (var m in new IFormatModule[] { new Rpf9Module(), new TtpfModule(), new AudioModule(), new VideoModule(), new StructuredDataModule() })
    ModuleRegistry.Default.Register(m);

int fails = 0;
void Check(bool ok, string name) { Console.WriteLine($"{(ok ? "OK  " : "FAIL")} {name}"); if (!ok) fails++; }

byte[] Zlib(byte[] d, CompressionLevel lvl = CompressionLevel.SmallestSize)
{ using var ms = new MemoryStream(); using (var z = new ZLibStream(ms, lvl, true)) z.Write(d); return ms.ToArray(); }

var tmp = Path.Combine(Path.GetTempPath(), "gtaall_smoke_" + Guid.NewGuid().ToString("N"));
var src = Path.Combine(tmp, "src"); var outDir = Path.Combine(tmp, "out"); var cache = Path.Combine(tmp, "cache");
Directory.CreateDirectory(src);

// Archive synthétique : en-tête + fausse TOC chiffrée + 3 fichiers
var xml = Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><root>" + new string('a', 3000) + "</root>");
var pso = new byte[200]; "PSIN"u8.CopyTo(pso); new Random(1).NextBytes(pso.AsSpan(4));
var big = new byte[65536 + 1000]; for (int i = 0; i < big.Length; i++) big[i] = (byte)((i * 7) % 13 + 0x80); big[0] = (byte)0x3C; // fichier xml-like en 2 flux (un "bin" pur serait collé au précédent, limite documentée de l heuristique) // "bin" en deux morceaux
var ms = new MemoryStream();
var hdr = new byte[0x40]; Rpf9Header.Magic.CopyTo(hdr, 0);
BitConverter.GetBytes(0x1000u).CopyTo(hdr, 4); BitConverter.GetBytes(3u).CopyTo(hdr, 0x24);
ms.Write(hdr); var toc = new byte[0x1000 - 0x40]; new Random(3).NextBytes(toc); for (int i = 0; i < toc.Length; i++) if (toc[i] == 0x78) toc[i] = 0; ms.Write(toc);
void Align() { while (ms.Length % 16 != 0) ms.WriteByte(0); }
long offXml = ms.Position; ms.Write(Zlib(xml)); Align();
long offPso = ms.Position; ms.Write(Zlib(pso)); Align();
long offBig = ms.Position; ms.Write(Zlib(big.AsSpan(0, 65536).ToArray())); Align(); ms.Write(Zlib(big.AsSpan(65536).ToArray())); Align();
var rpf = Path.Combine(src, "test.rpf"); File.WriteAllBytes(rpf, ms.ToArray());
File.WriteAllBytes(Path.Combine(src, "other.rpf"), new byte[100]);
var rpf7Header = new byte[33]; Rpf7Header.Magic.CopyTo(rpf7Header, 0);
BitConverter.GetBytes(1u).CopyTo(rpf7Header, 4); BitConverter.GetBytes(1u).CopyTo(rpf7Header, 8);
File.WriteAllBytes(Path.Combine(src, "test7.rpf"), rpf7Header);
File.WriteAllBytes(Path.Combine(src, "clip.bik"), new byte[10]);

// Inflater vs ZLibStream (niveaux variés)
foreach (var lvl in new[] { CompressionLevel.NoCompression, CompressionLevel.Fastest, CompressionLevel.Optimal, CompressionLevel.SmallestSize })
{
    var z = Zlib(xml, lvl);
    bool ok = ZlibInflater.TryInflate(z, 0, z.Length, 1 << 20, out var o, out int n, out int used) && n == xml.Length && o.AsSpan(0, n).SequenceEqual(xml) && used == z.Length;
    Check(ok, $"inflate {lvl}");
}

var files = SourceScanner.Scan(src);
Check(files.Count(f => f.Type == SourceType.Rpf9) == 1, "scan : 1 RPF9 reconnu");
Check(files.Count(f => f.Type == SourceType.Rpf7) == 1, "scan : 1 RPF7 reconnu séparément");
Check(files.Single(f => f.Type == SourceType.Rpf7).CanIndex, "scan : RPF7 à index lisible marqué indexable");
Check(files.Count(f => f.Type == SourceType.RpfOther) == 1, "scan : RPF inconnu signalé");

var hdrParsed = Rpf9Header.Parse(File.ReadAllBytes(rpf).AsSpan(0, 0x40), new FileInfo(rpf).Length);
Check(hdrParsed.TocEnd == 0x1000 && hdrParsed.EntryCountHint == 3, "en-tête");
var rpf7Parsed = Rpf7Header.Parse(rpf7Header, rpf7Header.Length);
Check(rpf7Parsed.EntryCount == 1 && rpf7Parsed.CanReadIndex, "en-tête RPF7 : index ouvert borné et reconnu");

var idx = Rpf9Indexer.Build(rpf, null, default);
Check(idx.Entries.Count == 3, $"3 entrées (obtenu {idx.Entries.Count})");
Check(idx.Entries[0].Kind == EntryKind.Xml && idx.Entries[0].Offset == offXml, "entrée xml");
Check(idx.Entries[1].Kind == EntryKind.Pso && idx.Entries[1].Offset == offPso, "entrée pso");
Check(idx.Entries[2].Kind == EntryKind.Xml && idx.Entries[2].StreamCount == 2 && idx.Entries[2].Offset == offBig, "entrée de 2 flux jointe");

var before = File.ReadAllBytes(rpf);
var p = Rpf9Exporter.Export(rpf, idx.Entries[2], outDir);
Check(File.ReadAllBytes(p).AsSpan().SequenceEqual(big), "export identique aux données d'origine");
Check(File.ReadAllBytes(rpf).AsSpan().SequenceEqual(before), "archive source inchangée");
try { Rpf9Exporter.Export(rpf, idx.Entries[0], Path.Combine(src, "sub")); Check(false, "refus export dans les sources"); }
catch (InvalidOperationException) { Check(true, "refus export dans les sources"); }

IndexCache.Save(cache, idx);
var again = IndexCache.TryLoad(cache, rpf);
Check(again != null && again.Entries.Count == 3 && again.Entries[0].Head.Length > 0, "cache aller-retour");

Check(EntryFilter.Apply(idx.Entries, new EntryQuery("xml")).Count == 2, "filtre texte");
Check(EntryFilter.Apply(idx.Entries, new EntryQuery("", EntryKind.Pso)).Count == 1, "filtre type");
Check(EntryFilter.Apply(idx.Entries, new EntryQuery(offPso.ToString("X"))).Count >= 1, "filtre offset hex");


// --- Paramètres et modules
var setPath = Path.Combine(tmp, "cfg", "settings.json");
var store = new SettingsStore(setPath);
var fresh = store.Load();
Check(!fresh.FirstRunCompleted && fresh.IsEnabled(ModuleId.Rpf9), "premier démarrage : assistant requis, RPF9 activé");
fresh.FirstRunCompleted = true; fresh.EnabledModules = new() { ModuleId.Rpf9, (ModuleId)99, ModuleId.Rpf9 }; fresh.WorkDirectory = Path.Combine(tmp, "w");
store.Save(fresh);
var back = store.Load();
Check(back.FirstRunCompleted && back.EnabledModules.SequenceEqual(new[] { ModuleId.Rpf9 }), "préférences : aller-retour, valeur de module inconnue et doublon retirés");
Check(!back.IsEnabled(ModuleId.Models) && back.IsEnabled(ModuleId.Rpf9), "un module absent de la liste n'est pas activé");
File.WriteAllText(setPath, "{ corrompu");
Check(!store.Load().FirstRunCompleted, "fichier corrompu : valeurs par défaut");
Check(ModuleCatalog.All.Count == 8 && ModuleCatalog.All.All(m => m.Implemented) && ModuleCatalog.Get(ModuleId.Models).Name == "Modèles 3D", "catalogue : 8 modules, tous implémentés (RPF9, TTPF, Audio, Vidéo, Texte/données, Images, ZIP, Modèles 3D)");
Check(ModuleCatalog.ForSourceType(SourceType.Rpf9) == ModuleId.Rpf9 && ModuleCatalog.ForSourceType(SourceType.Rpf7) == ModuleId.Rpf9 && ModuleCatalog.ForSourceType(SourceType.Unknown) == null, "types RPF7/RPF9 -> module d'archives");
var inside = new AppSettings { WorkDirectory = Path.Combine(src, "cache") };
Check(inside.WorkDirIsInside(src) && !back.WorkDirIsInside(src), "détection d'un dossier de travail dans les sources");
Check(new AppSettings().EffectiveWorkDirectory.Contains("GTAALL-tool"), "dossier de travail par défaut");

// --- Apparence
var cat = AppearanceCatalog.Default;
Check(cat.Themes.Count == 4 && cat.Styles.Count == 2, "catalogue d'apparence : 4 thèmes, 2 styles");
Check(cat.FindStyle(AppearanceCatalog.GlassStyle)!.IsBeta && !cat.FindStyle(AppearanceCatalog.StandardStyle)!.IsBeta, "Liquid Glass marqué bêta, Standard stable");
Check(new AppearanceSettings().StyleKey == AppearanceCatalog.StandardStyle && new AppSettings().Appearance.StyleKey == AppearanceCatalog.StandardStyle, "la bêta n'est jamais activée par défaut");
Check(new AppearanceSettings().ThemeKey == "charcoal-teal", "thème par défaut = thème actuel");

// Lisibilité de chaque thème (WCAG)
foreach (var t in cat.Themes)
{
    var pal = t.Palette; Rgb C(string h) => Rgb.Parse(h);
    bool ok = true; string why = "";
    void Min(string n, string fg, string bgc, double min) { var r = ColorMath.Contrast(C(fg), C(bgc)); if (r < min) { ok = false; why += $" {n}={r:0.0}"; } }
    foreach (var bgc in new[] { pal.Bg, pal.Panel, pal.Panel2, pal.Input }) { Min("texte/" + bgc, pal.Text, bgc, 7); Min("muted/" + bgc, pal.Muted, bgc, 4.5); }
    foreach (var bgc in new[] { pal.Bg, pal.Panel, pal.Panel2, pal.Input }) { Min("accent", pal.Accent, bgc, 3); Min("erreur", pal.Error, bgc, 3); Min("alerte", pal.Warn, bgc, 3); Min("ok", pal.Ok, bgc, 3); }
    Min("surAccent", pal.OnAccent, pal.Accent, 4.5); Min("selection", pal.OnSelection, pal.AccentDim, 7);
    Min("texte/survol", pal.Text, pal.Hover, 4.5); Min("muted/survol", pal.Muted, pal.Hover, 4.5);
    Min("texte/ligne sélectionnée", pal.Text, pal.AccentDim, 4.5); Min("texte/ligne alternée", pal.Text, pal.PanelAlt, 7);
    Check(ok, $"contraste du thème {t.Key}{why}");
}

// Préréglages d'accent : lisibles sur tous les thèmes, texte lisible sur l'accent
bool accentsOk = true;
foreach (var t in cat.Themes) foreach (var a in AppearanceCatalog.AccentPresets)
{
    var r = AppearanceResolver.Resolve(new AppearanceSettings { ThemeKey = t.Key, AccentHex = a.Hex }, true, GlassCapabilities.Full);
    Rgb Col(string k) => Rgb.Parse(((SolidBrushSpec)r.Brushes[k]).Argb[3..]);
    if (ColorMath.Contrast(Col("AccentBrush"), Col("PanelSolidBrush")) < 2.99) accentsOk = false;
    if (ColorMath.Contrast(Col("OnAccentBrush"), Col("AccentBrush")) < 4.5) accentsOk = false;
    if (ColorMath.Contrast(Col("OnSelectionBrush"), Col("AccentDimBrush")) < 4.5) accentsOk = false;
}
Check(accentsOk, "accents prédéfinis lisibles sur les 4 thèmes");

// Normalisation et compatibilité
var bad = new AppearanceSettings { ThemeKey = "inconnu", StyleKey = "xyz", AccentHex = "pas-une-couleur", TransparencyPercent = 999 };
var notes = bad.Normalize();
Check(bad.ThemeKey == "charcoal-teal" && bad.StyleKey == "standard" && bad.AccentHex == null && bad.TransparencyPercent == 50 && notes.Count == 1, "valeurs invalides corrigées");
var oled = new AppearanceSettings { ThemeKey = "oled-black", StyleKey = AppearanceCatalog.GlassStyle };
oled.Normalize();
Check(oled.StyleKey == "standard" && oled.ThemeKey == "oled-black", "OLED + Liquid Glass incompatibles : style Standard, thème conservé");
Check(cat.Compatible("white", AppearanceCatalog.GlassStyle) && cat.Compatible("charcoal-petrol", AppearanceCatalog.GlassStyle), "Liquid Glass compatible avec les autres thèmes");

// Retrait propre de la bêta : style supprimé du catalogue -> Standard, le reste est conservé
var noGlass = new AppearanceCatalog(cat.Themes, cat.Styles.Where(x => x.Key == "standard"));
var kept = new AppearanceSettings { ThemeKey = "charcoal-petrol", StyleKey = AppearanceCatalog.GlassStyle, AccentHex = "#9B7BEA", TransparencyPercent = 20, FollowWindowsTheme = false };
var n2 = kept.Normalize(noGlass);
Check(kept.StyleKey == "standard" && kept.ThemeKey == "charcoal-petrol" && kept.AccentHex == "#9B7BEA" && kept.TransparencyPercent == 20 && n2.Count == 1, "retrait de la bêta : style Standard, autres préférences conservées + message");
var rr = AppearanceResolver.Resolve(new AppearanceSettings { StyleKey = AppearanceCatalog.GlassStyle }, true, GlassCapabilities.Full, noGlass);
Check(rr.Style.Key == "standard" && !rr.Translucent, "résolution avec bêta retirée : rendu opaque stable");

// Un settings.json existant (version 1, sans apparence) ou avec style inconnu reste lisible
var oldPath = Path.Combine(tmp, "old", "settings.json"); Directory.CreateDirectory(Path.GetDirectoryName(oldPath)!);
File.WriteAllText(oldPath, "{\"Version\":1,\"FirstRunCompleted\":true,\"EnabledModules\":[0],\"WorkDirectory\":\"C:\\\\w\"}");
var oldS = new SettingsStore(oldPath).Load();
Check(oldS.FirstRunCompleted && oldS.Appearance.ThemeKey == "charcoal-teal" && oldS.Appearance.StyleKey == "standard", "ancien settings.json : préférences conservées, apparence par défaut");
Check(oldS.Version == AppSettings.CurrentVersion && oldS.IsEnabled(ModuleId.Rpf9) && oldS.IsEnabled(ModuleId.Images) && oldS.IsEnabled(ModuleId.Zip) && oldS.IsEnabled(ModuleId.Audio),
      "migration v1 -> v4 : modules de la visionneuse et 3D activés, RPF9 conservé");
{
    var rs = new AppSettings(); for (int i = 0; i < 14; i++) rs.RememberPath("C:\\x\\" + i); rs.RememberPath("c:\\X\\3");
    Check(rs.RecentPaths.Count == AppSettings.MaxRecent && rs.RecentPaths[0] == "c:\\X\\3" && rs.RecentPaths.Count(p => p.Equals("C:\\x\\3", StringComparison.OrdinalIgnoreCase)) == 1, "récents : 10 au plus, sans doublon (casse ignorée), le plus récent en tête");
    var badRecent = new AppSettings { RecentPaths = new() { "", "a", "A", " " }, CacheBudgetMb = 0 }; badRecent.Normalize();
    Check(badRecent.RecentPaths.Count == 1 && badRecent.CacheBudgetMb == 256, "réglages : récents nettoyés, budget de cache par défaut si absent");
    var bigCache = new AppSettings { CacheBudgetMb = 999999 }; bigCache.Normalize();
    Check(bigCache.CacheBudgetMb == 4096 && bigCache.CacheBudgetBytes == 4096L << 20, "réglages : budget de cache borné");
}
File.WriteAllText(oldPath, "{\"Version\":3,\"FirstRunCompleted\":true,\"EnabledModules\":[0]}");
var v3 = new SettingsStore(oldPath).Load();
Check(v3.Version == AppSettings.CurrentVersion && v3.EnabledModules.SequenceEqual(new[] { ModuleId.Rpf9, ModuleId.Models }), "migration v3 -> v4 : seul le module 3D est ajouté, les autres choix sont respectés");
File.WriteAllText(oldPath, "{\"Version\":4,\"FirstRunCompleted\":true,\"EnabledModules\":[0]}");
Check(new SettingsStore(oldPath).Load().EnabledModules.SequenceEqual(new[] { ModuleId.Rpf9 }), "v4 : choix de l'utilisateur respectés, pas de réactivation");
File.WriteAllText(oldPath, "{\"FirstRunCompleted\":true,\"Appearance\":{\"ThemeKey\":\"white\",\"StyleKey\":\"style-supprime\",\"AccentHex\":\"#4C8DF6\"}}");
var oldS2 = new SettingsStore(oldPath).Load();
Check(oldS2.Appearance.ThemeKey == "white" && oldS2.Appearance.StyleKey == "standard" && oldS2.Appearance.AccentHex == "#4C8DF6" && oldS2.StartupNotices.Count == 1, "style inconnu dans le fichier : repli Standard + message, thème et accent conservés");

// Liste de modules invalide (valeur inconnue venant d'une version plus récente ou d'une édition manuelle, négative, doublon,
// non implémentée, ou null) : le chargement ne doit jamais échouer ni perdre le reste des préférences.
File.WriteAllText(oldPath, "{\"FirstRunCompleted\":true,\"EnabledModules\":[0,99,-5,0,40],\"WorkDirectory\":\"C:\\\\w\"}");
bool modulesRobust;
try { var badMods = new SettingsStore(oldPath).Load(); modulesRobust = badMods.FirstRunCompleted && badMods.WorkDirectory == "C:\\w" && badMods.EnabledModules.SequenceEqual(new[] { ModuleId.Rpf9 }); }
catch (Exception) { modulesRobust = false; }
Check(modulesRobust, "settings.json avec modules inconnus/doublons : chargé sans erreur, préférences conservées");
File.WriteAllText(oldPath, "{\"FirstRunCompleted\":true,\"EnabledModules\":null}");
bool nullRobust;
try { var nullMods = new SettingsStore(oldPath).Load(); nullRobust = nullMods.FirstRunCompleted && nullMods.EnabledModules.SequenceEqual(AppSettings.DefaultModules()); }
catch (Exception) { nullRobust = false; }
Check(nullRobust, "settings.json avec liste de modules null : valeur par défaut, sans erreur");
File.WriteAllText(oldPath, "{\"FirstRunCompleted\":true,\"EnabledModules\":[]}");
Check(new SettingsStore(oldPath).Load().EnabledModules.Count == 0, "liste de modules vide : respectée (aucun module activé)");

// Apparence précédente
var hist = new AppSettings();
hist.CommitAppearance(new AppearanceSettings { ThemeKey = "white" });
Check(hist.Appearance.ThemeKey == "white" && hist.PreviousAppearance?.ThemeKey == "charcoal-teal", "l'apparence précédente est mémorisée");
Check(hist.SwapWithPreviousAppearance() && hist.Appearance.ThemeKey == "charcoal-teal" && hist.PreviousAppearance!.ThemeKey == "white", "retour immédiat à l'apparence précédente");
Check(!new AppSettings().SwapWithPreviousAppearance(), "pas de précédente : retour impossible, sans erreur");
var same = new AppSettings(); same.CommitAppearance(new AppearanceSettings());
Check(same.PreviousAppearance == null, "pas de précédente si rien n'a changé");

// Enregistrement transactionnel (fenêtre Paramètres) : si l'écriture échoue, les réglages en mémoire reviennent à leur état d'origine,
// sinon « Annuler » appliquerait ensuite des réglages qui n'ont jamais été enregistrés.
var okPath = Path.Combine(tmp, "ok", "settings.json");
var okStore = new SettingsStore(okPath); var okSettings = new AppSettings();
okStore.ApplyAndSave(okSettings, cfg => { cfg.WorkDirectory = "C:\\w"; cfg.CommitAppearance(new AppearanceSettings { ThemeKey = "white", AccentHex = "#4C8DF6" }); });
var okBack = okStore.Load();
Check(okBack.WorkDirectory == "C:\\w" && okBack.Appearance.ThemeKey == "white" && okBack.Appearance.AccentHex == "#4C8DF6" && okBack.PreviousAppearance?.ThemeKey == "charcoal-teal",
      "ApplyAndSave : changements enregistrés puis relus");
var blocker = Path.Combine(tmp, "blocker"); File.WriteAllText(blocker, "x");      // un fichier là où il faudrait un dossier : l'écriture échoue
var failStore = new SettingsStore(Path.Combine(blocker, "settings.json"));
var live = new AppSettings { WorkDirectory = "C:\\avant" };
bool threw = false;
try { failStore.ApplyAndSave(live, cfg => { cfg.WorkDirectory = "C:\\apres"; cfg.EnabledModules = new(); cfg.CommitAppearance(new AppearanceSettings { ThemeKey = "white" }); }); }
catch (IOException) { threw = true; }
catch (UnauthorizedAccessException) { threw = true; }
Check(threw && live.WorkDirectory == "C:\\avant" && live.EnabledModules.SequenceEqual(AppSettings.DefaultModules())
      && live.Appearance.ThemeKey == "charcoal-teal" && live.PreviousAppearance == null,
      "ApplyAndSave : écriture impossible -> réglages en mémoire rétablis, erreur propagée");

// Résolution : clés, thèmes et styles
bool keysOk = true;
foreach (var t in cat.Themes) foreach (var st in cat.Styles) foreach (var caps in new[] { GlassCapabilities.Full, GlassCapabilities.NoBackdrop, GlassCapabilities.Opaque })
{
    var r = AppearanceResolver.Resolve(new AppearanceSettings { ThemeKey = t.Key, StyleKey = st.Key }, true, caps);
    if (AppearanceResolver.RequiredBrushKeys.Any(k => !r.Brushes.ContainsKey(k))) keysOk = false;
}
Check(keysOk, "toutes les clés de ressources fournies pour chaque thème, style et capacité");

var std = AppearanceResolver.Resolve(new AppearanceSettings(), true, GlassCapabilities.Full);
Check(std.Brushes["PanelBrush"] is SolidBrushSpec { Argb: "#FF1C2024" } && std.Brushes["AccentBrush"] is SolidBrushSpec { Argb: "#FF2CC4B6" } && std.Brushes["AccentDimBrush"] is SolidBrushSpec { Argb: "#FF17524D" }, "thème actuel inchangé (couleurs identiques)");

var glass = new AppearanceSettings { StyleKey = AppearanceCatalog.GlassStyle, TransparencyPercent = 50 };
var g1 = AppearanceResolver.Resolve(glass, true, GlassCapabilities.Full);
Check(g1.Translucent && g1.UseBackdrop && g1.Brushes["WindowBackgroundBrush"] is SolidBrushSpec w1 && w1.Argb.StartsWith("#00"), "Liquid Glass avec flou système : fond de fenêtre transparent");
var g2 = AppearanceResolver.Resolve(glass, true, GlassCapabilities.NoBackdrop);
Check(g2.Translucent && !g2.UseBackdrop && g2.Brushes["WindowBackgroundBrush"] is LinearBrushSpec && g2.Notes.Any(x => x.Contains("sans flou")), "sans flou système : translucide + dégradé de fond + message");
var g3 = AppearanceResolver.Resolve(glass, true, GlassCapabilities.Opaque);
Check(!g3.Translucent && g3.Brushes["PanelBrush"] is SolidBrushSpec { Argb: "#FF1C2024" }, "transparences désactivées dans Windows : rendu opaque");
var g4 = AppearanceResolver.Resolve(new AppearanceSettings { StyleKey = AppearanceCatalog.GlassStyle, ReduceTransparency = true }, true, GlassCapabilities.Full);
Check(!g4.Translucent && !g4.UseBackdrop, "mode sans transparence respecté");
var g5 = AppearanceResolver.Resolve(glass, true, new GlassCapabilities(true, true, true));
Check(g5.Style.Key == "standard" && !g5.Translucent, "contraste élevé de Windows : Standard imposé");

// Lisibilité du verre au pire niveau de transparence
bool glassReadable = true;
foreach (var t in cat.Themes.Where(x => x.AllowsTranslucency))
{
    var r = AppearanceResolver.Resolve(new AppearanceSettings { ThemeKey = t.Key, StyleKey = AppearanceCatalog.GlassStyle, TransparencyPercent = 50 }, true, GlassCapabilities.Full);
    var worstBackdrop = t.IsDark ? new Rgb(0x50, 0x50, 0x50) : new Rgb(0xD0, 0xD0, 0xD0);
    var spec = (SolidBrushSpec)r.Brushes["PanelBrush"];
    double alpha = Convert.ToInt32(spec.Argb.Substring(1, 2), 16) / 255.0;
    var panelOver = ColorMath.Blend(Rgb.Parse(spec.Argb[3..]), worstBackdrop, alpha);
    if (ColorMath.Contrast(Rgb.Parse(t.Palette.Text), panelOver) < 7 || ColorMath.Contrast(Rgb.Parse(t.Palette.Muted), panelOver) < 4.5) glassReadable = false;
    var inp = (SolidBrushSpec)r.Brushes["InputBrush"];
    if (Convert.ToInt32(inp.Argb.Substring(1, 2), 16) / 255.0 < 0.84) glassReadable = false;
}
Check(glassReadable, "Liquid Glass lisible à 50 % de transparence (texte, zones de données)");

// Suivi de Windows
var follow = new AppearanceSettings { FollowWindowsTheme = true, WindowsDarkThemeKey = "charcoal-petrol", ThemeKey = "oled-black" };
Check(AppearanceResolver.Resolve(follow, true, GlassCapabilities.Full).Theme.Key == "charcoal-petrol" && AppearanceResolver.Resolve(follow, false, GlassCapabilities.Full).Theme.Key == "white", "suivi de Windows : sombre -> thème choisi, clair -> Blanc");
var badDark = new AppearanceSettings { WindowsDarkThemeKey = "white" }; badDark.Normalize();
Check(badDark.WindowsDarkThemeKey == "charcoal-teal", "le thème 'sombre' de Windows doit être sombre");

// ---- Modules Vidéo / Audio / Données structurées ----
// Les valeurs affichées ne doivent pas dépendre de la langue de Windows (virgule décimale en français).
var savedCulture = System.Globalization.CultureInfo.CurrentCulture;
try { System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("fr-FR"); } catch (System.Globalization.CultureNotFoundException) { }
{
    var d = Path.Combine(tmp, "mods"); Directory.CreateDirectory(d);
    // Bink 2 synthétique
    var bk = new byte[0x40]; "KB2i"u8.CopyTo(bk);
    BitConverter.GetBytes((uint)(bk.Length - 8)).CopyTo(bk, 4); BitConverter.GetBytes(120u).CopyTo(bk, 8);
    BitConverter.GetBytes(4096u).CopyTo(bk, 0xC); BitConverter.GetBytes(1920u).CopyTo(bk, 0x14); BitConverter.GetBytes(1080u).CopyTo(bk, 0x18);
    BitConverter.GetBytes(30000u).CopyTo(bk, 0x1C); BitConverter.GetBytes(1001u).CopyTo(bk, 0x20); BitConverter.GetBytes(2u).CopyTo(bk, 0x28);
    var bkp = Path.Combine(d, "a.bk2"); File.WriteAllBytes(bkp, bk);
    var vr = FileInspector.Inspect(SourceScanner.Scan(d).First(x => x.Type == SourceType.Video))!;
    Check(vr.Fields.Any(x => x.Name == "largeur" && x.Value == "1920") && vr.Fields.Any(x => x.Name == "hauteur" && x.Value == "1080"), "Bink : dimensions lues");
    Check(vr.Fields.Any(x => x.Name.StartsWith("cadence") && x.Value.Contains("29.97")), "Bink : cadence 30000/1001");
    Check(vr.Fields.Any(x => x.Name == "images" && x.Value == "120") && vr.Notes.All(x => !x.Contains("≠")), "Bink : images, taille cohérente");
    var trunc = Path.Combine(d, "t.bik"); File.WriteAllBytes(trunc, bk.AsSpan(0, 0x20).ToArray()); File.Delete(bkp);
    var tr = FileInspector.Inspect(SourceScanner.Scan(d).First(x => x.Type == SourceType.Video))!;
    Check(tr.Fields.Count == 0 && tr.Notes.Any(x => x.Contains("tronqué") || x.Contains("absente")), "Bink tronqué : pas d'exception, note explicite");
    // Audio WAV
    var wav = new byte[44]; "RIFF"u8.CopyTo(wav.AsSpan(0)); BitConverter.GetBytes(36u).CopyTo(wav, 4); "WAVE"u8.CopyTo(wav.AsSpan(8)); "fmt "u8.CopyTo(wav.AsSpan(12));
    BitConverter.GetBytes(16u).CopyTo(wav, 16); BitConverter.GetBytes((ushort)1).CopyTo(wav, 20); BitConverter.GetBytes((ushort)2).CopyTo(wav, 22);
    BitConverter.GetBytes(48000u).CopyTo(wav, 24); BitConverter.GetBytes((ushort)16).CopyTo(wav, 34);
    File.WriteAllBytes(Path.Combine(d, "s.wav"), wav);
    var ar = FileInspector.Inspect(SourceScanner.Scan(d).First(x => x.Type == SourceType.Audio))!;
    Check(ar.Fields.Any(x => x.Name == "fréquence (Hz)" && x.Value == "48000") && ar.Fields.Any(x => x.Name == "canaux" && x.Value == "2"), "WAV : fréquence et canaux");
    var awc = new byte[16]; "ADAT"u8.CopyTo(awc);
    var awr = AudioInspector.Inspect(awc, 16);
    Check(awr.Fields.Any(x => x.Confidence == Confidence.Inferred && x.Value.Contains("AWC")), "AWC : reconnu avec certitude 'Inferred' seulement");
    Check(AudioInspector.Inspect(new byte[2], 2).Notes.Any(x => x.Contains("non reconnu")), "audio minuscule/inconnu sans exception");
    // Structurées
    File.WriteAllText(Path.Combine(d, "ok.xml"), "<?xml version=\"1.0\"?><root a=\"1\"><x/><y><z b=\"2\"/></y></root>");
    File.WriteAllText(Path.Combine(d, "bad.xml"), "<root><x></root>");
    File.WriteAllText(Path.Combine(d, "dtd.xml"), "<?xml version=\"1.0\"?><!DOCTYPE r [<!ENTITY e SYSTEM \"file:///etc/passwd\">]><r>&e;</r>");
    var all = SourceScanner.Scan(d).Where(x => x.Type == SourceType.Structured).ToDictionary(x => x.RelativePath);
    var ok = FileInspector.Inspect(all["ok.xml"])!;
    Check(ok.Fields.Any(x => x.Name == "élément racine" && x.Value == "root") && ok.Fields.Any(x => x.Name == "éléments" && x.Value == "4") && ok.Fields.Any(x => x.Name == "profondeur max" && x.Value == "3"), "XML valide : racine, 4 éléments, profondeur 3");
    var badXml = FileInspector.Inspect(all["bad.xml"])!;
    Check(badXml.Fields.Any(x => x.Name == "XML bien formé" && x.Value == "non") && badXml.Notes.Count > 0, "XML invalide signalé");
    var dtd = FileInspector.Inspect(all["dtd.xml"])!;
    Check(dtd.Fields.Any(x => x.Value == "non"), "XML avec DTD/entité externe refusé (pas de lecture de fichier local)");
    File.WriteAllBytes(Path.Combine(d, "p.pso"), "PSIN\0\0\0\0"u8.ToArray());
    var pso2 = FileInspector.Inspect(SourceScanner.Scan(d).First(x => x.RelativePath == "p.pso"))!;
    Check(pso2.Fields.Any(x => x.Value.Contains("PSIN")) && pso2.Notes.Any(x => x.Contains("non analysée")), "PSO : signature seule, limite annoncée");
    Check(FileInspector.Inspect(new SourceFile("x", "x", 0, SourceType.Rpf9, "")) == null, "RPF9 non traité par FileInspector");
}

{
    // Tous les modules du catalogue sont implémentés : l'invariant « un module non implémenté n'est jamais activé » est vérifié avec un prédicat simulé.
    var keptModules = AppSettings.SanitizeModules(new[] { ModuleId.Rpf9, ModuleId.Models, ModuleId.Rpf9, (ModuleId)99, (ModuleId)(-5) }, id => id != ModuleId.Models);
    Check(keptModules.SequenceEqual(new[] { ModuleId.Rpf9 }), "module non implémenté, valeur inconnue (99, -5) et doublon : tous retirés, un seul RPF9 conservé");
    Check(AppSettings.SanitizeModules(new[] { ModuleId.Models, ModuleId.Zip }, _ => true).SequenceEqual(new[] { ModuleId.Models, ModuleId.Zip }), "modules implémentés : ordre et contenu conservés");
}

System.Globalization.CultureInfo.CurrentCulture = savedCulture;

// ---- TTPF (index RDS5/ETPF, lecture seule) ----
{
    byte[] MakeTtpf(int textures, bool goodMagic = true, uint chunkCount = 3, uint etpfCount = 0xFFFFFFFF)
    {
        var b = new byte[0x100 + 16 + 24 * textures + 64];
        (goodMagic ? "RDS5"u8 : "XXXX"u8).CopyTo(b.AsSpan(0));
        BitConverter.GetBytes(chunkCount).CopyTo(b, 4); BitConverter.GetBytes(0x20000u).CopyTo(b, 8);
        // bloc 0 : zlib (0x20), fichier 0x1000, virtuel page 0 ; bloc 1 : BC7 (0x1C) ; bloc 2 : terminateur
        BitConverter.GetBytes((0x20u << 24) | (0x1000u >> 8)).CopyTo(b, 0x18); BitConverter.GetBytes(0u).CopyTo(b, 0x1C);
        BitConverter.GetBytes((0x1Cu << 24) | (0x2000u >> 8)).CopyTo(b, 0x20); BitConverter.GetBytes(1u).CopyTo(b, 0x24);
        "ETPF"u8.CopyTo(b.AsSpan(0x100)); BitConverter.GetBytes(0x27Au).CopyTo(b, 0x104);
        BitConverter.GetBytes(etpfCount == 0xFFFFFFFF ? (uint)textures : etpfCount).CopyTo(b, 0x108);
        for (int i = 0; i < textures; i++)
        {
            uint d0 = (uint)(255) | ((uint)(127) << 14) | (3u << 28);                  // 256x128, champ mips 3
            uint d1 = (98u << 3) | (2u << 20) | (0u << 24);                            // BC7, 2D, tile mode 0
            BitConverter.GetBytes(d0).CopyTo(b, 0x110 + 16 * i); BitConverter.GetBytes(d1).CopyTo(b, 0x114 + 16 * i);
            BitConverter.GetBytes(0x1000UL * (ulong)i).CopyTo(b, 0x118 + 16 * i);
            BitConverter.GetBytes(0x1111UL * (ulong)(i + 1)).CopyTo(b, 0x110 + 16 * textures + 8 * i);
        }
        return b;
    }
    var tt = Path.Combine(tmp, "ttpf"); Directory.CreateDirectory(tt);
    var good = Path.Combine(tt, "g.ttpf"); File.WriteAllBytes(good, MakeTtpf(3));
    var st = TtpfInspector.Read(good);
    Check(st.Textures.Count == 3 && st.Textures[0].Width == 256 && st.Textures[0].Height == 128 && st.Textures[0].FormatName == "BC7" && st.Textures[0].KindName == "2D" && st.Textures[0].MipField == 3, "TTPF : dimensions, format BC7, type 2D, champ mips");
    Check(st.Textures[2].Hash == 0x1111UL * 3 && st.EtpfVersion == 0x27A, "TTPF : hash 64 bits et version ETPF");
    Check(st.Chunks.Count == 2 && st.Chunks[0].Codec == "zlib" && st.Chunks[1].Codec == "BCPack BC7" && st.Chunks[1].FileOffset == 0x2000 && st.Chunks[1].VirtualOffset == 0x1000 + 0x4000, "TTPF : table de blocs (codec, offset fichier, offset virtuel)");
    var ir = FileInspector.Inspect(SourceScanner.Scan(tt).First(x => x.Type == SourceType.Ttpf))!;
    Check(ir.Fields.Any(x => x.Name == "textures" && x.Value == "3") && ir.Notes.Any(x => x.Contains("aucun pixel")), "TTPF : résumé + limite annoncée (aucun décodage)");
    // robustesse : ne doit jamais lever autre chose qu'une note
    foreach (var (name, data) in new (string, byte[])[] {
        ("magic", MakeTtpf(2, goodMagic: false)), ("chunks", MakeTtpf(2, chunkCount: 0xFFFFFFF0)),
        ("etpf", MakeTtpf(2, etpfCount: 0x7FFFFFFF)), ("court", new byte[10]), ("tronque", MakeTtpf(3)[..0x120]) })
    {
        var pth = Path.Combine(tt, name + ".ttpf"); File.WriteAllBytes(pth, data);
        InspectionResult? r2 = null; bool tthrew = false;
        try { r2 = TtpfInspector.Inspect(pth, data.Length); } catch (Exception) { tthrew = true; }
        Check(!tthrew && r2 != null && r2.Fields.Count == 0 && r2.Notes.Any(x => x.Contains("illisible")), $"TTPF invalide ({name}) : note explicite, pas d'exception");
    }
}

// ---- Architecture : registre, journal, accès fichiers ----
{
    var reg = new ModuleRegistry();
    reg.Register(new VideoModule()); reg.Register(new VideoModule());
    Check(reg.Modules.Count == 1, "registre : enregistrement idempotent par identifiant");
    bool refused = false;
    try { reg.Register(new ConflictModule()); } catch (InvalidOperationException) { refused = true; }
    Check(refused && reg.Modules.Count == 1, "registre : conflit d'extension refusé sans remplacement silencieux");
    Check(reg.ForExtension(".BK2") is VideoModule && reg.ForExtension(".xml") == null, "registre : extensions insensibles à la casse, inconnues ignorées");
    var dscan = Path.Combine(tmp, "reg"); Directory.CreateDirectory(dscan);
    File.WriteAllText(Path.Combine(dscan, "a.xml"), "<r/>"); File.WriteAllBytes(Path.Combine(dscan, "b.bk2"), new byte[8]);
    Check(SourceScanner.Scan(dscan, default, reg).Count == 1, "scanner : n'expose que les formats des modules enregistrés");
    var empty = new ModuleRegistry();
    Check(SourceScanner.Scan(dscan, default, empty).Count == 0, "scanner : registre vide -> aucun fichier reconnu");
    var allTypes = Path.Combine(tmp, "all-types"); Directory.CreateDirectory(Path.Combine(allTypes, "nested"));
    File.WriteAllBytes(Path.Combine(allTypes, "one.png"), new byte[5]);
    File.WriteAllBytes(Path.Combine(allTypes, "two.PNG"), new byte[7]);
    File.WriteAllBytes(Path.Combine(allTypes, "model.ydr"), new byte[3]);
    File.WriteAllText(Path.Combine(allTypes, "nested", "README"), "x");
    var scanReport = SourceScanner.ScanAllTypes(allTypes, new ResourceRegistry());
    Check(scanReport.TotalFiles == 4 && scanReport.TotalBytes == 16 && scanReport.Types.Count == 3, "scanner global : compte tous les fichiers, inconnus et sous-dossiers compris");
    Check(scanReport.Types.Single(t => t.Extension == ".png").Count == 2
          && scanReport.Types.Single(t => t.Extension == ".ydr").Availability == "Non pris en charge"
          && scanReport.Types.Single(t => t.Extension == "(sans extension)").Count == 1,
        "scanner global : regroupe les extensions sans tenir compte de la casse et signale les formats non pris en charge");
    using var canceledScan = new CancellationTokenSource(); canceledScan.Cancel();
    bool scanCanceled = false;
    try { SourceScanner.ScanAllTypes(allTypes, new ResourceRegistry(), canceledScan.Token); }
    catch (OperationCanceledException) { scanCanceled = true; }
    Check(scanCanceled, "scanner global : l'annulation est respectée");
    Check(FileInspector.Inspect(new SourceFile("x", "x", 0, SourceType.Video, ""), empty) == null, "inspecteur : sans module -> null");

    var logDir = Path.Combine(tmp, "logs"); var fl = new GtaAll.Core.Logging.FileLog(logDir);
    fl.Write(GtaAll.Core.Logging.LogLevel.Error, "test", "ligne1\nligne2", new IOException("boum"));
    var logTxt = File.ReadAllText(fl.PathForToday);
    Check(logTxt.Contains("ERROR") && logTxt.Contains("boum") && logTxt.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length == 1, "journal : une ligne par événement, erreur incluse");
    var badLog = new GtaAll.Core.Logging.FileLog(Path.Combine(tmp, "reg", "a.xml", "impossible"));
    bool logThrew = false; try { badLog.Write(GtaAll.Core.Logging.LogLevel.Info, "t", "m"); } catch { logThrew = true; }
    Check(!logThrew, "journal : une erreur d'E/S n'interrompt jamais l'application");
    var fbad = new SourceFile(Path.Combine(tmp, "absent.bk2"), "absent.bk2", 0, SourceType.Video, "");
    var rb = FileInspector.Inspect(fbad, reg);
    Check(rb != null && rb.Notes.Any(x => x.Contains("illisible")), "inspecteur : fichier disparu -> note, pas d'exception");

    bool outsideRefused = false;
    try { GtaAll.Core.IO.SafeFileAccess.EnsureOutputOutsideSources(dscan, Path.Combine(dscan, "out")); } catch (InvalidOperationException) { outsideRefused = true; }
    GtaAll.Core.IO.SafeFileAccess.EnsureOutputOutsideSources(dscan, Path.Combine(tmp, "ailleurs"));
    Check(outsideRefused, "SafeFileAccess : sortie dans les sources refusée, hors sources acceptée");
    Check(!typeof(ModuleRegistry).Assembly.GetReferencedAssemblies().Any(a => a.Name!.StartsWith("GtaAll.") && a.Name != "GtaAll.Core"), "Core ne dépend d'aucun module");
}

// ---- RPF9 sans flux zlib (cas réel : petite archive aux données non zlib) ----
{
    var dz = Path.Combine(tmp, "nozlib"); Directory.CreateDirectory(dz);
    var raw = new byte[0x400 + 4096]; "9FPR"u8.CopyTo(raw.AsSpan(0)); BitConverter.GetBytes(0x400u).CopyTo(raw, 4);
    var rnz = new Random(3); for (int i = 0x40; i < raw.Length; i++) { byte x; do x = (byte)rnz.Next(256); while (x == 0x78); raw[i] = x; }
    var pz = Path.Combine(dz, "enc.rpf"); File.WriteAllBytes(pz, raw);
    var iz = Rpf9Indexer.Build(pz, null, default);
    Check(iz.Entries.Count == 0 && iz.Warnings.Any(w => w.Contains("chiffré ou compressé autrement")), "RPF9 données aléatoires : 0 entrée + avertissement explicite (chiffré/autre compression)");
    var padded = (byte[])raw.Clone(); Array.Clear(padded, 0x400 + 600, 2700);
    var pz3 = Path.Combine(dz, "padded.rpf"); File.WriteAllBytes(pz3, padded);
    Check(Rpf9Indexer.Build(pz3, null, default).Warnings.Any(w => w.Contains("chiffré ou compressé autrement")), "RPF9 données aléatoires + remplissage de zéros : toujours qualifié chiffré/autre compression");
    var zeros = new byte[0x400 + 4096]; "9FPR"u8.CopyTo(zeros.AsSpan(0)); BitConverter.GetBytes(0x400u).CopyTo(zeros, 4);
    var pz2 = Path.Combine(dz, "zero.rpf"); File.WriteAllBytes(pz2, zeros);
    Check(Rpf9Indexer.Build(pz2, null, default).Warnings.Any(w => w.Contains("sans compression zlib")), "RPF9 données non aléatoires : avertissement 'stocké sans compression zlib'");
}

// ---- Décodage des textures : blocs BCn, disposition Gfx10, lecture du magasin, PNG/DDS ----
{
    var bcVectors = new (string fmt, string block, string rgba)[]
    {
        ("Bc7", "9d79b1a37f31801cd11a6706fb40d6bd", "c6d642ffc6e488ff92928bffb5b584ffc6d642ffa4a487ff8c8c8cff8a119cffb5b584ff9d9d89ff6c0fadff500dbeff92928bff500dbeff1808deffa6148bff"),
        ("Bc7", "56526846903bb13ede562439e9c1b823", "5151f6ff5962f2ff5962f2ff7ca8e4ff8d5aa7ff5151f6ff7497e8ff85b9e1ff994cb5ff994cb5ff6273efff6b86ebff75778cff44b154ff994cb5ff5151f6ff"),
        ("Bc7", "ac6089bca71f3d1a6d2d3cadb3669cbd", "84ff5aff298c5aff47b25aff8cf7c6ff298c5aff84ff5aff298c5aff8cf7c6ffef18b5ff4a6b73ffb9339fffc97daaffb9339fff4a6b73ff4a6b73ffc97daaff"),
        ("Bc7", "58e165e434249d8b829f411669842a97", "f020c0ffc25ab5ff64d29efff020c0ffcf9366fff020c0fff020c0ffc25ab5ffcc8275ffcf9366ff9298a9fff020c0ffd2a258ffcc8275ffcc8275ff9298a9ff"),
        ("Bc7", "9011036cf3e822086ecaa0075a69fc17", "8c00b58eae72c38ebeaaca9ca454c08e8c00b58eae72c39cbeaaca8e9c38bc8e941cb9bab68ec79c941cb9babeaaca8ec6c6ce9cc6c6ce9cb68ec7ac8c00b59c"),
        ("Bc7", "a0a8f83718aa8f3bd1f65e8144e61d9a", "50e342bfb3b2b497b3e3b49780b279abe37feb83b3b2b497e37feb83804e79abe3b2eb83e34eeb83b3b2b497b3e3b497507f42bf507f42bf50b242bf807f79ab"),
        ("Bc7", "c00fcb06a6c1ad8f2906e732b10f4db7", "4683898743797a994a8f9a733f6d69ad4b94a16a57bcda2843797a99447e8190417271a452abc14559c1e11f3f6d69ad55b5d033468389874b94a16a52abc145"),
        ("Bc7", "80d35ea68c088ab3f648818ba4a6656b", "b23f88693000b2c32d0d8a902b1b605b86679f3db23f88692b1b605b2b1b605bb23f8869b23f886986679f3d2d0d8a905d8eb61486679f3d86679f3db23f8869"),
        ("Bc1", "1ff8e0071b1b1b1b", "55aa55ffaa55aaff00ff00ffff00ffff55aa55ffaa55aaff00ff00ffff00ffff55aa55ffaa55aaff00ff00ffff00ffff55aa55ffaa55aaff00ff00ffff00ffff"),
        ("Bc3", "c828e0cb6e38ff7200f81f00e4e4e4e4", "ff0000c80000ff83aa00553e5500aa6cff0000830000ff6caa00559a5500aa9aff0000c80000ff3eaa0055835500aa3eff00003e0000ff6caa0055835500aa9a"),
        ("Bc4", "fa0aac1dda963747", "930000ff700000ff4e0000ff4e0000ff0a0000ff930000ff4e0000ff4e0000ff4e0000ffd70000ff4e0000ffb50000ffb50000ff4e0000ff0a0000ffd70000ff"),
        ("Bc5", "fa0a8bd536cf8ade1edc1fe7a90141c2", "b5ff00ff0a6a00ff4e9000ffd76a00ff700000ff706a00ff704400ff0ab600ff2cdc00ff0a1e00ffb59000ff701e00fffa9000ff709000ff2c1e00ff4e0000ff"),
    };
    foreach (var (fmt, block, expected) in bcVectors)
    {
        var f = Enum.Parse<BcDecoder.Format>(fmt);
        var got = new byte[64]; BcDecoder.DecodeBlock(f, Convert.FromHexString(block), got);
        var exp = Convert.FromHexString(expected);
        int[] chans = fmt == "Bc4" ? new[] { 0 } : fmt == "Bc5" ? new[] { 0, 1 } : new[] { 0, 1, 2, 3 };
        bool bcSame = true; for (int pi = 0; pi < 16; pi++) foreach (var c in chans) if (got[pi * 4 + c] != exp[pi * 4 + c]) bcSame = false;
        Check(bcSame, $"décodage {fmt} : bloc identique à la référence ({block[..8]}…)");
    }
    var bc1t = new byte[] { 0x1F, 0x00, 0xE0, 0x07, 0x1B, 0x1B, 0x1B, 0x1B };   // c0 < c1 : mode 3 couleurs
    var o1 = new byte[64]; BcDecoder.DecodeBlock(BcDecoder.Format.Bc1, new byte[] { 0x1F, 0x00, 0xE0, 0x07, 0xFF, 0xFF, 0xFF, 0xFF }, o1);
    Check(o1[3] == 0 && o1[0] == 0 && o1[1] == 0 && o1[2] == 0, "BC1 mode 3 couleurs : 4e couleur = noir transparent (spécification D3D)");
    var o3 = new byte[64]; BcDecoder.DecodeBlock(BcDecoder.Format.Bc3, new byte[] { 255, 255, 0, 0, 0, 0, 0, 0, 0x1F, 0x00, 0xE0, 0x07, 0xFF, 0xFF, 0xFF, 0xFF }, o3);
    Check(o3[3] == 255 && o3[0] != 0 || o3[1] != 0, "BC3 : toujours 4 couleurs, même si c0 < c1 (spécification D3D)");
    var o7 = new byte[64]; BcDecoder.DecodeBlock(BcDecoder.Format.Bc7, new byte[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, o7);
    Check(o7.All(x => x == 0), "BC7 : bloc réservé (mode > 7) -> transparent noir, sans exception");
    // BC6H (HDR) : blocs de référence décodés par un décodeur indépendant (validé contre Pillow sur les 14 modes) ; aperçu = Reinhard + gamma 2,2
    foreach (var (zBlk, zExp) in new[] {
        ("83FA3A51B386450B5733DB23E18DB361", "FFF68EFFFEF599FFFFF68EFFFFF68EFF72EDC5FF31E9CFFFFFF68EFFFFF787FFFFF87DFF1CE6D4FF31E9CFFFECF1B1FFFFF68EFF72EDC5FFFFF87DFFFCF3A3FF"),
        ("58F0678B7433277ABAEAA94E6D012F32", "FFFEEEFFFFFEEEFFFFFEECFFFFFEEDFFFFFEEEFFFFFEECFFFFFEECFFFFFEECFFFFFEEFFFFFFEEFFFFFFEEBFFFFFEEDFFFFFEEAFFFFFEEAFFFFFEEAFFFFFEEAFF"),
        ("9EAE06718F8B6B19AAF6F76D9324CB60", "FF19FFFFFF96FFFFC5605DFFFC94FFFFFC94FFFFFF76FFFFFF42FFFFE972DEFFE972DEFFFF42FFFFFF42FFFFF783FCFFE972DEFF604608FFFF12FFFFFF2FFFFF") })
    {
        var zGot = BcDecoder.Decode(BcDecoder.Format.Bc6, Convert.FromHexString(zBlk), 4, 4);
        Check(zGot.SequenceEqual(Convert.FromHexString(zExp)), $"BC6H : bloc {zBlk[..6]}… identique à la référence");
        var zDds = DdsReader.Decode(ImageFiles.DdsBytes(4, 4, 95, Convert.FromHexString(zBlk)), out var zInfo);
        Check(zInfo.Decodable && zDds.Rgba.SequenceEqual(Convert.FromHexString(zExp)), $"BC6H : DDS {zBlk[..6]}… décodé (plus « non décodé »)");
    }
    var zRes = BcDecoder.Decode(BcDecoder.Format.Bc6, new byte[] { 0x13, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, 4, 4);
    Check(zRes.Where((zv, zi) => zi % 4 != 3).All(zv => zv == 0) && zRes.Where((zv, zi) => zi % 4 == 3).All(zv => zv == 255), "BC6H : mode réservé -> noir opaque, sans exception");
    Check(BcDecoder.Decode(BcDecoder.Format.Bc6, new byte[16], 7, 5).Length == 7 * 5 * 4, "BC6H : image non multiple de 4, taille w*h*4");
    Check(BcDecoder.Decode(BcDecoder.Format.Bc7, new byte[16], 3, 5).Length == 3 * 5 * 4, "décodage d'une image non multiple de 4 : taille w*h*4");
    Check(BcDecoder.Decode(BcDecoder.Format.Bc1, new byte[4], 8, 8).Length == 8 * 8 * 4, "données trop courtes : pas d'exception");

    // disposition Gfx10 : valeurs mesurées sur le vrai fichier (2048x2048 BC7, SW_64KB_D, 8 mips)
    var lay = Gfx10Layout.Create(true, 512, 512, 8, 16)!;
    Check(lay.SliceBytes == 5636096 && lay.MipSpan(0) == (0x160000L, 0x560000L) && lay.MipSpan(1) == (0x60000L, 0x160000L) && lay.MipSpan(4) == (0L, 0x10000L),
        "Gfx10 : 2048x2048 BC7 -> 5 636 096 octets, mip0 0x160000-0x560000 (mesuré sur le fichier réel)");
    foreach (var (d64, w, h, mips, bpe) in new[] { (true, 64, 64, 1, 16), (false, 100, 36, 4, 16), (true, 33, 17, 3, 8), (false, 20, 20, 1, 4), (true, 128, 128, 5, 1) })
    {
        var l = Gfx10Layout.Create(d64, w, h, mips, bpe)!;
        var seen = new HashSet<long>(); bool inRange = true, uniq = true;
        var (a, b) = l.MipSpan(0);
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) { long ad = l.Addr(0, x, y); if (ad < a || ad + bpe > b) inRange = false; if (!seen.Add(ad)) uniq = false; }
        Check(inRange && uniq, $"Gfx10 {(d64 ? "64K" : "4K")} {w}x{h} bpe{bpe} : adresses de la mip 0 uniques et dans sa plage");
    }
    Check(Gfx10Layout.Create(true, 8, 8, 1, 3) == null, "Gfx10 : taille d'élément non gérée -> null (pas d'exception)");

    {   // tableaux et cubes : valeurs de référence calculées par gfx10.py (gta6-explorer, MIT), indépendant de Gfx10Layout.cs
        var zArr = Gfx10Layout.Create(false, 16, 16, 5, 16)!.WithSlices(4);
        Check(zArr.Slices == 4 && !zArr.SliceMajor && zArr.Total == 32768, "Gfx10 tableau 16x16 x4 : 32 768 octets, niveau par niveau");
        Check(zArr.Addr(0, 3, 5, 7) == 29552 && zArr.Addr(2, 1, 1, 2) == 5728 && zArr.Addr(4, 2, 0, 0) == 9216 && zArr.Addr(3, 0, 2, 1) == 1424,
            "Gfx10 tableau : adresses identiques à la référence (dont les mips du tail)");
        var zCube = Gfx10Layout.Create(false, 32, 32, 6, 8)!.WithCubeCopies(6, 2, null)!;
        Check(zCube.SliceMajor && zCube.Slices == 6 && zCube.Base == 24576 && zCube.Total == 98304, "Gfx10 cube (2 copies) : base 24 576, total 98 304");
        Check(zCube.Addr(0, 5, 3, 4) == 90440 && zCube.Addr(3, 2, 0, 1) == 50448 && zCube.Addr(5, 0, 0, 0) == 25344, "Gfx10 cube : adresses identiques à la référence");
        var zCube2 = Gfx10Layout.Create(false, 32, 32, 6, 8)!.WithCubeCopies(6, 1, 0x30000)!;
        Check(zCube2.Total == 270336 && zCube2.Addr(0, 5, 3, 4) == 262472, "Gfx10 cube : base lue dans la table de blocs (0x30000)");
        Check(Gfx10Layout.Create(false, 32, 32, 6, 8)!.WithCubeCopies(6, 99, null) == null, "Gfx10 cube : plus de copies que d'unités -> null");
        bool zDisjoint = true;
        for (int zf = 0; zf < 6; zf++)
            for (int zg = zf + 1; zg < 6; zg++)
            {
                var (zf0, zf1) = zCube.MipSpan(0, zf); var (zg0, zg1) = zCube.MipSpan(0, zg);
                if (zf0 < zg1 && zg0 < zf1) zDisjoint = false;
            }
        Check(zDisjoint, "Gfx10 cube : les 6 faces de la mip 0 ne se recouvrent pas");
        var zOne = Gfx10Layout.Create(true, 64, 64, 4, 16)!;
        Check(zOne.Slices == 1 && zOne.Total == zOne.SliceBytes && zOne.Addr(1, 5, 6) == zOne.Addr(1, 0, 5, 6), "Gfx10 : une seule tranche, les anciennes signatures donnent les mêmes adresses");
    }

    // PNG / DDS
    var px = new byte[4 * 3 * 4]; for (int i = 0; i < px.Length; i++) px[i] = (byte)(i * 7);
    var png = ImageFiles.PngBytes(px, 4, 3);
    Check(png.AsSpan(0, 8).SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }), "PNG : signature");
    {   // relecture : on extrait IDAT, on décompresse et on retrouve les pixels
        int pp = 8; var idat = new MemoryStream(); bool crcOk = true;
        while (pp < png.Length)
        {
            int len = (png[pp] << 24) | (png[pp + 1] << 16) | (png[pp + 2] << 8) | png[pp + 3];
            var type = System.Text.Encoding.ASCII.GetString(png, pp + 4, 4);
            uint crc = 0xFFFFFFFF; for (int i = pp + 4; i < pp + 8 + len; i++) { crc ^= png[i]; for (int k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1; } crc ^= 0xFFFFFFFF;
            uint stored = (uint)((png[pp + 8 + len] << 24) | (png[pp + 9 + len] << 16) | (png[pp + 10 + len] << 8) | png[pp + 11 + len]);
            if (crc != stored) crcOk = false;
            if (type == "IDAT") idat.Write(png, pp + 8, len);
            pp += 12 + len;
        }
        idat.Position = 0; var raw = new MemoryStream(); new System.IO.Compression.ZLibStream(idat, System.IO.Compression.CompressionMode.Decompress).CopyTo(raw);
        var rb = raw.ToArray(); bool pix = rb.Length == 3 * (1 + 16);
        for (int y = 0; pix && y < 3; y++) { if (rb[y * 17] != 0) pix = false; for (int x = 0; x < 16; x++) if (rb[y * 17 + 1 + x] != px[y * 16 + x]) pix = false; }
        Check(crcOk && pix, "PNG : CRC de chaque bloc valides et pixels relus identiques");
    }
    var dds = ImageFiles.DdsBytes(8, 4, 98, new byte[32 * 1]);
    Check(dds.AsSpan(0, 4).SequenceEqual("DDS "u8) && BitConverter.ToUInt32(dds, 12) == 4 && BitConverter.ToUInt32(dds, 16) == 8 && BitConverter.ToUInt32(dds, 128) == 98 && dds.Length == 148 + 32, "DDS : en-tête DX10, dimensions, format DXGI, taille");

    // magasin TTPF synthétique : 2 blocs zlib + 1 bloc BCPack, une texture RGBA8 4x4 + une R8 en tuilage 0
    {
        byte[] Z(byte[] d) { using var ms = new MemoryStream(); using (var z = new System.IO.Compression.ZLibStream(ms, System.IO.Compression.CompressionLevel.Optimal, true)) z.Write(d); return ms.ToArray(); }
        var t0 = new TtpfTexture(0x11, 8, 8, 61 /*R8*/, 2, 1, 1, 0, 0, 0x1000);       // virt 0x1000, tile 1 (SW_4KB_S), R8, 1 mip
        var l0 = TextureLayouts.LayoutFor(t0, 1)!;
        var tiled = new byte[0x4000]; var grad = new byte[64];
        for (int y = 0; y < 8; y++) for (int x = 0; x < 8; x++) { grad[y * 8 + x] = (byte)(y * 16 + x); tiled[l0.Addr(0, x, y)] = grad[y * 8 + x]; }
        var c0 = Z(tiled); var c1 = Z(new byte[0x4000].Select((_, i) => (byte)(i & 0xFF)).ToArray());
        var file = new List<byte>(); file.AddRange("RDS5"u8.ToArray()); file.AddRange(BitConverter.GetBytes(4u)); file.AddRange(BitConverter.GetBytes(0x10000u)); file.AddRange(new byte[12]);
        file.AddRange(new byte[0x1000 - file.Count]);
        long off0 = 0x1000; file.AddRange(c0); while (file.Count % 0x100 != 0) file.Add(0);
        long off1 = file.Count; file.AddRange(c1); while (file.Count % 0x100 != 0) file.Add(0);
        long off2 = file.Count; file.AddRange(new byte[0x100]);   // bloc BCPack factice
        long end = file.Count + 0x100; file.AddRange(new byte[0x100]);
        uint A(uint fl, long o) => (fl << 24) | (uint)(o >> 8);
        var tab = new List<byte>();
        foreach (var (fl, o, vp) in new[] { (0x20u, off0, 0u), (0x20u, off1, 1u), (0x1Cu, off2, 2u), (0x00u, end, 3u) }) { tab.AddRange(BitConverter.GetBytes(A(fl, o))); tab.AddRange(BitConverter.GetBytes(vp)); }
        var arr = file.ToArray(); BitConverter.GetBytes(4u).CopyTo(arr, 4); tab.CopyTo(arr, 0x18);
        var full = new byte[0x1000 + 0x400]; // l'index ETPF doit se trouver à align(0x10+8n,0x100)
        long eoff = (0x10L + 8 * 4 + 0xFF) & ~0xFFL;
        // l'index ETPF (0x100) tient dans l'en-tête de 0x1000 octets
        "ETPF"u8.CopyTo(arr.AsSpan((int)eoff)); BitConverter.GetBytes(0x27Au).CopyTo(arr, (int)eoff + 4); BitConverter.GetBytes(1u).CopyTo(arr, (int)eoff + 8);
        uint d0 = 7u | (7u << 14), d1 = (61u << 3) | (2u << 20) | (1u << 24);
        BitConverter.GetBytes(d0).CopyTo(arr, (int)eoff + 16); BitConverter.GetBytes(d1).CopyTo(arr, (int)eoff + 20); BitConverter.GetBytes(0UL).CopyTo(arr, (int)eoff + 24);
        BitConverter.GetBytes(0x11UL).CopyTo(arr, (int)eoff + 32);
        var pth = Path.Combine(tmp, "synth.ttpf"); File.WriteAllBytes(pth, arr);
        var synthStore = TtpfInspector.Read(pth);
        Check(synthStore.Textures.Count == 1 && synthStore.Textures[0].Virt == 0x1000 && synthStore.Textures[0].Mips == 1 && synthStore.Textures[0].DataSize == l0.SliceBytes, "TTPF synthétique : emplacement des données, mips, taille calculée");
        using var fsx = File.OpenRead(pth);
        var v = TtpfImages.ReadVirtual(fsx, synthStore, 0x1000 + 0x4000 + 5, 8, out long miss0);
        Check(miss0 == 0 && v.SequenceEqual(new byte[] { 5, 6, 7, 8, 9, 10, 11, 12 }), "lecture de l'espace virtuel : octets du 2e bloc zlib corrects");
        var vb = TtpfImages.ReadVirtual(fsx, synthStore, 0x1000 + 0x8000, 16, out long missB);
        Check(missB == 16 && vb.All(x => x == 0), "lecture : bloc BCPack -> octets manquants comptés, pas d'exception");
        var imgR = TtpfImages.DecodeMip0(fsx, synthStore, synthStore.Textures[0], out var prob);
        bool g = imgR != null && imgR.Width == 8 && imgR.Height == 8;
        for (int i = 0; g && i < 64; i++) if (imgR!.Rgba[i * 4] != grad[i] || imgR.Rgba[i * 4 + 3] != 255) g = false;
        Check(g && prob == null, "décodage de bout en bout (R8, tuilage 4K) : dégradé retrouvé");
        var straddle = synthStore.Textures[0] with { Virt = 0x1000 + 0x8000 - 16 };
        Check(TtpfImages.DecodeMip0(fsx, synthStore, straddle, out var p2) == null && p2 != null && p2.Contains("BCPack"), "texture dans un bloc BCPack : refus explicite, jamais d'image fausse");
        Check(TtpfImages.DecodeMip0(fsx, synthStore, synthStore.Textures[0] with { Kind = 4 }, out var p3) == null && p3 != null, "cube/tableau : refus explicite");

        // Unavailable : mêmes verdicts que DecodeMip, sans lire de pixels
        Check(TtpfImages.Unavailable(synthStore, synthStore.Textures[0]) == null, "Unavailable : texture en bloc zlib -> décodable (null)");
        Check(TtpfImages.Unavailable(synthStore, straddle) is { } u1 && u1.Contains("BCPack"), "Unavailable : texture sur un bloc BCPack -> raison explicite");
        Check(TtpfImages.Unavailable(synthStore, synthStore.Textures[0] with { Kind = 4 }) != null, "Unavailable : cube -> refus");
        Check(TtpfImages.Unavailable(synthStore, synthStore.Textures[0], 5) == "mip inexistante", "Unavailable : mip hors limites -> mip inexistante");

        // planche-contact : filtre par hash, champ de recherche, taille des vignettes
        {
            var all = TtpfContactSheet.Build(pth, 10);
            var none = TtpfContactSheet.Build(pth, 10, default, 160, t => t.Hash == 0xDEADUL);
            var one = TtpfContactSheet.Build(pth, 10, default, 512, t => t.Hash == 0x11UL);
            Check(all.Shown == 1 && none.Shown == 0 && none.Failed == 0 && one.Shown == 1, "planche : le filtre par hash garde ou écarte la texture");
            Check(all.Html.Contains("id=\"q\"") && one.Html.Contains("width:522px") && all.Html.Contains("width:170px"), "planche : champ de recherche et largeur selon --taille");
        }

        // liste de textures de l'interface : lignes, filtre, description
        {
            var rows = TextureCatalog.Build(synthStore);
            var many = new List<TextureRow>
            {
                rows[0],
                new TextureRow(1, synthStore.Textures[0] with { Hash = 0xABCD0123UL, Width = 1024, Height = 512, DxgiFormat = 98 }, null),
                new TextureRow(2, synthStore.Textures[0] with { Hash = 0x77UL, Kind = 4 }, "type cube / 1 tranche(s) : non géré"),
            };
            Check(rows.Count == 1 && rows[0].Index == 0 && rows[0].Hash == "0000000000000011" && rows[0].Decodable && rows[0].State == "ok" && rows[0].SizeText == "8×8", "liste de textures : une ligne par texture, état ok");
            Check(TextureCatalog.Filter(many, "", false).Count == 3 && TextureCatalog.Filter(many, null, false).Count == 3, "filtre : vide = tout");
            Check(TextureCatalog.Filter(many, "abcd", false) is [{ Index: 1 }] && TextureCatalog.Filter(many, "0xABCD", false) is [{ Index: 1 }], "filtre : hash partiel, casse et préfixe 0x ignorés");
            Check(TextureCatalog.Filter(many, "1024x512", false) is [{ Index: 1 }] && TextureCatalog.Filter(many, "1024×512", false) is [{ Index: 1 }], "filtre : taille avec x ou ×");
            Check(TextureCatalog.Filter(many, "bc7 1024", false).Count == 1 && TextureCatalog.Filter(many, "bc7 zzz", false).Count == 0, "filtre : tous les mots doivent correspondre");
            Check(TextureCatalog.Filter(many, "", true).Count == 2 && TextureCatalog.Filter(many, "cube", false) is [{ Index: 2 }], "filtre : « décodables seulement » écarte les refusées, l'état est cherchable");
            var desc = TextureCatalog.Describe(rows[0]);
            Check(desc.Contains("0000000000000011") && desc.Contains("8×8") && desc.Contains("R8") && desc.Contains("décodable") && TextureCatalog.Describe(many[2]).Contains("non géré"), "description : hash, taille, format et état");
            var bgraSrc = new byte[] { 1, 2, 3, 4, 10, 20, 30, 0 };
            Check(ImageFiles.RgbaToBgra(bgraSrc).SequenceEqual(new byte[] { 3, 2, 1, 4, 30, 20, 10, 0 }) && ImageFiles.RgbaToBgra(bgraSrc, true).SequenceEqual(new byte[] { 3, 2, 1, 255, 30, 20, 10, 255 }) && bgraSrc[0] == 1, "RGBA -> BGRA : canaux R/B échangés, alpha forçable, source intacte");
        }

        // export en lot : fichiers écrits, textures non décodables écartées, annulation, refus dans le dossier source
        {
            var rowsE = TextureCatalog.Build(synthStore);
            var withBad = new List<TextureRow>(rowsE) { new TextureRow(7, synthStore.Textures[0] with { Hash = 0x99UL, Kind = 4 }, "type cube : non géré") };
            var outE = Path.Combine(Path.GetTempPath(), "gtaall-export-" + Guid.NewGuid().ToString("N"));
            try
            {
                var seen = new List<ExportProgress>();
                var rE = TextureExporter.ExportAll(pth, synthStore, withBad, outE, true, new Progress<ExportProgress>(seen.Add));
                var nameE = TextureExporter.FileName(synthStore.Textures[0]);
                Check(rE.Exported == 1 && rE.Failed == 0 && rE.Skipped == 1 && !rE.Cancelled && File.Exists(Path.Combine(outE, nameE + ".png")) && File.Exists(Path.Combine(outE, nameE + ".dds")), "export en lot : PNG + DDS écrits, texture non décodable écartée");
                Check(File.ReadAllBytes(Path.Combine(outE, nameE + ".png")).AsSpan(0, 4).SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47 }) && rE.Reasons.ContainsKey("type cube : non géré"), "export en lot : fichier PNG valide, raison du refus notée");
                var outD = outE + "-sans-dds";
                var rD = TextureExporter.ExportAll(pth, synthStore, rowsE, outD, false);
                Check(rD.Exported == 1 && !File.Exists(Path.Combine(outD, nameE + ".dds")) && File.Exists(Path.Combine(outD, nameE + ".png")), "export en lot : sans DDS si demandé");
                Directory.Delete(outD, true);
                var cancelled = new CancellationTokenSource(); cancelled.Cancel();
                var rC = TextureExporter.ExportAll(pth, synthStore, rowsE, outE + "-annule", true, null, cancelled.Token);
                Check(rC.Cancelled && rC.Exported == 0, "export en lot : annulation propre, sans erreur");
                Directory.Delete(outE + "-annule", true);
                bool refused = false;
                try { TextureExporter.ExportAll(pth, synthStore, rowsE, Path.Combine(Path.GetDirectoryName(pth)!, "sortie-interdite"), true); }
                catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException) { refused = true; }
                Check(refused && !Directory.Exists(Path.Combine(Path.GetDirectoryName(pth)!, "sortie-interdite")), "export en lot : sortie dans le dossier source refusée, rien créé");
            }
            finally { if (Directory.Exists(outE)) Directory.Delete(outE, true); }
        }

        // cache de blocs : mêmes résultats qu'avec lecture directe, y compris bloc BCPack et budget qui force l'éviction
        {
            var chunkCache = new TtpfChunkCache();
            var c1a = TtpfImages.ReadVirtual(fsx, synthStore, 0x1000 + 0x4000 + 5, 8, out long mc1, chunkCache);
            var c1b = TtpfImages.ReadVirtual(fsx, synthStore, 0x1000 + 0x4000 + 5, 8, out long mc2, chunkCache);
            Check(mc1 == 0 && mc2 == 0 && c1a.SequenceEqual(v) && c1b.SequenceEqual(v) && chunkCache.Hits == 1 && chunkCache.Misses == 1, "cache de blocs : 2e lecture servie par le cache, octets identiques");
            var cb = TtpfImages.ReadVirtual(fsx, synthStore, 0x1000 + 0x8000, 16, out long mcb, chunkCache);
            Check(mcb == 16 && cb.All(x => x == 0), "cache de blocs : bloc BCPack toujours compté comme manquant");
            var none = new TtpfChunkCache(0);
            var z1 = TtpfImages.ReadVirtual(fsx, synthStore, 0x1000 + 0x4000 + 5, 8, out long mn1, none);
            var z2 = TtpfImages.ReadVirtual(fsx, synthStore, 0x1000 + 0x4000 + 5, 8, out long mn2, none);
            Check(mn1 == 0 && mn2 == 0 && z1.SequenceEqual(v) && z2.SequenceEqual(v) && none.Hits == 0, "cache de blocs : budget nul -> aucune mémorisation, résultat correct");
            var imgC = TtpfImages.DecodeMip0(fsx, synthStore, synthStore.Textures[0], out var probC, new TtpfChunkCache());
            Check(imgC != null && probC == null && imgR != null && imgC.Rgba.SequenceEqual(imgR.Rgba), "cache de blocs : décodage d'une texture identique avec ou sans cache");
        }

        // point d'accroche BCPack : sans décodeur, refus explicite ; avec un décodeur branché, le bloc est lu
        {
            Check(TtpfImages.Diagnose(synthStore, straddle).Issue == TextureIssue.BcPack, "Diagnose : bloc BCPack sans décodeur -> catégorie BcPack");
            BcPackCodecs.Decoder = new ZFakeBcPack();
            try
            {
                var zHook = TtpfImages.ReadVirtual(fsx, synthStore, 0x1000 + 0x8000, 16, out long zMiss);
                Check(zMiss == 0 && zHook.All(zb => zb == 7), "BCPack : un décodeur branché fournit les octets du bloc");
                Check(TtpfImages.Diagnose(synthStore, straddle).Ok, "Diagnose : bloc BCPack avec décodeur -> décodable");
            }
            finally { BcPackCodecs.Decoder = new BcPackBc1Decoder(); }
            Check(TtpfImages.Diagnose(synthStore, straddle).Issue == TextureIssue.BcPack, "BCPack : décodeur retiré -> de nouveau refusé");
        }

        // BCPack BC1 : décodeur intégré (port de bcpack-rs). Vecteur synthétique de bcpack-rs/tests/vectors/synthetic_11.json (flux écrit par son encodeur
        // Rust, tables de test de tests/roundtrip.rs) : la couche entropique doit redonner exactement les blocs attendus (SHA-256 identique).
        {
            const string bpHex =
            "15141b1bdf1013143d3e0911032814030101f51c011005117117b7af000ffd546cd2eaa47468dc766c102bed1d6501f4" +
            "1b1891e3c1741b181c27031cd50549282123f3a681061d6bab65db8a93dca83da80466f51a543ddf1a934a771b363c93" +
            "6022312ac4a3259f97e1fca17966d0bba11828c4c727ae63d6dc02edbb720a0a2faef42ae4ec11a791d6c23d1f5fe9e9" +
            "f57134c7521acb80d40a22fd095bf964ef543aaa20930639841501ff6dc74cba235d2b5d255e3db2451915498be65eb9" +
            "082a450c74da1af0d71601bcce47f079f31a58e96adf0377271173850de4830100636bbf674385cd75223f3b0c4d0bea" +
            "dcf70903010cf50ba316883d93202516b7d82c59e89f04872e7e04c16b42fc1597b515132b1860017207c456e012a7f4" +
            "c79c8e7bfbfba01196077c347d05db970b3299dff62cdef05d2149643d6a7e206bf9b1792220b694644fa3d20d841e44" +
            "7009518b3e6736077a9abb357994030f248f7711afcd1d0534df3985578986c5a27ad4139aed76526f2c253de0231df3" +
            "a2ee66b84e333af3caa4422c882bb43fd1916af12750045d96b6c41feb95caf603010448119f6d23f61e50817efb9118" +
            "0eb7a84e5609f6e835e1f352170a01ae4b3defff85a559da2e66066ff630362d99b05f8625d5b3462762f2d0d287f796" +
            "009c35d22b8814856b20888760f0c10c7772d3d32003e53d9720463194e0a4c080f64c";
            var bpVec = Convert.FromHexString(bpHex);
            var bpSyms = BcPackBc1.DecodeSymbols(bpVec, 64, out int bpUsed);
            Check(bpSyms.Length == 12 && bpSyms.All(bq => bq.Length == 64) && bpUsed <= bpVec.Length && bpVec.Skip(bpUsed).All(bx => bx == 0), "BCPack BC1 : 12 voies × 64 symboles, octets restants = remplissage nul");
            var bpWin = new byte[256 * 6]; var bpFit = new byte[256]; Array.Fill(bpFit, (byte)1);
            int[] bpW = { 5, 6, 5, 5, 6, 5 };
            for (int bs = 0; bs < 256; bs++) for (int bk = 0; bk < 6; bk++) bpWin[bs * 6 + bk] = (byte)((bs * 7 + bk * 13) % (1 << bpW[bk]));
            var bpQuad = new byte[256 * 4];
            for (int bs = 0; bs < 256; bs++) for (int bk = 0; bk < 4; bk++) bpQuad[bs * 4 + bk] = (byte)((bs >> (2 * bk)) & 3);
            var bpBc1 = BcPackBc1.Assemble(bpSyms, bpWin, bpFit, bpQuad, out int bpBad, indexReference: false);   // vecteur antérieur à bcpack-rs#11 : voie 1 ignorée
            Check(bpBad == 0 && bpBc1.Length == 64 * 8 && Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bpBc1)).Equals("2cd7ef1ec482d1c09b2420b821cda81166c49170d69aa8c8a313852fcd258fca", StringComparison.OrdinalIgnoreCase),
                "BCPack BC1 : blocs BC1 du vecteur synthétique identiques à la référence (SHA-256)");

            var bpDec = new BcPackBc1Decoder();
            Check(bpDec.CanDecode(0x04) && !bpDec.CanDecode(0x0C) && !bpDec.CanDecode(0x1C) && bpDec.IsApproximate(0x04), "BCPack : le décodeur intégré ne traite que BC1 et se déclare approché");
            Check(bpDec.Decode(0x1C, bpVec, 64 * 8) == null && bpDec.Decode(0x04, bpVec, 64 * 8 + 3) == null, "BCPack : codec non géré ou taille non multiple de 8 -> refus (null)");
            Check(bpDec.Decode(0x04, bpVec.AsSpan(0, 40), 64 * 8) == null, "BCPack : flux tronqué -> refus (null), jamais d'image fausse");
            var bpRnd = new byte[600]; new Random(7).NextBytes(bpRnd);
            Check(bpDec.Decode(0x04, bpRnd, 64 * 8) == null, "BCPack : octets aléatoires -> refus (null)");
            Check(BcPackCodecs.Decoder is BcPackBc1Decoder, "BCPack : décodeur BC1 branché par défaut");

            // rapport de diagnostic : textures non décodables avec cause et codec de bloc ; les textures sûres n'y figurent pas
            var bpDg = TtpfImages.Diagnose(synthStore, straddle);
            var bpRows = new List<TextureRow> { new(0, straddle, bpDg.Message, bpDg.Issue), new(1, synthStore.Textures[0], null) };
            var bpReport = TextureCatalog.BuildReport(synthStore, bpRows);
            Check(bpReport.StartsWith("index;hash;format;") && bpReport.Contains(";non_decodable;BcPack;") && bpReport.Contains("BCPack BC7") && bpReport.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length == 2,
                "rapport CSV : en-tête, une ligne par texture non décodable (cause, codec de bloc), textures sûres omises");
            Check(TextureCatalog.SummarizeByFormat(bpRows) == $"{straddle.FormatName} : 1" && TextureCatalog.UnknownCodecs(synthStore, bpRows).Count == 0 && TextureCatalog.CodecName(0x2C) == "inconnu 0x2C",
                "rapport : bilan par format, aucun codec inconnu ici, nom d'un codec inconnu");

            // de bout en bout : le vecteur synthétique de bcpack-rs a une voie 1 aléatoire ; avec la règle de la voie 1 (bcpack-rs#11), ses blocs
            // font référence à des indices situés avant le bloc 0 (table inconnue) : le bloc est refusé en entier, jamais décodé de travers
            var bpChunks = new List<TtpfChunk> { new(0, 0x1000, 0x04, 0), new(bpVec.Length, 0x1000 + 512, 0x00, 0) };
            var bpStore = new TtpfStore(bpVec.Length, 0x1000 + 512, bpChunks, Array.Empty<TtpfTexture>(), 0x27A, new List<string>());
            var bpRead = TtpfImages.ReadVirtual(new MemoryStream(bpVec), bpStore, 0x1000, 512, out long bpMissing);
            Check(bpMissing == 512 && bpRead.All(x => x == 0), "BCPack BC1 : flux dont la voie 1 référence des indices avant le bloc 0 -> refusé en entier (aucune donnée inventée)");
            Check(BcPackBc1Decoder.TryDecodeBc1(bpVec, 64, out _) == false, "BCPack BC1 : TryDecode refuse sans lever d'exception");

            // flux valides fabriqués avec l'encodeur de test (miroir de bcpack-rs/src/encode.rs), relus à l'identique par le décodeur de référence de bcpack-rs ;
            // références d'endpoints et d'indice toujours dans le chunk. Sommes attendues calculées par un miroir Python de la règle de bcpack-rs#11.
            const string bpLane0Hex =
                "070707070707070726212a382c2e312d11290402010315160bc4deb8445ae4850404fefffeede7ffa1d1e22a92298752" +
                "1c322cb47380c9225f34070707073e3d3d3dff3c130199709ff5e9bafefb489cb746fbed966a9bce07c5f9d89a975cd0" +
                "73faf7469fe9cd56677bb31964a3fb6a19364238169fe8976654fd0f25d4dd83ff1fb47c6749062394cc311bb7fae9c1" +
                "346e22334879f01c047eab9a4f61f545943570323b00006644ad24c26d5bfc31d6ed147281b6373dd43174e202ef599d" +
                "ab2438e93d3a2312a4faf84b2129ba35610a81c257aef6696fe1b9f92ad012fab68fb942dcfefb8473d0f0f376605560" +
                "3f36c4ff188af77a3e37feda55be790ec160aa2001ff10fe20521b38b63fc3894440c54004bf71c4c6c7ff902d40cfec" +
                "e94de4259afbd30db3a8647bfed2c459a8ed1e00dc12e45f1ea136a78868baba091ebc95d7b6fc72b00ed9938043dc10" +
                "91fdfeea2085856fde86dde7f619b4e658a5d56449c07b091efa4dce6debe042c234dc86ebfee694d50a6d19e21cf054" +
                "5eb47b09f5555f7a750ad98a3b1e6a90923eb6afc2dbeafedca742df919bcb24f58f6175fd2646fbae4d79ced37efdbd" +
                "178aeffd3d4dcff3370024fdb0723a9f5d5afe46a86c45b0fa77437c4ac17e26d9a224d1fc9aeefe9935f0b46076f177" +
                "150231ed89cfd39e7ba9fbfea9f3b0544d6f83af7b602e5f107cd6aa429bd01a230488ffe98d4ba56ac369dff66dec6a" +
                "018c1ccefe8c1372eee3763f7fc95be35400edc2ce0cd6fce2fd118911adfdbdfc38bad0b443bac5d8d8923412912d98" +
                "8beee8bb30d9fc099090809108a7a51b2e9f98e3e15e796a6ac9ccfafea51b525c243d322dfff1a4cf38f05100565e91" +
                "fee00b48e00000000000";
            const string bpLane1Hex =
                "0707070707070707252331302f2e362b0523052c0f06fc12e148f44ce18005760700fffafcdffd1460549f949614212a" +
                "6eebd52c4ed1fb14070707073f423e3f22320822d529dbd3fcfffafff497950c254697d92df9c1c943edb729a71fcdfd" +
                "0877e6c62976c91445ff31f1b45d69fe224cf473fcfcd62aee359d307a0d6f284ebac218860ad5a185fffc6b93ffdbb2" +
                "8c34ffece5870d1b6619b8df9275edba1c88bb86c3c4faf3567aacfad4d3d1037caae3256bfb4e6101cdfe4a6018dcac" +
                "425e1082d0fdec8f4ed55947ba65dbf41b2cfdfc1f74e97f9665fb8d23a6f3c892f7afbff66d4fcfeed4efb5adda4687" +
                "4ff2c2c6a3299c60fa74cfba801d0c7fa867e00aff892f19f4c343ceff0c627cf6a3e4009b546cf5ee4adae2fdfafdd5" +
                "c55f8966004230fcc2223b22d7849dc97738fa87fc952f97fbdcfb47766822081a32f686539a781945b30066c2fe01df" +
                "f7d94874b0a6abf6accec8c2fe523b1bffdefe21b2233e2dcc3d841da4c2e3787d05fe2c9322dbf4c1fd961dffe4fa44" +
                "139e9a2eb6bdab12a438af75d55838cfcbc94dfc091709db85ad472a1247f2fcb50ba0a5d1fd9ea3dd150a1b7423ab5c" +
                "e9a69518f292e358e7fe8706a2bbcaff8dfc918795fba45d6e615b8d2baafad4fc7783fb2ea8ff3d71d585596c732199" +
                "53fa3bd5473b3a83feb0c0de410b62a37991c283dbfed44ac9ba49c6abfc1b91a9212e837a608cdd619a9dbaab461afd" +
                "cffa0ae2fc2104ffa47a9eba36fc124fe6d7b48e733ee87c47ec3bd1fd9fb20c4039fc7e5429298734a36f229cca9447" +
                "229282266e83937030d3a2c0e58afc1da9316f34ff7e111341388be937ba87d659b928c2ea51e6e1c52dccfae1fb97e0" +
                "fe6117209c71a8080338f05eaae49c5effa4dc000050000000";
            var bpZ = Convert.FromHexString(bpLane0Hex);
            var bpI = Convert.FromHexString(bpLane1Hex);
            var bpZsyms = BcPackBc1.DecodeSymbols(bpZ, 48, out int bpZused);
            var bpIsyms = BcPackBc1.DecodeSymbols(bpI, 48, out int bpIused);
            Check(bpZused == bpZ.Length && bpIused == bpI.Length && bpZsyms[1].All(bx => bx == 0) && bpIsyms[1].Any(bx => bx != 0), "BCPack BC1 : flux encodés relus en entier ; voie 1 nulle dans l'un, non nulle dans l'autre");
            var bpZout = BcPackBc1.Decode(bpZ, 48);
            var bpIout = BcPackBc1.Decode(bpI, 48);
            Check(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bpZout)).Equals("f6d5c002f5c3b1a1541bdead3d1581aaa87b30ffb8b86946970420707bec2bdb", StringComparison.OrdinalIgnoreCase),
                "BCPack BC1 : flux sans référence d'indice -> blocs attendus (tables intégrées)");
            Check(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bpIout)).Equals("046115a30affbbebc49ab17a7344f787c8037e93eeff8c91ab902203700d13f0", StringComparison.OrdinalIgnoreCase),
                "BCPack BC1 : flux avec référence d'indice (voie 1) -> blocs attendus (règle bcpack-rs#11)");
            var bpLegacy = BcPackBc1.AssembleBuiltIn(bpIsyms, out _, indexReference: false);
            Check(!bpLegacy.AsSpan().SequenceEqual(bpIout), "BCPack BC1 : ignorer la voie 1 donnerait des blocs différents (le défaut corrigé était réel)");
            // cas chiffré de bcpack-rs#10 (sorties de VIctory) : bloc 0 a1 17 5d f0 50 50 fa af ; bloc 1 de référence d'indice 1, résidu « tout code 2 » -> indices 0a 0a 5f f5
            Check(BcPackBc1.AddIndexLines(0xAFFA5050u, 0xAAAAAAAAu) == 0xF55F0A0Au && BcPackBc1.AddIndexLines(0x12345678u, 0u) == 0x12345678u,
                "BCPack BC1 : résidu d'indice ajouté le long de la ligne d'endpoints (cas bcpack-rs#10), résidu nul = identité");
            var bpIStore = new TtpfStore(bpI.Length, 0x1000 + 48 * 8, new List<TtpfChunk> { new(0, 0x1000, 0x04, 0), new(bpI.Length, 0x1000 + 48 * 8, 0x00, 0) }, Array.Empty<TtpfTexture>(), 0x27A, new List<string>());
            var bpIread = TtpfImages.ReadVirtual(new MemoryStream(bpI), bpIStore, 0x1000, 48 * 8, out long bpImiss);
            Check(bpImiss == 0 && bpIread.AsSpan().SequenceEqual(bpIout), "BCPack BC1 : lecture d'un bloc valide par ReadVirtual identique au décodage direct");

            // tables BC1 remplaçables (format JSON de bcpack-rs) : relecture identique, validation stricte, usage réel dans le décodage
            var bpT = BcPackBc1Tables.BuiltIn;
            Func<int, string> bpSlot = bi => bpT.Fitted[bi] == 0 ? "null" : "[" + string.Join(",", Enumerable.Range(0, 6).Select(bk => (int)bpT.Window[bi * 6 + bk])) + "]";
            string bpWj = "[" + string.Join(",", Enumerable.Range(0, 256).Select(bpSlot)) + "]";
            Func<Func<int, int>, string> bpQuadJson = map => "{\"entries\":[" + string.Join(",", Enumerable.Range(0, 256).Select(bi => "{\"sym\":" + bi + ",\"codes\":[" + string.Join(",", Enumerable.Range(0, 4).Select(bk => (int)bpT.Quads[map(bi) * 4 + bk])) + "]}")) + "]}";
            var bpL = BcPackBc1Tables.FromJson(bpWj, bpQuadJson(bi => bi), "test");
            Check(bpL.Window.AsSpan().SequenceEqual(bpT.Window) && bpL.Fitted.AsSpan().SequenceEqual(bpT.Fitted) && bpL.Quads.AsSpan().SequenceEqual(bpT.Quads) && bpL.FittedCount == bpT.FittedCount && bpT.FittedCount >= 250,
                "tables BC1 : relues depuis le format JSON de bcpack-rs, identiques aux tables intégrées");
            Check(BcPackBc1.Decode(bpI, 48, bpL).AsSpan().SequenceEqual(bpIout), "tables BC1 : décodage avec des tables chargées identique à celui des tables intégrées");
            var bpShift = BcPackBc1Tables.FromJson(bpWj, bpQuadJson(bi => (bi + 1) % 256), "decale");
            Check(!BcPackBc1.Decode(bpI, 48, bpShift).AsSpan().SequenceEqual(bpIout), "tables BC1 : les tables passées au décodeur sont réellement utilisées");
            bool bpThrowA = false, bpThrowB = false, bpThrowC = false, bpThrowD = false;
            try { BcPackBc1Tables.FromJson("[]", bpQuadJson(bi => bi), "t"); } catch (BcPackException) { bpThrowA = true; }
            try { BcPackBc1Tables.FromJson(bpWj, bpQuadJson(bi => bi == 1 ? 0 : bi), "t"); } catch (BcPackException) { bpThrowB = true; }   // deux symboles de même motif : pas une bijection
            try { BcPackBc1Tables.FromJson("{not json", bpQuadJson(bi => bi), "t"); } catch (BcPackException) { bpThrowC = true; }
            string bpWjBad = "[[40,0,0,0,0,0]," + string.Join(",", Enumerable.Range(1, 255).Select(bpSlot)) + "]";   // R0 sur 5 bits : 40 hors bornes
            try { BcPackBc1Tables.FromJson(bpWjBad, bpQuadJson(bi => bi), "t"); } catch (BcPackException) { bpThrowD = true; }
            Check(bpThrowA && bpThrowB && bpThrowC && bpThrowD, "tables BC1 : fichiers invalides (nombre d'entrées, bijection, JSON, valeurs hors bornes) -> BcPackException, rien de chargé à moitié");
            var bpCut = bpVec.AsSpan(0, 100).ToArray();
            var bpStore2 = new TtpfStore(bpCut.Length, 0x1000 + 512, new List<TtpfChunk> { new(0, 0x1000, 0x04, 0), new(bpCut.Length, 0x1000 + 512, 0x00, 0) }, Array.Empty<TtpfTexture>(), 0x27A, new List<string>());
            Check(TtpfImages.ReadVirtual(new MemoryStream(bpCut), bpStore2, 0x1000, 512, out long bpMissing2).All(x => x == 0) && bpMissing2 == 512, "BCPack BC1 : bloc tronqué -> 512 octets manquants, aucune donnée inventée");
        }

        // textures synthétiques stockées sans compression : tableau, cube, 3D, formats 16 bits et RG8
        {
            (TtpfStore, MemoryStream, TtpfTexture) ZSynth(TtpfTexture zt0, Action<Gfx10Layout, byte[]> zfill)
            {
                int zm = TextureLayouts.MipCount(zt0);
                var zt1 = zt0 with { Mips = zm };
                var zl = TextureLayouts.LayoutFor(zt1, zm)!;
                var zd = new byte[zl.Total];
                zfill(zl, zd);
                var zch = new List<TtpfChunk> { new(0, 0x1000, 0x00, 0), new(zd.Length, 0x1000 + zd.Length, 0x00, 0) };
                return (new TtpfStore(zd.Length, (uint)(0x1000 + zd.Length), zch, new[] { zt1 }, 0x27A, new List<string>()), new MemoryStream(zd), zt1);
            }

            foreach (var (zName, zKind, zTile, zSlices) in new[] { ("tableau", 10, 1, 3), ("cube", 4, 9, 6) })
            {
                var (zst, zms, zt) = ZSynth(new TtpfTexture(0x22, 8, 8, 61, zKind, zTile, zSlices, 0, 0, 0x1000),
                    (zl, zd) => { for (int zs = 0; zs < zSlices; zs++) for (int zy = 0; zy < 8; zy++) for (int zx = 0; zx < 8; zx++) zd[zl.Addr(0, zs, zx, zy)] = (byte)(zs * 40 + zy * 4 + zx); });
                Check(TtpfImages.Diagnose(zst, zt).Ok && TtpfImages.SliceCount(zt) == zSlices, $"{zName} synthétique : décodable, {zSlices} tranches");
                bool zAll = true;
                for (int zs = 0; zs < zSlices; zs++)
                {
                    var zel = TtpfImages.ReadMipElements(zms, zst, zt, 0, out var zp, null, zs);
                    if (zel == null) { zAll = false; continue; }
                    for (int zi = 0; zi < 64; zi++) if (zel[zi] != (byte)(zs * 40 + (zi / 8) * 4 + zi % 8)) zAll = false;
                }
                Check(zAll, $"{zName} synthétique : chaque tranche retrouve son propre dégradé");
                Check(TtpfImages.ReadMipElements(zms, zst, zt, 0, out var zbad, null, zSlices) == null && zbad != null, $"{zName} synthétique : tranche hors limites -> refus explicite");
                var zdec = TtpfImages.DecodeMip(zms, zst, zt, 0, out _, null, 1);
                Check(zdec != null && zdec.Rgba[0] == 40 && zdec.Rgba[3] == 255, $"{zName} synthétique : DecodeMip de la tranche 1 (RGBA)");
            }

            var (z3st, _, z3t) = ZSynth(new TtpfTexture(0x23, 8, 8, 61, 2, 1, 1, 0, 0, 0x1000), (zl, zd) => { });
            var z3 = TtpfImages.Diagnose(z3st, z3t with { Kind = 6, Slices = 8 });
            Check(z3.Issue == TextureIssue.Volume3D && z3.Message!.Contains("3D"), "Diagnose : texture 3D -> catégorie Volume3D, message précis");
            Check(TtpfImages.Diagnose(z3st, z3t with { DxgiFormat = 26 }).Message == "format DXGI 26 non reconnu", "Diagnose : format inconnu -> « format DXGI 26 non reconnu »");
            Check(TtpfImages.Diagnose(z3st, z3t with { TileMode = 6 }).Issue == TextureIssue.TileMode, "Diagnose : tuilage 6 -> catégorie TileMode");
            Check(TtpfImages.Diagnose(z3st, z3t with { Kind = 4 }).Issue == TextureIssue.CubeTileMode, "Diagnose : cube sans tuilage de cube -> catégorie CubeTileMode");

            // textures 3D (volumes SW_4KB_S, une mip, éléments de 2 ou 8 octets) : briques, adressage, lecture par plan, DDS Texture3D
            foreach (var (zvw, zvh, zvd, zvbpe, zvtot) in new[] { (32, 64, 32, 8, 524288L), (32, 32, 32, 8, 262144L), (256, 32, 8, 2, 262144L), (10, 10, 3, 8, 16384L) })
            {
                var zvl = Gfx10Layout.Create3D(zvw, zvh, zvd, zvbpe);
                bool zvOk = zvl != null && zvl.Is3D && zvl.Total == zvtot && zvl.Slices == zvd && zvl.BlockBytes == 4096;
                var zvSeen = new HashSet<long>();
                if (zvl != null)
                    for (int zvz = 0; zvz < zvd; zvz++) for (int zvy = 0; zvy < zvh; zvy++) for (int zvx = 0; zvx < zvw; zvx++)
                    {
                        long zva = zvl.Addr(0, zvz, zvx, zvy);
                        if (zva < 0 || zva + zvbpe > zvl.Total || !zvSeen.Add(zva)) zvOk = false;
                    }
                Check(zvOk && zvSeen.Count == zvw * zvh * zvd, $"volume {zvw}×{zvh}×{zvd} ({zvbpe} octets/élément) : taille attendue, adressage injectif dans [0, Total)");
            }
            Check(Gfx10Layout.Create3D(8, 8, 8, 4) == null && Gfx10Layout.Create3D(8, 8, 8, 1) == null, "volume : tailles d'élément sans équation mesurée (1, 4, 16 octets) -> refus");

            var (zvst, zvms, zvt) = ZSynth(new TtpfTexture(0x28, 8, 8, 10, 6, 1, 8, 0, 0, 0x1000),
                (zl, zd) => { for (int zs = 0; zs < 8; zs++) for (int zy = 0; zy < 8; zy++) for (int zx = 0; zx < 8; zx++) zd[zl.Addr(0, zs, zx, zy)] = (byte)(zs * 37 + zy * 5 + zx); });
            Check(TtpfImages.Diagnose(zvst, zvt).Ok && TtpfImages.IsVolume(zvt) && TtpfImages.SliceCount(zvt) == 8 && zvt.Mips == 1, "volume synthétique RGBA16F 8×8×8 : décodable, 8 plans, une mip");
            bool zvAll = true;
            var zvParts = new List<byte[]>();
            for (int zs = 0; zs < 8; zs++)
            {
                var zel = TtpfImages.ReadMipElements(zvms, zvst, zvt, 0, out _, null, zs);
                if (zel == null || zel.Length != 8 * 8 * 8) { zvAll = false; continue; }
                zvParts.Add(zel);
                for (int zi = 0; zi < 64; zi++) if (zel[zi * 8] != (byte)(zs * 37 + (zi / 8) * 5 + zi % 8)) zvAll = false;
            }
            Check(zvAll, "volume synthétique : chaque plan de profondeur retrouve son propre motif après désentrelacement");
            Check(TtpfImages.ReadMipElements(zvms, zvst, zvt, 0, out var zvbad, null, 8) == null && zvbad != null, "volume synthétique : plan hors profondeur -> refus explicite");
            var zvDds = ImageFiles.DdsBytesVolume(8, 8, 8, 10, zvParts.SelectMany(zp => zp).ToArray());
            var zvInfo = DdsReader.ReadInfo(zvDds);
            Check(zvDds.Length == 148 + 4096 && BitConverter.ToUInt32(zvDds, 24) == 8 && BitConverter.ToUInt32(zvDds, 112) == 0x200000 && BitConverter.ToUInt32(zvDds, 132) == 4 && zvInfo.IsVolume,
                "DDS Texture3D : profondeur 8, drapeau volume, dimension DX10 = 3D, relu comme volume");
            Check(TtpfImages.Diagnose(zvst, zvt with { TileMode = 0 }).Issue == TextureIssue.Volume3D && TtpfImages.Diagnose(zvst, zvt with { DxgiFormat = 28 }).Issue == TextureIssue.Volume3D,
                "Diagnose : volume en tuilage 0 ou à éléments de 4 octets -> catégorie Volume3D, message précis");

            // BCPack BC1 vérifié dès le listing : Diagnose ne lit aucune donnée, VerifyBcPack tente la lecture et grise les textures dont le flux est refusé
            var (_, _, zbT) = ZSynth(new TtpfTexture(0x31, 16, 16, 71, 2, 1, 1, 0, 0, 0x1000), (zl, zd) => { });
            long zbTotal = TextureLayouts.LayoutFor(zbT, zbT.Mips)!.Total;
            var zbJunk = new byte[600]; new Random(5).NextBytes(zbJunk);
            var zbSt = new TtpfStore(zbJunk.Length, (uint)(0x1000 + zbTotal), new List<TtpfChunk> { new(0, 0x1000, 0x04, 0), new(zbJunk.Length, 0x1000 + zbTotal, 0x00, 0) }, new[] { zbT }, 0x27A, new List<string>());
            var zbRows = TextureCatalog.Build(zbSt);
            Check(zbRows.Count == 1 && zbRows[0].Decodable && TtpfImages.UsesApproximateBcPack(zbSt, zbT), "BCPack BC1 : texture annoncée décodable par Diagnose (aucune donnée lue) et signalée « approchée »");
            var zbVer = TextureCatalog.VerifyBcPack(new MemoryStream(zbJunk), zbSt, zbRows);
            Check(zbVer.Count == 1 && !zbVer[0].Decodable && zbVer[0].Issue == TextureIssue.BcPack && zbVer[0].Reason!.Contains("BCPack"),
                "BCPack BC1 : VerifyBcPack grise la texture dont le flux est refusé, avec la cause (catégorie BcPack)");
            Check(TextureCatalog.BuildReport(zbSt, zbVer).Contains(";non_decodable;BcPack;"), "rapport : la texture BCPack refusée y figure comme non décodable");

            // de bout en bout, cas positif : texture BC1 16×16 (tuilage 1, une mip, 4 Kio = 512 blocs) dont le bloc est un flux BCPack valide de 512 blocs ;
            // ReadMipElements doit rendre les 16 blocs de la texture, pris à leurs adresses Gfx10 dans le résultat du décodage direct
            const string bpBigHex =
                "27272727272727279262d300c6c1fec1000000010000000007690105030311014e4bc96a0a84bd500603e2fefefbffee" +
                "f0ca7a1d1e0a9ec3c37327fc3b6c80c7f8272727278e8d817f010101011f01440a7f5c3f1dffe8f60c654962d7697478" +
                "caebfffdcbc25f31b5477e64cfeb7d3629fbee5fdadf27dfa3bcdc452b1724fb419ca7a806bb55ed77dbcce7bbceb8e5" +
                "594f6c4314b84dc54cfa4d6acddba2fba1b5fa3ab09de3e5858802dced4bf5a7393a0070c62db46299fbfc67daca427d" +
                "518d3bfdcf1354a83fcaf9febd107da54fb7b11fc255ed5d4562c952b785bf02e81493eb690ec1fa88d716f5e08afbff" +
                "7195ccc0fb064e9d0ab84b02b47fa86ebac143999f4d4efb381bed7f00fabc9ffeef12596b6176c7ef3df1fe231fd110" +
                "687dfbed8a2c2fd17869ff863e0467bda50defe994fae0fd49596b6e5984ffe93ba73e63207e35eeefadf7fcfcce748c" +
                "d8d64b033e6bd26e65e3e57461d1aafff8f3ffa8a83a3fa6d65715d8ff2274d09c836086cf6d8e9e2b0fd27f79966fcd" +
                "c0c495f3172885fad27f4608ff7f06cc5f5d26daffd475986224bafd50ffc8401e76cc2a2116e5f3facfdbef93dbfc45" +
                "a3b5fffd474d54c7c0b047e0e5b2f4b723dce0fe6dfbebe8d4fc42f143d5ec5246d8b01cfe6274cd82fbda3be49fbf0e" +
                "3e0b6dff238bfaea59d09931a114ef48ee35ebffd52ad69b1306e7a3a2e995df4cc3d72dc4cdfec9bc4f4160e025fbfd" +
                "945c900a90b444bfe9dd62c9fb559bec655f50e0264981a6b7e766ed634ec5d00669e00cff6a86459d0422a86930494d" +
                "26252adff755cd3050dfd9ffb003ddc491fb62fdcc3f5719d66877ea7da1fc54dcc03b9eedba843085f4443573dddeb8" +
                "b7c25635cde7a3fc80b66853c837f3d1568427815b82b23f3bf6aa19b8f6f0dffe0cf90c8c34b2e1e6e407605012b90b" +
                "d9d9fc78d1b2635552d1f2785599e748b8785f5dab5f813f77e5ec56ffcf2cdfbdaece7344a6d980852f67f6ed11fb17" +
                "fc99fd4cfee9db5f909443e3571a8ce2b1ac12950da60565983c17ae12c9fc868fe18afadd2b224fe1c33cfc857bbadb" +
                "ebcc11fafffb4d07f75f5b11e7514afaaef069139fba68f59c96af4914b60bf4b3ee9a4cfe0188fac57e605beb020485" +
                "6783ffe29afc06b4ad04ff2bb4c166f3d31e942ae591b10ecf96a2e5fd23ff22d4e35e0b9baa6697abc7fd33df112556" +
                "a25635204587fa9e9d17a99105c06abaeaecc3d8c06bfa69de4c35bb29f76e3c97c93b97fd3bb31dfaaa90b8fa9c4dd0" +
                "d11f4394e91b94132fbf02b7c76aeafdfdc8bba0a8f82bd49eba92ee3bae087e3aa7b9fa8685731dff96c9d2ff82f436" +
                "1f7c92e5a4da42f7b283939e536e6c74d1e47900593b8557bd1b556f5e757b8f0faf707ae3d3a1076e628d924efb12aa" +
                "f2ff5d51e374dce44807faca22ab3c4f0a31f52c661f088f1afb24e0badffcd9d7580be0c696fed07a7a3a908d4dfec5" +
                "58fed83b313e3e51d61d409ba1681fff402a9bdffecc20d9b7dc1a52ab13fc3f7a73b198a04053edfe69f21ed087fb70" +
                "54f2082be2eef630cbd203bd23e4026fd2489d9806618cc939dbc4effbd9fe6d96bcae9f456175f27d726b5382d54dfe" +
                "0c0856e99aec79581ac8b6e3e015fe007fb3fb52d896c772d255ff7cfa8438e6b8effb7d5ee8c7fa8ea593c2a268d64b" +
                "fd4e6fe79cf16abefed5d960907b93b4ad339456ce3d663aa5c7c2d37074fe0efc1f3e33b4da897688f53316dc7a141d" +
                "efcebfdaec564dd1df37222d07fa6ac5ba1b523498b1feffe68295331ee4269c802c2046fe9435b93ad0fb9ffb8beafe" +
                "282141ac1cceefe4ae5f571efd5661929bc6e3ff51ed7f40155193bceca7fcf8ed86268b2e28cc74effb21ca523478fa" +
                "07d72d82cbbdb6dcc792d1ede224fbc780444aaf53000d8ee8fc1d75a06258214bff53ae32fb61e1fdfbe5e72e37acf9" +
                "fa1e53bc2d7b8a546d014c9c3c057f08c940034fee2cfb9bfcac703c50e82e04d47fb4fadba9eef75433b8423cfed427" +
                "91dbcb613375de9e70b5bc5ce1ba2c3ade1963e273a27d1b183b33e0d2fe6ca119c26dfa3ad1f7eba88619a49aa317c7" +
                "add9d80945ebfcd5f4a0ce44e9e63dd56afb903eb382bb78fa86ed827c7b6db0c3fc48fe4a24fc110bb38d6d9fffd88a" +
                "83262ff66c3901cc7df1ca912ffff2ede18df3a8ef628e52093ef41654ae2613c8fefe257498c6f9dfacfee06fe266c4" +
                "07faca0771ffc38899de3e833eb92cfa440b62ff22d8bd0bb2fd3685ca57f350bcd7b6ec323f7be4ace8f35e7b668afb" +
                "eae724803b757aeb87453bafb9fba2fb72b3ce39fa5dfac5ddc1f3fb398d5550e8ec4409c30ad6c9f3deaebfd29f96e6" +
                "c8d82d09b0e2f7fe0239b89879d4456ad9fa6e3ce5723217abfad7b10074c4f5fc1382584d04c1170ed23ba110b7b9c4" +
                "fbdee5fa9a71b9c96a7f00fde9ea51792a8f7eff312ce29effd98de445a5c67a7914536a394edbfbfa594ab3c30956f0" +
                "d26fb0fd9abe40e5090211ada977df4e9c06fc966e63bedb913fe3ba9d6f327307aeff65277b5e2ea7aff3ca405b6a92" +
                "6ffbedd79a12fe1e3dcfa839d8ede0e34297fca3b9ff3ca8e86429f9e533d74188d0c6bc8a75ab268d357c1e7340b06b" +
                "0a34c48f91a9fe0aacfecc655ae3e62b03fcfd5fd08dc3ffd9d3a6fa046d5d235460a1c423fb7cbed388fdfad3f69787" +
                "69f1cbad1f5f7d7dd4a022d924bbdf25faceaa36277975e3ff06b7d3fa94a0fcf2cdff47cf53fcc697c4b395f33e1218" +
                "da1c8689ebde47d0892c54fb7c36bb30bee9dbcef5eb475c0ffbff62485e5a63e24e9f983f4acff6b5aab68409e9d5d4" +
                "1bff1ad64f0add2b65742dd70dee56dbfc3059643d4bdb984faf59963791eece3fe3417e506d03bd3fe8a05576fd01d2" +
                "fbd4fe987658787936955cb024fdfba0b7fc4136d472ef8c6d3ceb0c27e7fbab54d913cea5ee1484fafc33c92af3b5df" +
                "d6c61123a93b3791e8c59b3352fcb777fc5acbf9f41214f0474042cae1f58246fb36425cac244bfb6babf57bda5cab4d" +
                "449704fdb1d9c33ffd4e64663fed2ac6136f267e342d5eff346f3860fafde6dd73558da656161fdb75eea26f71aec6b7" +
                "ebf4caef934a600847acfe56ff1b6c0b00e68aa66adfae9a6bb0a2efcf0fb903c63039eddbefd7ffaae7035bdea239ff" +
                "241a44a211f515fb505ffed39ab521fc836d4dfe004986303cf60f159f977cebfd7db3881dba8efcfceb4bf06afbafec" +
                "18f266401e3f95b461a857f5d349ef925a8ffafffc6188e7329e1b1e1afe6ceec38e9e9eff2aff8be98832834045dd51" +
                "80867947080fabfeae842d3d74fafadcf43b8c7e371d8ae863b91b73013a4cd8f968fda57eff47066d7ba7ffc14274a6" +
                "fa448429f726913cb216eb5c37bd09b46a747f2ff29afb133b84c934faa7e6462205dd56befcd6a0ea9a50fd15f7cc91" +
                "c01fb3efe512937299a5b5b69fa3a8fffbb75c49eefdfa8842aaf8473362ca6edb9100235bcb525efa0479d6c8a700cc" +
                "61d3d1c7e5e0ffe447b6b820a08a821648ac2ffb4d5e2668a277ca02fd65242afcc23699b1a8d5999d532dddd0eaeb27" +
                "fbff1122f1e832fa1df2df359c822efaec7f9b3f2213be717e6abe6ffd881f6eb1b0fffcd9c7ec901fcf062bf235cab4" +
                "22fa41fbcc8aaffd1f5b8c5d2f6c83c378bf1960937f5fd8ea418d8439a6bcf7ec1edcc91f3af1ceff8d9df1153cc66d" +
                "45fc31eb4ddb2af39fca7bed00dfe6b374fc6f7bfefd965b1ffa6b1c0ce4ea76fffd1b57b1e270a06b07a4e087ff320a" +
                "9665a144867c56049ce4f85d2082429ee13ada29c4dc8f54fc0e9d26a985483fff0b34f260fb861073080165fccfed9e" +
                "696afe4344fa2cf466cafccd66e1fe83ba0f453dfe6bef8dfd269a681a2afe540cecca59916ed02466b2086b4eb9cfb1" +
                "d7f6ef4dac4bf2e6592dd8cd7559d65e43465f94fd8ced3c83776cb7e94918f1acf5a3b57ffc10fd2d9f03abfd6a7ff8" +
                "ba7d4f92ced925c2ebc903fb159ade86a3453490ee56867f1ed9f044a38d22807217faed420d2b0ed35614e6849c4cb6" +
                "57033018d5ad9a8efbd9eb18cc3ca6884a81e6fbffa8809e5d81ee914e6c3456ee51f8e3546f1efca7b98e2bbb6736a5" +
                "e307d5abc3c94a2a87888e79739122c19102fbe1eb6ff2435ecffa3cfbbcfefb2801f93aab854eaafeeffec0d829cb47" +
                "ced00f807d63926dfafaa437d2a3ac0366ffdc739188a9f6adfddf89237a0a979cc9aa29f50eda1ecff7860c3966fde1" +
                "47f4c1f706002bfeabffb61e36146dec87fe1815e60449c6f5c658d39a6311a237dafd70fb913e13fce0d4898cde41fe" +
                "4d41a451b69b1007b307deba5661ab10b4a0c1a6fc5faaee6f996fbcfa80fac23be88a796cebd62af6fa7182dbc5dce7" +
                "a066b08bf0091c8eec2070d0e516f7bf647e7f64d7148c005bdd950313959928a16ba94fcefadaa2d3c66aab8211a4af" +
                "81bde0faa2baae408f002208faadbe52fdfcf63c481dd08a9e4a3a72d4de59ddb07cafc8008efe974bfa8eefb9dca3fd" +
                "1022a7d5aca1bbc97dab8457285bacfd66d22b0cc0430f00c082cae24540b5fa9ada2269bdfca1079abde9f5e4f5c3db" +
                "ff59e161e59cdef184fe7d432cc18bfb5451348016b47b6c8b2c5fb35aaa8fd641ed4570fda8e69560db2d6a9fad6a46" +
                "3f75dccd1471a4832dbd61e4fe4af85e8c863229fb2f490ff3f0baeee2d7fbee72a2f7e0faf7311f8bb9efef0a213b0e" +
                "5ffafbe3af97396cf0540730a767646163e2fefefdbfcdfc6df5258c1f341adfe8eefacc40c2ec12356c9766dd8c345e" +
                "1f0e74efdcba27e3d5dcf8d28bfa6cfa06841324bbe072fc25247f2406851433a4e1052b0eff60ce4e7da3fda5cfa351" +
                "2773fe2211fa25c4734f4dce27b37d9e76fd335eb76543803f565101d4976b516298a921e5e96c6156e1ce507cfa4f7b" +
                "972ffa104374c377d9edc3845ef28f00edb924c95fa08ceee4fdeffcfa6cdf5bb6a2ff79bc74dab3ebfac52fe89d42ed" +
                "f1fb03314c657750d5c86cefbdd05bd005a202a1e6ecc1dfeb24cc27ffedf0af9be3dd43fb68aeaecfca2113c83b77e5" +
                "6bcf53e851fd83671ce9f9bedbe61118e982c39b759f7d1106ddfe5daf0c02945238b18ebe70fbf366526558993da8a7" +
                "fdfefc99e46877ecd7f4d281b9828400ca1b219ae4ea6e06295a71f357dfbf19f99008c892bbe32f3a10548ffbd596c8" +
                "7897fc550ede5862ad8bf90ef9e99d1e62966c52c1dd1af7021ad4fe0f5a40c3d0d503fde8077e5a3e51aff69d09f4fc" +
                "467e7e60acfcf5fe9e22d71a10db7da62aeeecae2b7879fd4775751ca50a75a4fb1cff8c63fe075e0256fbfbd9b148c8" +
                "e1deb23a3ec8186ceffa290af388fe5a5d8b253cfae1bf1d94c1de3d83b97167fafa2f8a8ef6d0844c0bc868ccfc5a31" +
                "b7f09ffda038f4ff609113eca2cc1231d382aef7f819fd8c4ebfd6ebcbffdad1e000e5f4a75f2374960cd4ca6cd8fdf4" +
                "5befa7adef33a56fc29fe6fb80b3c8cca9da4015cfa094082554fe6afe07f16b606ac0175ffee4a64a8a418db59786d8" +
                "dd81cdb9e86804b3e423f2201351904b46fa9d89c6e56e1efb46fe7f95c0d2de95c558e1519dc3b763eecaadee4dfa91" +
                "6682fc321cfb2f21a12ece7694e9d59a7d34699a03cf244aa7ad0bc102fefe31889e1ee86d47dfcdfebb9098e131ba06" +
                "d73848fb5ab59d732049098cfdacb5ea95ccc0fb43c51232830b2b8e56c0689284d6e30157cafbcfe06cd0ec865996ff" +
                "12e410bcc9d80c1e6a7ab9a7cf17f37663316affd7fe3c59c9bd1b078b3aff06d2325fc7dd20a201100efbdc3bfe4e74" +
                "bbff9aebc3e5b0715f7bf32ffb97bd33500cfcfd17dcaba4fad8fabfabf6b097fc6304e6c51cc6563c2dfafeab5bb50b" +
                "18ff1baf06a2e8788059590f91587760f7b7ffcf9af1e6ade73317c92e379b36fbacff5e13807f37a881e627f454fc6a" +
                "4bf6ddfcfc1765c6a67100b66e5018a968f5abf03ee7c1861a45b9baf6daf87c07f62a7a7dff8d6cc40db4de81d3d452" +
                "9fb13c03878099d8de1b503e408bff2a9fcdfbda06fde60b7c1b0063aefbbf1efe9a11548a8d62ac38e3b1e2f2e1fe23" +
                "760f1ee1e90aa0e684219ecfd9efb080fa93cfe8e4ed28322a47ce6b2d2b4ec8a5d1ebfd55266fb97093ef3dc3ce6f65" +
                "0233d9bac579dd57ff7fb126f330740f85fd18facb6d1460b8b62cfbfd53fac570655ff7ccff72fc93ba35e43f05e6e1" +
                "06fa22aad1c39c7f6411b9fb1a62d06fbd28bf1f1d0f38aaeabae9c6b7fb1ae02f24ee0ff4bb77cefbfe5b8c4f6664fd" +
                "dfa7fe02a65962faa0e4db84b4474056c5788ee27ac3044bfa388b5d6d99effb6f925c0fb8a1168f3eb3be7fff133a34" +
                "fb4750fbee34c3b4a66d362aebb14d6a91aebffc4fceeb25703feff3b32816c88b6cbadce5de77fd6afbfc867e9b61fe" +
                "57f901ee846cfa9ef232334662b83d03cf665e670cfd1d0bfea0ef3191aeb5e9fff82046c8c884b0f3b2a1e30a4dfda0" +
                "0133a30ac9d9fadedb628683ca265f2c9ca86008484c94fbe44359fccf2dfb37fbef8f32fc546c309f0748c35798c112" +
                "ffcd7f8bd28ffaa063462c9a400784fb087fc7ed64ff8a05addeb5618912fabeccaa09773d0500d252ebefff3bc4e668" +
                "ece6fef50a893874ecdec3de3ce1d6521f3bed4e89a98328d58fb80fbb2f696af5fcd26ae5f771299993a7665caad9ea" +
                "df13c7f24889be84d3e20b20fc3a899233fae4a7b529f5ca30aeea25c7a5bdb161fb0e514c7688e64bd2978b329cfbe1" +
                "1d2af6397d62229ce080414432e457fdfb2b0f2e6c6750165a1794290adc83c7b49f97fde6f9b59fafe1cd6d74496b24" +
                "99bc2a2e92fd3134feb2a16cfaf1fd0ae87f2b99faeca42d1a9b874233eb61ec10916dd2fe648f7096f642dc679c2ae5" +
                "fd56daf6f4831cdf48c4def0dcccdc41efd471c5b4c5fbef7393fc0f1b960c57ddff087528fc60f8337db75cb85db25e" +
                "3bfe0c0483cc9a793cb88c76d6eefb796ec3b29765a86d51c54cdafcfed2be13968519bf567751d96a1fd6770605fefe" +
                "f0bca5c4a706f1c02d52349d07a2fbfc1de3cf13aea9a341fdc48295cde961defffa9ffa9f49d048f3935e2919e7e50e" +
                "9658ee9e4d5a8aed3a2dc4fffce0349ffb28e346ee77b88be52e8d653ae613feed8ac32f33c91218fe41fb7c0425ecdb" +
                "077debbe255687945658775fdade76069ff0069a8fdbb2bb14ff205a1a539321aef5f3018d7bb7f69551fe9457fbfaf1" +
                "bd87a533f7b27ff3d6cf42f67313da09ecb0ff4be3e88aeda224cefdf281e45df2faffe83b9b8efe0dbebf415acdfcc3" +
                "0b28303cb9d63dcf3ae80c9d2ec11ca2553cf8fbd0157a47e05bbefd2f5d5ce144ead95c54ad9dffb2610aafbfb5d117" +
                "3ea18e3057af1c72623348ee86f5418c57fefdb0b6fbfcff08e6f3d522572ecca019803ecc63bd3285ecd0d66a5daefa" +
                "563a4b29eaab76133ee0d5faeba1b9323014f180bd82cf34ce72ea63611383b670989fb36cd64751edcad891f2e4f461" +
                "f9a6fabb5caaff4e67c90533cafcfd25f49a2b3ec154fe371eced15507e14ec0b6f7e783b5036e1e64fbffffcd8a3ae9" +
                "4c7dc6da2f9d7777eb4c33ebfa309afdf5f36bfa67f0f50f5607fa4e1efdac2d19861585477070f3794311fc1d45fce0" +
                "7e1428820070fccf131fdae354df7ea490e3fcb1d92fb8fe17eb6d7cd5e90139d94185e2f1c66993ac651ab2d9a9b48b" +
                "e60df68bf4feae3af8c27b0c5969fff907a7d838fae0b649ba88807d579ba4f79b05653cfb0e8650296b6cb5e0fc20b1" +
                "b08bfdb7e612a2cde1e4019cc8f9fccd0ce8a04fdafa78b2303adba72713a598596a598e28802dee486d823f0ff5f4f8" +
                "31f0c769fe39fbf107ad79fe1516f0ec66fec2abbe32a3e4c7d669547ffa8a70a8d9363b15fe78ec9d6ac651c0d24cfd" +
                "1b3952cefb4b2331f6c9c9420fc4affe4774e2e5fdfb39fabb4858a27a5a5e70251abdc07ffa4e8a9abc4ea318093ef4" +
                "a69789fabbec35ef166cd17b25b5daf1b7fba06239c4e0fd61ff9884029c68d0fa3dfa8a90857a06ed7aecc8415dfdd1" +
                "694aed047c06ddfbb3cbc6fcdc19a79d30a6e236fede5868555093228d8a4a0e10503bfffdb4ca116aecdbf4b7ff459c" +
                "0b6ee34bf6cea53cb2fb45edd1b5fdfe3380eafbd58f9fad6af44c0bc815c94c65350b3c53e0fafa8e137bdbfa6f72bf" +
                "59c0805e3fb8d1fddd41af9d8ffa1e0a5bfee15b16aadc207ef152be22bd7d2b063a487e45de75e5766bfb8ed7fbaa96" +
                "299aa15b10850d8cea1e45a2fd7126ffffb13ca384e8feed46ef56cef7b4e8f66d133a093eb46496b6bdded4cd4ec6f3" +
                "22c9daf75a0adfcd010fce9a89d01a5cdd3a1fd202f6c418ad991e46d4eb58e5333c179e30b2eebfe3641396d9aadb33" +
                "f9d5e379f3b391181b416441b28bc4c4d5fc286bad16ef34fe443ddf96dfe5fc151ae68a05e3fcee6e3c2326ef2b175b" +
                "0bdb2f52dd92ce0a179dfd75ef6599d3950cde2092caedfdd98c5dfb33cc46ddbcb6b19eca9b1c14e635ea44eeaee20d" +
                "25a9bbe03590fcfa9a768e78f627b2f163fad231aa49dcc74e2e8886fdefb97a49024a7049fcfde08488bddfe5e8aad9" +
                "1c9862fafc6ac125a379fd6329e434d9f40cdebe9f82ed5bd041fa8462eba3e64823c63940d84d06fb2796ffa33d778d" +
                "66ae99b55ebcd52f3383d4bcaa001fd840191d0da3fdedf3f803806e72bd5f86e651af6794d0fc821ded7fc71fecfd13" +
                "3a206283c22b73fb7c5e683eee3630acd1f730262da0a5f60012bf00fc80678cfb000000c000e400";
            var bpBig = Convert.FromHexString(bpBigHex);
            var bpBigDec = BcPackBc1.Decode(bpBig, 512);
            Check(bpBig.Length == 6232 && Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bpBigDec)).Equals("78bc501d7581ad810e520e4266da1a0a8dad42951cd530bc073be57a7a295703", StringComparison.OrdinalIgnoreCase),
                "BCPack BC1 : flux de 512 blocs (références d'endpoints et d'index) -> blocs attendus");
            var bpLay = TextureLayouts.LayoutFor(zbT, zbT.Mips)!;
            Check(bpLay.Total == 4096 && zbT.Mips == 1, "texture BC1 16×16 en tuilage 1 : 4 096 octets, une mip");
            var bpBigStore = new TtpfStore(bpBig.Length, 0x1000 + 4096, new List<TtpfChunk> { new(0, 0x1000, 0x04, 0), new(bpBig.Length, 0x1000 + 4096, 0x00, 0) }, new[] { zbT }, 0x27A, new List<string>());
            Check(TtpfImages.Diagnose(bpBigStore, zbT).Ok && TextureCatalog.VerifyBcPack(new MemoryStream(bpBig), bpBigStore, TextureCatalog.Build(bpBigStore))[0].Decodable,
                "BCPack BC1 : texture dont le flux est valide -> reste décodable après vérification réelle");
            var bpEl = TtpfImages.ReadMipElements(new MemoryStream(bpBig), bpBigStore, zbT, 0, out var bpWhy, null, 0);
            bool bpAt = bpEl != null && bpEl.Length == 16 * 8;
            for (int bpy = 0; bpAt && bpy < 4; bpy++)
                for (int bpx = 0; bpx < 4; bpx++)
                {
                    long bpBlock = bpLay.Addr(0, 0, bpx, bpy) / 8;
                    if (!bpEl!.AsSpan((bpy * 4 + bpx) * 8, 8).SequenceEqual(bpBigDec.AsSpan((int)bpBlock * 8, 8))) bpAt = false;
                }
            Check(bpAt && bpWhy == null, "BCPack BC1 : ReadMipElements rend les 16 blocs de la texture, pris aux adresses Gfx10 du résultat décodé (flux -> lecture virtuelle -> désentrelacement)");
            var bpDec = TtpfImages.DecodeMip0(new MemoryStream(bpBig), bpBigStore, zbT, out var bpDecWhy);
            Check(bpDec != null && bpDecWhy == null && bpDec.Rgba.Length == 16 * 16 * 4, "BCPack BC1 : DecodeMip0 produit l'image RGBA 16×16 (rendu approché, signalé comme tel)");

            // formats élargis : RG8, R16F, RGBA16F décodés en RGBA8
            var (zrg, zrgm, zrgt) = ZSynth(new TtpfTexture(0x24, 8, 8, 49, 2, 1, 1, 0, 0, 0x1000), (zl, zd) => { for (int zy = 0; zy < 8; zy++) for (int zx = 0; zx < 8; zx++) { long za = zl.Addr(0, zx, zy); zd[za] = 10; zd[za + 1] = 20; } });
            var zrgi = TtpfImages.DecodeMip0(zrgm, zrg, zrgt, out var zrgp);
            Check(zrgi != null && zrgi.Rgba[0] == 10 && zrgi.Rgba[1] == 20 && zrgi.Rgba[2] == 0 && zrgi.Rgba[3] == 255, "RG8 : décodé (R, G, 0, 255)");
            var (zhf, zhfm, zhft) = ZSynth(new TtpfTexture(0x25, 8, 8, 54, 2, 1, 1, 0, 0, 0x1000), (zl, zd) => { for (int zy = 0; zy < 8; zy++) for (int zx = 0; zx < 8; zx++) { long za = zl.Addr(0, zx, zy); zd[za] = 0x00; zd[za + 1] = 0x38; } });   // 0x3800 = 0,5
            var zhfi = TtpfImages.DecodeMip0(zhfm, zhf, zhft, out _);
            Check(zhfi != null && zhfi.Rgba[0] == 128 && zhfi.Rgba[2] == 128 && zhfi.Rgba[3] == 255, "R16F : 0,5 -> 128 (écrêté à 0-1)");
            var (zqf, zqfm, zqft) = ZSynth(new TtpfTexture(0x26, 8, 8, 10, 2, 1, 1, 0, 0, 0x1000), (zl, zd) => { for (int zy = 0; zy < 8; zy++) for (int zx = 0; zx < 8; zx++) { long za = zl.Addr(0, zx, zy); zd[za + 1] = 0x3C; zd[za + 7] = 0x3C; } });   // R = 1,0 ; A = 1,0
            var zqfi = TtpfImages.DecodeMip0(zqfm, zqf, zqft, out _);
            Check(zqfi != null && zqfi.Rgba[0] == 255 && zqfi.Rgba[1] == 0 && zqfi.Rgba[3] == 255, "RGBA16F : R=1, G=0, A=1 -> 255, 0, 255");
            var zbc2 = new TtpfTexture(0x27, 8, 8, 74, 2, 1, 1, 0, 0, 0x1000);
            Check(TtpfImages.Diagnose(zrg, zbc2).Ok, "BC2 : n'est plus refusé");
        }
    }
}

Directory.Delete(tmp, true);
Console.WriteLine(fails == 0 ? "TOUS LES TESTS PASSENT" : $"{fails} ECHEC(S)");
return fails;

sealed class ConflictModule : IFormatModule
{
    public ModuleId Id => ModuleId.Models;
    public IReadOnlyCollection<string> Extensions { get; } = new[] { ".bk2" };
    public SourceClassification Classify(string path, string extension) => new(SourceType.Video, "");
    public InspectionResult? Inspect(SourceFile file) => null;
}

sealed class ZFakeBcPack : IBcPackDecoder
{
    public bool CanDecode(int codec) => codec == 0x1C;
    public byte[]? Decode(int codec, ReadOnlySpan<byte> packed, long virtualLength) => Enumerable.Repeat((byte)7, (int)virtualLength).ToArray();
}
