using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GtaAll.Presentation;

namespace GtaAll.App.Views;

public partial class AudioPlayerView : UserControl
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(33) };

    public AudioPlayerView()
    {
        InitializeComponent();
        _timer.Tick += (_, _) =>
        {
            // pendant un glissement du curseur, on ne ré-écrase pas la valeur ; la fin de lecture est détectée au tick suivant
            if (DataContext is AudioPlayerViewModel vm && !PosSlider.IsMouseCaptureWithin) vm.Tick();
        };
        Loaded += (_, _) => _timer.Start();
        Unloaded += (_, _) => _timer.Stop();
        Wave.SeekRequested += f => { if (DataContext is AudioPlayerViewModel vm) vm.SeekFraction(f); };
    }
}
