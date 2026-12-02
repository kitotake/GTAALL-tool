// Tables de la couche « blocs » BC1 de BCPack : fenêtre d'endpoints préréglée (256 emplacements) et codebook d'indices (256 entrées de 2×2 codes).
// Format JSON compatible avec bcpack-rs/data/bc1_window.json et bc1_quad_table.json (bcpack-rs, Ahmet Dedeler, MIT OR Apache-2.0), pour qu'une version
// plus récente de ces fichiers puisse être utilisée sans recompiler (variable GTAALL_BCPACK_TABLES_DIR ou BcPackBc1Tables.FromDirectory).
using System.Text.Json;

namespace GtaAll.Textures.Decoding.BcPack;

/// <summary>Jeu de tables BC1 (fenêtre d'endpoints, indicateurs d'emplacements ajustés, codebook d'indices).</summary>
public sealed class BcPackBc1Tables
{
    private static readonly int[] Widths = { 5, 6, 5, 5, 6, 5 };

    /// <summary>256 × (R0, G0, B0, R1, G1, B1).</summary>
    public byte[] Window { get; }

    /// <summary>256 indicateurs : 1 si l'emplacement est connu, 0 sinon (un bloc qui en dépend est refusé).</summary>
    public byte[] Fitted { get; }

    /// <summary>256 × (TL, TR, BL, BR) codes de 2 bits.</summary>
    public byte[] Quads { get; }

    /// <summary>Provenance lisible (« intégrées », chemin du dossier…).</summary>
    public string Source { get; }

    /// <summary>Nombre d'emplacements de fenêtre connus (sur 256).</summary>
    public int FittedCount => Fitted.Count(f => f != 0);

    internal BcPackBc1Tables(byte[] window, byte[] fitted, byte[] quads, string source)
    {
        Window = window; Fitted = fitted; Quads = quads; Source = source;
    }

    /// <summary>Tables livrées avec l'application (générées par tools/gen_bcpack_tables.py).</summary>
    public static BcPackBc1Tables BuiltIn { get; } =
        new(BcPackTables.Bc1Window, BcPackTables.Bc1WindowFitted, BcPackTables.Bc1Quads, "intégrées");

    /// <summary>
    /// Lit les deux fichiers JSON de bcpack-rs. Fenêtre : tableau (ou objet « slots ») de 256 éléments, chacun null (inconnu), un tableau de 6 entiers
    /// ou un objet avec « value ». Codebook : tableau (ou objet « entries ») de 256 éléments, chacun un tableau de 4 codes ou un objet « sym » + « codes ».
    /// Lève <see cref="BcPackException"/> si les fichiers sont invalides (jamais de table à moitié chargée).
    /// </summary>
    public static BcPackBc1Tables FromJson(string windowJson, string quadJson, string source)
    {
        var window = new byte[256 * 6];
        var fitted = new byte[256];
        var quads = new byte[256 * 4];
        try
        {
            using (var wd = JsonDocument.Parse(windowJson))
            {
                var slots = Elements(wd.RootElement, "slots");
                if (slots.Count != 256) throw new BcPackException($"fenêtre : 256 emplacements attendus, {slots.Count} trouvés");
                for (int i = 0; i < 256; i++)
                {
                    var el = slots[i];
                    if (el.ValueKind == JsonValueKind.Object)
                    {
                        if (!el.TryGetProperty("value", out var v)) throw new BcPackException($"fenêtre : emplacement {i} sans « value »");
                        el = v;
                    }
                    if (el.ValueKind == JsonValueKind.Null) continue;
                    if (el.ValueKind != JsonValueKind.Array || el.GetArrayLength() != 6) throw new BcPackException($"fenêtre : emplacement {i} n'est pas un tableau de 6 valeurs");
                    for (int k = 0; k < 6; k++)
                    {
                        int val = el[k].GetInt32();
                        if (val < 0 || val >= (1 << Widths[k])) throw new BcPackException($"fenêtre : emplacement {i}, champ {k} = {val} hors de [0, {(1 << Widths[k]) - 1}]");
                        window[i * 6 + k] = (byte)val;
                    }
                    fitted[i] = 1;
                }
            }

            var seen = new HashSet<int>();
            var placed = new bool[256];
            using (var qd = JsonDocument.Parse(quadJson))
            {
                var entries = Elements(qd.RootElement, "entries");
                if (entries.Count != 256) throw new BcPackException($"codebook : 256 entrées attendues, {entries.Count} trouvées");
                for (int i = 0; i < 256; i++)
                {
                    var el = entries[i];
                    int sym = i;
                    if (el.ValueKind == JsonValueKind.Object)
                    {
                        if (!el.TryGetProperty("sym", out var sv) || !el.TryGetProperty("codes", out var cv)) throw new BcPackException($"codebook : entrée {i} sans « sym » ou « codes »");
                        sym = sv.GetInt32();
                        el = cv;
                    }
                    if (sym < 0 || sym > 255 || placed[sym]) throw new BcPackException($"codebook : symbole {sym} invalide ou en double");
                    if (el.ValueKind != JsonValueKind.Array || el.GetArrayLength() != 4) throw new BcPackException($"codebook : symbole {sym} n'a pas 4 codes");
                    int pattern = 0;
                    for (int k = 0; k < 4; k++)
                    {
                        int code = el[k].GetInt32();
                        if (code < 0 || code > 3) throw new BcPackException($"codebook : symbole {sym}, code {code} hors de [0, 3]");
                        quads[sym * 4 + k] = (byte)code;
                        pattern |= code << (2 * k);
                    }
                    placed[sym] = true;
                    if (!seen.Add(pattern)) throw new BcPackException($"codebook : le motif du symbole {sym} existe déjà (le codebook doit être une bijection)");
                }
            }
        }
        catch (JsonException ex) { throw new BcPackException("JSON invalide : " + ex.Message); }
        catch (InvalidOperationException ex) { throw new BcPackException("valeur JSON inattendue : " + ex.Message); }
        catch (FormatException ex) { throw new BcPackException("valeur JSON inattendue : " + ex.Message); }
        return new BcPackBc1Tables(window, fitted, quads, source);
    }

    /// <summary>Charge bc1_window.json et bc1_quad_table.json depuis un dossier (par exemple le dossier « data » d'un clone de bcpack-rs).</summary>
    public static BcPackBc1Tables FromDirectory(string dir)
    {
        var w = Path.Combine(dir, "bc1_window.json");
        var q = Path.Combine(dir, "bc1_quad_table.json");
        if (!File.Exists(w) || !File.Exists(q)) throw new BcPackException($"bc1_window.json et bc1_quad_table.json attendus dans {dir}");
        return FromJson(File.ReadAllText(w), File.ReadAllText(q), dir);
    }

    private static List<JsonElement> Elements(JsonElement root, string property)
    {
        var arr = root;
        if (root.ValueKind == JsonValueKind.Object)
        {
            if (!root.TryGetProperty(property, out arr)) throw new BcPackException($"propriété « {property} » absente");
        }
        if (arr.ValueKind != JsonValueKind.Array) throw new BcPackException($"« {property} » doit être un tableau");
        return arr.EnumerateArray().ToList();
    }
}
