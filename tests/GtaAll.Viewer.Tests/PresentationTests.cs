using GtaAll.Core.Media;
using GtaAll.Core.Resources;
using GtaAll.Imaging;
using GtaAll.Presentation;
using GtaAll.Presentation.Export;
using static T;

static class PresentationTests
{
    /// <summary>Attend que l'explorateur ait fini de charger (liste et ouverture d'archive).</summary>
    static async Task<bool> Settled(ExplorerViewModel ex, Func<bool>? extra = null)
    {
        await Task.Delay(5);
        return await PumpContext.Until(() => !ex.IsListLoading && !ex.IsBusy && (extra?.Invoke() ?? true));
    }

    public static void Run()
    {
        NaturalOrder();
        PumpContext.Run(Explorer);
        PumpContext.Run(Archives);
        PumpContext.Run(MainFlow);
        ImageViewer();
        AudioPlayer();
        PumpContext.Run(BatchDialog);
    }

    static void NaturalOrder()
    {
        var l = new[] { "file10", "File2", "file1", "a", "file02", "B" }.OrderBy(s => s, NaturalComparer.Instance).ToArray();
        Check(l.SequenceEqual(new[] { "a", "B", "file1", "File2", "file02", "file10" }), "tri naturel : file2 avant file10, casse ignorée, zéros initiaux tolérés (" + string.Join(",", l) + ")");
    }

