using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using GtaAll.Core.Media;
using GtaAll.Presentation;

namespace GtaAll.App.Views;

/// <summary>Dessin 3D. Toute la logique de caméra est dans <see cref="ModelViewerViewModel"/> (testée) ; cette vue convertit et dessine.</summary>
public partial class ModelViewerView : UserControl
{
    private ModelViewerViewModel? _vm;
    private Point _last;
    private bool _orbit, _pan;

    public ModelViewerView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach(DataContext as ModelViewerViewModel);
        Unloaded += (_, _) => Attach(null);
    }

    private void Attach(ModelViewerViewModel? vm)
    {
        if (ReferenceEquals(vm, _vm)) return;
        if (_vm != null) { _vm.CameraChanged -= OnCameraChanged; _vm.ModelChanged -= OnModelChanged; }
        _vm = vm;
        if (vm == null) { ModelHost.Content = null; return; }   // libère les maillages quand la vue disparaît
        vm.CameraChanged += OnCameraChanged; vm.ModelChanged += OnModelChanged;
        if (Viewport.ActualWidth > 8 && Viewport.ActualHeight > 8) vm.SetViewport(Viewport.ActualWidth, Viewport.ActualHeight);
        RebuildModel(); UpdateCamera();
    }

    private void OnCameraChanged(object? sender, EventArgs e) => UpdateCamera();
    private void OnModelChanged(object? sender, EventArgs e) => RebuildModel();

    private static Point3D P(Vec3 v) => new(v.X, v.Y, v.Z);
    private static Vector3D V(Vec3 v) => new(v.X, v.Y, v.Z);

    private void UpdateCamera()
    {
        if (_vm == null) return;
        Camera.Position = P(_vm.CameraPosition);
        Camera.LookDirection = V(_vm.LookDirection);
        Camera.UpDirection = V(_vm.UpDirection);
        Camera.FieldOfView = _vm.FieldOfView;
        Camera.NearPlaneDistance = _vm.NearPlane;
        Camera.FarPlaneDistance = _vm.FarPlane;
        HeadLight.Direction = V(_vm.LookDirection);   // lampe frontale : l'éclairage suit la caméra
    }

    private void RebuildModel()
    {
        if (_vm == null) return;
        var display = _vm.Display;
        var group = new Model3DGroup();
        var visible = _vm.VisibleParts;
        // partie unique (ou toutes visibles et une seule) : on utilise directement les tableaux ; sinon chaque partie est compactée
        bool single = _vm.Parts.Count == 1;
        foreach (var part in visible)
        {
            var mesh = single ? display : display.ExtractPart(part.Part);
            group.Children.Add(BuildGeometry(mesh, part.ColorHex));
        }
        group.Freeze();
        ModelHost.Content = group;
    }

    private GeometryModel3D BuildGeometry(MeshData m, string colorHex)
    {
        var g = new MeshGeometry3D();
        var positions = new Point3DCollection(m.VertexCount);
        for (int i = 0; i < m.Positions.Length; i += 3) positions.Add(new Point3D(m.Positions[i], m.Positions[i + 1], m.Positions[i + 2]));
        g.Positions = positions;
        if (m.Normals != null)
        {
            var normals = new Vector3DCollection(m.VertexCount);
            for (int i = 0; i < m.Normals.Length; i += 3) normals.Add(new Vector3D(m.Normals[i], m.Normals[i + 1], m.Normals[i + 2]));
            g.Normals = normals;
        }
        g.TriangleIndices = new Int32Collection(m.Indices);
        g.Freeze();

        var color = (Color)ColorConverter.ConvertFromString(colorHex);
        var front = new MaterialGroup();
        front.Children.Add(new DiffuseMaterial(new SolidColorBrush(color)));
        front.Children.Add(new SpecularMaterial(new SolidColorBrush(Color.FromRgb(70, 70, 70)), 30));
        front.Freeze();
        var model = new GeometryModel3D(g, front);
        if (_vm!.TwoSided)
        {
            // l'intérieur des faces est légèrement assombri pour qu'on distingue un modèle ouvert ou à normales inversées
            var back = new DiffuseMaterial(new SolidColorBrush(Color.FromRgb((byte)(color.R * 0.55), (byte)(color.G * 0.55), (byte)(color.B * 0.55))));
            back.Freeze();
            model.BackMaterial = back;
        }
        return model;
    }

    private void Viewport_SizeChanged(object sender, SizeChangedEventArgs e) => _vm?.SetViewport(Viewport.ActualWidth, Viewport.ActualHeight);

    // ---- souris : gauche = tourner, droite ou milieu (ou Maj + gauche) = déplacer, molette = zoom, double-clic = recadrer ----
    private void Overlay_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_vm == null) return;
        if (e.ChangedButton == MouseButton.Left && e.ClickCount == 2) { _vm.ResetView(); return; }
        _last = e.GetPosition(Overlay);
        _pan = e.ChangedButton is MouseButton.Right or MouseButton.Middle || (e.ChangedButton == MouseButton.Left && (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
        _orbit = !_pan && e.ChangedButton == MouseButton.Left;
        if (_pan || _orbit) { Overlay.CaptureMouse(); Overlay.Cursor = _pan ? Cursors.SizeAll : Cursors.Hand; }
    }

    private void Overlay_MouseMove(object sender, MouseEventArgs e)
    {
        if (_vm == null || (!_orbit && !_pan)) return;
        var p = e.GetPosition(Overlay);
        double dx = p.X - _last.X, dy = p.Y - _last.Y;
        _last = p;
        if (_orbit) _vm.Orbit(dx, dy); else _vm.Pan(dx, dy, Viewport.ActualHeight);
    }

    private void Overlay_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_orbit && !_pan) return;
        _orbit = _pan = false; Overlay.ReleaseMouseCapture(); Overlay.Cursor = Cursors.Hand;
    }

    private void Overlay_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        _vm?.Zoom(e.Delta > 0 ? 1.15 : 1 / 1.15);
        e.Handled = true;
    }
}
