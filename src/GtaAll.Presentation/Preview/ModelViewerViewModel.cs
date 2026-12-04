using GtaAll.Core.Media;
using GtaAll.Core.Resources;

namespace GtaAll.Presentation;

/// <summary>Vecteur 3D simple, indépendant de WPF ; la vue le convertit en Point3D / Vector3D.</summary>
public readonly record struct Vec3(double X, double Y, double Z)
{
    public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);
    public Vec3 Normalized() { var l = Length; return l < 1e-300 ? this : new Vec3(X / l, Y / l, Z / l); }
    public static Vec3 operator +(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vec3 operator -(Vec3 a, Vec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vec3 operator -(Vec3 a) => new(-a.X, -a.Y, -a.Z);
    public static Vec3 operator *(Vec3 a, double k) => new(a.X * k, a.Y * k, a.Z * k);
    public static double Dot(Vec3 a, Vec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    public static Vec3 Cross(Vec3 a, Vec3 b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
}

public enum ShadingMode { Smooth, Flat }
public sealed record ShadingOption(ShadingMode Mode, string Label);
public sealed record UpAxisOption(bool ZUp, string Label);

/// <summary>Une partie du modèle (primitive glTF, groupe OBJ) : nom, couleur, visibilité.</summary>
public sealed class ModelPartViewModel : ObservableObject
{
    private bool _visible = true;
    private readonly Action _changed;
    public ModelPartViewModel(MeshPart part, Action changed) { Part = part; _changed = changed; }
    public MeshPart Part { get; }
    public string Name => Part.Name;
    public string Detail => $"{Part.IndexCount / 3:N0} triangles";
    /// <summary>Couleur de la partie (« #RRGGBB »), ou la couleur par défaut du visualiseur.</summary>
    public string ColorHex => Part.Rgb.HasValue ? $"#{Part.Rgb.Value & 0xFFFFFF:X6}" : ModelViewerViewModel.DefaultColorHex;
    public bool IsVisible { get => _visible; set { if (Set(ref _visible, value)) _changed(); } }
}

/// <summary>
/// Visionneuse 3D : caméra orbitale (angles, distance, cible), ajustement automatique au modèle et à la fenêtre, six vues standard,
/// ombrage lisse ou à facettes, axe vertical Y ou Z, parties masquables. Toute la mathématique est ici (testable) ; la vue WPF ne fait que dessiner.
/// </summary>
public sealed class ModelViewerViewModel : ObservableObject
{
    public const string DefaultColorHex = "#C4CBD6";
    public const double MaxPitch = 89, DefaultFieldOfView = 45, DefaultYaw = 35, DefaultPitch = 20;

    private readonly MeshData _smooth;
    private MeshData? _flat;
    private bool _zUp, _twoSided = true;
    private ShadingMode _shading = ShadingMode.Smooth;
    private double _yaw = DefaultYaw, _pitch = DefaultPitch, _distance = 1, _fov = DefaultFieldOfView, _aspect = 1.6;
    private Vec3 _target;
    private readonly double _radius;

    public ModelViewerViewModel(ModelContent content)
    {
        _smooth = content.Mesh.Normals != null ? content.Mesh : content.Mesh.WithNormals();
        _zUp = content.ZUp;
        _radius = Math.Max(_smooth.Radius, 1e-3);
        Parts = _smooth.Parts.Select(p => new ModelPartViewModel(p, OnPartsChanged)).ToList();
        ResetViewCommand = new RelayCommand(ResetView);
        SetViewCommand = new RelayCommand(p => { if (p is string s) SetView(s); });
        ResetView();
    }

    public static IReadOnlyList<ShadingOption> ShadingOptions { get; } = new[] { new ShadingOption(ShadingMode.Smooth, "Lisse"), new ShadingOption(ShadingMode.Flat, "Facettes") };
    public static IReadOnlyList<UpAxisOption> UpAxisOptions { get; } = new[] { new UpAxisOption(false, "Y vers le haut"), new UpAxisOption(true, "Z vers le haut") };

    // ---- contenu ----
    public IReadOnlyList<ModelPartViewModel> Parts { get; }
    public bool HasSeveralParts => Parts.Count > 1;
    public MeshData Source => _smooth;
    /// <summary>Maillage à dessiner selon l'ombrage (les facettes sont calculées à la demande, une seule fois).</summary>
    public MeshData Display => _shading == ShadingMode.Smooth ? _smooth : _flat ??= _smooth.Unrolled();
    /// <summary>Parties actuellement visibles.</summary>
    public IReadOnlyList<ModelPartViewModel> VisibleParts => Parts.Where(p => p.IsVisible).ToList();
    public string InfoText
    {
        get
        {
            var s = _smooth.Size;
            return $"{_smooth.VertexCount:N0} sommets · {_smooth.TriangleCount:N0} triangles · {s[0]:0.##} × {s[1]:0.##} × {s[2]:0.##}";
        }
    }

    // ---- options d'affichage ----
    public ShadingMode Shading { get => _shading; set { if (Set(ref _shading, value)) { Raise(nameof(SelectedShading)); Raise(nameof(Display)); ModelChanged?.Invoke(this, EventArgs.Empty); } } }
    public ShadingOption SelectedShading { get => ShadingOptions.First(o => o.Mode == _shading); set { if (value != null) Shading = value.Mode; } }
    public bool TwoSided { get => _twoSided; set { if (Set(ref _twoSided, value)) ModelChanged?.Invoke(this, EventArgs.Empty); } }
    public bool ZUp { get => _zUp; set { if (Set(ref _zUp, value)) { Raise(nameof(SelectedUpAxis)); NotifyCamera(); } } }
    public UpAxisOption SelectedUpAxis { get => UpAxisOptions.First(o => o.ZUp == _zUp); set { if (value != null) ZUp = value.ZUp; } }

    // ---- caméra ----
    /// <summary>Champ de vision HORIZONTAL en degrés (c'est la convention de PerspectiveCamera dans WPF).</summary>
    public double FieldOfView => _fov;
    public double Yaw => _yaw;
    public double Pitch => _pitch;
    public double Distance => _distance;
    public Vec3 Target => _target;
    public double MinDistance => _radius * 0.02;
    public double MaxDistance => _radius * 60;

    /// <summary>Direction de la cible vers la caméra, dans le repère du modèle (Y ou Z vers le haut).</summary>
    private Vec3 Outward
    {
        get
        {
            double y = _yaw * Math.PI / 180, p = _pitch * Math.PI / 180;
            var v = new Vec3(Math.Cos(p) * Math.Sin(y), Math.Sin(p), Math.Cos(p) * Math.Cos(y));   // repère « Y vers le haut »
            return _zUp ? new Vec3(v.X, -v.Z, v.Y) : v;                                             // rotation de 90° autour de X pour « Z vers le haut »
        }
    }

    public Vec3 UpDirection => _zUp ? new Vec3(0, 0, 1) : new Vec3(0, 1, 0);
    public Vec3 CameraPosition => _target + Outward * _distance;
    public Vec3 LookDirection => -Outward;
    /// <summary>Plans de découpe adaptés à la distance et à la taille du modèle (évite à la fois le rognage et le z-fighting).</summary>
    public double NearPlane => Math.Max(_radius * 1e-4, _distance * 0.01);
    public double FarPlane => _distance + _radius * 8;

    public System.Windows.Input.ICommand ResetViewCommand { get; }
    public System.Windows.Input.ICommand SetViewCommand { get; }

    public event EventHandler? CameraChanged;
    public event EventHandler? ModelChanged;

    /// <summary>Taille de la zone d'affichage : l'ajustement automatique en dépend (un modèle ne doit pas être rogné dans une fenêtre haute).</summary>
    public void SetViewport(double width, double height)
    {
        if (width < 8 || height < 8) return;
        double a = width / height;
        if (Math.Abs(a - _aspect) < 1e-6) return;
        bool wasFitted = _fitted;
        _aspect = a;
        if (wasFitted) { _distance = FitDistance(); _fitted = true; NotifyCamera(); }
    }

    private bool _fitted;

    private double FitDistance()
    {
        double h = _fov * Math.PI / 180 / 2;                       // demi-angle horizontal
        double v = Math.Atan(Math.Tan(h) / _aspect);               // demi-angle vertical déduit du rapport d'aspect
        double half = Math.Min(h, v);                              // l'angle le plus étroit contraint l'ajustement
        return _radius / Math.Sin(half) * 1.08;
    }

    public void ResetView()
    {
        _yaw = DefaultYaw; _pitch = DefaultPitch;
        var c = _smooth.Center; _target = new Vec3(c[0], c[1], c[2]);
        _distance = FitDistance(); _fitted = true;
        NotifyCamera();
    }

    /// <summary>Vues standard : « Front », « Back », « Left », « Right », « Top », « Bottom », « Iso ».</summary>
    public void SetView(string name)
    {
        switch (name)
        {
            case "Front": _yaw = 0; _pitch = 0; break;
            case "Back": _yaw = 180; _pitch = 0; break;
            case "Right": _yaw = 90; _pitch = 0; break;
            case "Left": _yaw = -90; _pitch = 0; break;
            case "Top": _pitch = MaxPitch; break;
            case "Bottom": _pitch = -MaxPitch; break;
            case "Iso": _yaw = DefaultYaw; _pitch = DefaultPitch; break;
            default: return;
        }
        NotifyCamera();
    }

    /// <summary>Rotation autour de la cible (déplacement de la souris en pixels).</summary>
    public void Orbit(double dxPixels, double dyPixels)
    {
        const double degPerPixel = 0.4;
        _yaw -= dxPixels * degPerPixel;
        _yaw = ((_yaw + 180) % 360 + 360) % 360 - 180;               // ramené dans [-180, 180)
        _pitch = Math.Clamp(_pitch + dyPixels * degPerPixel, -MaxPitch, MaxPitch);
        _fitted = false;
        NotifyCamera();
    }

    /// <summary>Déplacement latéral de la cible dans le plan de l'écran ; la vitesse suit la distance pour que le modèle « colle » au curseur.</summary>
    public void Pan(double dxPixels, double dyPixels, double viewportHeight)
    {
        if (viewportHeight < 8) return;
        var look = LookDirection; var right = Vec3.Cross(look, UpDirection).Normalized(); var camUp = Vec3.Cross(right, look).Normalized();
        double halfV = Math.Atan(Math.Tan(_fov * Math.PI / 360) / _aspect);
        double perPixel = 2 * _distance * Math.Tan(halfV) / viewportHeight;
        _target = _target + (right * (-dxPixels) + camUp * dyPixels) * perPixel;
        _fitted = false;
        NotifyCamera();
    }

    /// <summary>Zoom par facteur (&gt; 1 : on se rapproche). Borné pour ne jamais traverser le modèle ni le perdre de vue.</summary>
    public void Zoom(double factor)
    {
        if (factor <= 0 || double.IsNaN(factor)) return;
        _distance = Math.Clamp(_distance / factor, MinDistance, MaxDistance);
        _fitted = false;
        NotifyCamera();
    }

    private void NotifyCamera()
    {
        Raise(nameof(Yaw)); Raise(nameof(Pitch)); Raise(nameof(Distance)); Raise(nameof(Target));
        Raise(nameof(CameraPosition)); Raise(nameof(LookDirection)); Raise(nameof(UpDirection)); Raise(nameof(NearPlane)); Raise(nameof(FarPlane));
        CameraChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnPartsChanged() { Raise(nameof(VisibleParts)); ModelChanged?.Invoke(this, EventArgs.Empty); }
}