    static async Task Explorer()
    {
        var env = new Env(); var ex = new ExplorerViewModel(env.Services);
        await ex.OpenPathAsync(env.Tree.Root);
        Check(await PumpContext.Until(() => ex.Items.Count > 0), "explorateur : dossier ouvert, liste remplie");
        Check(ex.Roots.Count == 1 && ex.Current == ex.Roots[0] && ex.CurrentPath == Path.GetFileName(env.Tree.Root), "explorateur : racine sélectionnée, chemin affiché");
        var names = ex.Items.Select(i => i.Name).ToList();
        Check(ex.Items.Take(5).All(i => i.IsFolder) && names.IndexOf("bin") < names.IndexOf("big.zip".Length > 0 ? "garbage.zip" : "x"), "explorateur : dossiers en tête, puis fichiers triés");
        Check(ex.Summary.Contains("élément") && ex.Summary.Contains("dossier"), "explorateur : résumé (" + ex.Summary + ")");
        Check(env.Recent.Count == 1, "explorateur : dossier mémorisé dans les récents");

        // arbre : dossiers + archives, pas les fichiers
        var root = ex.Roots[0];
        Check(await PumpContext.Until(() => root.Children.Any(c => !c.IsPlaceholder)), "arbre : enfants chargés à l'expansion");
        var kids = root.Children.Select(c => c.Name).ToList();
        Check(kids.Contains("img") && kids.Contains("pack.zip") && kids.Contains("test.rpf") && kids.Contains("synth.ttpf") && !kids.Contains("readme.txt") && !kids.Any(k => k.EndsWith(".png")), "arbre : dossiers et archives (ZIP, RPF, TTPF), pas les fichiers ordinaires");
        Check(root.Children.First(c => c.Name == "pack.zip").Kind == NodeKind.Archive && root.Children.First(c => c.Name == "img").Kind == NodeKind.Folder, "arbre : types de nœuds");

        // ouverture d'un dossier depuis la liste, retour, avant
        await ex.OpenItemAsync(env.Item(ex, "img"));
        Check(await Settled(ex, () => ex.Current?.Name == "img" && ex.Items.Any(i => i.Name == "a.png")), "double-clic sur un dossier : navigation");
        Check(ex.Items.Count == 4 && ex.Items.All(i => !i.IsFolder), "dossier img : 4 fichiers");
        ex.GoUpCommand.Execute(null);
        Check(await Settled(ex, () => ex.Current == root && ex.Items.Count > 5), "monter d'un niveau");
        ex.GoBackCommand.Execute(null);
        Check(await Settled(ex, () => ex.Current?.Name == "img"), "précédent : retour au dossier img");
        ex.GoForwardCommand.Execute(null);
        Check(await Settled(ex, () => ex.Current == root), "suivant");
        await ex.OpenItemAsync(env.Item(ex, "img"));
        await Settled(ex, () => ex.Current?.Name == "img" && ex.Items.Count == 4);

        // filtres par famille
        ex.SelectedFilter = ex.Filters.First(f => f.Label == "Images");
        Check(await PumpContext.Until(() => ex.Items.All(i => i.Category == ResourceCategory.Image) && ex.Items.Count == 4), "filtre Images : 4 images");
        ex.SelectedFilter = ex.Filters.First(f => f.Label == "Audio");
        Check(await PumpContext.Until(() => ex.Items.Count == 0) && ex.IsEmpty, "filtre Audio dans un dossier d'images : liste vide");
        ex.SelectedFilter = ex.Filters.First(f => f.Label == "3D");
        Check(ex.EmptyMessage.Contains("formats propriétaires GTA") && ex.EmptyMessage.Contains("OBJ"), "filtre 3D vide : explique les formats pris en charge et les limites GTA");
        ex.SelectedFilter = FilterOption.All;
        await Settled(ex, () => ex.Items.Count == 4);

        // recherche texte (par nom et par type)
        ex.SearchText = "dds";
        Check(await PumpContext.Until(() => ex.Items.Count == 1 && ex.Items[0].Name == "b.dds"), "recherche « dds » : trouve par type et par nom");
        ex.SearchText = "";
        await Settled(ex, () => ex.Items.Count == 4);

        // tri par colonne
        ex.SortBy("Size");
        var asc = ex.Items.Select(i => i.Size).ToList();
        Check(asc.SequenceEqual(asc.OrderBy(x => x)) && !ex.SortDescending, "tri par taille croissante");
        ex.SortBy("Size");
        var desc = ex.Items.Select(i => i.Size).ToList();
        Check(desc.SequenceEqual(desc.OrderByDescending(x => x)) && ex.SortDescending, "second clic : taille décroissante");
        ex.SortBy("Name");

        // recherche récursive depuis la racine
        ex.GoUpCommand.Execute(null);
        await Settled(ex, () => ex.Current == root && ex.Items.Count > 5);
        ex.SearchSubfolders = true;
        ex.SearchText = "a.png";
        Check(await PumpContext.Until(() => ex.Items.Count == 2), "recherche récursive « a.png » : 2 résultats (img et img2)");
        Check(ex.Items.Select(i => i.Location).OrderBy(x => x).SequenceEqual(new[] { "img", "img2" }) && ex.Items.All(i => i.HasLocation), "recherche récursive : dossier d'origine renseigné");
        // ouvrir un résultat : navigue vers son dossier et le sélectionne
        var hit = ex.Items.First(i => i.Location == "img");
        await ex.OpenItemAsync(hit);
        Check(await Settled(ex, () => ex.Current?.Name == "img" && ex.SelectedItems.Count == 1 && ex.SelectedItems[0].Name == "a.png"), "ouvrir un résultat de recherche : dossier ouvert, fichier sélectionné");
        ex.SearchText = ""; ex.SearchSubfolders = false;
        await Settled(ex, () => ex.Items.Count == 4);

        // erreurs d'ouverture
        await ex.OpenPathAsync(Path.Combine(env.Tree.Root, "n'existe pas"));
        Check(ex.HasError && ex.Error!.Contains("Introuvable"), "chemin inexistant : erreur affichée, pas d'exception");

        // fichier ordinaire : son dossier est ouvert et le fichier sélectionné
        var ex2 = new ExplorerViewModel(env.Services);
        await ex2.OpenPathAsync(Path.Combine(env.Tree.Root, "docs", "data.xml"));
        Check(await PumpContext.Until(() => ex2.SelectedItems.Count == 1 && ex2.SelectedItems[0].Name == "data.xml" && ex2.Current?.Name == "docs"), "ouvrir un fichier : dossier parent ouvert, fichier sélectionné");

        // fermeture d'une racine
        ex.CloseRoot(root);
        Check(ex.Roots.Count == 0 && ex.Current == null && ex.Items.Count == 0 && !ex.GoUpCommand.CanExecute(null), "fermer la racine : explorateur vidé");
        ex.Dispose(); ex2.Dispose();
    }

