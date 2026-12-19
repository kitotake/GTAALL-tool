# HANDOFF — contexte compressé pour reprendre le projet

> Écrit pour qu'un autre assistant (ou développeur) reprenne **sans relire les conversations**. Mis à jour le 18 décembre 2026. Tout ce qui est affirmé a été vérifié, sauf mention « non vérifié ». Langue de travail : **français** (messages, commentaires, docs, noms de tests). Statut par format : `docs/STATUT.md`.

## 1. En une minute
- **Projet** : GTAALL-tool — visionneuse de ressources C# / .NET 10 / WPF, lecture seule, pour explorer les fichiers d'**une copie du jeu que possède l'utilisateur** (dépôt GitHub `kitotake/GTAALL-tool`). Explorateur (arbre, liste, filtres, recherche), visionneuses (image, modèle 3D, son, texte, hexadécimal), archives ZIP / RPF7 / RPF9 / TTPF / AWC ouvertes comme des dossiers, export individuel et en lot avec conversion.
- **Branches sur GitHub** (vérifié le 18 décembre 2026) :

| Branche | Tip | Contenu |
|---|---|---|
| `master` | `630a680` | commit « FIX » du propriétaire. **Ne compile pas** (CS0173, `Rpf9Container.cs`) : corrigé par le premier commit de `feature/rage-series`. |
| `feature/rage-series` | `83ca496` | 12 commits de l'assistant (RPF7 intégrité, projet `GtaAll.Rage`, RPF9 durci, MeshData étendu, M-3) + un commit du propriétaire (`patches/`, `tools/rage-series/`). |
| `feature/rage-series-4` | voir `git log` | **ce travail**, posé sur `feature/rage-series` : mémoire RPF7 bornée (P7-7), RPF7 imbriqué lu en place (P7-6), indexeur RPF9 allégé (P9-6), durcissement BMP/TGA/TTPF, outil de fuzz, documentation, nettoyage de l'échafaudage d'intégration. |
| `fix/cs0433-duplicate-types` | `ac0fc74` | ancienne ligne divergente : **ne pas fusionner**. |

