# HANDOFF — contexte compressé pour reprendre le projet

> Document écrit pour qu'un autre assistant (ou développeur) reprenne **sans relire la conversation**. Tout ce qui est affirmé ici a été vérifié, sauf mention « non vérifié ». Langue de travail : **français** (messages, commentaires, docs, noms de tests).

## 1. En une minute
- **Projet** : GTAALL-tool — visionneuse de ressources C# / .NET 10 / WPF, lecture seule, pour explorer les fichiers d'**une copie du jeu que possède l'utilisateur** (dépôt GitHub `kitotake/GTAALL-tool`).
- **Fait** : explorateur (arbre + liste + filtres + recherche récursive), visionneuses intégrées (image, **modèle 3D**, son, texte/XML/JSON, hexadécimal), archives **ZIP / RPF9 / TTPF** ouvertes comme des dossiers, export individuel et en lot avec conversion, cache LRU, modules indépendants.
- **Scanner** : bouton qui compte les fichiers et extensions sous le dossier racine ouvert, y compris les formats inconnus ; le rapport précise que le contenu interne des archives est exclu.
- **Dernier chantier** : prise en charge expérimentale des modèles statiques GTA VI RPF9 `.#dr`/`.#ft` — reconstruction des pages RAGE, décodage de positions et meshlets vers `MeshData`, réutilisation de la visionneuse existante.
- **État avant ce chantier** : tests Core et Viewer exécutés sous Windows et réussis (633 vérifications Viewer) ; solution Release compilée, y compris `GtaAll.App`, sans avertissement. Les nouveaux changements RPF9/GTA VI **n'ont pas été compilés ni exécutés dans cette session**; l'application n'a pas été lancée ni vérifiée visuellement.
- **Prochaine action concrète** : lancer l'application et vérifier le rendu 3D sur des fichiers de test, voir §8.

## 2. Utilisateur et environnement
- Windows, PowerShell 5.1, dépôt local `C:\Users\ahmed\Pictures\gtaa\GTAALL-tool`. Pousse sur GitHub (`master`). Francophone. Veut de l'autonomie, de la rigueur, pas de questions inutiles, des réponses honnêtes sur ce qui est vérifié.
- **État Git au début de l'intégration** : branche `master`, HEAD `ce8d403`; le ZIP était basé sur un état antérieur (`ee7730e`). Ses changements ont été fusionnés sélectivement par rapport à cette base, sans remplacer les évolutions ultérieures (notamment TTPF et .NET 10).
- Les modifications locales préexistantes des quatre sous-modules `sous-tool/*` ont été conservées. Aucun commit n'a été créé.
- Le projet `GtaAll.Models` cible .NET 10, comme le reste de la solution.

## 3. Architecture (détails : `docs/ARCHITECTURE.md`)
| Projet | Rôle |
|---|---|
| `GtaAll.Core` | Noyau sans module : `IResourceContainer`, `IContainerProvider`, `IResourceHandler`, `IResourceModule`, `ResourceRegistry`, `ResourceCache` (LRU), `BatchExporter`, `FolderContainer`, `FileNames` (assainissement), types `RasterImage`, `PcmAudio`, `MeshData`, réglages (`AppSettings` v4 + migrations), thèmes. |
| `GtaAll.Imaging` | Codecs de pixels : PNG, DDS, BMP, TGA, BC1–BC7 (`BcDecoder`, `ImageFiles` déplacés ici depuis Textures). |
| `GtaAll.Images` / `.Models` / `.Archives` (ZIP, RPF9) / `.Textures` (TTPF) / `.Audio` / `.Video` / `.StructuredData` | Modules : chacun implémente `IResourceModule` (+ `IFormatModule` historique). Ne dépendent que de Core (et Imaging). |
| `GtaAll.BuiltIn` | **Seule** liste des modules livrés (`BuiltInModules.Create`). |
| `GtaAll.Presentation` | ViewModels MVVM **sans WPF** (Explorer, Preview, Image/Audio/Texte/Hex/Modèle, BatchExport, Main). Testable partout. |
| `GtaAll.App` | WPF : XAML, vues, services Windows (NAudio, WIC, dialogues). Thèmes/Settings/Welcome conservés de l'ancienne version. |
| `GtaAll.Diag` | Outil en ligne de commande d'origine (inchangé). |
| `tests/GtaAll.Core.SmokeTests` | Tests du noyau. `tests/GtaAll.Viewer.Tests` : tests de la visionneuse et des modèles 3D + `TestData/` (fichiers de référence) + `XamlTests` (vérifie liaisons/ressources/gestionnaires du XAML). |

