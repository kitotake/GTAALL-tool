using System.Numerics;

namespace GtaAll.Textures.Decoding;

/// <summary>
/// Disposition mémoire AMD Gfx10 (RDNA2 / Xbox Series) d'une texture 2D : modes SW_4KB_S (tile 1-3 ; 9-12 pour les cubes) et
/// SW_64KB_D (tile 0), sans XOR de pipe/bank. Mipmaps stockées de la plus petite à la plus grande (mip 0 en dernier),
/// petites mips regroupées dans un bloc « mip tail ».
/// Tableaux (<see cref="WithSlices"/>) : niveau par niveau, les tranches d'un niveau côte à côte. Cubes (<see cref="WithCubeCopies"/>) :
/// la copie pleine résolution range les tranches l'une après l'autre, chacune avec toute sa chaîne de mips.
/// Réécriture C# d'après la description de SixNG (gfx10.rs, GPL-3.0, mesurée sur les magasins) et d'AMD addrlib (MIT).
/// Les équations de bits sont des données de format ; la correction est vérifiée sur le fichier réel (voir tests/rapport).
/// </summary>
public sealed class Gfx10Layout
{
    private const byte X = 0, Y = 1, Z = 2;

    private static (byte axis, byte bit)[]? Equation(bool d64k, int bpe) => (d64k, bpe) switch
    {
        (false, 16) => new (byte, byte)[] { (Y, 0), (Y, 1), (X, 0), (X, 1), (Y, 2), (X, 2), (Y, 3), (X, 3) },
        (false, 8) => new (byte, byte)[] { (X, 0), (Y, 0), (Y, 1), (X, 1), (X, 2), (Y, 2), (X, 3), (Y, 3), (X, 4) },
        (true, 16) => new (byte, byte)[] { (X, 0), (Y, 0), (X, 1), (Y, 1), (Y, 2), (X, 2), (Y, 3), (X, 3), (Y, 4), (X, 4), (Y, 5), (X, 5) },
        (true, 8) => new (byte, byte)[] { (X, 0), (Y, 0), (X, 1), (X, 2), (Y, 1), (Y, 2), (X, 3), (Y, 3), (X, 4), (Y, 4), (X, 5), (Y, 5), (X, 6) },
        (false, 4) => new (byte, byte)[] { (X, 0), (X, 1), (Y, 0), (Y, 1), (Y, 2), (X, 2), (Y, 3), (X, 3), (Y, 4), (X, 4) },
        (true, 4) => new (byte, byte)[] { (X, 0), (X, 1), (Y, 0), (Y, 1), (X, 2), (Y, 2), (Y, 3), (X, 3), (Y, 4), (X, 4), (Y, 5), (X, 5), (Y, 6), (X, 6) },
        (false, 2) => new (byte, byte)[] { (X, 0), (X, 1), (X, 2), (Y, 0), (Y, 1), (Y, 2), (X, 3), (Y, 3), (X, 4), (Y, 4), (X, 5) },
        (true, 2) => new (byte, byte)[] { (X, 0), (X, 1), (X, 2), (Y, 0), (Y, 1), (Y, 2), (X, 3), (Y, 3), (X, 4), (Y, 4), (X, 5), (Y, 5), (X, 6), (Y, 6), (X, 7) },
        (false, 1) => new (byte, byte)[] { (X, 0), (X, 1), (X, 2), (X, 3), (Y, 0), (Y, 1), (Y, 2), (Y, 3), (Y, 4), (X, 4), (Y, 5), (X, 5) },
        (true, 1) => new (byte, byte)[] { (X, 0), (X, 1), (X, 2), (Y, 1), (Y, 0), (Y, 2), (X, 3), (Y, 3), (Y, 4), (X, 4), (Y, 5), (X, 5), (Y, 6), (X, 6), (Y, 7), (X, 7) },
        _ => null
    };

    /// <summary>
    /// Ordre des bits de coordonnées d'élément dans un bloc de 4 Kio d'une texture 3D SW_4KB_S (motif « S3 » non XOR d'AMD addrlib, MIT ;
    /// mesuré par SixNG sur les magasins). Seuls les éléments de 2 octets (volume R16F, blocs 8×16×16) et de 8 octets (RGBA16F, blocs 8×8×8) sont connus.
    /// </summary>
    private static (byte axis, byte bit)[]? Equation3D(int bpe) => bpe switch
    {
        2 => new (byte, byte)[] { (X, 0), (Z, 0), (Y, 0), (Z, 1), (Y, 1), (X, 1), (Z, 2), (Y, 2), (X, 2), (Z, 3), (Y, 3) },
        8 => new (byte, byte)[] { (X, 0), (Z, 0), (Y, 0), (X, 1), (Z, 1), (Y, 1), (X, 2), (Z, 2), (Y, 2) },
        _ => null
    };

