using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using GtaAll.Core.Media;

namespace GtaAll.Models;

/// <summary>
/// glTF 2.0 (.glb, et .gltf à tampon intégré en base64) : géométrie seulement (positions, normales, indices ; triangles, bandes et éventails),
/// hiérarchie de nœuds avec transformations, jeux de coordonnées de texture (jusqu'à 8, convention glTF : origine en haut à gauche) et matériaux
/// (couleur de base, opacité, double face) et une peau : un seul squelette, quatre influences d'os par sommet (JOINTS_0, WEIGHTS_0), matrices de
/// repos inverses obligatoires ; sinon le modèle est lu sans peau et la raison est donnée dans la note. Ni images de texture, ni animations : leur
/// présence est seulement signalée (ParseResult.Unread), détectée par les clés du fichier sans les décoder.
/// Refus explicites : compression Draco/meshopt, tampons dans des fichiers externes, accesseurs « sparse ».
/// </summary>
internal static class GltfFormat
{
    private const int MaxParts = 512, MaxInstances = 10_000, MaxDepth = 128;
    private const long MaxBufferBytes = 1L << 30;

    private sealed class Prim { public string Name = ""; public float[] Pos = Array.Empty<float>(); public float[]? Nor; public int[] Idx = Array.Empty<int>(); public uint? Rgb; public Dictionary<int, float[]> Uv = new(); public int Material = -1; public ushort[]? Joints; public float[]? Weights; public string? SkinProblem; }

    public static bool IsGlb(ReadOnlySpan<byte> d) => d.Length >= 12 && d[0] == 'g' && d[1] == 'l' && d[2] == 'T' && d[3] == 'F';