Idée centrale : **tout est un flux d'octets**. Une texture TTPF est un `.dds` virtuel, une entrée RPF9 un `.xml`/`.dds`, etc. : les gestionnaires ne savent jamais d'où vient un fichier.

## 4. Commandes
```bash
dotnet build GtaAllTool.sln                                        # Windows (WPF inclus)
dotnet run --project src/GtaAll.App                                # lancer l'appli (Windows)
dotnet run --project tests/GtaAll.Core.SmokeTests
dotnet run -c Release --project tests/GtaAll.Viewer.Tests          # 633 vérifications dans l'état validé
GTAALL_KEEP_MODELS=/tmp/models_out dotnet run -c Release --project tests/GtaAll.Viewer.Tests   # conserve les fichiers 3D écrits
```
Fichiers de référence : `python3 tests/GtaAll.Viewer.Tests/TestData/make_fixtures.py` (images/audio) et `make_model_fixtures.py` (3D). Outils : `tools/README.md`.

## 5. Recette du bac à sable Linux (si l'assistant n'a pas WPF)
`tools/sandbox-setup.sh` (testée depuis un dossier vierge) installe le SDK et construit **NVorbis 0.10.5** et **Concentus 2.2.2** depuis leurs sources (commits épinglés) dans un flux NuGet local, car nuget.org est inaccessible. Ensuite `dotnet restore <projet> --source /tmp/localfeed`, `dotnet build --no-restore`. `nuget.org` bloqué ⇒ projets sans paquet : `--source /tmp/emptyfeed`. Outils Python (Pillow, trimesh, soundfile), Node (`gltf-validator`) installables (pypi/npm sont autorisés). **`GtaAll.App` ne se compile pas sous Linux.**

## 6. Vérifié / non vérifié
**Vérifié (tests exécutés)** : décodeurs PNG/DDS/BMP/TGA contre Pillow ; WAV/Vorbis/Opus contre libsndfile ; analyseurs 3D contre **trimesh** ; les 24 fichiers 3D écrits relus par trimesh ; les GLB écrits validés par le **validateur Khronos** (0 erreur, 0 avertissement) ; ZIP (imbriqué, chemin d'évasion, grosse entrée), RPF9 et TTPF **synthétiques** ; export en lot (conflits, annulation, chemins hostiles) ; cache ; tous les ViewModels (faux thread d'interface `PumpContext`) ; fuzz (240 images, 75 sons, 360 modèles corrompus) ; performances (PNG 3000² : 260 ms puis 0,01 ms en cache ; 30 000 fichiers listés en 0,3 s ; PLY de 2,1 M triangles lu en 0,75 s) ; scanner des extensions, y compris inconnues ; XAML : 156 liaisons, 305 ressources, 35 gestionnaires résolus ; Roslyn sans WPF : aucune erreur sur les API du projet.
**Vérifié dans cette intégration** : les deux commandes de tests ci-dessus ont réussi sous Windows ; `dotnet build GtaAllTool.sln -c Release --no-restore` a réussi sous .NET SDK 10.0.404, avec 0 avertissement et 0 erreur, y compris la compilation WPF de `ModelViewerView`.
**Non vérifié** : lancement réel de l'application et rendu visuel (thèmes, icônes, vue 3D) ; lecture audio NAudio ; décodage WIC (JPEG/GIF/TIFF) ; vraies archives RPF/TTPF du jeu.