    static async Task Archives()
    {
        var env = new Env(); var ex = new ExplorerViewModel(env.Services);
        await ex.OpenPathAsync(env.Tree.Root);
        await Settled(ex);
        var root = ex.Roots[0];

        // ZIP depuis la liste
        await ex.OpenItemAsync(env.Item(ex, "pack.zip"));
        Check(await Settled(ex, () => ex.Current?.Name == "pack.zip" && ex.Items.Count > 0), "ZIP : ouvert comme un dossier depuis la liste");
        Check(ex.Current!.Kind == NodeKind.Archive && ex.CurrentContainer is GtaAll.Archives.ZipContainer && ex.CurrentPath.Contains("pack.zip"), "ZIP : nœud d'archive, chemin « dossier › archive »");
        var zn = ex.Items.Select(i => i.Name).ToList();
        Check(zn.Contains("tex") && zn.Contains("inner.zip") && !zn.Contains("evil.txt") && !zn.Contains(".."), "ZIP : contenu, sans entrée d'évasion");
        Check(!ex.IsBusy, "ZIP : plus d'occupation après l'ouverture");

        // sous-dossier puis ZIP imbriqué
        await ex.OpenItemAsync(env.Item(ex, "tex"));
        Check(await Settled(ex, () => ex.Current?.Name == "tex" && ex.Items.Any(i => i.Name == "t1.png")), "ZIP : sous-dossier ouvert");
        ex.GoUpCommand.Execute(null);
        await Settled(ex, () => ex.Current?.Name == "pack.zip" && ex.Items.Count > 3);
        await ex.OpenItemAsync(env.Item(ex, "inner.zip"));
        Check(await Settled(ex, () => ex.Current?.Name == "inner.zip" && ex.Items.Any(i => i.Name == "x.bmp")), "ZIP imbriqué : ouvert, contenu listé");
        Check(ex.Current!.Parent!.Name == "pack.zip", "ZIP imbriqué : hiérarchie de l'arbre conservée");

        // recherche récursive dans une archive
        ex.GoUpCommand.Execute(null); await Settled(ex, () => ex.Current?.Name == "pack.zip" && ex.Items.Count > 3);
        ex.SearchSubfolders = true; ex.SearchText = "t2";
        Check(await PumpContext.Until(() => ex.Items.Count == 1 && ex.Items[0].Location == "tex/deep"), "recherche récursive dans un ZIP : tex/deep/t2.tga");
        ex.SearchText = ""; ex.SearchSubfolders = false; await PumpContext.Until(() => ex.Items.Count > 3);

        // RPF9
        ex.GoUpCommand.Execute(null); await Settled(ex, () => ex.Current == root && ex.Items.Count > 5);
        await ex.OpenItemAsync(env.Item(ex, "test.rpf"));
        Check(await Settled(ex, () => ex.Current?.Name == "test.rpf" && ex.Items.Count == 3), "RPF9 : ouvert, 3 entrées indexées");
        Check(ex.HasNotice && ex.Notice!.Contains("Noms d'origine"), "RPF9 : avertissement sur les noms affiché");
        Check(ex.Items.Any(i => i.Category == ResourceCategory.Text) && ex.Items.Any(i => i.Category == ResourceCategory.Data), "RPF9 : familles (texte, données)");

        // TTPF
        ex.GoUpCommand.Execute(null); await Settled(ex, () => ex.Current == root && ex.Items.Count > 5);
        await ex.OpenItemAsync(env.Item(ex, "synth.ttpf"));
        Check(await Settled(ex, () => ex.Current?.Name == "synth.ttpf" && ex.Items.Count == 2), "TTPF : ouvert, 2 textures");
        Check(ex.Items.Count(i => i.IsUnavailable) == 1 && ex.Items.First(i => i.IsUnavailable).ToolTip!.Contains("BCPack"), "TTPF : texture indisponible grisée avec sa raison en info-bulle");

        // erreurs : ZIP invalide, RPF non RPF9
        ex.GoUpCommand.Execute(null); await Settled(ex, () => ex.Current == root && ex.Items.Count > 5);
        await ex.OpenItemAsync(env.Item(ex, "garbage.zip"));
        Check(await PumpContext.Until(() => ex.HasError) && ex.Error!.Contains("ZIP") && ex.Items.Count == 0 && !ex.IsBusy, "ZIP invalide : erreur claire, liste vide, aucune occupation résiduelle");
        ex.GoUpCommand.Execute(null);
        // le nœud en erreur reste, on peut revenir et réessayer sans planter
        await Settled(ex, () => ex.Current == root && ex.Items.Count > 5);
        Check(!ex.HasError, "retour au dossier : l'erreur est effacée");
        await ex.OpenItemAsync(env.Item(ex, "notrpf9.rpf"));
        Check(await PumpContext.Until(() => ex.HasError) && ex.Error!.Contains("RPF9"), "RPF non RPF9 : refus explicite");

        // ouvrir directement un ZIP depuis le disque (racine sans parent)
        var ex3 = new ExplorerViewModel(env.Services);
        await ex3.OpenPathAsync(Path.Combine(env.Tree.Root, "pack.zip"));
        Check(await Settled(ex3, () => ex3.Current?.Name == "pack.zip" && ex3.Items.Count > 0) && ex3.Roots.Count == 1 && ex3.Roots[0].Kind == NodeKind.Archive, "ouvrir un ZIP directement : racine d'archive");
        await ex3.OpenPathAsync(Path.Combine(env.Tree.Root, "pack.zip"));
        Check(ex3.Roots.Count == 1, "ouvrir deux fois la même archive : une seule racine");
        ex3.CloseRoot(ex3.Roots[0]);
        Check(ex3.Roots.Count == 0, "fermeture d'une archive racine");
        ex.Dispose(); ex3.Dispose();
    }

