using System.Collections.Concurrent;
using GtaAll.Core.Media;
using GtaAll.Core.Resources;
using GtaAll.Core.Sources;
using GtaAll.Presentation;
using GtaAll.Presentation.Export;
using GtaAll.BuiltIn;

/// <summary>Imite le thread d'interface : les continuations des <c>await</c> reviennent toutes sur un même thread, comme avec le Dispatcher WPF.</summary>
sealed class PumpContext : SynchronizationContext
{
    private readonly BlockingCollection<(SendOrPostCallback cb, object? st)> _q = new();
    public override void Post(SendOrPostCallback d, object? state) => _q.Add((d, state));
    public override void Send(SendOrPostCallback d, object? state) => d(state);

    public static void Run(Func<Task> body, int timeoutSeconds = 60)
    {
        var ctx = new PumpContext(); var old = Current; SetSynchronizationContext(ctx);
        try
        {
            var task = body();
            var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
            while (!task.IsCompleted)
            {
                if (DateTime.UtcNow > deadline) throw new TimeoutException("Le test d'interface ne s'est pas terminé.");
                if (ctx._q.TryTake(out var item, 20)) item.cb(item.st);
            }
            while (ctx._q.TryTake(out var rest)) rest.cb(rest.st);
            task.GetAwaiter().GetResult();
        }
        finally { SetSynchronizationContext(old); }
    }

    /// <summary>Attend (en laissant tourner la pompe) qu'une condition devienne vraie.</summary>
    public static async Task<bool> Until(Func<bool> cond, int timeoutMs = 8000)
    {
        var end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!cond()) { if (DateTime.UtcNow > end) return false; await Task.Delay(10); }
        return true;
    }
}

sealed class FakeAudioOutput : IAudioOutput
{
    public PcmAudio? Audio; public bool Disposed; public int Stops;
    public PlaybackState State { get; private set; }
    public double Position { get; set; }
    public float Volume { get; set; }
    public void Load(PcmAudio a) => Audio = a;
    public void Play() => State = PlaybackState.Playing;
    public void Pause() => State = PlaybackState.Paused;
    public void Stop() { State = PlaybackState.Stopped; Position = 0; Stops++; }
    /// <summary>Simule l'écoulement du temps de lecture ; à la fin, la lecture s'arrête d'elle-même (position à la fin).</summary>
    public void Advance(double seconds)
    {
        if (State != PlaybackState.Playing) return;
        Position += seconds; double d = Audio!.Duration.TotalSeconds;
        if (Position >= d) { Position = d; State = PlaybackState.Stopped; }
    }
    public void Dispose() => Disposed = true;
}

sealed class FakeAudioFactory : IAudioOutputFactory
{
    public readonly List<FakeAudioOutput> Created = new();
    public bool Fail;
    public IAudioOutput Create() { if (Fail) throw new InvalidOperationException("pas de carte son"); var o = new FakeAudioOutput(); Created.Add(o); return o; }
}

sealed class FakeDialogs : IDialogService
{
    public string? NextFolder, NextFile; public readonly List<string> Errors = new(); public BatchExportViewModel? LastBatch; public FileTypeScanReport? LastScanReport; public int SettingsShown;
    public Action<BatchExportViewModel>? OnBatch;
    public string? PickFolder(string title, string? initial) => NextFolder;
    public string? PickFile(string title, string filter) => NextFile;
    public string? PickSaveFile(string title, string name, string filter) => null;
    public void ShowError(string title, string message) => Errors.Add(message);
    public bool Confirm(string title, string message) => true;
    public void ShowBatchExport(BatchExportViewModel vm) { LastBatch = vm; OnBatch?.Invoke(vm); }
    public void ShowScanReport(FileTypeScanReport report) => LastScanReport = report;
    public void ShowSettings() => SettingsShown++;
}

sealed class FakeShell : IShellService { public readonly List<string> Opened = new(); public void OpenInFileManager(string path) => Opened.Add(path); }

sealed class Env
{
    public readonly Tree Tree = Tree.Build();
    public readonly FakeDialogs Dialogs = new();
    public readonly FakeAudioFactory Audio = new();
    public readonly FakeShell Shell = new();
    public readonly ResourceCache Cache = new(64L << 20);
    public readonly string CacheDir = T.TempDir("cache"), ExportDir = T.TempDir("exports");
    public readonly List<string> Recent = new();
    public ViewerServices Services;

    public Env()
    {
        var reg = new ResourceRegistry(); BuiltInModules.RegisterAll(reg);
        Services = new ViewerServices
        {
            Registry = reg, Cache = Cache, Dialogs = Dialogs, Shell = Shell, Audio = Audio,
            CacheDirectory = () => CacheDir, ExportDirectory = () => ExportDir,
            RecentPaths = () => Recent, RememberPath = p => { Recent.Remove(p); Recent.Insert(0, p); }
        };
    }

    public ResourceItemViewModel Item(ExplorerViewModel ex, string name) => ex.Items.First(i => i.Name == name);
}
