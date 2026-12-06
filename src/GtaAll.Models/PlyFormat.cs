using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using GtaAll.Core.Media;

namespace GtaAll.Models;

/// <summary>
/// PLY : ASCII, binaire petit-boutiste et gros-boutiste ; tous les types numériques ; éléments et propriétés inconnus ignorés ;
/// faces à n côtés triangulées en éventail. Les couleurs et les coordonnées de texture ne sont pas lues : leur présence est signalée.
/// </summary>
internal static class PlyFormat
{
    private sealed record Prop(string Name, string Type, string? CountType);
    private sealed record Elem(string Name, long Count, List<Prop> Props);

    private static int SizeOf(string t) => t switch
    {
        "char" or "int8" or "uchar" or "uint8" => 1,
        "short" or "int16" or "ushort" or "uint16" => 2,
        "int" or "int32" or "uint" or "uint32" or "float" or "float32" => 4,
        "double" or "float64" => 8,
        _ => throw new InvalidDataException($"PLY : type de donnée « {t} » inconnu.")
    };

    public static ParseResult Parse(byte[] data)
    {
        // ---- en-tête ----
        int endHdr = IndexOf(data, "end_header"u8);
        if (endHdr < 0 || endHdr > 65536) throw new InvalidDataException("PLY : en-tête absent ou trop long.");
        int bodyStart = endHdr + "end_header".Length;
        if (bodyStart < data.Length && data[bodyStart] == '\r') bodyStart++;
        if (bodyStart < data.Length && data[bodyStart] == '\n') bodyStart++;
        var lines = Encoding.ASCII.GetString(data, 0, endHdr).Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        if (lines.Count == 0 || lines[0] != "ply") throw new InvalidDataException("Signature PLY absente.");

        string? format = null; var elems = new List<Elem>();
        foreach (var l in lines.Skip(1))
        {
            var p = l.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            switch (p[0])
            {
                case "format": if (p.Length < 2) throw new InvalidDataException("PLY : ligne « format » invalide."); format = p[1]; break;
                case "element":
                    if (p.Length < 3 || !long.TryParse(p[2], NumberStyles.None, CultureInfo.InvariantCulture, out var cnt)) throw new InvalidDataException("PLY : ligne « element » invalide.");
                    elems.Add(new Elem(p[1], cnt, new())); break;
                case "property":
                    if (elems.Count == 0) throw new InvalidDataException("PLY : propriété avant tout élément.");
                    if (p.Length >= 5 && p[1] == "list") { SizeOf(p[2]); SizeOf(p[3]); elems[^1].Props.Add(new Prop(p[4], p[3], p[2])); }
                    else if (p.Length >= 3) { SizeOf(p[1]); elems[^1].Props.Add(new Prop(p[2], p[1], null)); }
                    else throw new InvalidDataException("PLY : ligne « property » invalide.");
                    break;
            }
        }
        bool ascii = format == "ascii", little = format == "binary_little_endian";
        if (!ascii && !little && format != "binary_big_endian") throw new InvalidDataException($"PLY : format « {format} » non pris en charge.");

        var cur = new Cursor(data, bodyStart, ascii, little);
        float[]? positions = null, normals = null; var indices = new List<int>(); int skippedFaces = 0;

        foreach (var el in elems)
        {
            if (el.Count > cur.Remaining) throw new InvalidDataException($"PLY : l'élément « {el.Name} » annonce {el.Count:N0} entrées, plus que le fichier ne peut en contenir.");
            if (el.Name == "vertex")
            {
                if (el.Count > MeshLimits.MaxVertices) throw new NotSupportedException($"Trop de sommets ({el.Count:N0}, maximum {MeshLimits.MaxVertices:N0}).");
                int ix = el.Props.FindIndex(p => p.Name == "x" && p.CountType == null), iy = el.Props.FindIndex(p => p.Name == "y" && p.CountType == null), iz = el.Props.FindIndex(p => p.Name == "z" && p.CountType == null);
                if (ix < 0 || iy < 0 || iz < 0) throw new InvalidDataException("PLY : l'élément « vertex » n'a pas de propriétés x, y, z.");
                int inx = el.Props.FindIndex(p => p.Name == "nx" && p.CountType == null), iny = el.Props.FindIndex(p => p.Name == "ny" && p.CountType == null), inz = el.Props.FindIndex(p => p.Name == "nz" && p.CountType == null);
                bool hasN = inx >= 0 && iny >= 0 && inz >= 0;
                if (!ascii && el.Props.All(p => p.CountType == null) && el.Count * el.Props.Sum(p => (long)SizeOf(p.Type)) > cur.Remaining) throw new InvalidDataException("PLY tronqué (sommets).");
                positions = new float[el.Count * 3]; if (hasN) normals = new float[el.Count * 3];
                for (long v = 0; v < el.Count; v++)
                    for (int pi = 0; pi < el.Props.Count; pi++)
                    {
                        var pr = el.Props[pi];
                        if (pr.CountType != null) { SkipList(cur, pr); continue; }
                        float val = (float)cur.Read(pr.Type);
                        if (pi == ix) positions[v * 3] = val; else if (pi == iy) positions[v * 3 + 1] = val; else if (pi == iz) positions[v * 3 + 2] = val;
                        else if (hasN) { if (pi == inx) normals![v * 3] = val; else if (pi == iny) normals![v * 3 + 1] = val; else if (pi == inz) normals![v * 3 + 2] = val; }
                    }
            }
            else if (el.Name == "face")
            {
                int il = el.Props.FindIndex(p => p.CountType != null && (p.Name == "vertex_indices" || p.Name == "vertex_index"));
                if (il < 0) throw new InvalidDataException("PLY : l'élément « face » n'a pas de liste vertex_indices.");
                var face = new List<int>(8);
                for (long f = 0; f < el.Count; f++)
                    for (int pi = 0; pi < el.Props.Count; pi++)
                    {
                        var pr = el.Props[pi];
                        if (pr.CountType == null) { cur.Read(pr.Type); continue; }
                        long n = (long)cur.Read(pr.CountType);
                        if (n < 0 || n > cur.Remaining) throw new InvalidDataException("PLY : nombre de sommets de face incohérent.");
                        if (pi != il) { for (long k = 0; k < n; k++) cur.Read(pr.Type); continue; }
                        face.Clear();
                        for (long k = 0; k < n; k++) { long id = (long)cur.Read(pr.Type); if (id < 0 || id > int.MaxValue) throw new InvalidDataException("PLY : indice de sommet invalide."); face.Add((int)id); }
                        if (face.Count < 3) { skippedFaces++; continue; }
                        for (int k = 1; k + 1 < face.Count; k++) { indices.Add(face[0]); indices.Add(face[k]); indices.Add(face[k + 1]); }
                        if (indices.Count / 3 > MeshLimits.MaxTriangles) throw new NotSupportedException($"Trop de triangles (maximum {MeshLimits.MaxTriangles:N0}).");
                    }
            }
            else
                for (long e = 0; e < el.Count; e++)
                    foreach (var pr in el.Props) { if (pr.CountType != null) SkipList(cur, pr); else cur.Read(pr.Type); }
        }
        if (positions == null) throw new InvalidDataException("PLY sans élément « vertex ».");
        if (indices.Count == 0) throw new InvalidDataException("PLY sans face (nuage de points) : rien à afficher en 3D.");
        var mesh = new MeshData(positions, indices.ToArray(), normals);
        string kind = ascii ? "PLY ASCII" : little ? "PLY binaire (petit-boutiste)" : "PLY binaire (gros-boutiste)";
        return new ParseResult(mesh, kind, ZUp: true, skippedFaces > 0 ? $"{skippedFaces} face(s) de moins de 3 sommets ignorée(s)." : null, DetectUnread(elems));
    }