    public sealed record MipPlace(int W, int H, long Offset, (int x, int y)? Tail);

    private readonly (byte axis, byte bit)[] _eq;
    private readonly MipPlace[] _mips;
    public int Bpe { get; }
    public int BlockW { get; }
    public int BlockH { get; }
    /// <summary>Profondeur d'un bloc en éléments : 1 pour la 2D, plus pour une texture 3D (dont <see cref="Slices"/> est la profondeur).</summary>
    public int BlockD { get; }
    /// <summary>Vrai pour une texture 3D (volume).</summary>
    public bool Is3D => BlockD > 1;
    public long BlockBytes { get; }
    public IReadOnlyList<MipPlace> Mips => _mips;
    /// <summary>Octets d'une tranche (toute la chaîne de mips).</summary>
    public long SliceBytes { get; }
    /// <summary>Nombre de tranches : 1 pour une texture 2D simple, 6 faces pour un cube, N pour un tableau.</summary>
    public int Slices { get; }
    /// <summary>true : chaque tranche est rangée avec toute sa chaîne de mips (cubes) ; false : niveau par niveau (tableaux).</summary>
    public bool SliceMajor { get; }
    /// <summary>Décalage de la tranche 0 (cubes : après les copies de plus basse résolution). 0 sinon.</summary>
    public long Base { get; }
    /// <summary>Octets de la texture entière (toutes mips, toutes tranches).</summary>
    public long Total { get; }

    private Gfx10Layout((byte, byte)[] eq, int bpe, int bw, int bh, long bs, MipPlace[] mips, long sliceBytes,
        int slices = 1, bool sliceMajor = false, long baseOffset = 0, long total = -1, int blockD = 1)
    {
        _eq = eq; Bpe = bpe; BlockW = bw; BlockH = bh; BlockD = blockD; BlockBytes = bs; _mips = mips; SliceBytes = sliceBytes;
        Slices = slices; SliceMajor = sliceMajor; Base = baseOffset; Total = total >= 0 ? total : sliceBytes * slices;
    }

    /// <summary>Octets pour <paramref name="slices"/> tranches (tableaux : niveau par niveau, toutes tranches ensemble).</summary>
    public long TotalFor(int slices) => SliceBytes * Math.Max(1, slices);

    /// <param name="w">largeur en éléments (blocs BCn)</param><param name="h">hauteur en éléments</param>
    public static Gfx10Layout? Create(bool d64k, int w, int h, int mips, int bpe)
    {
        var eq = Equation(d64k, bpe);
        if (eq == null || w < 1 || h < 1) return null;
        int nx = eq.Count(e => e.axis == X);
        int bw = 1 << nx, bh = 1 << (eq.Length - nx);
        long bs = (long)bw * bh * bpe;
        int log2 = BitOperations.Log2((ulong)bs);
        int maxTail = log2 <= 11 ? 1 + (1 << (log2 - 9)) : log2 - 4;
        int tw = bw / 2, th = bh;
        int nm = Math.Max(1, mips);
        var dims = Enumerable.Range(0, nm).Select(i => (w: Math.Max(1, w >> i), h: Math.Max(1, h >> i))).ToArray();
        // le mip tail n'existe que pour plus d'une mip ; une mip unique commence à l'offset 0
        int first = nm;
        if (nm == 1) first = 1;
        else for (int i = 0; i < nm; i++) if (dims[i].w <= tw && dims[i].h <= th && nm - i <= maxTail) { first = i; break; }
        var place = dims.Select(d => new MipPlace(d.w, d.h, 0, null)).ToArray();
        long off = first < nm ? bs : 0;
        for (int i = first - 1; i >= 0; i--)
        {
            place[i] = place[i] with { Offset = off };
            off += (long)CeilDiv(dims[i].w, bw) * bw * CeilDiv(dims[i].h, bh) * bh * bpe;
        }
        var (b256w, b256h) = bpe switch { 16 => (4, 4), 8 => (8, 4), 4 => (8, 8), 2 => (16, 8), _ => (16, 16) };
        for (int k = first; k < nm; k++)
        {
            int m = maxTail - 1 - (k - first);
            int mo = m > 6 ? 16 << m : m << 8;
            int mx = 0, my = 0;
            for (int b = 0; b < 6; b++) { mx |= ((mo >> (9 + 2 * b)) & 1) << b; my |= ((mo >> (8 + 2 * b)) & 1) << b; }
            place[k] = place[k] with { Offset = 0, Tail = (mx * b256w, my * b256h) };
        }
        return new Gfx10Layout(eq, bpe, bw, bh, bs, place, off);
    }

