using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GtaAll.Presentation;

namespace GtaAll.App.Views;

public partial class ImageViewerView : UserControl
{
    private Point _dragStart;
    private double _startH, _startV;
    private bool _dragging;

    public ImageViewerView() => InitializeComponent();

    private ImageViewerViewModel? Vm => DataContext as ImageViewerViewModel;

    // Zone d'affichage utile : on retire la bordure et une marge, sans dépendre des barres de défilement (évite les oscillations).
    private void Stage_SizeChanged(object sender, SizeChangedEventArgs e) => Vm?.SetViewport(Math.Max(0, Stage.ActualWidth - 8), Math.Max(0, Stage.ActualHeight - 8));

    private void Scroller_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Vm == null) return;
        Vm.ZoomBy(e.Delta > 0 ? 1.15 : 1 / 1.15);
        e.Handled = true;   // la molette zoome ; le défilement se fait par glisser ou barres
    }

    private void Scroller_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragging = true; _dragStart = e.GetPosition(Scroller); _startH = Scroller.HorizontalOffset; _startV = Scroller.VerticalOffset;
        Scroller.CaptureMouse(); Scroller.Cursor = Cursors.SizeAll;
    }

    private void Scroller_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging) return;
        var p = e.GetPosition(Scroller);
        Scroller.ScrollToHorizontalOffset(_startH - (p.X - _dragStart.X));
        Scroller.ScrollToVerticalOffset(_startV - (p.Y - _dragStart.Y));
    }

    private void Scroller_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false; Scroller.ReleaseMouseCapture(); Scroller.Cursor = Cursors.Arrow;
    }
}