## 7. Pièges et décisions à connaître
- **Ne pas extraire l'ancien ZIP directement par-dessus le dépôt** : il cible .NET 8 et précède des changements présents dans l'état actuel. La fusion sélective a conservé ces changements. `nettoyer-ancienne-version.ps1` supprime certains anciens fichiers et dossiers `bin/obj` ; ne l'exécuter que si une ancienne copie superposée a réellement laissé ces fichiers.
- **Ne jamais committer `bin/` ni `obj/`** (déjà dans `.gitignore`).
- WPF : `PerspectiveCamera.FieldOfView` est **horizontal** ; une valeur locale d'attribut **écrase** les `DataTrigger` d'un style (mettre la valeur par défaut dans le style) ; un `RadioButton` lié en `OneWay` se détache au premier clic (utiliser `ComboBox`) ; `Path.Fill` dans un arbre/une cellule : lier `(TextElement.Foreground)` avec `RelativeSource Self`, pas `AncestorType=ContentControl`.
- Les ViewModels **partagent** les opérations asynchrones en cours (ouverture d'archive, chargement de l'arbre) : ne pas les relancer (défauts réels corrigés).
- BMP 32 bits : alpha uniquement via masque V4/V5 (le 4ᵉ octet de `BI_RGB` est « réservé »).
- Adresses TTPF : en pages de 4 Kio relatives à `0x1000` (`Virt = 0x1000 + valeur × 0x1000`) — source d'une erreur de fixture.
- RPF9 : table des matières **chiffrée, aucun déchiffrement tenté** ; noms d'origine indisponibles ; entrées retrouvées par repérage de flux zlib. **Ne pas ajouter de déchiffrement** sans décision explicite de l'utilisateur.
- RPF9 : les ressources classées `RageObj` reconstruisent maintenant pages système/graphiques depuis les flux zlib. Le décodeur statique GTA VI prend uniquement les `.#dr`/`.#ft` dont les descripteurs de géométrie `0x1601`, indices `0x1380`, mesh blobs et meshlets correspondent aux notes locales; il ne reconstitue pas l'arbre drawable/LOD et doit encore être validé par compilation, tests synthétiques et archive réelle.
- **Fichiers voisins** : `SiblingFiles` (Core) donne aux gestionnaires un accès borné aux fichiers du même dossier/archive (utilisé par glTF + `.bin`). Mutation testée : la règle « .. » est doublée par la règle « ne finit pas par un point » et par la résolution par liste du conteneur ; ne pas les simplifier. Le cache d'aperçu ne voit pas un `.bin` modifié seul.
- Modèles GTA VI : sous-ensemble `.#dr`/`.#ft` statique implémenté d'après les notes communautaires présentes dans `sous-tool/GTA6-Asset-Info`; pas de textures, matériaux, skinning ni animations. Les types non documentés sont refusés explicitement. Les modèles GTA V RPF7 (`.ydr`, `.ydd`, `.yft`, `.wdr`, `.wft`) restent non gérés.
- Un test qui échoue est d'abord examiné : plusieurs fois c'était le **test** qui avait tort (référence flottante libsndfile, normales absentes chez trimesh, invariant de colinéarité faux, champ de vision horizontal). Corriger le bon côté.

## 8. Backlog priorisé
1. **Validation manuelle Windows** : lancer l'application et essayer un dossier, PNG, DDS, WAV/OGG, ZIP, puis un `.glb`, `.obj` ou `.stl` (rotation, zoom, parties).
2. Corriger ce que le lancement réel révèle (mise en page, thèmes, icônes, audio).
3. Vérifier le nouveau décodeur GTA VI RPF9 : lancer les tests Viewer, corriger les écarts, puis essayer une archive réelle `.#dr`/`.#ft`. Un test synthétique de routage vers `ModelContent` a été ajouté mais n'a pas encore été exécuté; l'ouverture visuelle réelle reste à vérifier.
4. Implémenter séparément les modèles GTA V/RPF7 seulement à partir de formats suffisamment documentés et testables.
5. Améliorations identifiées, non faites : sélection de mip DDS ; lecture AWC ; vignettes d'images (grille virtualisée) ; recherche dans la vue hexadécimale ; glisser-déposer pour exporter ; textures de modèle ; wireframe 3D ; réglage de la taille/zoom de la liste ; mise en cache disque des aperçus lourds.
4. Hygiène : supprimer `Themes/Dark.xaml` s'il n'est plus référencé (note du README d'origine) ; envisager `Directory.Build.props` (analyseurs, `TreatWarningsAsErrors`).

## 9. Protocole de reprise
1. Lire ce fichier, `README.md`, `docs/ARCHITECTURE.md`, `docs/TRAVAIL-REALISE.md`.
2. Lancer les deux suites (§4), puis compiler la solution sous Windows ; le dernier état validé a réussi les tests et le build Release.
3. Ne rien déclarer « fonctionnel » sans l'avoir exécuté ; distinguer *implémenté / testé / à faire* comme dans le README.