    static async Task MainFlow()
    {
        var env = new Env(); var main = new MainViewModel(env.Services); var ex = main.Explorer; var pv = main.Preview;
        Check(pv.IsIdle && pv.Viewer == null, "principal : aperçu au repos au démarrage");
        await main.OpenPathsAsync(new[] { env.Tree.Root });
        await Settled(ex);
        main.ScanProjectCommand.Execute(null);
        Check(await PumpContext.Until(() => env.Dialogs.LastScanReport != null), "scan global : le rapport de types s'affiche après le scan");
        Check(env.Dialogs.LastScanReport!.RootPath == Path.GetFullPath(env.Tree.Root)
              && env.Dialogs.LastScanReport.Types.Any(t => t.Extension == ".png" && t.Availability != "Non pris en charge")
              && env.Dialogs.LastScanReport.ScopeNote.Contains("archives"),
            "scan global : analyse la racine ouverte, reconnaît les formats connus et annonce la limite des archives");
        await ex.OpenItemAsync(env.Item(ex, "img")); await Settled(ex, () => ex.Current?.Name == "img" && ex.Items.Count == 4);

        // image
        ex.SetSelection(new[] { env.Item(ex, "a.png") });
        Check(await PumpContext.Until(() => pv.State == PreviewState.Ready && pv.Viewer is ImageViewerViewModel), "sélection d'un PNG : visionneuse d'image");
        var iv = (ImageViewerViewModel)pv.Viewer!;
        Check(iv.Source.Width == 13 && pv.Properties.Any(p => p.Name == "Dimensions" && p.Value.Contains("13")) && pv.Properties.Any(p => p.Name == "Nom" && p.Value == "a.png"), "aperçu image : dimensions et informations de l'élément");
        Check(main.CacheText.Contains("1 élément"), "cache : l'aperçu est mémorisé (" + main.CacheText + ")");
        ex.SetSelection(new[] { env.Item(ex, "c.bmp") }); await PumpContext.Until(() => pv.Viewer is ImageViewerViewModel v && v != iv && pv.State == PreviewState.Ready);
        ex.SetSelection(new[] { env.Item(ex, "a.png") }); await PumpContext.Until(() => pv.Viewer is ImageViewerViewModel && pv.State == PreviewState.Ready);
        Check(env.Cache.Stats.Hits >= 1, "cache : revenir sur un fichier déjà vu est servi par le cache");

        // fichier corrompu : message, pas d'exception
        ex.SetSelection(new[] { env.Item(ex, "corrupt.png") });
        Check(await PumpContext.Until(() => pv.Viewer is InfoViewModel { IsError: true }), "PNG corrompu : message d'erreur dans l'aperçu");

        // sélection multiple et vide
        ex.SetSelection(new[] { env.Item(ex, "a.png"), env.Item(ex, "b.dds") });
        Check(pv.IsIdle && pv.Title.Contains("2 éléments") && pv.Viewer == null, "sélection multiple : résumé");
        ex.SetSelection(Array.Empty<ResourceItemViewModel>());
        Check(pv.IsIdle && pv.Properties.Count == 0, "sélection vide : aperçu effacé");

        // audio + arrêt à la désélection
        ex.GoUpCommand.Execute(null); await Settled(ex, () => ex.Current == ex.Roots[0] && ex.Items.Count > 5);
        await ex.OpenItemAsync(env.Item(ex, "snd")); await Settled(ex, () => ex.Current?.Name == "snd" && ex.Items.Count == 3);
        ex.SetSelection(new[] { env.Item(ex, "s.wav") });
        Check(await PumpContext.Until(() => pv.Viewer is AudioPlayerViewModel), "sélection d'un WAV : lecteur audio");
        var ap = (AudioPlayerViewModel)pv.Viewer!;
        ap.PlayPause();
        var fake = env.Audio.Created.Last();
        Check(ap.IsPlaying && fake.State == PlaybackState.Playing, "lecteur : lecture démarrée");
        ex.SetSelection(new[] { env.Item(ex, "o.opus") });
        await PumpContext.Until(() => pv.Viewer is AudioPlayerViewModel a2 && a2 != ap);
        Check(fake.Disposed && fake.Stops >= 1, "changement de sélection : la lecture précédente est arrêtée et libérée");

        // contenu texte, binaire et archive
        ex.GoUpCommand.Execute(null); await Settled(ex, () => ex.Current == ex.Roots[0] && ex.Items.Count > 5);
        await ex.OpenItemAsync(env.Item(ex, "docs")); await Settled(ex, () => ex.Current?.Name == "docs" && ex.Items.Count == 4);
        ex.SetSelection(new[] { env.Item(ex, "data.xml") });
        Check(await PumpContext.Until(() => pv.Viewer is TextViewerViewModel { Syntax: "xml" }), "XML : visionneuse de texte mise en forme");
        ex.GoUpCommand.Execute(null); await Settled(ex, () => ex.Current == ex.Roots[0] && ex.Items.Count > 5);
        await ex.OpenItemAsync(env.Item(ex, "bin")); await Settled(ex, () => ex.Current?.Name == "bin" && ex.Items.Count == 1);
        ex.SetSelection(new[] { env.Item(ex, "raw.bin") });
        Check(await PumpContext.Until(() => pv.Viewer is HexViewerViewModel hv && hv.Text.Contains("00000000")), "binaire : vue hexadécimale");

        // TTPF : texture indisponible -> information ; texture décodable -> image
        ex.GoUpCommand.Execute(null); await Settled(ex, () => ex.Current == ex.Roots[0] && ex.Items.Count > 5);
        await ex.OpenItemAsync(env.Item(ex, "synth.ttpf")); await Settled(ex, () => ex.Current?.Name == "synth.ttpf" && ex.Items.Count == 2);
        ex.SetSelection(new[] { ex.Items.First(i => !i.IsUnavailable) });
        Check(await PumpContext.Until(() => pv.Viewer is ImageViewerViewModel { Source.Width: 8 }), "TTPF : texture décodable affichée");
        ex.SetSelection(new[] { ex.Items.First(i => i.IsUnavailable) });
        Check(await PumpContext.Until(() => pv.Viewer is InfoViewModel { IsError: false } iv2 && iv2.Message.Contains("BCPack")), "TTPF : texture BCPack -> explication, pas d'image");

        // sélections rapides : seule la dernière compte
        ex.SetSelection(new[] { ex.Items.First(i => !i.IsUnavailable) });
        ex.SetSelection(new[] { ex.Items.First(i => i.IsUnavailable) });
        await Task.Delay(300); await PumpContext.Until(() => pv.State == PreviewState.Ready);
        Check(pv.Viewer is InfoViewModel, "sélections rapides : l'aperçu final correspond à la dernière sélection");

        // commandes
        Check(!main.ExportSelectionCommand.CanExecute(null) == (ex.SelectedItems.Count == 0), "export : commande « sélection » cohérente avec la sélection");
        main.ClearCacheCommand.Execute(null);
        Check(env.Cache.Stats.Entries == 0 && main.CacheText == "Cache vide", "vider le cache");
        main.SettingsCommand.Execute(null);
        Check(env.Dialogs.SettingsShown == 1, "commande Paramètres : dialogue demandé");
        env.Dialogs.NextFolder = Path.Combine(env.Tree.Root, "docs");
        main.OpenFolderCommand.Execute(null);
        Check(await PumpContext.Until(() => ex.Roots.Count == 2), "commande Ouvrir un dossier : racine ajoutée");
        env.Dialogs.NextFile = Path.Combine(env.Tree.Root, "docs", "readme.txt");
        main.OpenFileCommand.Execute(null);
        Check(await Settled(ex, () => ex.SelectedItems.Count == 1 && ex.SelectedItems[0].Name == "readme.txt"), "commande Ouvrir un fichier : dossier ouvert et fichier sélectionné");
        Check(await PumpContext.Until(() => main.Preview.Viewer is TextViewerViewModel { Text: var t } && t.Contains("monde")), "commande Ouvrir un fichier : aperçu affiché");
        Check(env.Recent.Count >= 2 && env.Recent[0].EndsWith("readme.txt"), "récents : le dernier fichier ouvert est en tête");
        main.Dispose();
    }

