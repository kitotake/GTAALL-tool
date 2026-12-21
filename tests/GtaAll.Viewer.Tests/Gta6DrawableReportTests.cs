using GtaAll.Core.Media;
using GtaAll.Core.Resources;
using GtaAll.Models;
using static T;

/// <summary>
/// Corrections du décodeur de drawables GTA VI (fiche M-10) : triangles retournés d'après les normales, triangles dégénérés ignorés, permutation
/// d'axes des positions quantifiées. Elles ne doivent jamais être faites en silence : la remarque du panneau de propriétés les compte.
/// </summary>
static class Gta6DrawableReportTests
{
    sealed class FixedSource(RageResourcePages pages) : IRageResourcePageSource
    {
        public RageResourcePages ReadPages(CancellationToken ct) => pages;
        public void ReleasePages() { }
    }

    static string Remark(RageResourcePages pages)
    {
        var item = new ResourceItem("test.rageobj.bin", "test.rageobj.bin", false) { Tag = new FixedSource(pages) };
        var content = (ModelContent)new ModelHandler().Preview(new PreviewRequest(item, Stream.Null, default));
        return content.Properties.Single(p => p.Name == "Remarque").Value;
    }

    const string Original = "Aperçu statique : géométries repérées via les enregistrements documentés; ordre, transformations et LOD du drawable non reconstitués. Textures, matériaux, skinning et animations non décodés.";

    public static void Run()
    {
        var floating = Remark(Rpf9ModelTests.SyntheticDrawable());
        Check(floating.StartsWith(Original) && floating.Contains("0 triangle(s) sur 1 retourné(s) d'après les normales décodées") && floating.Contains("1 triangle(s) dégénéré(s) ignoré(s)")
              && floating.Contains("1 géométrie(s) sans normales décodées, ordre des triangles d'origine conservé") && !floating.Contains("mode d'axes"),
            "GTA VI remarque : positions flottantes -> la phrase d'origine, le triangle dégénéré ignoré et l'absence de normales sont comptés, aucun mode d'axes");

        for (uint axis = 0; axis <= 2; axis++)
        {
            var quantized = Remark(Rpf9ModelTests.SyntheticDrawable(quantized: true, axisMode: axis));
            Check(quantized.StartsWith(Original) && quantized.Contains($"composantes permutées selon le mode d'axes {axis} (2 : a b c, 1 : b c a, 0 : c b a)")
                  && quantized.Contains("0 triangle(s) sur 1 retourné(s)") && !quantized.Contains("sans normales"),
                $"GTA VI remarque : positions quantifiées -> le mode d'axes {axis} lu dans la ressource est annoncé, normales décodées");
        }

        var reversed = Remark(Rpf9ModelTests.SyntheticDrawable(quantized: true, reverseWinding: true));
        Check(reversed.Contains("1 triangle(s) sur 1 retourné(s) d'après les normales décodées"), "GTA VI remarque : un triangle retourné d'après les normales est compté (winding inversé)");
        Check(reversed.EndsWith("."), "GTA VI remarque : la remarque se termine proprement");

        // la lecture elle-même n'a pas changé : mêmes résultats que les tests du décodeur, la remarque s'ajoute seulement
        var mesh = ModelFormats.ReadRageResource(Rpf9ModelTests.SyntheticDrawable(quantized: true, reverseWinding: true)).Mesh;
        Check(mesh.TriangleCount == 1 && mesh.HasNormals, "GTA VI remarque : le maillage décodé est inchangé");
    }
}
