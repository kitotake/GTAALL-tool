# GTAALL-tool

**Visionneuse de ressources** (C# / .NET 10 / WPF) pour explorer, afficher et exporter les fichiers d'**une copie du jeu que vous possédez**, en **lecture seule**. Un seul logiciel, plusieurs modules indépendants : images, modèles 3D, audio, archives ZIP, RPF7 et RPF9, magasins de textures TTPF, texte et données.

> Les sources ne sont jamais modifiées. Aucune dépendance Python, aucun lanceur d'outils tiers.

## Lancer (Windows 10/11)

Prérequis : **Visual Studio 2022 17.14+** ou Visual Studio 2026 (charge de travail « Développement .NET Desktop »), ou le **SDK .NET 10** seul.

1. Ouvrir `GtaAllTool.sln` dans Visual Studio. La restauration NuGet télécharge trois paquets : `NAudio 2.2.1` (sortie audio), `NVorbis 0.10.5` (décodage Ogg Vorbis), `Concentus 2.2.2` (décodage Opus).
2. Définir **`GtaAll.App`** comme projet de démarrage, puis **F5**.

En ligne de commande : `dotnet build GtaAllTool.sln` puis `dotnet run --project src/GtaAll.App`.

> **Mise à jour depuis une version antérieure du dépôt** : si vous copiez cette version *par-dessus* l'ancienne, lancez une fois `.\nettoyer-ancienne-version.ps1` à la racine. Des fichiers ont été déplacés (`BcDecoder.cs` et `ImageFiles.cs` vers `GtaAll.Imaging`) ou remplacés (`TextureViewerWindow`) ; leurs anciennes copies, si elles restent, provoquent l'erreur `CS0104 'ImageFiles' est une référence ambiguë`.

Tests (multiplateforme, ne demandent pas WPF) :
```
dotnet run --project tests/GtaAll.Core.SmokeTests
dotnet run -c Release --project tests/GtaAll.Viewer.Tests
```

## Utiliser

- **Ouvrir** : bouton « Dossier » / « Fichier », menu « Récents », ou **glisser-déposer** dans la fenêtre. Les archives **ZIP**, les **RPF7 non protégées**, la récupération partielle des **RPF9** et les magasins **TTPF** s'ouvrent comme des dossiers (dans l'arbre à gauche ou par double-clic dans la liste). Les ZIP imbriqués fonctionnent.
- **Filtrer** : champ de recherche (nom, type, détail), puces par famille (Images, Audio, Archives, Texte et données, Vidéo, Autres), case « Sous-dossiers » pour chercher récursivement. Tri par colonne.
- **Afficher** : sélectionner un fichier. Image (zoom à la molette, déplacement par glisser, canaux R/V/B/Alpha, fond damier/sombre/clair), son (lecture, pause, déplacement sur la forme d'onde, boucle, volume), modèle 3D (tourner, déplacer, zoomer, vues standard, ombrage lisse ou à facettes, parties masquables), texte/XML/JSON mis en forme, vue hexadécimale pour le reste. Panneau « Informations » à droite.
- **Scanner** : le bouton « Scanner » compte récursivement les fichiers et leurs extensions depuis le dossier racine ouvert, y compris les extensions inconnues. Le rapport indique les types reconnus et les formats non pris en charge ; les contenus internes des archives ne sont pas inclus.
- **Exporter** : « Exporter » (sélection) ou « Tout exporter » (tout ce qui est affiché, dossier ou résultats de recherche). Choix par famille : original, ou converti (images → PNG/BMP/TGA, OGG/Opus → WAV). Option arborescence, politique de conflit (renommer / ignorer / écraser), progression, annulation, liste des échecs.

| Raccourci | Action |
|---|---|
| Ctrl+O / Ctrl+Maj+O | Ouvrir un dossier / un fichier |
| Ctrl+F · Échap | Aller à la recherche · l'effacer |
| Alt+← / Alt+→ / Alt+↑ · F5 | Précédent / Suivant / Dossier parent · Actualiser |
| Entrée · double-clic | Ouvrir le dossier ou l'archive sélectionné |
| Ctrl+E / Ctrl+Maj+E | Exporter la sélection / tout ce qui est affiché |

## Formats pris en charge

> Statut à jour par format (implémenté, vérifié sur référence indépendante, synthétique ou fichier réel) : [`docs/STATUT.md`](docs/STATUT.md). Aucun format propre au jeu n'a encore été vérifié sur un fichier réel.

| Module | Ce qui est géré | Limites connues |
|---|---|---|
| **Images** | PNG (tous types, 1 à 16 bits, entrelacé), DDS (BC1, BC2, BC3, BC4, BC5, BC6H, BC7, RGBA/BGRA, 565, luminance, alpha, 16 bits), BMP, TGA ; JPEG, GIF, TIFF, ICO, WebP via le décodeur Windows (WIC). Export PNG/BMP/TGA | BC6H : aperçu 8 bits tonemappé (le DDS d'origine reste intact) ; DDS cube/volume/tableau : première face seulement ; mip 0 uniquement ; BMP compressé en RLE refusé |
| **Modèles 3D** | OBJ (faces à n côtés, indices négatifs, groupes), STL (binaire et ASCII), PLY (ASCII, binaire LE/BE), glTF 2.0 (GLB, .gltf à tampon intégré **ou avec ses .bin voisins**, hiérarchie de nœuds, couleur de matériau). Aperçu statique expérimental des drawables/fragments GTA VI RPF9 `.#dr`/`.#ft` (positions flottantes/quantifiées et indices meshlet). Conversion entre OBJ, STL, PLY et GLB | RAGE : géométries repérées avec les structures documentées; ordre/LOD non reconstitués. Textures, matériaux, skinning, animations, `.#dd` et autres ressources non pris en charge. Formats RPF7 GTA V (`.ydr`, `.ydd`, `.yft`, `.wdr`, `.wft`) non pris en charge. Formats ouverts : géométrie seulement ; tampons glTF externes lus **uniquement** dans le même dossier ou la même archive (références relatives strictes : `..`, chemin absolu, lecteur et schéma refusés) ; Draco/meshopt refusés ; polygones concaves triangulés en éventail ; au-delà de 2 millions de triangles, aperçu refusé (conversion possible) |
| **Images** | PNG (tous types, 1 à 16 bits, entrelacé), DDS (BC1, BC2, BC3, BC4, BC5, BC6H, BC7, RGBA/BGRA, 565, luminance, alpha, 16 bits), BMP, TGA ; JPEG, GIF, TIFF, ICO, WebP via le décodeur Windows (WIC). Export PNG/BMP/TGA | BC6H : aperçu 8 bits tonemappé (le DDS d'origine reste intact) ; DDS cube/volume/tableau : première face seulement ; mip 0 uniquement ; BMP compressé en RLE refusé |
| **Audio** | WAV (PCM 8/16/24/32 bits, flottant, A-law, µ-law), OGG Vorbis, Opus (mono/stéréo). Export WAV 16 bits | Opus multicanal (mappage ≠ 0) refusé ; **AWC** : les flux Opus des AWC musique sont lus et exportés (Ogg Opus ou WAV, repères dans `markers.txt`), les flux PCM sont grisés, un AWC qui n'est pas de la musique n'est décrit que par son en-tête ; audio décodé en mémoire (plafond 256 Mo) |
| **Archives ZIP** | Arborescence, sous-dossiers, ZIP imbriqués, ZIP64 ; entrées > 64 Mo lues en flux | Entrées chiffrées non gérées (message d'erreur) ; chemins `..` ignorés |
| **Archives RPF7 / RPF9** | RPF7 non protégées : arborescence, entrées stockées ou Deflate, export brut ; RPF9 : récupération partielle par flux zlib (index mis en cache), export brut et reconstruction des pages système/graphiques pour les ressources RAGE `.#dr`/`.#ft` compatibles avec l'aperçu statique | RPF7 avec index protégé ou entrée chiffrée refusée (aucun déchiffrement) ; noms d'origine RPF9 indisponibles ; aperçu RAGE limité à la géométrie statique documentée |
| **Textures TTPF** | Chaque texture = un `.dds` virtuel : BC1 à BC7 (dont BC6H), RGBA8, BGRA8, R8, RG8, R16, R16F, RGBA16, RGBA16F ; cubes (DDS cubemap à 6 faces) ; tableaux (tranche 0 à l'aperçu, toutes les tranches à l'export en lot) | **BCPack BC1 décodé de façon approchée** (signalé « rendu approché » ; flux douteux refusés) ; tables exactes extraites du jeu non distribuées et uniquement chargeables à l'exécution via `GTAALL_BCPACK_TABLES_DIR`. **Volumes 3D** à une mip (éléments de 2 ou 8 octets, export DDS Texture3D). Restent en grisé avec la cause précise, jamais affichés faux : BCPack BC3/BC4/BC5/BC6H/BC7 (pas encore portés, voir `docs/BCPACK-ETAT-DE-L-ART.md`) et les autres volumes. Voir `docs/TEXTURES-NON-DECODABLES.md` |
| **Texte et données** | Texte (encodage détecté), XML et JSON indentés (DTD refusée), RBF (arbre lu et mis en forme), PSO (enveloppe : sections, somme de contrôle, table de blocs) | Aperçu limité à 1 Mo ; le sens des champs RBF et le contenu des blocs PSO ne sont pas connus (export brut) |
| **Vidéo** | En-tête Bink 1/2 | Pas de lecture |

## Cache et performances

- **Aperçus** : cache mémoire LRU à budget d'octets (images et sons *décodés*, texte), 256 Mo par défaut, réglable (Paramètres → Visionneuse), vidage en un clic (barre d'état).
- **Index RPF9** : mémorisé sur disque, invalidé si la taille ou la date de l'archive change. La réouverture est immédiate.
- **TTPF** : cache des blocs zlib décompressés (256 Mo) par magasin ouvert.
- **Archives imbriquées** : un RPF7 stocké tel quel dans un autre est lu **en place** (aucune copie) ; les ZIP et les entrées compressées sont extraits une fois dans le dossier de cache.
- Toutes les lectures et décodages se font **hors du thread d'interface**, avec annulation : changer de sélection annule l'aperçu en cours.

Mesures réalisées par les tests (machine de développement, Linux) : PNG 3000×3000 : **≈ 260 ms** au premier affichage, **≈ 0,01 ms** depuis le cache ; dossier de **30 000 fichiers** : listage ≈ 0,3 s, filtre ≈ 40 ms, tri ≈ 100 ms ; recherche récursive dans 30 000 fichiers ≈ 0,4 s ; archives synthétiques : RPF7 de 500 000 entrées ouvert en ≈ 2 s, RPF9 de 791 Mio (100 000 flux) indexé en ≈ 6 s.

## État de la vérification

| Élément | État |
|---|---|
| Noyau, Imaging, Images, Archives, Textures, Audio, Vidéo, Données, BuiltIn, **Presentation** (ViewModels) | **Compilés et testés** (Windows, SDK .NET 10.0.404) ; build Release sans avertissement, tests Smoke et Viewer réussis |
| Décodeurs PNG/DDS/BMP/TGA | Comparés pixel à pixel (PNG, BMP, TGA, DDS non compressés : identiques) ou avec tolérance (DXT1/3/5 : écart max 8, moyen < 0,8) à des **fichiers de référence produits par des outils indépendants** (Pillow). 240 fichiers corrompus au hasard n'avaient rien révélé ; `tools/fuzz-readers` (plus de 170 000 fichiers abîmés, tous lecteurs) a signalé six cas BMP, TGA et TTPF, corrigés avec quatre cas voisins ; environ 94 000 fichiers abîmés de plus (peau GLB, matériaux, OBJ et `.mtl`) n'ont rien signalé : depuis, uniquement des erreurs prévues |
| Décodeurs audio | WAV, Vorbis, Opus comparés à libsndfile / libvorbis / libopus (WAV : écart ≤ 2 ; Vorbis et Opus : écart relatif < 2 %). 75 fichiers corrompus au hasard : erreurs prévues uniquement |
| Modèles 3D | Analyseurs comparés à **trimesh** sur 38 fichiers de référence (triangles, bornes, surface, volume), cas limites écrits à la main (quadrilatères, indices négatifs, PLY gros-boutiste, STL binaire commençant par « solid », échelle négative), 360 fichiers corrompus au hasard et données hostiles (en-têtes annonçant des milliards d'éléments, glTF cyclique) : refus clairs, jamais de plantage. Les **24 fichiers écrits par GTAALL-tool sont relus par trimesh** ; les GLB écrits, **peaux comprises**, passent le **validateur officiel glTF du Khronos** sans erreur ni avertissement ; **glTF-Transform** (indépendant) recalcule les matrices des nœuds d'os, et **trimesh** relit l'OBJ écrit avec son `.mtl`. L'export GLB redresse les modèles « Z vers le haut » (STL, PLY, drawables) en « Y vers le haut ». Mathématique de caméra (distance, regard, axes Y/Z, bornes, panoramique, ajustement tenant compte du champ horizontal de WPF) testée |
| Conteneurs, export, cache | ZIP (imbriqué, chemin d'évasion, entrée de 70 Mo), RPF9 et TTPF **synthétiques**, export en lot (conflits, annulation, chemins hostiles, fichiers illisibles), cache LRU : testés |
| ViewModels | Explorateur (arbre, liste, filtres, tri, recherche récursive, historique, archives, erreurs), aperçu (annulation, sélections rapides), lecteur audio, visionneuse d'image, boîte d'export : testés avec un faux thread d'interface et de faux services. Ces tests ont révélé **plusieurs défauts réels**, corrigés (sélection de l'arbre, ouverture d'archive lancée deux fois, chargement concurrent de l'arbre, liste périmée pendant l'ouverture d'une archive, annulation d'export) |
| Extensibilité | Un module d'exemple complet (nouveau type, visualiseur, conversion) s'intègre sans toucher au noyau : testé |
| `GtaAll.App` (WPF) | Compilation Release WPF réussie sur Windows avec .NET 10.0.404, sans avertissement. **L'application n'a pas encore été lancée ni vérifiée visuellement**. Le test `XamlTests` vérifie les liaisons `{Binding}` (134), ressources (287) et gestionnaires (34) |
| GTA VI RPF9 statique | Décodeur et tests synthétiques (séparation des pages, extensions système, positions float/quantifiées, meshlet, `ModelContent`) : compilés et exécutés sous Linux (1 075 vérifications). **Aucune archive réelle n'a été validée** ; le test de conformité sur un échantillon réel attend `GTAALL_SAMPLES_DIR` |
| BCPack BC1, volumes 3D, rapport de diagnostic | Compilés et exécutés dans les Smoke tests sur vecteurs synthétiques. Le rendu sur des données réelles du jeu reste à vérifier |
| Lecture audio (NAudio), décodage WIC | Compilation réussie ; lecture audio et décodage WIC restent à valider dans l'application |
| Aspect visuel | **Jamais vu** : mise en page, thèmes, icônes à valider à l'œil |
| Archives réelles du jeu | Jamais testé (données synthétiques uniquement) ; restauration NuGet réussie, les versions connues n'ont aucun paquet vulnérable signalé par `dotnet list package --vulnerable --include-transitive` |

### Validation manuelle restant à faire sous Windows
1. Lancer l'application : assistant de bienvenue, ouverture d'un dossier de test, un PNG, un DDS, un WAV, un OGG, un ZIP.
2. Lecture audio : vérifier le son, la pause, le déplacement, l'arrêt en changeant de fichier ; sans carte son, un message doit s'afficher.
3. Essayer un vrai `.rpf` et un vrai `.ttpf` ; tester l'export en lot d'un dossier vers un dossier **hors** des sources.
4. Changer de thème dans Paramètres et vérifier la lisibilité des listes, de l'arbre et des visionneuses.

## Apparence
- **Deux axes indépendants** : le *thème* (couleurs seules) et le *style* (surfaces : Standard ou Liquid Glass). L'*accent* se surcharge par-dessus le thème (7 préréglages ou `#RRGGBB`, ajusté automatiquement s'il est illisible).
- **Architecture** : `GtaAll.Core/Appearance` (catalogue, préférences, résolveur, testés) → `ThemeManager` (WPF) remplace les brosses de `Application.Resources` ; `Themes/Controls.xaml` ne contient plus aucune couleur et n'utilise que `DynamicResource` : le changement est immédiat, sans redémarrage.
- **Liquid Glass (Bêta)** : badge BÊTA et avertissement dans les Paramètres ; jamais activé automatiquement ; incompatible avec Noir OLED (désactivé dans la liste). Transparence réglable de 0 à 50 % (les zones de données restent quasi opaques, les listes déroulantes opaques).
- **Flou** : fond Mica de Windows 11 22H2+ (build ≥ 22621) uniquement. Ailleurs : surfaces translucides **sans flou** sur un dégradé. Pas de flou par panneau (impossible nativement en WPF).
- **Sans transparence** : option manuelle, et repli automatique si Windows désactive les effets de transparence ; le contraste élevé de Windows impose le style Standard.
- **Retrait de la bêta** : thème et style sont enregistrés sous forme de clés texte. Si le style n'existe plus, il est remplacé par Standard au chargement (message affiché), le reste des préférences est conservé.
- **Retour en arrière** : aperçu en direct dans les Paramètres, « Annuler » (ou fermer) restaure l'apparence enregistrée ; « Revenir à l'apparence précédente » recharge la précédente.
- **Suivre Windows** : sombre → thème sombre choisi, clair → Blanc ; réévalué quand Windows change (événement système, non testé ici).

## Architecture

Voir [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md). En bref : un noyau (`GtaAll.Core`) définit les **conteneurs** (dossier, ZIP, RPF, TTPF… vus comme des dossiers) et les **gestionnaires** (aperçu et conversion d'un type de fichier) ; chaque module les implémente ; une couche **MVVM sans dépendance WPF** (`GtaAll.Presentation`) porte toute la logique d'interface ; `GtaAll.App` n'est que XAML et services Windows.

**Ajouter un module** : voir [`docs/AJOUTER-UN-MODULE.md`](docs/AJOUTER-UN-MODULE.md) (squelette complet, testé).

## Limites
- RPF7 : les index protégés et les entrées chiffrées ne sont pas déchiffrés; les modèles GTA V ne sont pas encore décodés. RPF9 : noms d'origine indisponibles, car la table des matières n'est pas déchiffrée. Le décodeur GTA VI `.#dr`/`.#ft` est limité à la géométrie statique documentée et n'a pas encore été validé sur une archive réelle.
- Indexeur RPF9 monothread : environ 6 s pour une archive synthétique de 791 Mio ; performances sur de grosses archives réelles inconnues.
- Modèles 3D : les formats ouverts sont pris en charge; le sous-ensemble GTA VI RPF9 s'appuie sur les notes communautaires citées ci-dessous et reste expérimental. Les formats GTA V RPF7 et les ressources GTA VI autres que `.#dr`/`.#ft` ne sont pas gérés.
- Aperçu d'un `.gltf` à tampons externes : le résultat est mis en cache sur le nom, la taille et le chemin du `.gltf` ; si seul un `.bin` change, vider le cache (barre d'état).
- La vue 3D (`Viewport3D`) n'a jamais été affichée ; sa logique (caméra, parties, ombrage) est testée, son rendu ne l'est pas.
- Formats d'après des notes communautaires (GTA6-Asset-Info, GPL-3.0), non confirmées par le code du jeu.
- Les aperçus sont décodés en mémoire : un fichier démesuré est refusé avec un message plutôt que de saturer la mémoire.

## Ligne de commande
`GtaAll.Diag` (rapport texte, aperçu de textures, export) reste disponible : `dotnet run --project src/GtaAll.Diag -- fichier.ttpf --apercu page.html` ou `--export dossier`. Le dossier de sortie doit être hors des sources.

Textures non décodables : `dotnet run --project src/GtaAll.Diag -- fichier.ttpf --rapport rapport.csv` écrit un CSV (cause, format, codecs de bloc) et affiche le bilan par cause et par format. Tables BCPack BC1 plus récentes (dossier `data` d'un clone de bcpack-rs) : `--bcpack-tables <dossier>` ou variable d'environnement `GTAALL_BCPACK_TABLES_DIR`.

## Usage légitime
Travaillez uniquement avec vos propres fichiers. Ne redistribuez pas les ressources extraites.

## Sous-projets et licences
`docs/SOUS-PROJETS.md` (état de vérification des entrées de `sous-tool/`) et `THIRD_PARTY_NOTICES.md` (bibliothèques et sources de référence).