    static void ImageViewer()
    {
        var px = new byte[40 * 20 * 4]; for (int i = 0; i < px.Length; i += 4) { px[i] = 200; px[i + 1] = 100; px[i + 2] = 50; px[i + 3] = 255; }
        var vm = new ImageViewerViewModel(new RasterImage(40, 20, px));
        Check(vm.FitToWindow && vm.Zoom == 1 && vm.SizeText == "40 × 20", "visionneuse d'image : état initial");
        vm.SetViewport(400, 100);
        Check(Math.Abs(vm.Zoom - 4) < 1e-9, "ajustement : petite image agrandie au plus ×4 (zoom " + vm.Zoom + ")");
        vm.SetViewport(20, 20);
        Check(Math.Abs(vm.Zoom - 0.5) < 1e-9 && Math.Abs(vm.DisplayWidth - 20) < 1e-9, "ajustement : image réduite pour tenir dans la zone");
        vm.ZoomInCommand.Execute(null);
        Check(!vm.FitToWindow && Math.Abs(vm.Zoom - 0.625) < 1e-9, "zoom avant : quitte l'ajustement automatique");
        vm.SetViewport(1000, 1000);
        Check(Math.Abs(vm.Zoom - 0.625) < 1e-9, "après un zoom manuel, le redimensionnement ne change plus le zoom");
        vm.ActualSizeCommand.Execute(null);
        Check(vm.Zoom == 1 && vm.ZoomText == "100%" && !vm.PixelPerfect, "taille réelle : 100 %");
        for (int i = 0; i < 40; i++) vm.ZoomInCommand.Execute(null);
        Check(vm.Zoom == ImageViewerViewModel.MaxZoom && vm.PixelPerfect, "zoom borné au maximum, pixels carrés au-delà de 200 %");
        for (int i = 0; i < 80; i++) vm.ZoomOutCommand.Execute(null);
        Check(vm.Zoom == ImageViewerViewModel.MinZoom, "zoom borné au minimum");
        vm.FitCommand.Execute(null);
        Check(vm.FitToWindow, "commande Ajuster");
        vm.SetChannelCommand.Execute(ChannelMode.Red);
        Check(vm.Display.Rgba[0] == 200 && vm.Display.Rgba[1] == 200 && vm.Channel == ChannelMode.Red && vm.Source.Rgba[1] == 100, "canal rouge : affichage en gris, source intacte");
        vm.SetChannelCommand.Execute("Alpha");
        Check(vm.Channel == ChannelMode.Alpha && vm.Display.Rgba[0] == 255, "canal alpha (commande par nom)");
        vm.SetChannelCommand.Execute(ChannelMode.Normal);
        Check(ReferenceEquals(vm.Display, vm.Source), "retour au canal normal : image d'origine");
        vm.SetBackgroundCommand.Execute("Dark");
        Check(vm.Background == ImageBackground.Dark, "fond de l'image");
    }

