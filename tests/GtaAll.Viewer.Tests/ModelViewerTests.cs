using GtaAll.Core.Media;
using GtaAll.Core.Resources;
using GtaAll.Models;
using GtaAll.Presentation;
using GtaAll.Presentation.Export;
using static T;

static class ModelViewerTests
{
    static bool Near(double a, double b, double eps = 1e-9) => Math.Abs(a - b) <= eps;
    static bool Near(Vec3 a, Vec3 b, double eps = 1e-9) => Near(a.X, b.X, eps) && Near(a.Y, b.Y, eps) && Near(a.Z, b.Z, eps);

    static ModelViewerViewModel Make(string file, bool? zUp = null)
    {
        var (mesh, _, z) = ModelFormats.Read(Bytes(file), Path.GetExtension(file));
        return new ModelViewerViewModel(new ModelContent(mesh.WithNormals(), zUp ?? z, Array.Empty<PropertyEntry>()));
    }

    public static void Run()
    {
        // ---- caméra : invariants géométriques, pour toutes les combinaisons d'angles et les deux axes verticaux ----
        {
            bool dist = true, look = true, up = true, orth = true; int n = 0;
            foreach (var zUp in new[] { false, true })
            {
                var vm = Make("mesh_box.obj", zUp);
                foreach (var yaw in new[] { -170.0, -90, -35, 0, 45, 90, 179 })
                    foreach (var pitch in new[] { -80.0, -30, 0, 20, 60, 85 })
                    {
                        vm.Orbit(0, 0); // neutre
                        // on fixe les angles par la voie publique : un Orbit relatif depuis l'état courant
                        vm.Orbit((vm.Yaw - yaw) / 0.4, (pitch - vm.Pitch) / 0.4);
                        var toTarget = vm.Target - vm.CameraPosition;
                        dist &= Near(toTarget.Length, vm.Distance, 1e-7);
                        look &= Near(toTarget.Normalized(), vm.LookDirection, 1e-7) && Near(vm.LookDirection.Length, 1, 1e-9);
                        up &= Near(vm.UpDirection.Length, 1);
                        // regard·haut = −sin(inclinaison) exactement ; et |sin| ≤ sin 89° < 1 : le regard n'est jamais colinéaire au haut (pas de retournement)
                        orth &= Near(Vec3.Dot(vm.LookDirection, vm.UpDirection), -Math.Sin(vm.Pitch * Math.PI / 180), 1e-9) && Math.Abs(Vec3.Dot(vm.LookDirection, vm.UpDirection)) < 0.9999;
                        n++;
                    }
            }
            Check(dist && look && up && orth, $"caméra : {n} orientations × 2 axes : distance exacte à la cible, regard unitaire dirigé vers la cible, regard·haut = −sin(inclinaison), jamais colinéaire");
        }

        // ---- conventions de repère ----
        {
            var y = Make("mesh_box.obj", false); y.SetView("Front");
            var c = y.Target;
            Check(Near(y.CameraPosition, new Vec3(c.X, c.Y, c.Z + y.Distance), 1e-9) && Near(y.UpDirection, new Vec3(0, 1, 0)), "repère Y vers le haut, vue de face : caméra sur +Z, haut = +Y");
            var z = Make("mesh_box.obj", true); z.SetView("Front");
            Check(Near(z.CameraPosition, new Vec3(z.Target.X, z.Target.Y - z.Distance, z.Target.Z), 1e-9) && Near(z.UpDirection, new Vec3(0, 0, 1)), "repère Z vers le haut, vue de face : caméra sur −Y (convention CAO), haut = +Z");
            z.SetView("Top"); Check(z.CameraPosition.Z > z.Target.Z + z.Distance * 0.99, "repère Z : vue de dessus = caméra au-dessus (+Z)");
            y.SetView("Top"); Check(y.CameraPosition.Y > y.Target.Y + y.Distance * 0.99, "repère Y : vue de dessus = caméra au-dessus (+Y)");
            y.SetView("Right"); Check(y.CameraPosition.X > y.Target.X + y.Distance * 0.99, "vue de droite : caméra sur +X");
            y.SetView("Back"); Check(y.CameraPosition.Z < y.Target.Z - y.Distance * 0.99, "vue arrière : caméra sur −Z");
            y.SetView("Inconnue"); Check(true, "nom de vue inconnu : ignoré sans exception");
            y.ZUp = true; Check(y.SelectedUpAxis.ZUp && Near(y.UpDirection, new Vec3(0, 0, 1)), "changer l'axe vertical met à jour le haut de la caméra");
        }

        // ---- orbite, zoom, panoramique ----
        {
            var vm = Make("mesh_sphere.glb");
            for (int i = 0; i < 100; i++) vm.Orbit(3, 40);
            Check(vm.Pitch == ModelViewerViewModel.MaxPitch && vm.Yaw >= -180 && vm.Yaw < 180, "orbite : inclinaison bornée à ±89° (pas de retournement), lacet ramené dans [−180, 180)");
            for (int i = 0; i < 100; i++) vm.Orbit(0, -40);
            Check(vm.Pitch == -ModelViewerViewModel.MaxPitch, "orbite : borne basse atteinte");
            var d0 = vm.Distance; vm.Zoom(2); Check(Near(vm.Distance, d0 / 2), "zoom ×2 : distance divisée par 2");
            for (int i = 0; i < 200; i++) vm.Zoom(2); Check(vm.Distance == vm.MinDistance && vm.MinDistance > 0, "zoom avant borné (on ne traverse pas le modèle)");
            for (int i = 0; i < 400; i++) vm.Zoom(0.5); Check(vm.Distance == vm.MaxDistance, "zoom arrière borné (le modèle n'est jamais perdu de vue)");
            vm.Zoom(0); vm.Zoom(-3); vm.Zoom(double.NaN); Check(vm.Distance == vm.MaxDistance, "facteurs de zoom invalides ignorés");

            vm.ResetView();
            var right = Vec3.Cross(vm.LookDirection, vm.UpDirection).Normalized(); var camUp = Vec3.Cross(right, vm.LookDirection).Normalized();
            var t0 = vm.Target; double halfV = Math.Atan(Math.Tan(vm.FieldOfView * Math.PI / 360) / 1.6);
            double perPixel = 2 * vm.Distance * Math.Tan(halfV) / 600;
            vm.Pan(50, -20, 600);
            var moved = vm.Target - t0;
            Check(Near(Vec3.Dot(moved, right), -50 * perPixel, 1e-9) && Near(Vec3.Dot(moved, camUp), -20 * perPixel, 1e-9) && Near(Vec3.Dot(moved, vm.LookDirection), 0, 1e-9),
                  "panoramique : la cible se déplace dans le plan de l'écran, proportionnellement à la distance, sans avancer ni reculer");
            vm.Pan(10, 10, 0); Check(Near(vm.Target - t0, moved, 1e-12), "panoramique avec une zone d'affichage nulle : ignoré");
        }

        // ---- ajustement automatique ----
        {
            var wide = Make("mesh_sphere.glb"); wide.SetViewport(1600, 800);
            var tall = Make("mesh_sphere.glb"); tall.SetViewport(400, 800);
            var sq = Make("mesh_sphere.glb"); sq.SetViewport(800, 800);
            double R = sq.Source.Radius, h = sq.FieldOfView * Math.PI / 360;
            Check(sq.Distance >= R / Math.Sin(h) - 1e-9, $"ajustement : la sphère englobante tient dans le champ de vision (distance {sq.Distance:0.###} ≥ {R / Math.Sin(h):0.###})");
            // champ de vision HORIZONTAL fixe : fenêtre large -> l'angle vertical est le plus étroit, il faut reculer ; fenêtre haute -> l'horizontal contraint, comme en carré
            Check(wide.Distance > sq.Distance * 1.2 && Near(tall.Distance, sq.Distance, 1e-9), $"ajustement : fenêtre large plus éloignée ({wide.Distance:0.##}) que carrée ({sq.Distance:0.##}) ; fenêtre haute identique à la carrée ({tall.Distance:0.##})");
            // la sphère englobante est entièrement dans le cône horizontal ET vertical
            foreach (var (vm, aspect) in new[] { (wide, 2.0), (tall, 0.5), (sq, 1.0) })
            {
                double hx = vm.FieldOfView * Math.PI / 360, vy = Math.Atan(Math.Tan(hx) / aspect);
                double need = Math.Max(R / Math.Sin(hx), R / Math.Sin(vy));
                Check(vm.Distance >= need - 1e-9, $"ajustement (aspect {aspect}) : ni rogné horizontalement ni verticalement");
            }
            // un zoom manuel désactive l'ajustement automatique au redimensionnement
            var manual = Make("mesh_sphere.glb"); manual.SetViewport(800, 800); manual.Zoom(2); var dm = manual.Distance; manual.SetViewport(400, 800);
            Check(Near(manual.Distance, dm), "après un zoom manuel, redimensionner la fenêtre ne change plus la distance");
            manual.ResetView(); Check(manual.Distance > dm, "« Réinitialiser la vue » ré-active l'ajustement");
            var tiny = Make("mesh_sphere.glb"); tiny.SetViewport(2, 2); Check(true, "zone d'affichage minuscule : ignorée sans exception");
        }

        // ---- plans de découpe ----
        {
            var vm = Make("mesh_torus.ply");
            Check(vm.NearPlane > 0 && vm.NearPlane < vm.FarPlane && vm.FarPlane > vm.Distance + vm.Source.Radius, "plans de découpe : 0 < proche < lointain, le modèle entier est dans l'intervalle");
            vm.Zoom(1e6); Check(vm.NearPlane > 0 && vm.NearPlane < vm.Distance, "plans de découpe : toujours valides au zoom maximal");
        }

        // ---- ombrage, parties, options ----
        {
            var vm = Make("mesh_sphere.glb"); int changed = 0; vm.ModelChanged += (_, _) => changed++;
            var smooth = vm.Display; Check(ReferenceEquals(smooth, vm.Source) && vm.Display.VertexCount == vm.Source.VertexCount, "ombrage lisse : le maillage d'origine est dessiné");
            vm.SelectedShading = ModelViewerViewModel.ShadingOptions[1];
            var flat = vm.Display; Check(flat.VertexCount == vm.Source.TriangleCount * 3 && changed == 1, "ombrage facettes : un jeu de sommets par triangle, vue notifiée");
            vm.Shading = ShadingMode.Smooth; vm.Shading = ShadingMode.Flat;
            Check(ReferenceEquals(vm.Display, flat), "ombrage facettes calculé une seule fois (mis en cache)");
            vm.TwoSided = false; Check(!vm.TwoSided && changed >= 4, "double face : changement notifié");
            Check(vm.InfoText.Contains("162 sommets") && vm.InfoText.Contains("320 triangles"), "texte d'information : sommets, triangles, dimensions");

            var scene = Make("scene_nodes.glb"); int c2 = 0; scene.ModelChanged += (_, _) => c2++;
            Check(scene.Parts.Count == 2 && scene.HasSeveralParts && scene.VisibleParts.Count == 2 && scene.Parts.All(p => p.ColorHex == ModelViewerViewModel.DefaultColorHex), "parties : deux parties, visibles, couleur par défaut");
            scene.Parts[0].IsVisible = false;
            Check(scene.VisibleParts.Count == 1 && scene.VisibleParts[0] == scene.Parts[1] && c2 == 1, "masquer une partie : notifié, absente des parties visibles");
            scene.Parts[0].IsVisible = false; Check(c2 == 1, "même valeur : pas de notification superflue");
            Check(Make("mesh_red.glb").Parts[0].ColorHex == "#FF0000", "couleur de matériau transmise à la partie (#FF0000)");
            Check(scene.Parts[1].Detail == "12 triangles", "détail d'une partie : nombre de triangles");
        }

        // ---- extraction d'une partie : sommets compactés, géométrie identique ----
        {
            var scene = Make("scene_nodes.glb").Source;
            var p0 = scene.ExtractPart(scene.Parts[0]); var p1 = scene.ExtractPart(scene.Parts[1]);
            Check(p0.TriangleCount == 12 && p1.TriangleCount == 12 && p0.VertexCount + p1.VertexCount == scene.VertexCount && p0.HasNormals, "ExtractPart : sommets compactés (pas de duplication du tableau complet), normales conservées");
            Check(Near(p0.SurfaceArea() + p1.SurfaceArea(), scene.SurfaceArea(), 1e-4) && Near(p0.SignedVolume() + p1.SignedVolume(), scene.SignedVolume(), 1e-4), "ExtractPart : surface et volume des parties = ceux du tout");
            Check(p0.Parts.Count == 1 && p0.Parts[0].StartIndex == 0 && p0.Parts[0].IndexCount == 36, "ExtractPart : la partie extraite est un maillage autonome à une partie");
            bool threw = false; try { scene.ExtractPart(new MeshPart("x", 0, 9999)); } catch (ArgumentOutOfRangeException) { threw = true; }
            Check(threw, "ExtractPart : plage invalide refusée");
        }

        // ---- intégration : explorateur, filtre 3D, aperçu, export ----
        PumpContext.Run(Integration);
    }