    private static void SkipList(Cursor c, Prop p)
    {
        long n = (long)c.Read(p.CountType!);
        if (n < 0 || n > c.Remaining) throw new InvalidDataException("PLY : longueur de liste incohérente.");
        for (long k = 0; k < n; k++) c.Read(p.Type);
    }

    private static int IndexOf(byte[] d, ReadOnlySpan<byte> pat) => d.AsSpan().IndexOf(pat);

    /// <summary>Couleurs et coordonnées de texture déclarées dans l'en-tête, jamais lues (fiche M-3).</summary>
    private static string? DetectUnread(List<Elem> elements)
    {
        var colorNames = new HashSet<string> { "red", "green", "blue", "alpha", "diffuse_red", "diffuse_green", "diffuse_blue" };
        var uvNames = new HashSet<string> { "s", "t", "u", "v", "texture_u", "texture_v", "texture_s", "texture_t", "texcoord" };
        bool colors = false, uv = false;
        foreach (var element in elements)
            foreach (var property in element.Props)
            {
                if (element.Name == "vertex" && colorNames.Contains(property.Name)) colors = true;
                if (uvNames.Contains(property.Name)) uv = true;
            }
        var found = new List<string>();
        if (uv) found.Add("coordonnées de texture");
        if (colors) found.Add("couleurs par sommet");
        return found.Count == 0 ? null : string.Join(", ", found);
    }