    static void AudioPlayer()
    {
        var pcm = new PcmAudio(1000, 1, new short[2000]);   // 2 s
        var f = new FakeAudioFactory();
        var vm = new AudioPlayerViewModel(pcm, f);
        var o = f.Created[0];
        Check(vm.Duration == 2 && vm.PositionText == "0:00 / 0:02" && vm.Peaks.Length == 1800 && !vm.IsPlaying && vm.OutputError == null, "lecteur : durée, texte, forme d'onde");
        vm.PlayPauseCommand.Execute(null);
        Check(vm.IsPlaying && o.State == PlaybackState.Playing, "lecture");
        o.Advance(0.5); vm.Tick();
        Check(Math.Abs(vm.Position - 0.5) < 1e-9 && Math.Abs(vm.Fraction - 0.25) < 1e-9 && o.Position == 0.5, "tick : position mise à jour sans déplacer la lecture");
        vm.PlayPauseCommand.Execute(null);
        Check(!vm.IsPlaying && o.State == PlaybackState.Paused && vm.Position == 0.5, "pause : position conservée");
        vm.Position = 1.5;
        Check(o.Position == 1.5, "déplacement par le curseur : transmis à la sortie");
        vm.SeekFraction(0.1);
        Check(Math.Abs(o.Position - 0.2) < 1e-9, "déplacement par clic sur la forme d'onde");
        vm.Position = 99;
        Check(vm.Position == 2, "position bornée à la durée");
        vm.Position = 0.5; vm.PlayPauseCommand.Execute(null); o.Advance(5); vm.Tick();
        Check(!vm.IsPlaying && vm.Position == 0 && o.State == PlaybackState.Stopped, "fin de lecture : arrêt et retour au début");
        vm.Loop = true; vm.PlayPauseCommand.Execute(null); o.Advance(5); vm.Tick();
        Check(vm.IsPlaying && o.State == PlaybackState.Playing && vm.Position == 0, "boucle : la lecture reprend au début");
        vm.Volume = 3; Check(vm.Volume == 1 && o.Volume == 1, "volume borné à 1");
        vm.Volume = -1; Check(vm.Volume == 0, "volume borné à 0");
        vm.StopCommand.Execute(null);
        Check(!vm.IsPlaying && vm.Position == 0, "arrêt");
        vm.PlayPause(); vm.Dispose();
        Check(o.Disposed, "libération : la sortie est arrêtée et libérée");

        // lecture automatique
        var f2 = new FakeAudioFactory(); var auto = new AudioPlayerViewModel(pcm, f2, autoPlay: true);
        Check(auto.IsPlaying, "lecture automatique"); auto.Dispose();

        // pas de sortie audio
        var none = new AudioPlayerViewModel(pcm, null);
        Check(none.OutputError != null && !none.PlayPauseCommand.CanExecute(null), "sans sortie audio : message et commandes désactivées");
        var fail = new AudioPlayerViewModel(pcm, new FakeAudioFactory { Fail = true });
        Check(fail.OutputError!.Contains("carte son") && !fail.StopCommand.CanExecute(null), "sortie audio en échec : message, pas d'exception");
    }