    static async Task Integration()
    {
        var env = new Env(); var dir = TempDir("models_ui");
        foreach (var n in new[] { "mesh_box.glb", "mesh_sphere.stl", "hand_quads.obj", "mesh_torus.ply", "mesh_box.obj" }) File.WriteAllBytes(Path.Combine(dir, n), Bytes(n));
        File.WriteAllBytes(Path.Combine(dir, "x.png"), Bytes("png_rgb8.png"));
        File.WriteAllText(Path.Combine(dir, "note.txt"), "texte");

        var ex = new ExplorerViewModel(env.Services); await ex.OpenPathAsync(dir);
        await PumpContext.Until(() => ex.Items.Count == 7 && !ex.IsListLoading);
        Check(ex.Filters.Any(f => f.Label == "3D") && ex.Items.Where(i => i.Category == ResourceCategory.Model).All(i => i.IconKey == "model") && ex.Items.Count(i => i.Category == ResourceCategory.Model) == 5, "explorateur : les 5 modèles sont de la famille « 3D », icône « model »");
        ex.SelectedFilter = ex.Filters.First(f => f.Label == "3D");
        Check(await PumpContext.Until(() => ex.Items.Count == 5 && ex.Items.All(i => i.Category == ResourceCategory.Model)), "filtre « 3D » : n'affiche que les modèles");
        ex.SelectedFilter = FilterOption.All; await PumpContext.Until(() => ex.Items.Count == 7);

        var host = new PreviewHostViewModel(env.Services);
        await host.ShowAsync(ex.CurrentContainer!, ex.Items.First(i => i.Name == "mesh_sphere.stl").Item);
        Check(host.Viewer is ModelViewerViewModel { ZUp: true } m && m.Source.TriangleCount == 320 && host.Properties.Any(p => p.Name == "Triangles" && p.Value == "320"), "aperçu : STL → visionneuse 3D (axe Z vers le haut), propriétés");
        await host.ShowAsync(ex.CurrentContainer!, ex.Items.First(i => i.Name == "mesh_box.glb").Item);
        Check(host.Viewer is ModelViewerViewModel { ZUp: false }, "aperçu : GLB → visionneuse 3D (axe Y vers le haut)");

        // le même modèle est servi par le cache la seconde fois
        var hits = env.Cache.Stats.Hits; await host.ShowAsync(ex.CurrentContainer!, ex.Items.First(i => i.Name == "mesh_box.glb").Item);
        Check(env.Cache.Stats.Hits == hits + 1 && env.Cache.Stats.Bytes > 0, "aperçu 3D : le maillage décodé est mis en cache (et compté au budget)");

        // fichier 3D corrompu : message, pas d'exception
        File.WriteAllBytes(Path.Combine(dir, "casse.glb"), Bytes("mesh_box.glb").AsSpan(0, 60).ToArray());
        await ex.RefreshAsync(); await PumpContext.Until(() => ex.Items.Any(i => i.Name == "casse.glb") && !ex.IsListLoading);
        await host.ShowAsync(ex.CurrentContainer!, ex.Items.First(i => i.Name == "casse.glb").Item);
        Check(host.Viewer is InfoViewModel { IsError: true }, "GLB corrompu : message d'erreur dans l'aperçu");

        // glTF à tampon externe : explication claire
        File.WriteAllBytes(Path.Combine(dir, "ext.gltf"), Bytes("mesh_box_external.gltf"));
        await ex.RefreshAsync(); await PumpContext.Until(() => ex.Items.Any(i => i.Name == "ext.gltf") && !ex.IsListLoading);
        await host.ShowAsync(ex.CurrentContainer!, ex.Items.First(i => i.Name == "ext.gltf").Item);
        Check(host.Viewer is InfoViewModel { IsError: true, Message: var msg } && msg.Contains("externe") && msg.Contains("introuvable"), "glTF dont le .bin manque : le message nomme le tampon externe introuvable");
        File.WriteAllBytes(Path.Combine(dir, "gltf_buffer_0.bin"), Bytes("gltf_buffer_0.bin")); File.WriteAllBytes(Path.Combine(dir, "gltf_buffer_1.bin"), Bytes("gltf_buffer_1.bin"));
        await ex.RefreshAsync(); await PumpContext.Until(() => ex.Items.Any(i => i.Name == "gltf_buffer_0.bin") && !ex.IsListLoading);
        await host.ShowAsync(ex.CurrentContainer!, ex.Items.First(i => i.Name == "ext.gltf").Item);
        Check(host.Viewer is ModelViewerViewModel { Source.TriangleCount: 12 }, "glTF dont les .bin sont ajoutés à côté : le modèle s'affiche (les erreurs ne sont pas mises en cache)");

        // boîte d'export : famille « Modèles 3D » avec ses formats
        var items = ex.Items.Where(i => i.Category == ResourceCategory.Model && i.Name.StartsWith("mesh_")).Select(i => i.Item).ToList();
        var batch = new BatchExportViewModel(env.Services, ex.CurrentContainer!, items);
        var choice = batch.CategoryChoices.FirstOrDefault(c => c.Category == ResourceCategory.Model);
        Check(choice != null && choice.Label == "Modèles 3D" && new[] { "obj", "stl", "ply", "glb" }.All(id => choice.Formats.Any(f => f.Id == id)), "boîte d'export : famille « Modèles 3D », formats OBJ/STL/PLY/GLB proposés");
        choice!.Selected = choice.Formats.First(f => f.Id == "glb");
        batch.OutputDirectory = Path.Combine(TempDir("models_ui_out"), "o");
        await batch.StartAsync();
        Check(batch.Result!.Failed == 0 && batch.Result.Succeeded == items.Count && Directory.GetFiles(batch.OutputDirectory, "*.glb").Length == items.Count, $"export de {items.Count} modèles vers GLB depuis la boîte de dialogue : tous réussis");
        host.Dispose(); ex.Dispose();
    }
}