    /// <summary>Lecteur séquentiel de valeurs numériques, ASCII ou binaires dans l'un ou l'autre ordre d'octets.</summary>
    private sealed class Cursor
    {
        private readonly byte[] _d; private int _p; private readonly bool _ascii, _little;
        public Cursor(byte[] d, int start, bool ascii, bool little) { _d = d; _p = start; _ascii = ascii; _little = little; }
        public long Remaining => _d.Length - _p;

        public double Read(string type)
        {
            if (_ascii)
            {
                while (_p < _d.Length && _d[_p] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n') _p++;
                int s = _p;
                while (_p < _d.Length && !(_d[_p] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')) _p++;
                if (s == _p) throw new InvalidDataException("PLY ASCII tronqué.");
                int len = _p - s;
                if (len > 64) throw new InvalidDataException("PLY ASCII : nombre trop long.");
                Span<char> c = stackalloc char[len];
                for (int i = 0; i < len; i++) { byte b = _d[s + i]; if (b > 127) throw new InvalidDataException("PLY ASCII : nombre invalide."); c[i] = (char)b; }
                // chemin direct par type : les indices de faces (entiers) sont les valeurs les plus nombreuses, aucune allocation ici
                switch (type)
                {
                    case "float": case "float32":
                        if (!float.TryParse(c, NumberStyles.Float, CultureInfo.InvariantCulture, out var f)) throw new InvalidDataException("PLY ASCII : nombre invalide.");
                        return f;
                    case "double": case "float64":
                        if (!double.TryParse(c, NumberStyles.Float, CultureInfo.InvariantCulture, out var dd)) throw new InvalidDataException("PLY ASCII : nombre invalide.");
                        return dd;
                    default:
                        if (!long.TryParse(c, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l)) throw new InvalidDataException("PLY ASCII : entier invalide.");
                        return l;
                }
            }
            int size = SizeOf(type);
            if (_p + size > _d.Length) throw new InvalidDataException("PLY binaire tronqué.");
            var sp = _d.AsSpan(_p, size); _p += size;
            return type switch
            {
                "char" or "int8" => (sbyte)sp[0],
                "uchar" or "uint8" => sp[0],
                "short" or "int16" => _little ? BinaryPrimitives.ReadInt16LittleEndian(sp) : BinaryPrimitives.ReadInt16BigEndian(sp),
                "ushort" or "uint16" => _little ? BinaryPrimitives.ReadUInt16LittleEndian(sp) : BinaryPrimitives.ReadUInt16BigEndian(sp),
                "int" or "int32" => _little ? BinaryPrimitives.ReadInt32LittleEndian(sp) : BinaryPrimitives.ReadInt32BigEndian(sp),
                "uint" or "uint32" => _little ? BinaryPrimitives.ReadUInt32LittleEndian(sp) : BinaryPrimitives.ReadUInt32BigEndian(sp),
                "float" or "float32" => _little ? BinaryPrimitives.ReadSingleLittleEndian(sp) : BinaryPrimitives.ReadSingleBigEndian(sp),
                _ => _little ? BinaryPrimitives.ReadDoubleLittleEndian(sp) : BinaryPrimitives.ReadDoubleBigEndian(sp)
            };
        }
    }

    public static void Write(MeshData m, Stream dst)
    {
        var sb = new StringBuilder();
        sb.Append("ply\nformat binary_little_endian 1.0\ncomment exporté par GTAALL-tool\n");
        sb.Append($"element vertex {m.VertexCount}\nproperty float x\nproperty float y\nproperty float z\n");
        if (m.Normals != null) sb.Append("property float nx\nproperty float ny\nproperty float nz\n");
        sb.Append($"element face {m.TriangleCount}\nproperty list uchar int vertex_indices\nend_header\n");
        dst.Write(Encoding.ASCII.GetBytes(sb.ToString()));
        var buf = new byte[64 * 1024]; int o = 0;
        void Flush() { dst.Write(buf, 0, o); o = 0; }
        for (int v = 0; v < m.VertexCount; v++)
        {
            if (o + 24 > buf.Length) Flush();
            for (int k = 0; k < 3; k++) { BinaryPrimitives.WriteSingleLittleEndian(buf.AsSpan(o), m.Positions[v * 3 + k]); o += 4; }
            if (m.Normals != null) for (int k = 0; k < 3; k++) { BinaryPrimitives.WriteSingleLittleEndian(buf.AsSpan(o), m.Normals[v * 3 + k]); o += 4; }
        }
        for (int t = 0; t < m.Indices.Length; t += 3)
        {
            if (o + 13 > buf.Length) Flush();
            buf[o++] = 3;
            for (int k = 0; k < 3; k++) { BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(o), m.Indices[t + k]); o += 4; }
        }
        Flush();
    }
}
