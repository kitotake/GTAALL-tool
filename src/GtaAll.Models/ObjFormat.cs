using System.Text;
using GtaAll.Core.Media;

namespace GtaAll.Models;

/// <summary>
/// Wavefront OBJ : sommets, normales, faces à n côtés (triangulées en éventail : correct pour les polygones convexes), indices négatifs (relatifs),
/// groupes et matériaux (conservés comme parties, sans couleur), coordonnées de texture vt (une série ; l'axe V, orienté vers le haut dans OBJ, est
/// ramené à la convention de MeshData, celle de glTF, par v' = 1 − v). Les textures et le fichier .mtl ne sont pas lus : leur présence est signalée.
/// </summary>
internal static class ObjFormat
{
    private const int MaxParts = 256;

    public static ParseResult Parse(byte[] data)
    {
        var pos = new List<float>(); var nor = new List<float>(); var tex = new List<float>();
        var outPos = new List<float>(); var outNor = new List<float>(); var outUv = new List<float>(); var idx = new List<int>();
        var map = new Dictionary<(int Position, int TexCoord, int Normal), int>();
        var parts = new List<MeshPart>();
        bool allNormals = true; string group = "", material = "", objName = "";
        int partStart = 0, skippedLines = 0;
        bool anyUv = false, sawMaterialLibrary = false;

        void ClosePart()
        {
            if (idx.Count > partStart) parts.Add(new MeshPart(group.Length > 0 ? group : material.Length > 0 ? material : "Maillage", partStart, idx.Count - partStart));
            partStart = idx.Count;
        }

        var lr = new LineReader(data);
        while (lr.Next(out var line))
        {
            if (line.Length == 0 || line[0] == (byte)'#') continue;
            var rest = line;
            LineReader.Token(ref rest, out var cmd);
            if (cmd.SequenceEqual("v"u8) || cmd.SequenceEqual("vn"u8))
            {
                var dst = cmd.Length == 1 ? pos : nor;
                for (int k = 0; k < 3; k++)
                    if (!LineReader.Token(ref rest, out var t) || !LineReader.ParseFloat(t, out var f)) throw new InvalidDataException($"OBJ ligne {lr.LineNumber} : coordonnée invalide.");
                    else dst.Add(f);
                if (pos.Count / 3 > MeshLimits.MaxVertices) throw new NotSupportedException($"Trop de sommets (maximum {MeshLimits.MaxVertices:N0}).");
            }
            else if (cmd.SequenceEqual("f"u8))
            {
                var face = new List<int>(4);
                while (LineReader.Token(ref rest, out var t))
                {
                    if (t[0] == (byte)'#') break;   // commentaire en fin de ligne : hors spécification stricte mais fréquent
                    ParseFaceVertex(t, pos.Count / 3, tex.Count / 2, nor.Count / 3, lr.LineNumber, out int vi, out int ti, out int ni);
                    if (!map.TryGetValue((vi, ti, ni), out int o))
                    {
                        o = outPos.Count / 3; map[(vi, ti, ni)] = o;
                        outPos.Add(pos[vi * 3]); outPos.Add(pos[vi * 3 + 1]); outPos.Add(pos[vi * 3 + 2]);
                        if (ti >= 0) { outUv.Add(tex[ti * 2]); outUv.Add((float)(1.0 - tex[ti * 2 + 1])); anyUv = true; }
                        else { outUv.Add(0); outUv.Add(0); }
                        if (ni >= 0) { outNor.Add(nor[ni * 3]); outNor.Add(nor[ni * 3 + 1]); outNor.Add(nor[ni * 3 + 2]); }
                        else { allNormals = false; outNor.Add(0); outNor.Add(0); outNor.Add(0); }
                    }
                    face.Add(o);
                }
                if (face.Count < 3) { skippedLines++; continue; }
                for (int k = 1; k + 1 < face.Count; k++) { idx.Add(face[0]); idx.Add(face[k]); idx.Add(face[k + 1]); }
                if (idx.Count / 3 > MeshLimits.MaxTriangles) throw new NotSupportedException($"Trop de triangles (maximum {MeshLimits.MaxTriangles:N0}).");
            }
            else if (cmd.SequenceEqual("g"u8) || cmd.SequenceEqual("o"u8) || cmd.SequenceEqual("usemtl"u8))
            {
                ClosePart();
                var name = Encoding.UTF8.GetString(LineReader.Trim(rest));
                if (cmd.SequenceEqual("usemtl"u8)) material = name; else { group = name; if (cmd[0] == (byte)'o' && objName.Length == 0) objName = name; }
            }
            else if (cmd.SequenceEqual("vt"u8))
            {
                // u [v [w]] : v absent vaut 0, w (profondeur) est ignoré
                if (!LineReader.Token(ref rest, out var uToken) || !LineReader.ParseFloat(uToken, out var u) || !float.IsFinite(u))
                    throw new InvalidDataException($"OBJ ligne {lr.LineNumber} : coordonnée de texture invalide.");
                float vCoord = 0;
                if (LineReader.Token(ref rest, out var vToken) && (!LineReader.ParseFloat(vToken, out vCoord) || !float.IsFinite(vCoord)))
                    throw new InvalidDataException($"OBJ ligne {lr.LineNumber} : coordonnée de texture invalide.");
                tex.Add(u); tex.Add(vCoord);
                if (tex.Count / 2 > MeshLimits.MaxVertices) throw new NotSupportedException($"Trop de coordonnées de texture (maximum {MeshLimits.MaxVertices:N0}).");
            }
            else if (cmd.SequenceEqual("mtllib"u8)) sawMaterialLibrary = true;
            // s, l, p… : ignorés
        }
        ClosePart();
        if (idx.Count == 0) throw new InvalidDataException("OBJ sans face exploitable (au moins 3 sommets par face).");

        float[]? normals = null;
        if (allNormals)
        {
            normals = outNor.ToArray();
            for (int i = 0; i < normals.Length; i += 3)
            {
                double l = Math.Sqrt((double)normals[i] * normals[i] + (double)normals[i + 1] * normals[i + 1] + (double)normals[i + 2] * normals[i + 2]);
                if (l > 1e-30) { normals[i] = (float)(normals[i] / l); normals[i + 1] = (float)(normals[i + 1] / l); normals[i + 2] = (float)(normals[i + 2] / l); }
                else { normals[i] = 0; normals[i + 1] = 1; normals[i + 2] = 0; }
            }
        }
        var partList = parts.Count > MaxParts ? null : parts;   // trop de parties : une seule (un menu de milliers de lignes serait inutilisable)
        // Des sommets de faces sans vt dans un fichier où d'autres en ont reçoivent (0, 0) ; si aucune face n'utilise de vt, pas de jeu de coordonnées.
        var mesh = new MeshData(outPos.ToArray(), idx.ToArray(), normals, partList, objName, texCoords: anyUv ? new[] { outUv.ToArray() } : null);
        var unread = new List<string>();
        if (sawMaterialLibrary) unread.Add("bibliothèque de matériaux (.mtl)");
        return new ParseResult(mesh, "OBJ", ZUp: false, skippedLines > 0 ? $"{skippedLines} face(s) de moins de 3 sommets ignorée(s)." : null,
            unread.Count == 0 ? null : string.Join(", ", unread));
    }