    static async Task BatchDialog()
    {
        var env = new Env(); var main = new MainViewModel(env.Services); var ex = main.Explorer;
        await main.OpenPathsAsync(new[] { env.Tree.Root }); await Settled(ex);
        Check(!main.ExportSelectionCommand.CanExecute(null), "export : désactivé sans sélection");
        ex.SetSelection(new[] { env.Item(ex, "img"), env.Item(ex, "snd"), env.Item(ex, "docs") });
        Check(main.ExportSelectionCommand.CanExecute(null), "export : activé avec une sélection");

        BatchExportViewModel? vm = null;
        env.Dialogs.OnBatch = v => vm = v;
        main.ExportSelectionCommand.Execute(null);
        Check(vm != null && vm.SummaryText.Contains("3 dossier") && vm.Title.Contains("3 éléments"), "export : boîte de dialogue ouverte avec le résumé");
        var img = vm!.CategoryChoices.FirstOrDefault(c => c.Category == ResourceCategory.Image);
        var aud = vm.CategoryChoices.FirstOrDefault(c => c.Category == ResourceCategory.Audio);
        Check(img != null && aud != null && img.Formats[0].IsRaw && img.Formats.Any(f => f.Id == "png") && aud.Formats.Any(f => f.Id == "wav") && vm.CategoryChoices.All(c => c.Category is ResourceCategory.Image or ResourceCategory.Audio), "export : choix de format par famille (images : PNG/BMP/TGA, audio : WAV)");
        Check(vm.OutputDirectory.StartsWith(env.ExportDir), "export : dossier de sortie proposé sous le dossier d'export par défaut");
        img!.Selected = img.Formats.First(f => f.Id == "png"); aud!.Selected = aud.Formats.First(f => f.Id == "wav");
        vm.OutputDirectory = Path.Combine(TempDir("batchout"), "out");
        bool closed = false; vm.CloseRequested += (_, _) => closed = true;
        var states = new List<ExportState>(); vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(BatchExportViewModel.State)) states.Add(vm.State); };
        vm.StartCommand.Execute(null);
        Check(await PumpContext.Until(() => vm.IsDone, 20000), "export : terminé");
        Check(states.SequenceEqual(new[] { ExportState.Running, ExportState.Done }) && vm.Progress == 1, "export : états Prêt → En cours → Terminé");
        Check(vm.Result!.Succeeded == 11 && vm.Result.Failed == 0 && vm.ResultText.StartsWith("Terminé : 11 exporté"), "export : 11 fichiers exportés (" + vm.ResultText + ")");
        Check(File.Exists(Path.Combine(vm.OutputDirectory, "img", "b.png")) && File.Exists(Path.Combine(vm.OutputDirectory, "snd", "o.wav")), "export : fichiers convertis écrits");
        vm.OpenOutputCommand.Execute(null);
        Check(env.Shell.Opened.Count == 1 && env.Shell.Opened[0] == Path.GetFullPath(vm.OutputDirectory), "export : « ouvrir le dossier » demandé au système");
        vm.CancelCommand.Execute(null);
        Check(closed, "export : Fermer après la fin");

        // dossier de sortie refusé : message, pas d'exception
        ex.SetSelection(new[] { env.Item(ex, "docs") });
        main.ExportSelectionCommand.Execute(null);
        vm = env.Dialogs.LastBatch!;
        vm.OutputDirectory = Path.Combine(env.Tree.Root, "dedans");
        await vm.StartAsync();
        Check(vm.IsDone && vm.ResultText.StartsWith("Export impossible") && !Directory.Exists(Path.Combine(env.Tree.Root, "dedans")), "export vers la source : refusé avec un message, rien créé");
        Check(!vm.HasConversions || vm.CategoryChoices.All(c => c.Category != ResourceCategory.Image), "export : pas de conversion proposée pour un dossier de texte");

        // échecs listés
        File.WriteAllBytes(Path.Combine(env.Tree.Root, "img", "broken.bmp"), new byte[] { (byte)'B', (byte)'M', 1 });
        await ex.OpenItemAsync(env.Item(ex, "img")); await Settled(ex, () => ex.Current?.Name == "img" && ex.Items.Any(i => i.Name == "broken.bmp"));
        ex.SetSelection(ex.Items.ToList());
        main.ExportSelectionCommand.Execute(null);
        vm = env.Dialogs.LastBatch!; vm.OutputDirectory = Path.Combine(TempDir("batchout2"), "o");
        vm.CategoryChoices.First(c => c.Category == ResourceCategory.Image).Selected = vm.CategoryChoices.First(c => c.Category == ResourceCategory.Image).Formats.First(f => f.Id == "png");
        await vm.StartAsync();
        Check(vm.HasFailures && vm.Failures.Any(f => f.Contains("broken.bmp")) && vm.Result!.Succeeded >= 4 && vm.ResultText.Contains("en échec"), "export : échec isolé listé avec sa raison, le reste exporté");
        File.Delete(Path.Combine(env.Tree.Root, "img", "broken.bmp"));

        // annulation
        await ex.RefreshAsync(); await Settled(ex, () => ex.Items.Count == 4);
        main.ExportViewCommand.Execute(null);
        var vm2 = env.Dialogs.LastBatch!; vm2.OutputDirectory = Path.Combine(TempDir("batchout3"), "o");
        Check(vm2.Title.Contains("tout le dossier") && vm2.SummaryText.Contains("4 fichier"), "export de la vue : « Exporter tout le dossier »");
        vm2.StartCommand.Execute(null); vm2.CancelCommand.Execute(null);
        Check(await PumpContext.Until(() => vm2.IsDone, 20000), "annulation pendant l'export : termine proprement");
        main.Dispose();
    }
}