    /// <summary>
    /// Disposition d'une texture 3D à une seule mip de <paramref name="w"/> × <paramref name="h"/> × <paramref name="d"/> éléments : blocs de 4 Kio
    /// (petites briques x·y·z, Z entrelacé dans l'adresse), rangés x d'abord, puis y, puis z. Null si la taille d'élément n'a pas d'équation mesurée.
    /// </summary>
    public static Gfx10Layout? Create3D(int w, int h, int d, int bpe)
    {
        var eq = Equation3D(bpe);
        if (eq == null || w < 1 || h < 1) return null;
        int nx = eq.Count(e => e.axis == X), ny = eq.Count(e => e.axis == Y), nz = eq.Count(e => e.axis == Z);
        int bw = 1 << nx, bh = 1 << ny, bd = 1 << nz;
        long bs = (long)bw * bh * bd * bpe;
        int depth = Math.Max(1, d);
        long total = (long)CeilDiv(w, bw) * CeilDiv(h, bh) * CeilDiv(depth, bd) * bs;
        var mips = new[] { new MipPlace(w, h, 0, null) };
        return new Gfx10Layout(eq, bpe, bw, bh, bs, mips, total, depth, false, 0, total, bd);
    }

    private static int CeilDiv(int a, int b) => (a + b - 1) / b;

    private long InBlock(int x, int y, int z = 0)
    {
        long a = 0;
        for (int k = 0; k < _eq.Length; k++)
        {
            int v = _eq[k].axis == X ? x : _eq[k].axis == Y ? y : z;
            a |= (long)((v >> _eq[k].bit) & 1) << k;
        }
        return a;
    }

    /// <summary>Octets de la mip <paramref name="m"/> pour une tranche (le bloc entier pour les mips du tail).</summary>
    public long LevelBytes(int m)
    {
        var p = _mips[m];
        return p.Tail != null ? BlockBytes : (long)CeilDiv(p.W, BlockW) * BlockW * CeilDiv(p.H, BlockH) * BlockH * Bpe;
    }

    /// <summary>
    /// Même disposition pour un tableau de <paramref name="n"/> tranches : niveau par niveau, du plus petit au plus grand,
    /// les tranches d'un niveau l'une derrière l'autre (le bloc de queue de chaque tranche d'abord, puis la mip k de chaque tranche…).
    /// </summary>
    public Gfx10Layout WithSlices(int n)
    {
        n = Math.Max(1, n);
        return new Gfx10Layout(_eq, Bpe, BlockW, BlockH, BlockBytes, _mips, SliceBytes, n, false, 0, SliceBytes * n);
    }

    /// <summary>
    /// Disposition des cubes (tile 9-12) : la copie pleine résolution range les <paramref name="slices"/> faces l'une après l'autre,
    /// chacune avec toute sa chaîne de mips. Elle est précédée de copies plus petites (tile − 8 copies au total). <paramref name="cubeBase"/> :
    /// distance entre le début de la texture et la copie pleine résolution, lue dans la table de blocs ; sinon elle est recalculée
    /// (chaque copie est un bloc ; au-delà de 128 Kio un bloc est arrondi à 64 Kio). Retourne null si <paramref name="copies"/>
    /// dépasse le nombre d'unités de la chaîne.
    /// </summary>
    public Gfx10Layout? WithCubeCopies(int slices, int copies, long? cubeBase)
    {
        int first = _mips.Length;
        for (int i = 0; i < _mips.Length; i++) if (_mips[i].Tail != null) { first = i; break; }
        bool tail = first < _mips.Length;
        int units = first + (tail ? 1 : 0);
        if (copies <= 0 || copies > units) return null;
        long s = Math.Max(1, slices);
        // octets de la chaîne d'une tranche jusqu'à l'unité j incluse (une unité = le bloc de queue, ou une mip au-dessus)
        long Chain(int j)
        {
            if (tail && j == 0) return BlockBytes;
            int m = first - (j + 1 - (tail ? 1 : 0));
            return _mips[m].Offset + LevelBytes(m);
        }
        static long Pad(long v) => v > (128 << 10) ? (v + 0xFFFF) / 0x10000 * 0x10000 : v;
        long baseOffset = 0;
        if (cubeBase.HasValue) baseOffset = cubeBase.Value;
        else for (int c = 0; c < copies - 1; c++) baseOffset += Pad(s * Chain(units - copies + c));
        return new Gfx10Layout(_eq, Bpe, BlockW, BlockH, BlockBytes, _mips, SliceBytes, (int)s, true, baseOffset, baseOffset + s * SliceBytes);
    }

