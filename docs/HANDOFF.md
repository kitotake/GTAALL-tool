# HANDOFF — contexte compressé pour reprendre le projet

> Écrit pour qu'un autre assistant (ou développeur) reprenne **sans relire les conversations**. Mis à jour le 21 décembre 2026. Tout ce qui est affirmé a été vérifié, sauf mention « non vérifié ». Langue de travail : **français** (messages, commentaires, docs, noms de tests). Statut par format : `docs/STATUT.md`.

## 1. En une minute
- **Projet** : GTAALL-tool — visionneuse de ressources C# / .NET 10 / WPF, lecture seule, pour explorer les fichiers d'**une copie du jeu que possède l'utilisateur** (dépôt GitHub `kitotake/GTAALL-tool`). Explorateur (arbre, liste, filtres, recherche), visionneuses (image, modèle 3D, son, texte, hexadécimal), archives ZIP / RPF7 / RPF9 / TTPF / AWC ouvertes comme des dossiers, export individuel et en lot avec conversion.
- **Branches sur GitHub** (vérifié le 21 décembre 2026 par `git ls-remote`) :

| Branche | Tip | Contenu |
|---|---|---|
| `master` | `fa02a98` | fusion des PR #2, #3 et #4 : série 1 (`83ca496`) + série 4 (RPF7 mémoire bornée et imbriqué en place, indexeur RPF9, durcissement BMP/TGA/TTPF, fuzz, docs) + **série 5** (séries 2 et 3 refaites, peau GLB, OBJ avec `.mtl`, voir ci-dessous) + un commit `.gitignore` du propriétaire. Compile ; 1 075 vérifications (1 081 avec les cas lourds), SmokeTests réussis, vérifiés sur ce commit. |
| `feature/rage-series`, `feature/rage-series-3` | `83ca496` | **même commit** : série 1 (12 commits de l'assistant : RPF7 intégrité, projet `GtaAll.Rage`, RPF9 durci, MeshData étendu, M-3) + un commit du propriétaire. `feature/rage-series-3` n'a jamais reçu les commits de la série 3. |
| `feature/rage-series-4` | `6dcd349` | série 4 (fusionnée dans `master`). |
| `feature/rage-series-5` | `5832541` | série 5 : 12 commits (dont la documentation et, à part, le retrait de `patches/`), posés sur `5e2d53d`. **Fusionnée dans `master`** (PR #4) ; son arbre est identique à celui du `.mbox` livré. |
| `fix/cs0433-duplicate-types` | `ac0fc74` | ancienne ligne divergente : **ne pas fusionner**. |

- **Les séries 2 et 3 : ce qui s'est réellement passé.** Les « 7 commits locaux » (`rage-series-2.mbox` : 3 patchs ; `rage-series-3.mbox` : 4 patchs) n'ont jamais existé sur le PC du propriétaire. Constat du 21 décembre : aucune trace de `rage-series-2` (fichier, référence Git, raccourci récent) ; `git fsck` ne trouve que deux commits orphelins, M-10 et M-11, soit les patchs 1/4 et 2/4 de la série 3 appliqués puis annulés quand le 3/4 a échoué faute de la série 2. `rage-series-2.mbox` est **introuvable**. Les séries 2 et 3 ont donc été **refaites** dans `feature/rage-series-5` :
  - **Série 3 rejouée telle quelle** sur `master` (auteurs, dates et messages d'origine) : M-11 fuzz des drawables, M-10 corrections signalées, M-4 glTF (UV, tangentes, matériaux, sommets partagés), M-4 OBJ (`vt`). Seule différence avec l'original : la ligne d'inscription de chaque test dans `Program.cs`, refaite à la main.
  - **Série 2 réécrite** d'après sa seule description (code et tests neufs, **ce ne sont pas les originaux**) : M-5 rotation Z→Y de l'export GLB (`MeshData.ZUpToYUp`, `ModelFormats.Write(…, zUp)`) ; P7-5 noms RPF7 interdits sous Windows lisibles et assainis à l'export (et correction de `FileNames.SanitizeSegment` pour `aux.tar.gz`) ; P7-8 message de signature RPF inconnue (`RpfSignature`). Si `rage-series-2.mbox` est retrouvé un jour, **ne pas l'appliquer en plus** : doublons et conflits assurés.
  - **Nouveau** : peau GLB (écriture et lecture), sortie OBJ avec `.mtl` voisin (`IExportCompanions`), graines à peau et à matériaux dans `tools/fuzz-readers`.
- **État vérifié** (Linux, SDK .NET 10.0.116) : `master` (`fa02a98`) = **1 075 vérifications** (1 081 avec `GTAALL_HEAVY_TESTS=1`), SmokeTests réussis, 0 avertissement, `tools/fuzz-readers` sans constat. **Jamais exécuté** : sous Windows, dans l'application WPF, sur une archive réelle du jeu.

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
dotnet run -c Release --project tests/GtaAll.Viewer.Tests             # 1 075 vérifications sur master
dotnet run --project tests/GtaAll.Core.SmokeTests
GTAALL_HEAVY_TESTS=1 dotnet run -c Release --project tests/GtaAll.Viewer.Tests   # cas lourds (≈ 1 Gio de RAM) : 1 081
dotnet run -c Release --project tools/fuzz-readers -- --rounds 300    # fuzz des lecteurs, à relancer après toute modification d'un lecteur
```
Rapport sur archive réelle : `GTAALL_SAMPLES_DIR=<dossier> GTAALL_REPORT_DIR=<dossier>` avant la suite Viewer (détails dans `docs/STATUT.md`).

## 5. Recette du bac à sable Linux (vérifiée le 21 décembre 2026)
```bash
git clone https://github.com/kitotake/GTAALL-tool.git && cd GTAALL-tool && git checkout <branche>
bash tools/sandbox-setup.sh        # installe les SDK 8 et 10 s'ils manquent ; construit NVorbis et Concentus dans /tmp/localfeed (nuget.org est injoignable)
dotnet restore tests/GtaAll.Viewer.Tests --source /tmp/localfeed
dotnet build tests/GtaAll.Viewer.Tests --no-restore -c Release
dotnet run --no-build -c Release --project tests/GtaAll.Viewer.Tests
```
Réseau autorisé : github.com, PyPI, npm, dépôts Ubuntu. Lire GitHub avec `git clone` et `git ls-remote` (vérifiés), pas avec une récupération de page. Projets sans paquet : `--source /tmp/emptyfeed`. Contrôles externes : `pip install trimesh --break-system-packages`, `npm install gltf-validator` dans un dossier hors dépôt puis `NODE_PATH=<dossier>/node_modules node tools/validate-glb.js <DOSSIER de GLB>` (le script prend un dossier). **Après une mutation de test, recompiler avant de relancer** : restaurer le source ne restaure pas le binaire.

## 6. Vérifié / non vérifié
**Vérifié (tests exécutés)** : décodeurs PNG/DDS/BMP/TGA contre Pillow ; WAV/Vorbis/Opus contre libsndfile ; analyseurs 3D contre trimesh ; GLB écrits (peaux comprises) validés par le validateur Khronos, matrices de nœuds d'os recalculées par glTF-Transform, OBJ + `.mtl` relus par trimesh ; ZIP, RPF7, RPF9, TTPF, AWC, RBF, PSO **synthétiques** ; export en lot ; cache ; ViewModels (faux thread d'interface) ; XAML (liaisons, ressources, gestionnaires) ; fuzz : plus de 170 000 fichiers abîmés par `tools/fuzz-readers` (six cas signalés, corrigés avec quatre cas voisins : voir `docs/STATUT.md`), puis environ 94 000 de plus sur la peau, les matériaux et l'OBJ sans constat ; mesures de performance sur archives synthétiques.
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
- **Peau GLB** : un seul squelette, 4 influences par sommet, matrices de repos inverses obligatoires ; sinon le modèle est lu sans peau avec la raison dans la remarque. Le lecteur refuse une hiérarchie de nœuds de plus de **128 niveaux** (limite d'avant la peau) : une chaîne de plus de 128 os, que l'écriture produit sans limite, n'est pas relue. Un os cisaillé s'écrit en `matrix` ; les lecteurs qui décomposent la matrice (glTF-Transform, three.js) perdent le cisaillement.
- **Export OBJ** : le `.mtl` voisin est créé par l'hôte (`IExportCompanions`, fourni par `BatchExporter.ExportOne`) sous un nom **sans espace** ; il remplace un ancien `.mtl` seulement si l'OBJ est lui-même remplacé, sinon il prend un autre nom (`x_2.mtl`). En OBJ, `usemtl` reste actif jusqu'au suivant : les parties sans matériau citent `sans_materiau` quand d'autres en ont un. Un hôte sans voisins (`Companions` nul) obtient l'OBJ d'avant, sans référence.
- Les fichiers `patches/rage-series-3.mbox` et `rage-series-4.mbox` sont redondants une fois les séries appliquées : ils ont été retirés (dernier commit de la série 5).
- Modèles GTA VI : sous-ensemble `.#dr`/`.#ft` statique, d'après des notes communautaires (`sous-tool/GTA6-Asset-Info`), sans textures, matériaux, squelette ni animations. Modèles GTA V (`.ydr`, `.yft`…) non gérés.

## 8. Backlog priorisé
1. **L'essayer sous Windows** (la série 5 est fusionnée dans `master`, jamais exécutée là) : exporter un GLB à peau, un OBJ avec `.mtl` (« Enregistrer sous » et export en lot), un STL en GLB (le modèle doit être debout).
2. **Rapport sur archive réelle** (un `.rpf` RPF9 de la copie légale du propriétaire, hors dépôt) : décide des deux découpeurs de pages RAGE et fait enfin passer un format de « synthétique » à « réel ».
3. Lecture du `.mtl` (via `readSibling`) et des textures d'OBJ et de glTF ; les textures ne sont ni lues ni écrites.
4. Peau : plus de 4 influences par sommet (garder les 4 plus fortes, renormalisées), plusieurs peaux, animations ; lecture itérative des hiérarchies de plus de 128 niveaux.
5. **Validation visuelle sous Windows** : lancer l'application, ouvrir un `.glb`, un dossier, un ZIP, un `.rpf` ; décrire le rendu (M-9). M-6 et M-7 (WPF) ne sont pas testables sous Linux.
6. P7-4 (formule de taille des ressources RPF7) : demande une archive réelle. Décodeurs de collision, squelette de jeu, animation, textures de dictionnaire : bloqués faute d'échantillons ou de décisions.
7. Décisions à demander : déchiffrement (non par défaut), bibliothèque 3D ou lignes émulées (M-6), FBX ou non, licence.
8. Hygiène : `src/GtaAll.App/Themes/Dark.xaml` n'est référencé nulle part d'après `grep` (à confirmer sous Windows avant de le supprimer) ; envisager `TreatWarningsAsErrors` dans `Directory.Build.props`.

## 9. Protocole de reprise
1. Lire ce fichier, `docs/STATUT.md`, `docs/ARCHITECTURE.md`, `README.md`.
2. Cloner depuis GitHub (`git clone`), reconstruire l'environnement (§5), lancer les deux suites : elles doivent donner les chiffres du §4.
3. Un correctif = un test qui **échoue sans lui** (retirer le correctif pour le vérifier, recompiler), la suite complète relancée, puis un passage de `tools/fuzz-readers` si un lecteur est touché.
4. Livrer des patchs qui s'appliquent sur un **clone neuf** de GitHub : `git am`, build, tests, avant de les annoncer. Dire d'emblée ce qui dépend de l'utilisateur.