    private static void ParseFaceVertex(ReadOnlySpan<byte> t, int posCount, int texCount, int norCount, int line, out int vi, out int ti, out int ni)
    {
        // formes : v, v/vt, v//vn, v/vt/vn ; indices à partir de 1, ou négatifs (relatifs à la fin)
        int s1 = t.IndexOf((byte)'/');
        var vTok = s1 < 0 ? t : t[..s1];
        ReadOnlySpan<byte> tTok = default, nTok = default;
        if (s1 >= 0)
        {
            var after = t[(s1 + 1)..];
            int s2 = after.IndexOf((byte)'/');
            if (s2 >= 0) { tTok = after[..s2]; nTok = after[(s2 + 1)..]; }
            else tTok = after;
        }
        if (!LineReader.ParseInt(vTok, out int v) || v == 0) throw new InvalidDataException($"OBJ ligne {line} : indice de sommet invalide.");
        vi = v > 0 ? v - 1 : posCount + v;
        if ((uint)vi >= (uint)posCount) throw new InvalidDataException($"OBJ ligne {line} : indice de sommet hors limites ({v}, {posCount} sommets définis).");
        ti = -1;
        if (tTok.Length > 0)
        {
            if (!LineReader.ParseInt(tTok, out int tx) || tx == 0) throw new InvalidDataException($"OBJ ligne {line} : indice de coordonnée de texture invalide.");
            ti = tx > 0 ? tx - 1 : texCount + tx;
            if ((uint)ti >= (uint)texCount) throw new InvalidDataException($"OBJ ligne {line} : indice de coordonnée de texture hors limites ({tx}, {texCount} définie(s)).");
        }
        ni = -1;
        if (nTok.Length > 0)
        {
            if (!LineReader.ParseInt(nTok, out int n) || n == 0) throw new InvalidDataException($"OBJ ligne {line} : indice de normale invalide.");
            ni = n > 0 ? n - 1 : norCount + n;
            if ((uint)ni >= (uint)norCount) throw new InvalidDataException($"OBJ ligne {line} : indice de normale hors limites.");
        }
    }