    /// <summary>Début, dans la texture, de la mip <paramref name="m"/> de la tranche <paramref name="slice"/>.</summary>
    private long LevelStart(int m, int slice)
    {
        var p = _mips[m];
        if (SliceMajor) return Base + slice * SliceBytes + (p.Tail != null ? 0 : p.Offset);
        long b = p.Tail != null ? 0 : p.Offset * Slices;
        return b + slice * LevelBytes(m);
    }

    /// <summary>Plage [début, fin) que la mip occupe dans la texture (tranche 0).</summary>
    public (long start, long end) MipSpan(int m) => MipSpan(m, 0);

    /// <summary>Plage [début, fin) que la mip <paramref name="m"/> de la tranche <paramref name="slice"/> occupe dans la texture.</summary>
    public (long start, long end) MipSpan(int m, int slice)
    {
        if (Is3D) return (0, Total);   // une tranche de profondeur est répartie dans toutes les briques : il faut tout le volume
        long a = LevelStart(m, slice);
        return (a, a + LevelBytes(m));
    }

    /// <summary>Adresse en octets de l'élément (x, y) de la mip m, tranche 0.</summary>
    public long Addr(int m, int x, int y) => Addr(m, 0, x, y);

    /// <summary>Adresse en octets de l'élément (x, y) de la mip m de la tranche <paramref name="slice"/>.</summary>
    public long Addr(int m, int slice, int x, int y)
    {
        var p = _mips[m];
        if (Is3D)
        {
            long pitch3 = CeilDiv(p.W, BlockW), rows3 = CeilDiv(p.H, BlockH);
            long blk3 = (long)(slice / BlockD) * pitch3 * rows3 + (long)(y / BlockH) * pitch3 + x / BlockW;
            return blk3 * BlockBytes + InBlock(x % BlockW, y % BlockH, slice % BlockD) * Bpe;
        }
        long b = LevelStart(m, slice);
        if (p.Tail is { } t) return b + InBlock(x + t.x, y + t.y) * Bpe;
        long pitch = CeilDiv(p.W, BlockW);
        long blk = (long)(y / BlockH) * pitch + x / BlockW;
        return b + blk * BlockBytes + InBlock(x % BlockW, y % BlockH) * Bpe;
    }

    /// <summary>Éléments en ordre ligne par ligne de la mip m (tranche 0). <paramref name="src"/> commence à <paramref name="srcStart"/>
    /// (adresse dans la texture). Les octets absents restent à zéro.</summary>
    public byte[] Untile(ReadOnlySpan<byte> src, long srcStart, int m) => Untile(src, srcStart, m, 0);

    /// <summary>Comme <see cref="Untile(ReadOnlySpan{byte}, long, int)"/> pour la tranche <paramref name="slice"/>.</summary>
    public byte[] Untile(ReadOnlySpan<byte> src, long srcStart, int m, int slice)
    {
        var p = _mips[m];
        var o = new byte[(long)p.W * p.H * Bpe];
        for (int y = 0; y < p.H; y++)
            for (int x = 0; x < p.W; x++)
            {
                long s = Addr(m, slice, x, y) - srcStart;
                if (s >= 0 && s + Bpe <= src.Length)
                    src.Slice((int)s, Bpe).CopyTo(o.AsSpan((int)(((long)y * p.W + x) * Bpe), Bpe));
            }
        return o;
    }
}
