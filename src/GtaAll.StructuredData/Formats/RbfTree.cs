using System.Text;

namespace GtaAll.Core.Formats;

public enum RbfKind { Object, Raw64, Text, Bytes }

/// <summary>Un nœud de l'arbre RBF. Seule la structure est connue : le sens des champs et la signature des valeurs 64 bits ne le sont pas.</summary>
public sealed class RbfNode
{
    public int Index { get; init; }
    public int Depth { get; init; }
    /// <summary>« root », « attribute » ou « child ».</summary>
    public string Role { get; init; } = "";
    public string? Name { get; set; }
    public RbfKind Kind { get; set; }
    public long Offset { get; init; }
    public string? Text { get; set; }
    public ulong Raw { get; set; }
    public byte[]? Bytes { get; set; }
    /// <summary>Feuille d'octets qui se termine par un seul octet nul et se lit en UTF-8 : simple candidat, pas une certitude.</summary>
    public string? TextCandidate { get; set; }
    public List<RbfNode> Attributes { get; } = new();
    public List<RbfNode> Children { get; } = new();
}

public sealed class RbfDocument
{
    public RbfNode Root { get; init; } = null!;
    public IReadOnlyList<string> Descriptors { get; init; } = Array.Empty<string>();
    public int TreeNodes { get; init; }
    public int MaxDepth { get; init; }
    public long ByteLength { get; init; }
}

public sealed record RbfLimits(int MaxNodes = 100_000, int MaxDepth = 32, int MaxStringBytes = 4096, int MaxValueBytes = 1 << 20);

/// <summary>
/// Analyse du profil « RBF0 » observé : cadrage <c>RBF0 FB FF 01 00</c>, jetons de 16 bits (descripteur de nom sur 12 bits, genre sur 4 bits :
/// 0 objet, 1 valeur brute de 8 octets, 6 texte à longueur préfixée), 0xFFFD = feuille d'octets, 0xFFFF = fermeture.
/// Un nom de descripteur apparaît en ligne à sa première utilisation. Les profils non observés (autres genres, objets en attribut, octets restants…) sont <b>refusés en entier</b>.
/// D'après gta6-explorer/gta6x/rbf.py (MIT, observations locales du format) ; implémentation C# originale. Jamais essayée sur un fichier RBF réel du jeu.
/// </summary>
public static class RbfParser
{
    public const int MaxBytes = 16 << 20;
    public const int HardMaxDepth = 128;
    private static readonly byte[] Header = { (byte)'R', (byte)'B', (byte)'F', (byte)'0', 0xFB, 0xFF, 0x01, 0x00 };
    private static readonly UTF8Encoding Strict = new(false, true);

    public static bool HasHeader(ReadOnlySpan<byte> d) => d.Length >= 8 && d[..8].SequenceEqual(Header);

    /// <exception cref="InvalidDataException">Profil non pris en charge, données tronquées ou limite dépassée (le message le précise).</exception>
    public static RbfDocument Parse(byte[] data, RbfLimits? limits = null)
    {
        var l = limits ?? new RbfLimits();
        if (l.MaxNodes < 1 || l.MaxDepth < 1 || l.MaxStringBytes < 1 || l.MaxValueBytes < 1 || l.MaxDepth > HardMaxDepth)
            throw new ArgumentException("Limites invalides.", nameof(limits));
        if (data.Length > MaxBytes) throw new InvalidDataException($"Fichier RBF trop volumineux pour l'analyse (plus de {MaxBytes >> 20} Mo).");
        if (!HasHeader(data)) throw new InvalidDataException("Cadrage RBF0 non pris en charge (en-tête attendu : RBF0 FB FF 01 00).");
        return new Impl(data, l).Run();
    }

    private sealed class Impl
    {
        private readonly byte[] _d; private readonly RbfLimits _l;
        private int _pos = 8, _nodes, _maxDepth;
        private readonly List<(string Name, int Kind)> _desc = new();

        public Impl(byte[] d, RbfLimits l) { _d = d; _l = l; }

        public RbfDocument Run()
        {
            var root = Token("root", 0) ?? throw Refuse("jeton de fermeture inattendu");
            if (root.Kind != RbfKind.Object) throw Refuse("la racine doit être un objet");
            if (_pos != _d.Length) throw Refuse($"{_d.Length - _pos} octet(s) non pris en compte après l'arbre");
            return new RbfDocument { Root = root, Descriptors = _desc.Select(x => x.Name).ToList(), TreeNodes = _nodes, MaxDepth = _maxDepth, ByteLength = _d.Length };
        }

        private static InvalidDataException Refuse(string why) => new($"RBF refusé : {why}.");
        private static InvalidDataException Limit(string what) => new($"RBF au-delà de la limite d'analyse : {what}.");

        private ReadOnlySpan<byte> Read(long length)
        {
            if (length < 0 || _pos > _d.Length - length) throw Refuse("jeton ou valeur tronqué");
            var s = _d.AsSpan(_pos, (int)length); _pos += (int)length; return s;
        }
        private ushort U16() => System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(Read(2));
        private uint U32() => System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(Read(4));
        private void Consume() { if (_nodes + _desc.Count >= _l.MaxNodes) throw Limit($"plus de {_l.MaxNodes:N0} nœuds"); }

        private string Str(int length)
        {
            if (length > _l.MaxStringBytes) throw Limit($"texte de plus de {_l.MaxStringBytes} octets");
            var raw = Read(length);
            if (raw.IndexOf((byte)0) >= 0) throw Refuse("octet nul dans un texte");
            try { return Strict.GetString(raw); } catch (DecoderFallbackException) { throw Refuse("texte UTF-8 invalide"); }
        }