    /// <param name="materials">Plan des matériaux : quand il est donné avec <paramref name="materialLibrary"/>, l'OBJ cite le .mtl (mtllib) et chaque partie son matériau (usemtl). Sans eux, aucune référence n'est écrite.</param>
    /// <param name="materialLibrary">Nom du fichier .mtl voisin, sans dossier ni espace.</param>
    public static void Write(MeshData m, Stream dst, ObjMaterials? materials = null, string? materialLibrary = null)
    {
        using var w = new StreamWriter(dst, new UTF8Encoding(false), 1 << 16, leaveOpen: true) { NewLine = "\n" };
        w.WriteLine("# exporté par GTAALL-tool");
        if (materials != null && materialLibrary != null) w.WriteLine("mtllib " + materialLibrary);
        for (int i = 0; i < m.Positions.Length; i += 3) w.WriteLine($"v {Fmt.F(m.Positions[i])} {Fmt.F(m.Positions[i + 1])} {Fmt.F(m.Positions[i + 2])}");
        if (m.Normals != null)
            for (int i = 0; i < m.Normals.Length; i += 3) w.WriteLine($"vn {Fmt.F(m.Normals[i])} {Fmt.F(m.Normals[i + 1])} {Fmt.F(m.Normals[i + 2])}");
        // OBJ n'a qu'une série de coordonnées de texture : la première ; V est retourné (1 − v) pour la convention OBJ, origine en bas à gauche.
        bool hasUv = m.TexCoords.Count > 0;
        if (hasUv)
        {
            var uv = m.TexCoords[0];
            for (int i = 0; i < uv.Length; i += 2) w.WriteLine($"vt {Fmt.F(uv[i])} {Fmt.F((float)(1.0 - uv[i + 1]))}");
            if (m.TexCoords.Count > 1) w.WriteLine($"# {m.TexCoords.Count - 1} autre(s) jeu(x) de coordonnées de texture non écrit(s) : OBJ n'en gère qu'un");
        }
        for (int partIndex = 0; partIndex < m.Parts.Count; partIndex++)
        {
            var part = m.Parts[partIndex];
            w.WriteLine("g " + new string(part.Name.Select(c => char.IsWhiteSpace(c) || char.IsControl(c) ? '_' : c).ToArray()));
            if (materialLibrary != null && materials?.PartMaterials[partIndex] is { } material) w.WriteLine("usemtl " + material);
            for (int k = part.StartIndex; k < part.StartIndex + part.IndexCount; k += 3)
            {
                int a = m.Indices[k] + 1, b = m.Indices[k + 1] + 1, c = m.Indices[k + 2] + 1;
                string Corner(int i) => hasUv ? (m.Normals != null ? $"{i}/{i}/{i}" : $"{i}/{i}") : (m.Normals != null ? $"{i}//{i}" : $"{i}");
                w.WriteLine($"f {Corner(a)} {Corner(b)} {Corner(c)}");
            }
        }
    }
}