- **Non poussé au moment de cette rédaction** : 7 commits locaux du propriétaire, livrés en `rage-series-2.mbox` (rotation Z→Y de l'export GLB, M-5 ; message de signature RPF inconnue, P7-8 ; noms RPF7 interdits sous Windows assainis à l'export, P7-5) et `rage-series-3.mbox` (UV, tangentes et matériaux glTF/GLB, lus et écrits ; UV `vt` en OBJ, M-4 ; correction d'un GLB à N parties relu avec N fois les sommets ; corrections du décodeur de drawables M-10 et son fuzz M-11). Une conversation précédente les a vérifiés (954 vérifications, 960 avec les cas lourds, sur `83ca496` + ces 7 commits). **Je ne les ai pas vus** : ils ne sont ni sur GitHub ni dans les fichiers fournis.
- **Ordre à suivre** : pousser les 7 commits (`feature/rage-series-3`), puis appliquer `feature/rage-series-4` par-dessus (`git am --3way --ignore-whitespace`, ou `git rebase`). Fichiers où un conflit est possible, que je n'ai pas pu tester faute d'avoir ces 7 commits : `Rpf7Container.cs` (P7-5), `Rpf9Container.cs` (P7-8), `tests/GtaAll.Viewer.Tests/Program.cs` (inscription des tests), et la documentation. Les tests ajoutés ici sont dans des fichiers nouveaux. Résultat attendu après fusion : **986 vérifications (992 avec les cas lourds)** = 954 + 32 ajoutées ici (estimation, à confirmer).
- **État vérifié** (Linux, SDK .NET 10.0.116) : `feature/rage-series-4` = **911 vérifications** (917 avec `GTAALL_HEAVY_TESTS=1`), SmokeTests réussis, 0 avertissement. **Jamais exécuté** : sous Windows, dans l'application WPF, sur une archive réelle du jeu.

## 2. Utilisateur et environnement
- Windows (terminal `cmd`), dépôt local `C:\Users\ahmed\Pictures\gtaa\GTAALL-tool`. **Il pousse lui-même** sur GitHub : un assistant n'a aucun droit d'écriture et livre des branches à pousser ou des `.mbox` (`git am`). Francophone ; veut de l'autonomie, de la rigueur, des réponses honnêtes sur ce qui est vérifié, et du travail **par gros lots** plutôt que de petits pas qui s'arrêtent d'eux-mêmes.
- Les sous-modules `sous-tool/gta6-pc-port-hub` et `sous-tool/rage-tools-vi` ont des modifications locales : **ne jamais** faire `git add -A`, `git submodule update` ni lancer `nettoyer-ancienne-version.ps1`.
- Windows et fins de ligne : `git am --3way --ignore-whitespace` (les patchs sont en LF).

## 3. Architecture (détails : `docs/ARCHITECTURE.md`)
| Projet | Rôle |
|---|---|
| `GtaAll.Core` | Noyau sans module : `IResourceContainer`, `IContainerProvider`, `IResourceHandler`, `IResourceModule`, `IFileRangeSource`, `ResourceRegistry`, `ResourceCache` (LRU), `BatchExporter`, `FolderContainer`, `FileNames`, types `RasterImage`, `PcmAudio`, `MeshData`, réglages, thèmes. |
| `GtaAll.Imaging` | Codecs de pixels : PNG, DDS, BMP, TGA, BC1–BC7. |
| `GtaAll.Images` / `.Models` / `.Archives` (ZIP, RPF7, RPF9, AWC) / `.Textures` (TTPF) / `.Audio` / `.Video` / `.StructuredData` (RBF, PSO) | Modules : chacun implémente `IResourceModule`. Ne dépendent que de Core (et Imaging). |
| `GtaAll.Rage` | Bibliothèque (pas un module) : pointeurs RAGE, pages système/graphique, découpeur de flux ; dépend d'`Archives`. Utilisée par les tests et le rapport de conformité, **pas par `BuiltIn`**. |
| `GtaAll.BuiltIn` | **Seule** liste des modules livrés. |
| `GtaAll.Presentation` | ViewModels MVVM sans WPF. |
| `GtaAll.App` | WPF (XAML, services Windows). **Ne se compile pas sous Linux.** |
| `GtaAll.Diag` | Outil en ligne de commande d'origine. |
| `tests/GtaAll.Core.SmokeTests`, `tests/GtaAll.Viewer.Tests` | Suites de tests ; `TestData/` : fichiers de référence. |
| `tools/` | Outils hors solution : `sandbox-setup.sh`, `validate-glb.js`, `RoslynCheck`, **`fuzz-readers`**. |

## 4. Commandes
```bash
dotnet build GtaAllTool.sln                                           # Windows (WPF inclus)
dotnet run -c Release --project tests/GtaAll.Viewer.Tests             # 911 vérifications sur feature/rage-series-4
dotnet run --project tests/GtaAll.Core.SmokeTests
GTAALL_HEAVY_TESTS=1 dotnet run -c Release --project tests/GtaAll.Viewer.Tests   # cas lourds (≈ 1 Gio de RAM) : 917
dotnet run -c Release --project tools/fuzz-readers -- --rounds 300    # fuzz des lecteurs, à relancer après toute modification d'un lecteur
```
Rapport sur archive réelle : `GTAALL_SAMPLES_DIR=<dossier> GTAALL_REPORT_DIR=<dossier>` avant la suite Viewer (détails dans `docs/STATUT.md`).

## 5. Recette du bac à sable Linux (vérifiée le 18 décembre 2026)
```bash
git clone https://github.com/kitotake/GTAALL-tool.git && cd GTAALL-tool && git checkout <branche>
bash tools/sandbox-setup.sh        # installe les SDK 8 et 10 s'ils manquent ; construit NVorbis et Concentus dans /tmp/localfeed (nuget.org est injoignable)
dotnet restore tests/GtaAll.Viewer.Tests --source /tmp/localfeed
dotnet build tests/GtaAll.Viewer.Tests --no-restore -c Release
dotnet run --no-build -c Release --project tests/GtaAll.Viewer.Tests
```
Réseau autorisé : github.com, PyPI, npm, dépôts Ubuntu. Lire GitHub avec `git clone` et `git ls-remote` (vérifiés), pas avec une récupération de page. Projets sans paquet : `--source /tmp/emptyfeed`. Contrôles externes : `pip install trimesh --break-system-packages`, `npm install gltf-validator` dans un dossier hors dépôt puis `NODE_PATH=<dossier>/node_modules node tools/validate-glb.js <DOSSIER de GLB>` (le script prend un dossier). **Après une mutation de test, recompiler avant de relancer** : restaurer le source ne restaure pas le binaire.

## 6. Vérifié / non vérifié
**Vérifié (tests exécutés)** : décodeurs PNG/DDS/BMP/TGA contre Pillow ; WAV/Vorbis/Opus contre libsndfile ; analyseurs 3D contre trimesh ; GLB écrits validés par le validateur Khronos ; ZIP, RPF7, RPF9, TTPF, AWC, RBF, PSO **synthétiques** ; export en lot ; cache ; ViewModels (faux thread d'interface) ; XAML (liaisons, ressources, gestionnaires) ; fuzz : plus de 170 000 fichiers abîmés par `tools/fuzz-readers` (six cas signalés, corrigés avec quatre cas voisins : voir `docs/STATUT.md`) ; mesures de performance sur archives synthétiques.
**Non vérifié** : lancement réel et rendu de l'application (thèmes, icônes, vue 3D `Viewport3D`) ; lecture audio NAudio ; décodage WIC ; **toute archive réelle du jeu**. Un test synthétique prouve que le code relit ce qu'un générateur écrit d'après une description ; il ne prouve pas que le jeu écrit la même chose.

## 7. Pièges et décisions à connaître
- **Aucune clé de déchiffrement, ni fournie ni cherchée** : RPF7 chiffré et RPF9 (table des matières chiffrée) restent refusés ou partiels. **Ne pas ajouter de déchiffrement** sans décision explicite de l'utilisateur.
- **Aucun format déclaré « compatible » sans échantillon réel.** Écrire « implémenté », « testé synthétiquement » ou « vérifié sur fichier réel », comme dans `docs/STATUT.md`.
- **Deux découpeurs de pages RAGE** coexistent : `Rpf9RageResourceSource` (Archives, utilisé par l'application, seuil de 2 pointeurs) et `RageResourceSplitter` (`GtaAll.Rage`, seuil de 1). Ils divergent avec un seul pointeur, une cible non alignée et une carte de pages invalide ; seul le rapport de conformité sur un échantillon réel dit lequel garder. Ensuite, supprimer l'autre.
- Cache d'index RPF9 passé en **version 3** : le cache d'une archive est refait une fois à la prochaine ouverture.
- Un RPF7 imbriqué stocké est lu **en place** : `SourceDirectory` est le dossier de l'archive hôte (un export ne peut pas viser le dossier du jeu) et l'identifiant de cache contient la plage.
- Un test qui échoue est d'abord examiné : plusieurs fois c'était le **test** qui avait tort. Corriger le bon côté.
- WPF : `PerspectiveCamera.FieldOfView` est **horizontal** ; une valeur locale d'attribut **écrase** les `DataTrigger` d'un style ; un `RadioButton` lié en `OneWay` se détache au premier clic (utiliser `ComboBox`) ; `Path.Fill` dans un arbre ou une cellule : lier `(TextElement.Foreground)` avec `RelativeSource Self`.
- Les ViewModels **partagent** les opérations asynchrones en cours (ouverture d'archive, chargement de l'arbre) : ne pas les relancer.
- BMP 32 bits : alpha uniquement via masque V4/V5. Adresses TTPF : pages de 4 Kio relatives à `0x1000`.
- **Ne jamais committer `bin/` ni `obj/`**. Ne jamais travailler directement sur `master`.
- Licence : aucun fichier `LICENSE` ; `THIRD_PARTY_NOTICES.md` cite des descriptions de format sous GPL-3.0. À trancher par le propriétaire.
- Modèles GTA VI : sous-ensemble `.#dr`/`.#ft` statique, d'après des notes communautaires (`sous-tool/GTA6-Asset-Info`), sans textures, matériaux, squelette ni animations. Modèles GTA V (`.ydr`, `.yft`…) non gérés.

## 8. Backlog priorisé
1. **Pousser les 7 commits locaux**, puis fusionner `feature/rage-series-4` par-dessus et relancer les trois suites (986 / 992 attendus).
2. **Rapport sur archive réelle** (un `.rpf` RPF9 de la copie légale du propriétaire, hors dépôt) : décide des deux découpeurs de pages RAGE et fait enfin passer un format de « synthétique » à « réel ».
3. **Relancer `tools/fuzz-readers` sur le code des 7 commits** (lecture UV/matériaux glTF et OBJ, décodeur de drawables) : cet outil n'a pu les fuzzer que dans leur état antérieur.
4. Export GLB de la peau (`JOINTS_0`/`WEIGHTS_0`, `skins`, nœuds d'os déduits des matrices de repos inverses) et lecture correspondante : `MeshData` porte déjà les os et poids, rien ne les écrit. Dépend des 7 commits.
5. Sortie OBJ multi-fichiers (`.mtl` pour couleurs et matériaux) : demande une évolution de `ModelFormats.Write`, qui n'écrit aujourd'hui qu'un flux.
6. **Validation visuelle sous Windows** : lancer l'application, ouvrir un `.glb`, un dossier, un ZIP, un `.rpf` ; décrire le rendu (M-9). M-6 et M-7 (WPF) ne sont pas testables sous Linux.
7. P7-4 (formule de taille des ressources RPF7) : demande une archive réelle. Décodeurs de collision, squelette, animation, textures de dictionnaire : bloqués faute d'échantillons ou de décisions.
8. Décisions à demander : déchiffrement (non par défaut), bibliothèque 3D ou lignes émulées (M-6), FBX ou non, licence.
9. Hygiène : `src/GtaAll.App/Themes/Dark.xaml` n'est référencé nulle part d'après `grep` (à confirmer sous Windows avant de le supprimer) ; envisager `TreatWarningsAsErrors` dans `Directory.Build.props`.

## 9. Protocole de reprise
1. Lire ce fichier, `docs/STATUT.md`, `docs/ARCHITECTURE.md`, `README.md`.
2. Cloner depuis GitHub (`git clone`), reconstruire l'environnement (§5), lancer les deux suites : elles doivent donner les chiffres du §4.
3. Un correctif = un test qui **échoue sans lui** (retirer le correctif pour le vérifier, recompiler), la suite complète relancée, puis un passage de `tools/fuzz-readers` si un lecteur est touché.
4. Livrer des patchs qui s'appliquent sur un **clone neuf** de GitHub : `git am`, build, tests, avant de les annoncer. Dire d'emblée ce qui dépend de l'utilisateur.