        private RbfNode? Token(string role, int depth)
        {
            long at = _pos;
            ushort word = U16();
            if (word == 0xFFFF) { if (role != "child") throw Refuse("jeton de fermeture inattendu"); return null; }
            if (depth > _l.MaxDepth) throw Limit($"imbrication au-delà de {_l.MaxDepth} niveaux");
            _maxDepth = Math.Max(_maxDepth, depth);
            Consume();
            var node = new RbfNode { Index = _nodes++, Depth = depth, Role = role, Offset = at };

            if (word == 0xFFFD)
            {
                if (role != "child") throw Refuse("une feuille d'octets ne peut être ni racine ni attribut");
                uint len = U32();
                if (len > _l.MaxValueBytes) throw Limit($"feuille d'octets de plus de {_l.MaxValueBytes:N0} octets");
                var raw = Read(len);
                node.Kind = RbfKind.Bytes; node.Bytes = raw.ToArray();
                if (raw.Length > 0 && raw[^1] == 0 && raw[..^1].IndexOf((byte)0) < 0 && raw.Length - 1 <= _l.MaxStringBytes)
                    try { node.TextCandidate = Strict.GetString(raw[..^1]); } catch (DecoderFallbackException) { }
                return node;
            }

            int descriptor = word & 0xFFF, kind = word >> 12;
            if (kind is not (0 or 1 or 6)) throw Refuse($"genre de jeton 0x{kind:X} non pris en charge");
            if (descriptor == _desc.Count)
            {
                var name = Str(U16());
                if (name.Length == 0) throw Refuse("nom de descripteur vide");
                Consume();
                _desc.Add((name, kind));
            }
            else if (descriptor > _desc.Count) throw Refuse("descripteur inconnu ou hors ordre");
            var d = _desc[descriptor];
            if (d.Kind != kind) throw Refuse("descripteur réutilisé avec un autre genre");
            node.Name = d.Name;

            switch (kind)
            {
                case 0:
                    if (role == "attribute") throw Refuse("un attribut de genre objet n'est pas pris en charge");
                    if (U32() != 0) throw Refuse("mot réservé d'objet non nul");
                    int attrs = U16();
                    node.Kind = RbfKind.Object;
                    if (attrs > _l.MaxNodes - _nodes - _desc.Count) throw Limit("attributs au-delà de la limite de nœuds");
                    for (int i = 0; i < attrs; i++) node.Attributes.Add(Token("attribute", depth + 1)!);
                    for (RbfNode? c; (c = Token("child", depth + 1)) != null;) node.Children.Add(c);
                    break;
                case 1:
                    node.Kind = RbfKind.Raw64;
                    node.Raw = System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(Read(8));
                    break;
                default:
                    node.Kind = RbfKind.Text;
                    node.Text = Str(U16());
                    break;
            }
            return node;
        }
    }
}

/// <summary>Mise en forme textuelle d'un arbre RBF : un nœud par ligne, indentation par profondeur, attributs préfixés par « @ ».</summary>
public static class RbfTextFormatter
{
    /// <summary>Renvoie le texte et indique s'il a été tronqué à <paramref name="maxChars"/> caractères.</summary>
    public static string Format(RbfDocument doc, int maxChars, out bool truncated)
    {
        var sb = new StringBuilder();
        bool cut = false;
        void Line(int depth, string s)
        {
            if (cut) return;
            if (sb.Length + depth * 2 + s.Length + 1 > maxChars) { cut = true; return; }
            sb.Append(' ', depth * 2).Append(s).Append('\n');
        }
        Line(0, "# Arbre RBF0 (profil observé) : structure seule, le sens des champs n'est pas connu.");
        Line(0, $"# {doc.TreeNodes:N0} nœud(s), {doc.Descriptors.Count:N0} nom(s) de descripteur, profondeur max {doc.MaxDepth}");
        Walk(doc.Root, 0, Line);
        truncated = cut;
        if (cut) sb.Append("# … suite tronquée\n");
        return sb.ToString();
    }

    private static void Walk(RbfNode n, int depth, Action<int, string> line)
    {
        switch (n.Kind)
        {
            case RbfKind.Object:
                line(depth, $"{n.Name} {{ {n.Attributes.Count} attribut(s), {n.Children.Count} enfant(s) }}");
                foreach (var a in n.Attributes) line(depth + 1, "@" + Value(a));
                foreach (var c in n.Children) Walk(c, depth + 1, line);
                break;
            default:
                line(depth, Value(n));
                break;
        }
    }

    private static string Value(RbfNode n) => n.Kind switch
    {
        RbfKind.Text => $"{n.Name} = {Quote(n.Text!)}",
        RbfKind.Raw64 => $"{n.Name} = 0x{n.Raw:X16}  (64 bits ; signe et sens inconnus)",
        RbfKind.Bytes => $"(octets, {n.Bytes!.Length:N0}) {Hex(n.Bytes)}" + (n.TextCandidate != null ? $"  texte possible : {Quote(n.TextCandidate)}" : ""),
        _ => n.Name ?? "?"
    };

    private static string Hex(byte[] b) => Convert.ToHexString(b.AsSpan(0, Math.Min(b.Length, 32))) + (b.Length > 32 ? "…" : "");

    private static string Quote(string s)
    {
        var sb = new StringBuilder("\"");
        foreach (var c in s)
            sb.Append(c switch { '"' => "\\\"", '\\' => "\\\\", '\n' => "\\n", '\r' => "\\r", '\t' => "\\t", < ' ' => $"\\u{(int)c:X4}", _ => c.ToString() });
        return sb.Append('"').ToString();
    }
}