    public static ParseResult Parse(byte[] data, Func<string, byte[]?>? readSibling = null)
    {
        try { return ParseCore(data, readSibling); }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or OverflowException or ArgumentException or IndexOutOfRangeException)
        {
            // JSON mal formé, champ absent ou de mauvais type, base64 invalide : même message, jamais une exception technique
            throw new InvalidDataException("glTF invalide : " + ex.Message, ex);
        }
    }

    private static ParseResult ParseCore(byte[] data, Func<string, byte[]?>? readSibling)
    {
        byte[] json; byte[]? bin = null; bool glb = IsGlb(data);
        if (glb)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4, 4)) != 2) throw new NotSupportedException("GLB : seule la version 2 est prise en charge.");
            long total = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8, 4));
            if (total > data.Length) throw new InvalidDataException("GLB tronqué : la taille annoncée dépasse celle du fichier.");
            int pos = 12; json = Array.Empty<byte>();
            while (pos + 8 <= total)
            {
                long len = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos, 4)); uint type = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos + 4, 4));
                if (pos + 8 + len > total) throw new InvalidDataException("GLB : bloc tronqué.");
                if (type == 0x4E4F534A && json.Length == 0) json = data.AsSpan(pos + 8, (int)len).ToArray();
                else if (type == 0x004E4942 && bin == null) bin = data.AsSpan(pos + 8, (int)len).ToArray();
                pos += 8 + (int)len + 0;
                pos = (pos + 3) & ~3;   // les blocs sont alignés sur 4 octets
            }
            if (json.Length == 0) throw new InvalidDataException("GLB sans bloc JSON.");
        }
        else json = data;

        var opts = new JsonDocumentOptions { MaxDepth = 64, AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };
        using var doc = JsonDocument.Parse(json.AsMemory().Span[(json.Length >= 3 && json[0] == 0xEF && json[1] == 0xBB && json[2] == 0xBF ? 3 : 0)..].ToArray(), opts);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("glTF : la racine n'est pas un objet.");
        if (root.TryGetProperty("asset", out var asset) && asset.TryGetProperty("version", out var ver) && !(ver.GetString() ?? "").StartsWith("2"))
            throw new NotSupportedException($"glTF version {ver.GetString()} non prise en charge (seule la 2.0 l'est).");
        if (root.TryGetProperty("extensionsRequired", out var req))
            foreach (var e in req.EnumerateArray())
            {
                var n = e.GetString() ?? "";
                if (n is "KHR_draco_mesh_compression" or "EXT_meshopt_compression") throw new NotSupportedException($"Ce modèle utilise la compression « {n} », non prise en charge.");
            }

        List<JsonElement> bufferJson = root.TryGetProperty("buffers", out var bj) ? bj.EnumerateArray().ToList() : new List<JsonElement>();
        List<byte[]?> buffers = new();
        byte[] GetBuffer(int i)
        {
            if (i < 0 || i >= bufferJson.Count) throw new InvalidDataException($"glTF : tampon {i} inexistant.");
            while (buffers.Count <= i) buffers.Add(null);
            if (buffers[i] != null) return buffers[i]!;
            var b = bufferJson[i];
            if (!b.TryGetProperty("uri", out var uriEl))
            {
                if (!glb || bin == null || i != 0) throw new InvalidDataException("glTF : tampon sans uri en dehors d'un GLB.");
                return buffers[i] = bin;
            }
            var uri = uriEl.GetString() ?? "";
            if (!uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                // tampon dans un fichier voisin : lu via le conteneur (même dossier ou même archive), jamais ailleurs
                if (readSibling == null)
                    throw new NotSupportedException($"glTF avec tampon externe « {uri} » : ce contexte ne donne pas accès aux fichiers voisins. Ouvrez un .glb, ou un .gltf à tampon intégré.");
                var ext = readSibling(uri) ?? throw new InvalidDataException($"glTF : le tampon externe « {uri} » est introuvable à côté du fichier (même dossier ou même archive).");
                return buffers[i] = ext;
            }
            int comma = uri.IndexOf(',');
            if (comma < 0 || !uri[..comma].Contains("base64", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("glTF : URI de données invalide.");
            if (uri.Length - comma > MaxBufferBytes * 4 / 3 + 8) throw new NotSupportedException("glTF : tampon intégré trop volumineux.");
            return buffers[i] = Convert.FromBase64String(uri[(comma + 1)..]);
        }

        var views = root.TryGetProperty("bufferViews", out var bv) ? bv.EnumerateArray().ToList() : new List<JsonElement>();
        var accs = root.TryGetProperty("accessors", out var ac) ? ac.EnumerateArray().ToList() : new List<JsonElement>();
        foreach (var v in views) if (v.TryGetProperty("extensions", out var ext) && ext.TryGetProperty("EXT_meshopt_compression", out _)) throw new NotSupportedException("Ce modèle utilise la compression meshopt, non prise en charge.");

        static int CompSize(int ct) => ct switch { 5120 or 5121 => 1, 5122 or 5123 => 2, 5125 or 5126 => 4, _ => throw new InvalidDataException($"glTF : type de composante {ct} inconnu.") };
        static int TypeComps(string t) => t switch { "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, "MAT2" => 4, "MAT3" => 9, "MAT4" => 16, _ => throw new InvalidDataException($"glTF : type d'accesseur « {t} » inconnu.") };

        // Lit un accesseur en nombres (float pour les attributs, entiers via la même voie pour les indices)
        double[] ReadAccessor(int index, int maxCount, out int comps)
        {
            if (index < 0 || index >= accs.Count) throw new InvalidDataException($"glTF : accesseur {index} inexistant.");
            var a = accs[index];
            if (a.TryGetProperty("sparse", out _)) throw new NotSupportedException("glTF : accesseurs « sparse » non pris en charge.");
            int ct = a.GetProperty("componentType").GetInt32(); long count = a.GetProperty("count").GetInt64();
            comps = TypeComps(a.GetProperty("type").GetString() ?? "");
            bool norm = a.TryGetProperty("normalized", out var nEl) && nEl.GetBoolean();
            if (count < 0 || count > maxCount) throw new NotSupportedException($"glTF : accesseur trop grand ({count:N0} éléments, maximum {maxCount:N0}).");
            var res = new double[count * comps];
            if (!a.TryGetProperty("bufferView", out var bvIdx)) return res;   // sans vue : zéros, d'après la spécification
            var view = views[bvIdx.GetInt32()];
            var buf = GetBuffer(view.GetProperty("buffer").GetInt32());
            long vOff = view.TryGetProperty("byteOffset", out var vo) ? vo.GetInt64() : 0, vLen = view.GetProperty("byteLength").GetInt64();
            long aOff = a.TryGetProperty("byteOffset", out var ao) ? ao.GetInt64() : 0;
            int size = CompSize(ct), elem = size * comps;
            long stride = view.TryGetProperty("byteStride", out var st) && st.GetInt64() > 0 ? st.GetInt64() : elem;
            if (stride < elem) throw new InvalidDataException("glTF : byteStride inférieur à la taille d'un élément.");
            long start = vOff + aOff;
            if (vOff < 0 || aOff < 0 || vOff + vLen > buf.Length) throw new InvalidDataException("glTF : vue de tampon hors du tampon.");
            if (count > 0 && (start + (count - 1) * stride + elem > vOff + vLen)) throw new InvalidDataException("glTF : accesseur hors de sa vue de tampon.");
            for (long i = 0; i < count; i++)
                for (int c = 0; c < comps; c++)
                {
                    var sp = buf.AsSpan((int)(start + i * stride + c * size), size);
                    double v = ct switch
                    {
                        5120 => norm ? Math.Max((sbyte)sp[0] / 127.0, -1) : (sbyte)sp[0],
                        5121 => norm ? sp[0] / 255.0 : sp[0],
                        5122 => norm ? Math.Max(BinaryPrimitives.ReadInt16LittleEndian(sp) / 32767.0, -1) : BinaryPrimitives.ReadInt16LittleEndian(sp),
                        5123 => norm ? BinaryPrimitives.ReadUInt16LittleEndian(sp) / 65535.0 : BinaryPrimitives.ReadUInt16LittleEndian(sp),
                        5125 => BinaryPrimitives.ReadUInt32LittleEndian(sp),
                        _ => BinaryPrimitives.ReadSingleLittleEndian(sp)
                    };
                    res[i * comps + c] = v;
                }
            return res;
        }

        // ---- primitives de chaque maillage ----
        var materials = root.TryGetProperty("materials", out var mj) ? mj.EnumerateArray().ToList() : new List<JsonElement>();
        var meshes = root.TryGetProperty("meshes", out var msj) ? msj.EnumerateArray().ToList() : new List<JsonElement>();
        if (meshes.Count == 0) throw new InvalidDataException("glTF sans maillage.");
        var primCache = new Dictionary<int, List<Prim>>(); int ignoredModes = 0;

        // Attributs lus une seule fois par accesseur : des primitives qui référencent le même accesseur partagent le même tableau (même référence),
        // ce qu'exploite l'assemblage pour ne pas recopier leurs sommets. Sans cela, un GLB à N parties sur un tampon commun donnait N fois les sommets.
        var attributeCache = new Dictionary<int, (float[] Data, int Components, bool AllFinite)>();
        (float[] Data, int Components, bool AllFinite) Attribute(int accessor)
        {
            if (attributeCache.TryGetValue(accessor, out var cached)) return cached;
            var data = ReadAccessor(accessor, MeshLimits.MaxVertices, out int components);
            var floats = Array.ConvertAll(data, d => (float)d);
            return attributeCache[accessor] = (floats, components, floats.All(float.IsFinite));
        }

        // Influences d'os (JOINTS_0 + WEIGHTS_0), lues une fois par couple d'accesseurs : les primitives qui les partagent partagent les tableaux.
        // Un défaut n'est jamais une exception : il est rendu en texte, et la décision de lire ou non la peau se prend plus bas, pour tout le fichier.
        var influenceCache = new Dictionary<(int Joints, int Weights), (ushort[]? Joints, float[]? Weights, string? Problem)>();
        (ushort[]? Joints, float[]? Weights, string? Problem) Influences(int jointAccessor, int weightAccessor, int vertexCount)
        {
            if (influenceCache.TryGetValue((jointAccessor, weightAccessor), out var cached)) return cached;
            (ushort[]?, float[]?, string?) Refuse(string why) => influenceCache[(jointAccessor, weightAccessor)] = (null, null, why);
            if (jointAccessor < 0 || jointAccessor >= accs.Count || weightAccessor < 0 || weightAccessor >= accs.Count) return Refuse("accesseur d'influences inexistant");
            int jointType = accs[jointAccessor].GetProperty("componentType").GetInt32(), weightType = accs[weightAccessor].GetProperty("componentType").GetInt32();
            bool weightsNormalized = accs[weightAccessor].TryGetProperty("normalized", out var normalizedElement) && normalizedElement.ValueKind == JsonValueKind.True;
            if (jointType is not (5121 or 5123)) return Refuse("JOINTS_0 doit être en entiers non signés sur 8 ou 16 bits");
            if (!(weightType == 5126 || (weightType is 5121 or 5123 && weightsNormalized))) return Refuse("WEIGHTS_0 doit être en flottants ou en entiers normalisés");
            var jointData = Attribute(jointAccessor); var weightData = Attribute(weightAccessor);
            if (jointData.Components != 4 || weightData.Components != 4 || jointData.Data.Length != vertexCount * 4L || weightData.Data.Length != vertexCount * 4L)
                return Refuse("JOINTS_0 et WEIGHTS_0 doivent être de type VEC4, un élément par sommet");
            if (!weightData.AllFinite || weightData.Data.Any(weight => weight < 0)) return Refuse("poids d'os négatif ou non fini");
            var joints = new ushort[jointData.Data.Length];
            for (int i = 0; i < joints.Length; i++) joints[i] = (ushort)jointData.Data[i];
            return influenceCache[(jointAccessor, weightAccessor)] = (joints, weightData.Data, null);
        }

        List<Prim> GetPrims(int mi)
        {
            if (primCache.TryGetValue(mi, out var cached)) return cached;
            if (mi < 0 || mi >= meshes.Count) throw new InvalidDataException($"glTF : maillage {mi} inexistant.");
            var mesh = meshes[mi]; var list = new List<Prim>();
            string baseName = mesh.TryGetProperty("name", out var nm) && nm.GetString() is { Length: > 0 } s ? s : $"Maillage {mi}";
            var prims = mesh.GetProperty("primitives").EnumerateArray().ToList();
            for (int pi = 0; pi < prims.Count; pi++)
            {
                var p = prims[pi];
                if (p.TryGetProperty("extensions", out var pe) && pe.TryGetProperty("KHR_draco_mesh_compression", out _)) throw new NotSupportedException("Ce modèle utilise la compression Draco, non prise en charge.");
                int mode = p.TryGetProperty("mode", out var mo) ? mo.GetInt32() : 4;
                if (mode is not (4 or 5 or 6)) { ignoredModes++; continue; }   // points, lignes
                var attrs = p.GetProperty("attributes");
                var position = Attribute(attrs.GetProperty("POSITION").GetInt32());
                if (position.Components != 3) throw new InvalidDataException("glTF : POSITION doit être de type VEC3.");
                float[] pos = position.Data;
                float[]? nor = null;
                if (attrs.TryGetProperty("NORMAL", out var nEl)) { var normal = Attribute(nEl.GetInt32()); if (normal.Components == 3 && normal.Data.Length == pos.Length) nor = normal.Data; }
                int vc = pos.Length / 3;
                // Coordonnées de texture : TEXCOORD_0 à 7, 2 composantes par sommet. Un jeu mal formé (autre type, autre longueur, valeur non finie) est ignoré.
                var uvSets = new Dictionary<int, float[]>();
                foreach (var attribute in attrs.EnumerateObject())
                {
                    if (!attribute.Name.StartsWith("TEXCOORD_", StringComparison.Ordinal) || !int.TryParse(attribute.Name.AsSpan(9), out int set) || set < 0 || set >= MeshLimits.MaxTexCoordSets) continue;
                    var uvData = Attribute(attribute.Value.GetInt32());
                    if (uvData.Components == 2 && uvData.Data.Length == vc * 2L && uvData.AllFinite) uvSets[set] = uvData.Data;
                }
                ushort[]? joints = null; float[]? weights = null; string? skinProblem = null;
                bool hasJoints = attrs.TryGetProperty("JOINTS_0", out var jointElement), hasWeights = attrs.TryGetProperty("WEIGHTS_0", out var weightElement);
                if (hasJoints && hasWeights) (joints, weights, skinProblem) = Influences(jointElement.GetInt32(), weightElement.GetInt32(), vc);
                else if (hasJoints || hasWeights) skinProblem = "JOINTS_0 sans WEIGHTS_0, ou l'inverse";
                int materialIndex = p.TryGetProperty("material", out var materialElement) && materialElement.ValueKind == JsonValueKind.Number
                    && materialElement.GetInt32() is var candidate && candidate >= 0 && candidate < materials.Count ? candidate : -1;
                int[] raw;
                if (p.TryGetProperty("indices", out var iEl)) { var id = ReadAccessor(iEl.GetInt32(), 3 * MeshLimits.MaxTriangles, out _); raw = new int[id.Length]; for (int k = 0; k < id.Length; k++) raw[k] = id[k] > int.MaxValue ? -1 : (int)id[k]; }
                else { raw = new int[vc]; for (int k = 0; k < vc; k++) raw[k] = k; }
                foreach (var ix in raw) if ((uint)ix >= (uint)vc) throw new InvalidDataException($"glTF : indice de sommet hors limites ({ix}, {vc} sommets).");
                var tri = mode == 4 ? raw.Take(raw.Length / 3 * 3).ToArray() : ToTriangles(raw, mode == 5);
                if (tri.Length == 0) continue;
                uint? rgb = null;
                if (p.TryGetProperty("material", out var matEl) && matEl.GetInt32() is var mIdx && mIdx >= 0 && mIdx < materials.Count
                    && materials[mIdx].TryGetProperty("pbrMetallicRoughness", out var pbr) && pbr.TryGetProperty("baseColorFactor", out var bc) && bc.GetArrayLength() >= 3)
                {
                    uint C(int i) { double v = Math.Clamp(bc[i].GetDouble(), 0, 1); v = v <= 0.0031308 ? 12.92 * v : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055; return (uint)Math.Round(Math.Clamp(v, 0, 1) * 255); }
                    rgb = (C(0) << 16) | (C(1) << 8) | C(2);
                }
                list.Add(new Prim { Name = prims.Count > 1 ? $"{baseName}.{pi}" : baseName, Pos = pos, Nor = nor, Idx = tri, Rgb = rgb, Uv = uvSets, Material = materialIndex, Joints = joints, Weights = weights, SkinProblem = skinProblem });
            }
            return primCache[mi] = list;
        }

        // ---- nœuds : instances (maillage, matrice monde) ----
        var nodes = root.TryGetProperty("nodes", out var nj) ? nj.EnumerateArray().ToList() : new List<JsonElement>();
        var instances = new List<(int Mesh, double[] M, int Skin)>();
        void Visit(int ni, double[] parent, int depth)
        {
            if (depth > MaxDepth) throw new InvalidDataException("glTF : hiérarchie de nœuds trop profonde (ou cyclique).");
            if (ni < 0 || ni >= nodes.Count) throw new InvalidDataException($"glTF : nœud {ni} inexistant.");
            var n = nodes[ni]; var m = Mul(parent, LocalMatrix(n));
            if (n.TryGetProperty("mesh", out var me)) { if (instances.Count >= MaxInstances) throw new NotSupportedException("glTF : trop d'instances de maillage."); instances.Add((me.GetInt32(), m, n.TryGetProperty("skin", out var skinElement) && skinElement.ValueKind == JsonValueKind.Number ? skinElement.GetInt32() : -1)); }
            if (n.TryGetProperty("children", out var ch)) foreach (var c in ch.EnumerateArray()) Visit(c.GetInt32(), m, depth + 1);
        }
        var ident = Identity();
        if (nodes.Count == 0) for (int i = 0; i < meshes.Count; i++) instances.Add((i, ident, -1));
        else
        {
            var rootNodes = new List<int>();
            if (root.TryGetProperty("scenes", out var sc) && sc.GetArrayLength() > 0)
            {
                int si = root.TryGetProperty("scene", out var s0) ? s0.GetInt32() : 0;
                if (si < 0 || si >= sc.GetArrayLength()) throw new InvalidDataException("glTF : scène par défaut inexistante.");
                if (sc[si].TryGetProperty("nodes", out var sn)) foreach (var e in sn.EnumerateArray()) rootNodes.Add(e.GetInt32());
            }
            else
            {
                var children = new HashSet<int>();
                foreach (var n in nodes) if (n.TryGetProperty("children", out var ch)) foreach (var c in ch.EnumerateArray()) children.Add(c.GetInt32());
                for (int i = 0; i < nodes.Count; i++) if (!children.Contains(i)) rootNodes.Add(i);
            }
            foreach (var r in rootNodes) Visit(r, ident, 0);
        }
        if (instances.Count == 0) throw new InvalidDataException("glTF : aucun nœud ne référence de maillage.");

        // ---- peau : un seul squelette, lu seulement si tout le fichier le permet ----
        // Sinon le modèle se lit comme avant (géométrie seule) et la raison va dans la note : jamais de peau à moitié juste.
        var skinsJson = root.TryGetProperty("skins", out var skinsElement) && skinsElement.ValueKind == JsonValueKind.Array ? skinsElement.EnumerateArray().ToList() : new List<JsonElement>();
        var parentOfNode = new int[nodes.Count]; Array.Fill(parentOfNode, -1);
        for (int n = 0; n < nodes.Count; n++)
            if (nodes[n].TryGetProperty("children", out var childList) && childList.ValueKind == JsonValueKind.Array)
                foreach (var child in childList.EnumerateArray()) { int c = child.GetInt32(); if (c >= 0 && c < nodes.Count && c != n && parentOfNode[c] < 0) parentOfNode[c] = n; }

        string? PlanSkin(out MeshBone[]? result, out int[]? jointNodesOut)
        {
            result = null; jointNodesOut = null;
            var skinIds = instances.Select(instance => instance.Skin).Distinct().ToList();
            if (skinIds.Contains(-1)) return "des maillages sans peau voisinent avec des maillages à peau";
            if (skinIds.Count != 1) return $"{skinIds.Count} peaux distinctes (une seule est prise en charge)";
            if (skinIds[0] >= skinsJson.Count) return $"la peau {skinIds[0]} n'existe pas";
            var skin = skinsJson[skinIds[0]];
            if (!skin.TryGetProperty("joints", out var jointList) || jointList.ValueKind != JsonValueKind.Array || jointList.GetArrayLength() == 0) return "peau sans os";
            if (jointList.GetArrayLength() > MeshLimits.MaxBones) return $"trop d'os ({jointList.GetArrayLength():N0})";
            var jointNodes = jointList.EnumerateArray().Select(e => e.GetInt32()).ToArray();
            if (jointNodes.Any(node => node < 0 || node >= nodes.Count) || jointNodes.Distinct().Count() != jointNodes.Length) return "os qui ne désignent pas des nœuds distincts";
            if (!skin.TryGetProperty("inverseBindMatrices", out var inverseBindElement)) return "matrices de repos inverses absentes";
            var inverseBind = ReadAccessor(inverseBindElement.GetInt32(), jointNodes.Length, out int inverseBindComponents);
            if (inverseBindComponents != 16 || inverseBind.Length != jointNodes.Length * 16L || inverseBind.Any(v => !double.IsFinite(v) || Math.Abs(v) > float.MaxValue))
                return "matrices de repos inverses invalides (une MAT4 finie par os)";
            foreach (var instance in instances)
                foreach (var prim in GetPrims(instance.Mesh))
                {
                    if (prim.SkinProblem != null) return prim.SkinProblem;
                    if (prim.Joints == null || prim.Weights == null) return "une primitive sans JOINTS_0 ni WEIGHTS_0";
                    for (int k = 0; k < prim.Joints.Length; k++)
                        if (prim.Joints[k] >= jointNodes.Length && prim.Weights[k] > 0) return "un poids sur un os absent de la liste de la peau";
                }
            var boneOfNode = new Dictionary<int, int>();
            for (int i = 0; i < jointNodes.Length; i++) boneOfNode[jointNodes[i]] = i;
            var list = new MeshBone[jointNodes.Length];
            for (int i = 0; i < jointNodes.Length; i++)
            {
                int parent = -1, cursor = parentOfNode[jointNodes[i]];
                for (int guard = 0; cursor >= 0 && guard <= MaxDepth; guard++)         // l'os parent est l'ancêtre le plus proche qui est lui-même un os (au plus MaxDepth nœuds plus haut)
                {
                    if (boneOfNode.TryGetValue(cursor, out int found)) { parent = found; break; }
                    cursor = parentOfNode[cursor];
                }
                string name = nodes[jointNodes[i]].TryGetProperty("name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String && nameElement.GetString() is { Length: > 0 } text ? text : $"Os {i}";
                list[i] = new MeshBone(name, parent, Array.ConvertAll(inverseBind[(i * 16)..(i * 16 + 16)], v => (float)v));
            }
            var state = new byte[list.Length];                                       // 0 : à voir, 1 : sur le chemin en cours, 2 : sans cycle ; chaque os n'est vu qu'une fois
            for (int i = 0; i < list.Length; i++)
            {
                int c = i;
                while (c >= 0 && state[c] == 0) { state[c] = 1; c = list[c].Parent; }
                if (c >= 0 && state[c] == 1) return "hiérarchie d'os cyclique";
                for (int d = i; d >= 0 && state[d] == 1; d = list[d].Parent) state[d] = 2;
            }
            result = list; jointNodesOut = jointNodes;
            return null;
        }

        // matrice monde d'un nœud, mémorisée : chaque nœud n'est calculé qu'une fois, même pour des dizaines de milliers d'os en chaîne
        var worldMemo = new double[]?[nodes.Count]; var worldDone = new bool[nodes.Count];
        double[]? WorldOf(int node)
        {
            var chain = new List<int>();
            int cursor = node;
            while (cursor >= 0 && !worldDone[cursor] && chain.Count <= MaxDepth) { chain.Add(cursor); cursor = parentOfNode[cursor]; }
            if (cursor >= 0 && !worldDone[cursor]) return null;                    // trop profond ou cyclique
            var matrix = cursor >= 0 ? worldMemo[cursor] : Identity();
            if (matrix == null) return null;
            for (int i = chain.Count - 1; i >= 0; i--) { matrix = Mul(matrix, LocalMatrix(nodes[chain[i]])); worldMemo[chain[i]] = matrix; worldDone[chain[i]] = true; }
            return matrix;
        }

        string? skinNote = null, poseNote = null; MeshBone[]? bones = null;
        if (instances.Any(instance => instance.Skin >= 0))
        {
            skinNote = PlanSkin(out bones, out var skinJointNodes);
            if (bones != null)
            {
                // pose du fichier (nœuds d'os) et pose de repos de la peau (matrices inverses) : si elles diffèrent, la géométrie est lue en pose de repos
                bool differs = false;
                for (int i = 0; i < bones.Length && !differs; i++)
                {
                    var world = WorldOf(skinJointNodes![i]);
                    if (world == null) continue;
                    var product = Mul(world, bones[i].InverseBind.Select(v => (double)v).ToArray());
                    double scale = Math.Max(1, Math.Max(Math.Abs(world[12]), Math.Max(Math.Abs(world[13]), Math.Abs(world[14]))));
                    var identityMatrix = Identity();
                    for (int k = 0; k < 16; k++) if (Math.Abs(product[k] - identityMatrix[k]) > 1e-3 * scale) { differs = true; break; }
                }
                if (differs) poseNote = "La pose du fichier diffère de la pose de repos de sa peau : la géométrie est lue en pose de repos.";
            }
        }
        bool skinned = bones != null;

        // ---- assemblage ----
        var pos2 = new List<float>(); var nor2 = new List<float>(); var idx2 = new List<int>(); var parts = new List<MeshPart>();
        bool allNormals = true; long triTotal = 0;
        // Un jeu de coordonnées de texture existe pour tout le maillage dès qu'une primitive en a un ; les sommets des primitives qui n'en ont pas reçoivent (0, 0).
        var usedUv = new SortedSet<int>(instances.SelectMany(instance => GetPrims(instance.Mesh)).SelectMany(prim => prim.Uv.Keys));
        var uvLists = usedUv.ToDictionary(set => set, _ => new List<float>());
        MeshMaterial[]? meshMaterials = materials.Count > 0 && materials.Count <= MeshLimits.MaxMaterials ? materials.Select(ToMeshMaterial).ToArray() : null;
        var jointList2 = new List<ushort>(); var weightList2 = new List<float>();
        foreach (var (mi, instanceMatrix, _) in instances)
        {
            // spécification glTF : le nœud d'un maillage à peau n'a pas de transformation propre, seuls les os en ont
            var m = skinned ? ident : instanceMatrix;
            // Sommets déjà ajoutés pour CETTE instance, par tableau de positions (comparé par référence) : une primitive qui réutilise les mêmes positions,
            // normales et UV (accesseurs partagés, cas des GLB à nombreuses parties sur un tampon commun) reprend ces sommets au lieu de les recopier.
            var emitted = new Dictionary<float[], (float[]? Nor, float[]?[] Uv, ushort[]? Joints, float[]? Weights, int Base)>(ReferenceEqualityComparer.Instance);
            foreach (var pr in GetPrims(mi))
            {
                triTotal += pr.Idx.Length / 3;
                if (triTotal > MeshLimits.MaxTriangles) throw new NotSupportedException("glTF : le modèle dépasse les limites de taille.");
                var uvKey = usedUv.Select(set => pr.Uv.TryGetValue(set, out var uvValues) ? uvValues : null).ToArray();
                if (pr.Nor == null) allNormals = false;
                int baseV;
                if (emitted.TryGetValue(pr.Pos, out var earlier) && ReferenceEquals(earlier.Nor, pr.Nor) && uvKey.Zip(earlier.Uv).All(pair => ReferenceEquals(pair.First, pair.Second)) && ReferenceEquals(earlier.Joints, pr.Joints) && ReferenceEquals(earlier.Weights, pr.Weights))
                    baseV = earlier.Base;
                else
                {
                    if ((pos2.Count + pr.Pos.Length) / 3 > MeshLimits.MaxVertices) throw new NotSupportedException("glTF : le modèle dépasse les limites de taille.");
                    baseV = pos2.Count / 3;
                    emitted.TryAdd(pr.Pos, (pr.Nor, uvKey, pr.Joints, pr.Weights, baseV));
                    var nm = NormalMatrix(m);
                    for (int i = 0; i < pr.Pos.Length; i += 3)
                    {
                        double x = pr.Pos[i], y = pr.Pos[i + 1], z = pr.Pos[i + 2];
                        pos2.Add((float)(m[0] * x + m[4] * y + m[8] * z + m[12])); pos2.Add((float)(m[1] * x + m[5] * y + m[9] * z + m[13])); pos2.Add((float)(m[2] * x + m[6] * y + m[10] * z + m[14]));
                        if (pr.Nor != null)
                        {
                            double nx = pr.Nor[i], ny = pr.Nor[i + 1], nz = pr.Nor[i + 2];
                            double ox = nm[0] * nx + nm[3] * ny + nm[6] * nz, oy = nm[1] * nx + nm[4] * ny + nm[7] * nz, oz = nm[2] * nx + nm[5] * ny + nm[8] * nz, l = Math.Sqrt(ox * ox + oy * oy + oz * oz);
                            if (l > 1e-30) { ox /= l; oy /= l; oz /= l; } else { ox = 0; oy = 1; oz = 0; }
                            nor2.Add((float)ox); nor2.Add((float)oy); nor2.Add((float)oz);
                        }
                    }
                    foreach (var set in usedUv)
                        uvLists[set].AddRange(pr.Uv.TryGetValue(set, out var uvValues) ? uvValues : new float[pr.Pos.Length / 3 * 2]);
                    if (skinned)
                    {
                        foreach (var joint in pr.Joints!) jointList2.Add(joint < bones!.Length ? joint : (ushort)0);      // une place inutilisée (poids nul) peut citer n'importe quel indice
                        weightList2.AddRange(pr.Weights!);
                    }
                }
                double det = Det3(m);
                int start = idx2.Count;
                for (int t = 0; t < pr.Idx.Length; t += 3)
                {
                    if (det < 0) { idx2.Add(baseV + pr.Idx[t]); idx2.Add(baseV + pr.Idx[t + 2]); idx2.Add(baseV + pr.Idx[t + 1]); }   // échelle négative : miroir, on rétablit l'orientation des faces
                    else { idx2.Add(baseV + pr.Idx[t]); idx2.Add(baseV + pr.Idx[t + 1]); idx2.Add(baseV + pr.Idx[t + 2]); }
                }
                parts.Add(new MeshPart(pr.Name, start, idx2.Count - start, pr.Rgb, meshMaterials != null && pr.Material >= 0 ? pr.Material : null));
            }
        }
        if (idx2.Count == 0) throw new InvalidDataException("glTF : aucun triangle (seulement des points ou des lignes ?).");
        var mesh2 = new MeshData(pos2.ToArray(), idx2.ToArray(), allNormals ? nor2.ToArray() : null, parts.Count > MaxParts ? null : parts,
            texCoords: usedUv.Select(set => uvLists[set].ToArray()).ToArray(), materials: meshMaterials,
            boneIndices: skinned ? jointList2.ToArray() : null, boneWeights: skinned ? weightList2.ToArray() : null, skeleton: skinned ? bones : null);
        var notes = new List<string>();
        if (ignoredModes > 0) notes.Add($"{ignoredModes} primitive(s) de points ou de lignes ignorée(s).");
        if (skinNote != null) notes.Add($"Peau non lue : {skinNote}.");
        if (poseNote != null) notes.Add(poseNote);
        string note = string.Join(" ", notes);
        return new ParseResult(mesh2, glb ? "glTF binaire (GLB)" : "glTF (JSON)", ZUp: false, note.Length > 0 ? note : null, DetectUnread(root, skinned));
    }

    /// <summary>Matériau glTF -> MeshMaterial : nom, couleur de base (sRGB 0xRRGGBB), opacité (4e composante de baseColorFactor) et double face. Les textures ne sont pas lues.</summary>
    private static MeshMaterial ToMeshMaterial(JsonElement material, int index)
    {
        string name = material.TryGetProperty("name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String && nameElement.GetString() is { Length: > 0 } text ? text : $"Matériau {index}";
        uint? rgb = null;
        float alpha = 1f;
        if (material.TryGetProperty("pbrMetallicRoughness", out var pbr) && pbr.TryGetProperty("baseColorFactor", out var factor)
            && factor.ValueKind == JsonValueKind.Array && factor.GetArrayLength() >= 3 && factor.EnumerateArray().Take(3).All(e => e.ValueKind == JsonValueKind.Number))
        {
            uint Channel(int i) { double v = Math.Clamp(factor[i].GetDouble(), 0, 1); v = v <= 0.0031308 ? 12.92 * v : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055; return (uint)Math.Round(Math.Clamp(v, 0, 1) * 255); }
            rgb = (Channel(0) << 16) | (Channel(1) << 8) | Channel(2);
            if (factor.GetArrayLength() >= 4 && factor[3].ValueKind == JsonValueKind.Number && double.IsFinite(factor[3].GetDouble())) alpha = (float)Math.Clamp(factor[3].GetDouble(), 0, 1);
        }
        return new MeshMaterial(name, rgb, alpha, material.TryGetProperty("doubleSided", out var doubleSided) && doubleSided.ValueKind == JsonValueKind.True);
    }

    /// <summary>Éléments que le fichier contient et que ce lecteur ignore (fiche M-3) : repérés par la seule présence des clés glTF.</summary>
    private static string? DetectUnread(JsonElement root, bool skinRead)
    {
        static bool NonEmpty(JsonElement element, string key) =>
            element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Array && value.GetArrayLength() > 0;

        bool tangents = false, colors = false, joints = false, morph = false, extraInfluences = false;
        if (root.TryGetProperty("meshes", out var meshes) && meshes.ValueKind == JsonValueKind.Array)
            foreach (var mesh in meshes.EnumerateArray())
            {
                if (!mesh.TryGetProperty("primitives", out var primitives) || primitives.ValueKind != JsonValueKind.Array) continue;
                foreach (var primitive in primitives.EnumerateArray())
                {
                    if (primitive.TryGetProperty("attributes", out var attributes) && attributes.ValueKind == JsonValueKind.Object)
                        foreach (var attribute in attributes.EnumerateObject())
                        {
                            string name = attribute.Name;
                            if (name == "TANGENT") tangents = true;
                            else if (name.StartsWith("COLOR_", StringComparison.Ordinal)) colors = true;
                            else if (name.StartsWith("JOINTS_", StringComparison.Ordinal) || name.StartsWith("WEIGHTS_", StringComparison.Ordinal)) { joints = true; if (name is not ("JOINTS_0" or "WEIGHTS_0")) extraInfluences = true; }
                        }
                    if (NonEmpty(primitive, "targets")) morph = true;
                }
            }
        var found = new List<string>();
        if (NonEmpty(root, "textures") || NonEmpty(root, "images")) found.Add("textures");
        if (NonEmpty(root, "animations")) found.Add("animations");
        if (skinRead) { if (extraInfluences) found.Add("influences d'os au-delà de 4 par sommet"); }
        else if (NonEmpty(root, "skins") || joints) found.Add("peaux (squelette)");
        if (morph) found.Add("cibles de morphing");
        if (tangents) found.Add("tangentes");
        if (colors) found.Add("couleurs par sommet");
        return found.Count == 0 ? null : string.Join(", ", found);
    }

    private static int[] ToTriangles(int[] raw, bool strip)
    {
        if (raw.Length < 3) return Array.Empty<int>();
        var res = new List<int>((raw.Length - 2) * 3);
        for (int i = 0; i + 2 < raw.Length; i++)
        {
            if (strip) { if (i % 2 == 0) { res.Add(raw[i]); res.Add(raw[i + 1]); res.Add(raw[i + 2]); } else { res.Add(raw[i + 1]); res.Add(raw[i]); res.Add(raw[i + 2]); } }
            else { res.Add(raw[0]); res.Add(raw[i + 1]); res.Add(raw[i + 2]); }
        }
        return res.ToArray();
    }

    // ---- matrices 4×4 en colonnes (ordre glTF) ----
    private static double[] Identity() => new double[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };

    private static double[] Mul(double[] a, double[] b)
    {
        var r = new double[16];
        for (int c = 0; c < 4; c++) for (int rr = 0; rr < 4; rr++) { double s = 0; for (int k = 0; k < 4; k++) s += a[k * 4 + rr] * b[c * 4 + k]; r[c * 4 + rr] = s; }
        return r;
    }

    private static double[] LocalMatrix(JsonElement n)
    {
        if (n.TryGetProperty("matrix", out var mj))
        {
            if (mj.GetArrayLength() != 16) throw new InvalidDataException("glTF : une matrice de nœud doit avoir 16 valeurs.");
            return mj.EnumerateArray().Select(e => e.GetDouble()).ToArray();
        }
        double[] t = { 0, 0, 0 }, q = { 0, 0, 0, 1 }, s = { 1, 1, 1 };
        if (n.TryGetProperty("translation", out var tj)) t = tj.EnumerateArray().Select(e => e.GetDouble()).ToArray();
        if (n.TryGetProperty("rotation", out var rj)) q = rj.EnumerateArray().Select(e => e.GetDouble()).ToArray();
        if (n.TryGetProperty("scale", out var sj)) s = sj.EnumerateArray().Select(e => e.GetDouble()).ToArray();
        if (t.Length != 3 || q.Length != 4 || s.Length != 3) throw new InvalidDataException("glTF : translation/rotation/échelle de taille invalide.");
        double len = Math.Sqrt(q[0] * q[0] + q[1] * q[1] + q[2] * q[2] + q[3] * q[3]); if (len < 1e-12) { q = new double[] { 0, 0, 0, 1 }; len = 1; }
        double x = q[0] / len, y = q[1] / len, z = q[2] / len, w = q[3] / len;
        return new double[]
        {
            (1 - 2 * (y * y + z * z)) * s[0], (2 * (x * y + z * w)) * s[0], (2 * (x * z - y * w)) * s[0], 0,
            (2 * (x * y - z * w)) * s[1], (1 - 2 * (x * x + z * z)) * s[1], (2 * (y * z + x * w)) * s[1], 0,
            (2 * (x * z + y * w)) * s[2], (2 * (y * z - x * w)) * s[2], (1 - 2 * (x * x + y * y)) * s[2], 0,
            t[0], t[1], t[2], 1
        };
    }

    private static double Det3(double[] m) =>
        m[0] * (m[5] * m[10] - m[9] * m[6]) - m[4] * (m[1] * m[10] - m[9] * m[2]) + m[8] * (m[1] * m[6] - m[5] * m[2]);

    /// <summary>Matrice 3×3 des normales : inverse transposée de la partie linéaire (en lignes, indices 0..8 ordre colonne-majeur de la 3×3 résultante).</summary>
    private static double[] NormalMatrix(double[] m)
    {
        double det = Det3(m);
        // linéaire L (colonnes) : L = [m0 m1 m2; m4 m5 m6; m8 m9 m10] en colonnes
        if (Math.Abs(det) < 1e-18) return new[] { m[0], m[1], m[2], m[4], m[5], m[6], m[8], m[9], m[10] };   // dégénérée : à défaut, la matrice elle-même
        double a = m[0], b = m[4], c = m[8], d = m[1], e = m[5], f = m[9], g = m[2], h = m[6], i = m[10];   // lignes : [a b c; d e f; g h i]
        // inverse de la 3×3 (lignes)
        double[] inv = { (e * i - f * h) / det, (c * h - b * i) / det, (b * f - c * e) / det, (f * g - d * i) / det, (a * i - c * g) / det, (c * d - a * f) / det, (d * h - e * g) / det, (b * g - a * h) / det, (a * e - b * d) / det };
        // inverse transposée, rangée en colonnes : N[col*3+row] = (inv^T)[row][col] = inv[col][row] = inv[col*3+row] (lignes) -> même tableau
        return new[] { inv[0], inv[1], inv[2], inv[3], inv[4], inv[5], inv[6], inv[7], inv[8] };
    }

    // ================= écriture GLB =================

    /// <summary>Un attribut par sommet rangé dans le tampon : des flottants, ou (JOINTS_0) des entiers sur 16 bits.</summary>
    private sealed record Section(string Attribute, string Type, float[]? Floats = null, ushort[]? Shorts = null)
    {
        public int ComponentType => Floats != null ? 5126 : 5123;
        public long Bytes => Floats != null ? Floats.Length * 4L : Shorts!.Length * 2L;
    }

    /// <summary>
    /// Écrit le maillage en GLB : positions, normales, jeux de coordonnées de texture (TEXCOORD_n), tangentes, parties (une primitive chacune),
    /// matériaux (MeshMaterial : couleur, opacité, double face ; sinon une couleur par couleur de partie distincte) et, quand le maillage a un
    /// squelette avec ses indices et ses poids d'os, la peau : JOINTS_0 et WEIGHTS_0, un nœud par os (transformation déduite des matrices de repos
    /// inverses), une armature racine commune et les matrices de repos inverses. Pas encore écrits : images de texture et animations.
    /// Pour un maillage sans UV, tangente, matériau ni peau, le fichier est inchangé.
    /// </summary>
    public static void WriteGlb(MeshData m, Stream dst)
    {
        // glTF exige NORMAL quand TANGENT est présent (le validateur Khronos avertit sinon) : les normales lisses sont calculées au besoin.
        if (m.Tangents != null && m.Normals == null) m = m.WithNormals();
        // Une peau suppose un squelette ET des influences : des influences sans os, ou des os sans influences, n'ont rien à lier.
        (ushort[] Joints, float[] Weights)? influences = m.Skeleton.Count > 0 && m.BoneIndices != null && m.BoneWeights != null ? NormalizeInfluences(m.BoneIndices, m.BoneWeights) : null;
        // Attributs par sommet, dans l'ordre où ils sont rangés dans le tampon : l'accesseur i décrit la section i.
        var sections = new List<Section> { new("POSITION", "VEC3", m.Positions) };
        if (m.Normals != null) sections.Add(new("NORMAL", "VEC3", m.Normals));
        for (int set = 0; set < m.TexCoords.Count; set++) sections.Add(new($"TEXCOORD_{set}", "VEC2", m.TexCoords[set]));
        if (m.Tangents != null) sections.Add(new("TANGENT", "VEC4", m.Tangents));
        if (influences != null) { sections.Add(new("JOINTS_0", "VEC4", Shorts: influences.Value.Joints)); sections.Add(new("WEIGHTS_0", "VEC4", influences.Value.Weights)); }

        long attributeBytes = sections.Sum(section => section.Bytes), idxBytes = (long)m.Indices.Length * 4;
        long inverseBindBytes = influences != null ? m.Skeleton.Count * 64L : 0;
        long total = attributeBytes + idxBytes + inverseBindBytes;
        if (total > int.MaxValue - 1024) throw new NotSupportedException("Modèle trop volumineux pour un fichier GLB (2 Go).");
        var bin = new byte[total]; int o = 0;
        foreach (var section in sections)
        {
            if (section.Floats != null) foreach (var v in section.Floats) { BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(o), v); o += 4; }
            else foreach (var v in section.Shorts!) { BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(o), v); o += 2; }
        }
        foreach (var v in m.Indices) { BinaryPrimitives.WriteInt32LittleEndian(bin.AsSpan(o), v); o += 4; }
        if (influences != null) foreach (var bone in m.Skeleton) foreach (var v in bone.InverseBind) { BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(o), v); o += 4; }

        using var jm = new MemoryStream();
        using (var w = new Utf8JsonWriter(jm))
        {
            w.WriteStartObject();
            w.WriteStartObject("asset"); w.WriteString("version", "2.0"); w.WriteString("generator", "GTAALL-tool"); w.WriteEndObject();
            w.WriteNumber("scene", 0);
            // nœud 0 : le maillage ; avec une peau, nœud 1 : l'armature (racine commune des os), puis un nœud par os (2 + indice de l'os)
            w.WriteStartArray("scenes"); w.WriteStartObject(); w.WriteStartArray("nodes"); w.WriteNumberValue(0); if (influences != null) w.WriteNumberValue(1); w.WriteEndArray(); w.WriteEndObject(); w.WriteEndArray();
            w.WriteStartArray("nodes");
            w.WriteStartObject(); w.WriteNumber("mesh", 0); if (influences != null) w.WriteNumber("skin", 0); w.WriteEndObject();
            if (influences != null) WriteBoneNodes(w, m.Skeleton);
            w.WriteEndArray();
            if (influences != null)
            {
                int inverseBindAccessor = sections.Count + m.Parts.Count;     // après les accesseurs de sections et ceux d'indices
                w.WriteStartArray("skins"); w.WriteStartObject();
                w.WriteNumber("inverseBindMatrices", inverseBindAccessor); w.WriteNumber("skeleton", 1);
                w.WriteStartArray("joints"); for (int i = 0; i < m.Skeleton.Count; i++) w.WriteNumberValue(2 + i); w.WriteEndArray();
                w.WriteEndObject(); w.WriteEndArray();
            }

            // matériaux : ceux du maillage d'abord, puis une couleur par couleur de partie distincte pour les parties qui n'ont pas de matériau
            var colors = m.Parts.Where(p => p.MaterialIndex == null && p.Rgb.HasValue).Select(p => p.Rgb!.Value).Distinct().ToList();
            if (m.Materials.Count + colors.Count > 0)
            {
                w.WriteStartArray("materials");
                foreach (var material in m.Materials) WriteMaterial(w, material);
                foreach (var c in colors)
                {
                    w.WriteStartObject(); w.WriteStartObject("pbrMetallicRoughness");
                    w.WriteStartArray("baseColorFactor"); w.WriteNumberValue(Linear((c >> 16) & 255)); w.WriteNumberValue(Linear((c >> 8) & 255)); w.WriteNumberValue(Linear(c & 255)); w.WriteNumberValue(1.0); w.WriteEndArray();
                    w.WriteNumber("metallicFactor", 0.0); w.WriteNumber("roughnessFactor", 0.9);
                    w.WriteEndObject(); w.WriteEndObject();
                }
                w.WriteEndArray();
            }

            w.WriteStartArray("meshes"); w.WriteStartObject(); w.WriteString("name", string.IsNullOrEmpty(m.Name) ? "Maillage" : m.Name);
            w.WriteStartArray("primitives");
            for (int pi = 0; pi < m.Parts.Count; pi++)
            {
                var p = m.Parts[pi];
                w.WriteStartObject(); w.WriteStartObject("attributes");
                for (int section = 0; section < sections.Count; section++) w.WriteNumber(sections[section].Attribute, section);
                w.WriteEndObject();
                w.WriteNumber("indices", sections.Count + pi); w.WriteNumber("mode", 4);          // accesseurs : un par section, puis un d'indices par partie
                int? material = p.MaterialIndex ?? (p.Rgb.HasValue ? m.Materials.Count + colors.IndexOf(p.Rgb.Value) : null);
                if (material.HasValue) w.WriteNumber("material", material.Value);
                w.WriteEndObject();
            }
            w.WriteEndArray(); w.WriteEndObject(); w.WriteEndArray();

            w.WriteStartArray("accessors");
            for (int section = 0; section < sections.Count; section++)
            {
                w.WriteStartObject(); w.WriteNumber("bufferView", section); w.WriteNumber("componentType", sections[section].ComponentType); w.WriteNumber("count", m.VertexCount); w.WriteString("type", sections[section].Type);
                if (section == 0) { w.WriteStartArray("min"); foreach (var v in m.Min) w.WriteNumberValue(v); w.WriteEndArray(); w.WriteStartArray("max"); foreach (var v in m.Max) w.WriteNumberValue(v); w.WriteEndArray(); }
                w.WriteEndObject();
            }
            foreach (var p in m.Parts)
            {
                w.WriteStartObject(); w.WriteNumber("bufferView", sections.Count); w.WriteNumber("byteOffset", (long)p.StartIndex * 4);
                w.WriteNumber("componentType", 5125); w.WriteNumber("count", p.IndexCount); w.WriteString("type", "SCALAR"); w.WriteEndObject();
            }
            if (influences != null)
            { w.WriteStartObject(); w.WriteNumber("bufferView", sections.Count + 1); w.WriteNumber("componentType", 5126); w.WriteNumber("count", m.Skeleton.Count); w.WriteString("type", "MAT4"); w.WriteEndObject(); }
            w.WriteEndArray();

            w.WriteStartArray("bufferViews");
            long offset = 0;
            foreach (var section in sections)
            {
                long length = section.Bytes;
                w.WriteStartObject(); w.WriteNumber("buffer", 0); w.WriteNumber("byteOffset", offset); w.WriteNumber("byteLength", length); w.WriteNumber("target", 34962); w.WriteEndObject();
                offset += length;
            }
            w.WriteStartObject(); w.WriteNumber("buffer", 0); w.WriteNumber("byteOffset", attributeBytes); w.WriteNumber("byteLength", idxBytes); w.WriteNumber("target", 34963); w.WriteEndObject();
            if (influences != null)
            { w.WriteStartObject(); w.WriteNumber("buffer", 0); w.WriteNumber("byteOffset", attributeBytes + idxBytes); w.WriteNumber("byteLength", inverseBindBytes); w.WriteEndObject(); }
            w.WriteEndArray();
            w.WriteStartArray("buffers"); w.WriteStartObject(); w.WriteNumber("byteLength", total); w.WriteEndObject(); w.WriteEndArray();
            w.WriteEndObject();
        }
        var json = jm.ToArray();
        int jsonPad = (4 - json.Length % 4) % 4, binPad = (int)((4 - total % 4) % 4);
        long jsonLen = json.Length + jsonPad, binLen = total + binPad, length2 = 12 + 8 + jsonLen + 8 + binLen;
        Span<byte> h = stackalloc byte[12]; "glTF"u8.CopyTo(h); BinaryPrimitives.WriteUInt32LittleEndian(h[4..], 2); BinaryPrimitives.WriteUInt32LittleEndian(h[8..], (uint)length2); dst.Write(h);
        Span<byte> chunk = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(chunk, (uint)jsonLen); BinaryPrimitives.WriteUInt32LittleEndian(chunk[4..], 0x4E4F534A); dst.Write(chunk); dst.Write(json);
        for (int i = 0; i < jsonPad; i++) dst.WriteByte((byte)' ');
        BinaryPrimitives.WriteUInt32LittleEndian(chunk, (uint)binLen); BinaryPrimitives.WriteUInt32LittleEndian(chunk[4..], 0x004E4942); dst.Write(chunk); dst.Write(bin);
        for (int i = 0; i < binPad; i++) dst.WriteByte(0);
    }

    // ---- peau : influences valides et nœuds d'os ----

    /// <summary>
    /// Influences telles que glTF les exige : par sommet, des poids de somme 1, aucun os cité deux fois avec un poids non nul, et indice 0 pour une
    /// place inutilisée (poids nul). Les doublons sont fusionnés (leurs poids s'additionnent : même résultat de skinning), les poids renormalisés,
    /// et un sommet sans aucun poids est lié à 100 % au premier os (à la pose de repos, J0·IBM0 est l'identité : la géométrie ne bouge pas).
    /// </summary>
    internal static (ushort[] Joints, float[] Weights) NormalizeInfluences(ushort[] boneIndices, float[] boneWeights)
    {
        var joints = new ushort[boneIndices.Length]; var weights = new float[boneWeights.Length];
        Span<ushort> j = stackalloc ushort[4]; Span<double> wt = stackalloc double[4];
        for (int v = 0; v < boneIndices.Length; v += 4)
        {
            int used = 0; double sum = 0;
            for (int k = 0; k < 4; k++)
            {
                double weight = boneWeights[v + k];
                if (weight <= 0) continue;
                ushort bone = boneIndices[v + k]; int same = -1;
                for (int u = 0; u < used; u++) if (j[u] == bone) { same = u; break; }
                if (same >= 0) wt[same] += weight; else { j[used] = bone; wt[used] = weight; used++; }
                sum += weight;
            }
            if (used == 0 || !(sum > 0)) { joints[v] = 0; weights[v] = 1f; continue; }
            double rounded = 0; int largest = 0;
            for (int u = 0; u < used; u++)
            {
                joints[v + u] = j[u]; weights[v + u] = (float)(wt[u] / sum); rounded += weights[v + u];
                if (weights[v + u] > weights[v + largest]) largest = u;
            }
            weights[v + largest] += (float)(1.0 - rounded);      // le reste de l'arrondi va au plus gros poids : la somme en flottants est aussi proche de 1 que possible
        }
        return (joints, weights);
    }

    /// <summary>
    /// Nœuds de la peau : l'armature (nœud 1, racine commune de tous les os, glTF le demande pour les os d'une même peau) puis un nœud par os
    /// (nœud 2 + indice). La matrice monde d'un os au repos est l'inverse de sa matrice de repos inverse ; sa transformation locale s'en déduit par
    /// celle de son parent. Écrite en translation, rotation et échelle quand la matrice s'y décompose exactement, en matrice sinon.
    /// </summary>
    private static void WriteBoneNodes(Utf8JsonWriter w, IReadOnlyList<MeshBone> bones)
    {
        var children = new List<int>[bones.Count]; var roots = new List<int>();
        for (int i = 0; i < bones.Count; i++) children[i] = new List<int>();
        for (int i = 0; i < bones.Count; i++) { if (bones[i].Parent < 0) roots.Add(i); else children[bones[i].Parent].Add(i); }
        w.WriteStartObject(); w.WriteString("name", "Squelette");
        w.WriteStartArray("children"); foreach (int root in roots) w.WriteNumberValue(2 + root); w.WriteEndArray();
        w.WriteEndObject();
        // matrices de repos inverses (double) et mondes ; une matrice singulière n'a pas d'inverse : identité, la peau y perd sa pose mais reste valide
        var inverseBind = bones.Select(bone => bone.InverseBind.Select(v => (double)v).ToArray()).ToArray();
        var world = inverseBind.Select(ib => Invert(ib) ?? Identity()).ToArray();
        for (int i = 0; i < bones.Count; i++)
        {
            w.WriteStartObject();
            if (bones[i].Name.Length > 0) w.WriteString("name", bones[i].Name);
            if (children[i].Count > 0) { w.WriteStartArray("children"); foreach (int child in children[i]) w.WriteNumberValue(2 + child); w.WriteEndArray(); }
            int parent = bones[i].Parent;
            var parentInverse = parent < 0 ? Identity() : Invert(world[parent]) ?? Identity();
            WriteTransform(w, Mul(parentInverse, world[i]));
            w.WriteEndObject();
        }
    }

    /// <summary>
    /// Transformation locale d'un nœud : rien pour l'identité ; translation, rotation, échelle si la matrice s'y décompose (sans cisaillement) ; sinon la
    /// matrice, fidèle mais que les lecteurs qui la décomposent (glTF-Transform, three.js) ramènent à une translation, une rotation et une échelle :
    /// un cisaillement ne survit pas à ces lecteurs, c'est une limite de glTF et non de ce fichier.
    /// </summary>
    private static void WriteTransform(Utf8JsonWriter w, double[] local)
    {
        const double Tolerance = 1e-6;
        static bool IsOne(double v) => Math.Abs(v - 1) < Tolerance;
        static bool IsZero(double v) => Math.Abs(v) < Tolerance;
        var t = new[] { local[12], local[13], local[14] };
        double sx = Math.Sqrt(local[0] * local[0] + local[1] * local[1] + local[2] * local[2]);
        double sy = Math.Sqrt(local[4] * local[4] + local[5] * local[5] + local[6] * local[6]);
        double sz = Math.Sqrt(local[8] * local[8] + local[9] * local[9] + local[10] * local[10]);
        if (Det3(local) < 0) sx = -sx;                                       // miroir : porté par l'échelle en X
        bool affine = IsZero(local[3]) && IsZero(local[7]) && IsZero(local[11]) && IsOne(local[15]);
        double[]? q = null;
        if (affine && Math.Abs(sx) > 1e-9 && sy > 1e-9 && sz > 1e-9)
        {
            // colonnes de la rotation (divisées par l'échelle) : orthonormées sinon il y a cisaillement
            double[] r = { local[0] / sx, local[1] / sx, local[2] / sx, local[4] / sy, local[5] / sy, local[6] / sy, local[8] / sz, local[9] / sz, local[10] / sz };
            double d01 = r[0] * r[3] + r[1] * r[4] + r[2] * r[5], d02 = r[0] * r[6] + r[1] * r[7] + r[2] * r[8], d12 = r[3] * r[6] + r[4] * r[7] + r[5] * r[8];
            if (Math.Abs(d01) < 1e-5 && Math.Abs(d02) < 1e-5 && Math.Abs(d12) < 1e-5)
            {
                double r00 = r[0], r10 = r[1], r20 = r[2], r01 = r[3], r11 = r[4], r21 = r[5], r02 = r[6], r12 = r[7], r22 = r[8];
                double x, y, z, qw, trace = r00 + r11 + r22;
                if (trace > 0) { double sc = 0.5 / Math.Sqrt(trace + 1); qw = 0.25 / sc; x = (r21 - r12) * sc; y = (r02 - r20) * sc; z = (r10 - r01) * sc; }
                else if (r00 > r11 && r00 > r22) { double sc = 2 * Math.Sqrt(1 + r00 - r11 - r22); qw = (r21 - r12) / sc; x = 0.25 * sc; y = (r01 + r10) / sc; z = (r02 + r20) / sc; }
                else if (r11 > r22) { double sc = 2 * Math.Sqrt(1 + r11 - r00 - r22); qw = (r02 - r20) / sc; x = (r01 + r10) / sc; y = 0.25 * sc; z = (r12 + r21) / sc; }
                else { double sc = 2 * Math.Sqrt(1 + r22 - r00 - r11); qw = (r10 - r01) / sc; x = (r02 + r20) / sc; y = (r12 + r21) / sc; z = 0.25 * sc; }
                double norm = Math.Sqrt(x * x + y * y + z * z + qw * qw);
                if (norm > 1e-12) { if (qw < 0) norm = -norm; q = new[] { x / norm, y / norm, z / norm, qw / norm }; }
            }
        }
        if (q != null)
        {
            // la décomposition doit redonner la matrice, à la précision d'un flottant près : sinon (cisaillement, rotation douteuse), on écrit la matrice
            var rebuilt = Compose(t, q, new[] { sx, sy, sz });
            double scale = Math.Max(1, t.Select(Math.Abs).Max());
            if (rebuilt.Zip(local).Any(pair => Math.Abs(pair.First - pair.Second) > 1e-5 * scale)) q = null;
        }
        if (q == null)
        {
            if (local.Zip(Identity()).All(pair => Math.Abs(pair.First - pair.Second) < Tolerance)) return;
            w.WriteStartArray("matrix"); foreach (var v in local) w.WriteNumberValue((float)v); w.WriteEndArray();
            return;
        }
        static float Clean(double v) => Math.Abs(v) < Tolerance ? 0f : (float)v;           // pas de bruit d'arrondi du genre -2.2e-16 dans le fichier
        if (!(IsZero(t[0]) && IsZero(t[1]) && IsZero(t[2]))) { w.WriteStartArray("translation"); foreach (var v in t) w.WriteNumberValue(Clean(v)); w.WriteEndArray(); }
        if (!(IsZero(q[0]) && IsZero(q[1]) && IsZero(q[2]))) { w.WriteStartArray("rotation"); foreach (var v in q) w.WriteNumberValue(Clean(v)); w.WriteEndArray(); }
        if (!(IsOne(sx) && IsOne(sy) && IsOne(sz))) { w.WriteStartArray("scale"); w.WriteNumberValue((float)sx); w.WriteNumberValue((float)sy); w.WriteNumberValue((float)sz); w.WriteEndArray(); }
    }

    /// <summary>Matrice (colonnes) de translation t, rotation q (x, y, z, w unitaire) et échelle s : la même formule que la lecture d'un nœud (LocalMatrix).</summary>
    private static double[] Compose(double[] t, double[] q, double[] s)
    {
        double x = q[0], y = q[1], z = q[2], w = q[3];
        return new double[]
        {
            (1 - 2 * (y * y + z * z)) * s[0], (2 * (x * y + z * w)) * s[0], (2 * (x * z - y * w)) * s[0], 0,
            (2 * (x * y - z * w)) * s[1], (1 - 2 * (x * x + z * z)) * s[1], (2 * (y * z + x * w)) * s[1], 0,
            (2 * (x * z + y * w)) * s[2], (2 * (y * z - x * w)) * s[2], (1 - 2 * (x * x + y * y)) * s[2], 0,
            t[0], t[1], t[2], 1
        };
    }

    /// <summary>Inverse d'une matrice 4×4 (colonnes) par élimination de Gauss-Jordan avec pivot partiel ; null si elle est singulière.</summary>
    private static double[]? Invert(double[] a)
    {
        var m = new double[4, 8];
        for (int r = 0; r < 4; r++) for (int c = 0; c < 4; c++) { m[r, c] = a[c * 4 + r]; m[r, 4 + c] = r == c ? 1 : 0; }
        for (int col = 0; col < 4; col++)
        {
            int pivot = col;
            for (int r = col + 1; r < 4; r++) if (Math.Abs(m[r, col]) > Math.Abs(m[pivot, col])) pivot = r;
            if (Math.Abs(m[pivot, col]) < 1e-12) return null;
            if (pivot != col) for (int c = 0; c < 8; c++) (m[col, c], m[pivot, c]) = (m[pivot, c], m[col, c]);
            double d = m[col, col];
            for (int c = 0; c < 8; c++) m[col, c] /= d;
            for (int r = 0; r < 4; r++)
            {
                if (r == col || m[r, col] == 0) continue;
                double f = m[r, col];
                for (int c = 0; c < 8; c++) m[r, c] -= f * m[col, c];
            }
        }
        var result = new double[16];
        for (int r = 0; r < 4; r++) for (int c = 0; c < 4; c++) result[c * 4 + r] = m[r, 4 + c];
        return result;
    }

    /// <summary>sRGB (0 à 255) -> valeur linéaire, comme glTF attend baseColorFactor.</summary>
    private static double Linear(uint v) { double s = v / 255.0; return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }

    private static void WriteMaterial(Utf8JsonWriter w, MeshMaterial material)
    {
        w.WriteStartObject();
        if (material.Name.Length > 0) w.WriteString("name", material.Name);
        if (material.BaseColorRgb.HasValue || material.Alpha < 1f)
        {
            uint c = material.BaseColorRgb ?? 0xFFFFFF;
            w.WriteStartObject("pbrMetallicRoughness");
            w.WriteStartArray("baseColorFactor"); w.WriteNumberValue(Linear((c >> 16) & 255)); w.WriteNumberValue(Linear((c >> 8) & 255)); w.WriteNumberValue(Linear(c & 255)); w.WriteNumberValue((double)material.Alpha); w.WriteEndArray();
            w.WriteNumber("metallicFactor", 0.0); w.WriteNumber("roughnessFactor", 0.9);
            w.WriteEndObject();
        }
        if (material.Alpha < 1f) w.WriteString("alphaMode", "BLEND");
        if (material.DoubleSided) w.WriteBoolean("doubleSided", true);
        w.WriteEndObject();
    }
}
