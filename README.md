# GTAALL-tool

**Visionneuse de ressources** (C# / .NET 8 / WPF) pour explorer, afficher et exporter les fichiers d'**une copie du jeu que vous possédez**, en **lecture seule**. Un seul logiciel, plusieurs modules indépendants : images, audio, archives ZIP et RPF9, magasins de textures TTPF, texte et données.

> Les sources ne sont jamais modifiées. Aucune dépendance Python, aucun lanceur d'outils tiers.

## Lancer (Windows 10/11)

Prérequis : **Visual Studio 2022 17.8+** (charge de travail « Développement .NET Desktop ») ou le **SDK .NET 8** seul.

1. Ouvrir `GtaAllTool.sln` dans Visual Studio. La restauration NuGet télécharge trois paquets : `NAudio 2.2.1` (sortie audio), `NVorbis 0.10.5` (décodage Ogg Vorbis), `Concentus 2.2.2` (décodage Opus).
2. Définir **`GtaAll.App`** comme projet de démarrage, puis **F5**.

En ligne de commande : `dotnet build GtaAllTool.sln` puis `dotnet run --project src/GtaAll.App`.

Tests (multiplateforme, ne demandent pas WPF) :
```
dotnet run --project tests/GtaAll.Core.SmokeTests              # noyau d'origine : 158 vérifications
dotnet run -c Release --project tests/GtaAll.Viewer.Tests      # visionneuse : 300 vérifications
```

## Utiliser

- **Ouvrir** : bouton « Dossier » / « Fichier », menu « Récents », ou **glisser-déposer** dans la fenêtre. Les archives **ZIP**, **RPF9** et les magasins **TTPF** s'ouvrent comme des dossiers (dans l'arbre à gauche ou par double-clic dans la liste). Les ZIP imbriqués fonctionnent.
- **Filtrer** : champ de recherche (nom, type, détail), puces par famille (Images, Audio, Archives, Texte et données, Vidéo, Autres), case « Sous-dossiers » pour chercher récursivement. Tri par colonne.
- **Afficher** : sélectionner un fichier. Image (zoom à la molette, déplacement par glisser, canaux R/V/B/Alpha, fond damier/sombre/clair), son (lecture, pause, déplacement sur la forme d'onde, boucle, volume), texte/XML/JSON mis en forme, vue hexadécimale pour le reste. Panneau « Informations » à droite.
- **Exporter** : « Exporter » (sélection) ou « Tout exporter » (tout ce qui est affiché, dossier ou résultats de recherche). Choix par famille : original, ou converti (images → PNG/BMP/TGA, OGG/Opus → WAV). Option arborescence, politique de conflit (renommer / ignorer / écraser), progression, annulation, liste des échecs.

| Raccourci | Action |
|---|---|
| Ctrl+O / Ctrl+Maj+O | Ouvrir un dossier / un fichier |
| Ctrl+F · Échap | Aller à la recherche · l'effacer |
| Alt+← / Alt+→ / Alt+↑ · F5 | Précédent / Suivant / Dossier parent · Actualiser |
| Entrée · double-clic | Ouvrir le dossier ou l'archive sélectionné |
| Ctrl+E / Ctrl+Maj+E | Exporter la sélection / tout ce qui est affiché |

## Formats pris en charge

| Module | Ce qui est géré | Limites connues |
|---|---|---|
| **Images** | PNG (tous types, 1 à 16 bits, entrelacé), DDS (BC1, BC2, BC3, BC4, BC5, BC6H, BC7, RGBA/BGRA, 565, luminance, alpha, 16 bits), BMP, TGA ; JPEG, GIF, TIFF, ICO, WebP via le décodeur Windows (WIC). Export PNG/BMP/TGA | BC6H : aperçu 8 bits tonemappé (le DDS d'origine reste intact) ; DDS cube/volume/tableau : première face seulement ; mip 0 uniquement ; BMP compressé en RLE refusé |
| **Audio** | WAV (PCM 8/16/24/32 bits, flottant, A-law, µ-law), OGG Vorbis, Opus (mono/stéréo). Export WAV 16 bits | Opus multicanal (mappage ≠ 0) refusé ; AWC reconnu par en-tête seulement, **pas de lecture** ; audio décodé en mémoire (plafond 256 Mo) |
| **Archives ZIP** | Arborescence, sous-dossiers, ZIP imbriqués, ZIP64 ; entrées > 64 Mo lues en flux | Entrées chiffrées non gérées (message d'erreur) ; chemins `..` ignorés |
| **Archives RPF9** | Indexation par repérage des flux zlib (index mis en cache sur disque), aperçu, export brut | **Noms d'origine indisponibles** (table des matières chiffrée, aucun déchiffrement tenté) ; autres versions de RPF refusées explicitement |
| **Textures TTPF** | Chaque texture = un `.dds` virtuel : BC1 à BC7 (dont BC6H), RGBA8, BGRA8, R8, RG8, R16, R16F, RGBA16, RGBA16F ; cubes (DDS cubemap à 6 faces) ; tableaux (tranche 0 à l'aperçu, toutes les tranches à l'export en lot) | **BCPack BC1 décodé de façon approchée** (signalé « rendu approché » ; flux douteux refusés) ; **volumes 3D** à une mip (éléments de 2 ou 8 octets, export DDS Texture3D). Restent en grisé avec la cause précise, jamais affichés faux : BCPack BC3/BC4/BC5/BC6H/BC7 (pas encore portés, voir `docs/BCPACK-ETAT-DE-L-ART.md`) et les autres volumes. Voir `docs/TEXTURES-NON-DECODABLES.md` |
| **Texte et données** | Texte (encodage détecté), XML et JSON indentés (DTD refusée), PSO/RBF reconnus par signature | Aperçu limité à 1 Mo ; PSO/RBF en hexadécimal (pas d'analyse de structure) |
| **Vidéo** | En-tête Bink 1/2 | Pas de lecture |

## Cache et performances

- **Aperçus** : cache mémoire LRU à budget d'octets (images et sons *décodés*, texte), 256 Mo par défaut, réglable (Paramètres → Visionneuse), vidage en un clic (barre d'état).
- **Index RPF9** : mémorisé sur disque, invalidé si la taille ou la date de l'archive change. La réouverture est immédiate.
- **TTPF** : cache des blocs zlib décompressés (256 Mo) par magasin ouvert.
- **Archives imbriquées** : extraites une fois dans le dossier de cache.
- Toutes les lectures et décodages se font **hors du thread d'interface**, avec annulation : changer de sélection annule l'aperçu en cours.

Mesures réalisées par les tests (machine de développement, Linux) : PNG 3000×3000 : **≈ 260 ms** au premier affichage, **≈ 0,01 ms** depuis le cache ; dossier de **30 000 fichiers** : listage ≈ 0,3 s, filtre ≈ 40 ms, tri ≈ 100 ms ; recherche récursive dans 30 000 fichiers ≈ 0,4 s.

## État de la vérification

| Élément | État |
|---|---|
| Noyau, Imaging, Images, Archives, Textures, Audio, Vidéo, Données, BuiltIn, **Presentation** (ViewModels) | **Compilés et testés** (Linux, SDK .NET 8.0.134) : 0 avertissement, 0 erreur |
| Décodeurs PNG/DDS/BMP/TGA | Comparés pixel à pixel (PNG, BMP, TGA, DDS non compressés : identiques) ou avec tolérance (DXT1/3/5 : écart max 8, moyen < 0,8) à des **fichiers de référence produits par des outils indépendants** (Pillow). 240 fichiers d'image corrompus au hasard : uniquement des erreurs prévues, jamais de plantage |
| Décodeurs audio | WAV, Vorbis, Opus comparés à libsndfile / libvorbis / libopus (WAV : écart ≤ 2 ; Vorbis et Opus : écart relatif < 2 %). 75 fichiers corrompus au hasard : erreurs prévues uniquement |
| Conteneurs, export, cache | ZIP (imbriqué, chemin d'évasion, entrée de 70 Mo), RPF9 et TTPF **synthétiques**, export en lot (conflits, annulation, chemins hostiles, fichiers illisibles), cache LRU : testés |
| ViewModels | Explorateur (arbre, liste, filtres, tri, recherche récursive, historique, archives, erreurs), aperçu (annulation, sélections rapides), lecteur audio, visionneuse d'image, boîte d'export : testés avec un faux thread d'interface et de faux services. Ces tests ont révélé **plusieurs défauts réels**, corrigés (sélection de l'arbre, ouverture d'archive lancée deux fois, chargement concurrent de l'arbre, liste périmée pendant l'ouverture d'une archive, annulation d'export) |
| Extensibilité | Un module d'exemple complet (nouveau type, visualiseur, conversion) s'intègre sans toucher au noyau : testé |
| `GtaAll.App` (WPF) | **Jamais compilé ni lancé par l'auteur de cette version** (WPF ne se compile pas sous Linux ; NuGet inaccessible depuis l'environnement). Contrôles faits à la place : XAML bien formé ; **chaque liaison `{Binding}` (134) vérifiée par réflexion contre le ViewModel**, chaque ressource (287) et gestionnaire (34) résolus (test `XamlTests`, rejoué à chaque exécution) ; code C# compilé par Roslyn sans les assemblies WPF : aucune erreur sur les API du projet. **Ce n'est pas une compilation WPF** |
| BCPack BC1, volumes 3D, rapport de diagnostic (ajouts de décembre 2026) | **Jamais compilés ni exécutés en C#** (environnement sans `dotnet`). Vérifiés à la place : miroir Python de la logique contre le décodeur de référence de bcpack-rs et contre des flux fabriqués par un encodeur de test, adressage 3D injectif, contrôle d'équilibre syntaxique. Les tests `SmokeTests` correspondants sont à exécuter. Rendu sur données réelles non vérifié |
| Lecture audio (NAudio), décodage WIC | Écrits d'après l'API documentée, **jamais exécutés** |
| Aspect visuel | **Jamais vu** : mise en page, thèmes, icônes à valider à l'œil |
| Archives réelles du jeu | Jamais testé (données synthétiques uniquement) ; les noms de paquets NuGet/versions ont été vérifiés dans les sources officielles, la restauration depuis nuget.org n'a pas été exécutée |

### À faire sous Windows (première fois)
1. `dotnet build GtaAllTool.sln` : si une erreur de compilation WPF apparaît, c'est dans `src/GtaAll.App` (le reste est validé) ; envoyez-la.
2. Lancer l'application : assistant de bienvenue, ouverture d'un dossier de test, un PNG, un DDS, un WAV, un OGG, un ZIP.
3. Lecture audio : vérifier le son, la pause, le déplacement, l'arrêt en changeant de fichier ; sans carte son, un message doit s'afficher.
4. Essayer un vrai `.rpf` et un vrai `.ttpf` ; tester l'export en lot d'un dossier vers un dossier **hors** des sources.
5. Changer de thème dans Paramètres et vérifier la lisibilité des listes, de l'arbre et des visionneuses.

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
- Noms de fichiers RPF9 indisponibles : la table des matières est chiffrée, aucun déchiffrement n'est tenté. Les ressources RAGE ne sont pas réassemblées ; l'export est brut.
- Indexeur RPF9 monothread, performances sur de grosses archives réelles inconnues.
- Formats d'après des notes communautaires (GTA6-Asset-Info, GPL-3.0), non confirmées par le code du jeu.
- Les aperçus sont décodés en mémoire : un fichier démesuré est refusé avec un message plutôt que de saturer la mémoire.

## Ligne de commande
`GtaAll.Diag` (rapport texte, aperçu de textures, export) reste disponible : `dotnet run --project src/GtaAll.Diag -- fichier.ttpf --apercu page.html` ou `--export dossier`. Le dossier de sortie doit être hors des sources.

Textures non décodables : `dotnet run --project src/GtaAll.Diag -- fichier.ttpf --rapport rapport.csv` écrit un CSV (cause, format, codecs de bloc) et affiche le bilan par cause et par format. Tables BCPack BC1 plus récentes (dossier `data` d'un clone de bcpack-rs) : `--bcpack-tables <dossier>` ou variable d'environnement `GTAALL_BCPACK_TABLES_DIR`.

## Usage légitime
Travaillez uniquement avec vos propres fichiers. Ne redistribuez pas les ressources extraites.

## Sous-projets et licences
`docs/SOUS-PROJETS.md` (état de vérification des entrées de `sous-tool/`) et `THIRD_PARTY_NOTICES.md` (bibliothèques et sources de référence).
