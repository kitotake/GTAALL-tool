using System.IO;
using GtaAll.App.Services;
using GtaAll.BuiltIn;
using GtaAll.Core.Modules;
using GtaAll.Core.Resources;
using GtaAll.Presentation;
using Microsoft.Win32;

namespace GtaAll.App;

public partial class App : System.Windows.Application
{
    private MainViewModel? _main;

    protected override void OnStartup(System.Windows.StartupEventArgs e)
    {
        InstallLog();
        AppState.Load();
        ThemeManager.Apply(AppState.Settings.Appearance);   // avant la création de la première fenêtre
        SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged;
        base.OnStartup(e);

        // ---- Racine de composition : seul endroit qui assemble modules, services et fenêtres ----
        var settings = AppState.Settings;
        var registry = new ResourceRegistry(id => AppState.Settings.IsEnabled(id));   // lit les réglages à chaque recherche : pas de redémarrage
        BuiltInModules.RegisterAll(registry, ModuleRegistry.Default, new[] { new WicImageDecoder() });
        GtaAll.Core.Logging.Log.Info("app", "démarrage ; modules : " + string.Join(", ", registry.Modules.Select(m => m.Id)));

        var cache = new ResourceCache(settings.CacheBudgetBytes);
        var dialogs = new WpfDialogService();
        var services = new ViewerServices
        {
            Registry = registry,
            Cache = cache,
            Dialogs = dialogs,
            Shell = new ShellService(),
            Audio = new NAudioOutputFactory(),
            CacheDirectory = () => AppState.Settings.EffectiveWorkDirectory,
            ExportDirectory = () => Path.Combine(AppState.Settings.EffectiveWorkDirectory, "export"),
            RecentPaths = () => AppState.Settings.RecentPaths.ToList(),
            RememberPath = p => { AppState.Settings.RememberPath(p); TrySaveSettings(); },
            AutoPlayAudio = () => AppState.Settings.AutoPlayAudio
        };
        _main = new MainViewModel(services);
        dialogs.SettingsChanged = () =>
        {
            cache.Budget = AppState.Settings.CacheBudgetBytes;
            _main.Preview.Clear();
            _ = _main.Explorer.RefreshAsync();   // un module activé ou désactivé change ce qui est reconnu
            _main.RefreshCacheText();
        };

        var window = new MainWindow(_main, dialogs);
        dialogs.Owner = window;
        MainWindow = window;
        window.Show();

        // fichiers ou dossiers passés en argument (« Ouvrir avec… », ligne de commande)
        if (e.Args.Length > 0) _ = _main.OpenPathsAsync(e.Args);
    }

    private static void InstallLog() =>
        GtaAll.Core.Logging.Log.Current = new GtaAll.Core.Logging.FileLog(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GTAALL-tool", "logs"));

    private static void TrySaveSettings()
    {
        try { AppState.Store.Save(AppState.Settings); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            GtaAll.Core.Logging.Log.Warn("reglages", "enregistrement impossible", ex);
        }
    }

    protected override void OnExit(System.Windows.ExitEventArgs e)
    {
        SystemEvents.UserPreferenceChanged -= OnSystemPreferenceChanged;
        base.OnExit(e);
    }

    // Windows a changé de thème/couleurs : on réévalue (utile surtout en mode « suivre Windows »).
    private void OnSystemPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)
            Dispatcher.BeginInvoke(new Action(() => ThemeManager.Refresh(AppState.Settings.Appearance)));
    }
}
