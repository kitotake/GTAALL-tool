# Architecture

```
                       ┌──────────────────────────── GtaAll.App (WPF) ────────────────────────────┐
                       │ XAML + services Windows seulement : fenêtres, vues, NAudio, WIC, dialogues │
                       └───────────────┬───────────────────────────────────────────────────────────┘
                                       │ liaisons (MVVM)
                       ┌───────────────▼────────────── GtaAll.Presentation ───────────────────────┐
                       │ ViewModels sans WPF : Explorer, Preview, Image/Audio/Texte/Hex, Export    │
                       └───────────────┬───────────────────────────────────────────────────────────┘
                                       │
   GtaAll.BuiltIn  ◄── seule liste des modules livrés (racine de composition des modules)
        │
        ├── GtaAll.Images ───────────────┐
        ├── GtaAll.Models    (OBJ, STL, PLY, glTF/GLB)
        ├── GtaAll.Archives  (ZIP, RPF7, RPF9) │      chaque module ne dépend que de Core
        ├── GtaAll.Rage      (pages des ressources RAGE : bibliothèque appuyée sur Archives, hors BuiltIn)
        ├── GtaAll.Textures  (TTPF) ─────┼──►   (Images et Textures partagent GtaAll.Imaging)
        ├── GtaAll.Audio     (WAV/OGG/Opus)
        ├── GtaAll.Video, GtaAll.StructuredData
        ▼
   GtaAll.Imaging : codecs de pixels (PNG, DDS, BMP, TGA, BC1-BC7)          GtaAll.Core : noyau, sans module
```

## Le contrat des modules (`GtaAll.Core/Resources`)

| Notion | Rôle |
|---|---|
| `IResourceContainer` | Une source navigable vue comme un dossier : liste les enfants, énumère récursivement, ouvre un élément en lecture. Dossier, ZIP, RPF9, TTPF en sont des implémentations. Lecture seule, utilisable depuis plusieurs threads. |
| `IContainerProvider` | Sait ouvrir certains éléments (`.zip`, `.rpf`, `.ttpf`…) comme des conteneurs. Reçoit un `ContainerOpenContext` (dossier de cache, progression, annulation). |
| `IResourceHandler` | Sait **afficher** (`Preview` → un `PreviewContent`) et **convertir** (`ExportFormats` / `Export`) un type de fichier. |
| `PreviewContent` | Résultat d'aperçu : `ImageContent`, `AudioContent`, `ModelContent`, `TextContent`, `HexContent`, `InfoContent`… Ouvert : un module peut en ajouter. |
| `IResourceModule` | Un module = ses types connus (`KnownTypes`), ses fournisseurs de conteneurs et ses gestionnaires. Étend `IFormatModule` (reconnaissance de fichiers de l'outil en ligne de commande). |
| `ResourceRegistry` | Réunit les modules. Lit les réglages **à chaque recherche** : activer ou désactiver un module prend effet sans redémarrage. |

Idée centrale : **tout est un flux d'octets**. Une texture TTPF est exposée comme un `.dds` virtuel, une entrée RPF9 comme un fichier `.xml` ou `.dds`, une entrée ZIP comme elle-même. Les gestionnaires n'ont donc jamais besoin de savoir d'où vient un fichier : l'aperçu et la conversion DDS → PNG fonctionnent pareil dans un dossier, un ZIP, un RPF ou un TTPF.

## Modèles 3D

`MeshData` (Core, comme `RasterImage` et `PcmAudio`) : positions, normales, indices, parties colorées ; **validé à la construction** (indices dans les bornes, nombres finis, limites de taille) : un modèle corrompu est refusé avant tout rendu. `GtaAll.Models` contient les analyseurs et écrivains (OBJ, STL, PLY, glTF/GLB) et le gestionnaire. `ModelViewerViewModel` porte toute la mathématique de caméra (orbite, zoom, panoramique, ajustement au modèle et à la fenêtre, axe vertical Y ou Z, six vues standard) ; la vue WPF ne fait que convertir et dessiner. Point d'attention : `PerspectiveCamera.FieldOfView` de WPF est le champ **horizontal**.

### Fichiers voisins (`SiblingFiles`)
Un gestionnaire peut lire un fichier voisin de la ressource (le `.bin` d'un `.gltf`) via `PreviewRequest.ReadSibling` / `ExportRequest.ReadSibling`. Trois protections indépendantes : (1) `Normalize` refuse `..`, chemins absolus, lecteurs, schémas, caractères de contrôle, après décodage `%xx` ; (2) la résolution **parcourt la liste des éléments du conteneur** (jamais de concaténation de chemin) : un nom absent est « introuvable » ; (3) `FolderContainer` refuse lui aussi `..`. Un fichier voisin est borné à 256 Mo.

## Flux d'un aperçu

`sélection` → `PreviewHostViewModel` (annule l'aperçu précédent) → tâche de fond : `ResourceRegistry.LoadPreview` → cache ? sinon `container.OpenRead` → flux positionnable → `FindHandler` (extension, puis signature) → `handler.Preview` → `PreviewContent` mis en cache → `PreviewViewModelFactory` → ViewModel de visionneuse → `DataTemplate` WPF.
Toute erreur de décodage devient un `InfoContent` d'erreur affiché : le décodage de données externes ne fait jamais planter l'interface.

## Export

`BatchExporter` (indépendant de l'interface) : développe les dossiers, choisit pour chaque fichier le format demandé pour sa famille (sinon l'original), écrit dans `fichier.part` puis renomme (jamais de fichier à moitié écrit), applique la politique de conflit. Garanties testées : les noms sont assainis (caractères interdits, noms réservés Windows, longueur) ; `FileNames.SafeCombine` refuse toute sortie hors du dossier de destination (`..`, chemins absolus, lecteurs) ; le dossier de destination ne peut pas être dans les sources ; un échec isole le fichier fautif sans arrêter le lot ; l'annulation conserve ce qui est déjà écrit.

**Fichiers voisins à l'export** (`ExportRequest.Companions`, `IExportCompanions`) : un format qui a besoin d'un second fichier (le `.mtl` d'un OBJ) le demande à l'hôte, qui le nomme d'après le fichier principal, **sans espace** (`mtllib` sépare ses noms par des espaces), et le rend à l'appelant avec son nom définitif pour qu'il le cite. Garanties testées : un fichier existant n'est remplacé que si le fichier principal l'est aussi, sinon le voisin prend un autre nom (`x_2.mtl`) ; dans un lot, les chemins déjà réservés sont évités et ceux des voisins s'ajoutent aux réservés ; les voisins s'écrivent en `.part` et sont renommés avant le fichier principal ; un échec supprime les `.part` et les voisins que cet export a créés (ceux qu'il a remplacés ne peuvent pas être restaurés). Sans hôte qui offre des voisins (`Companions` nul), un format se contente d'un seul fichier.

## Archives imbriquées (`IFileRangeSource`)

Un conteneur dont un élément est stocké tel quel dans un fichier du disque (RPF7 : ni compressé ni chiffré) l'annonce par `IFileRangeSource.TryGetFileRange` : fichier hôte, décalage, longueur. `Rpf9ContainerProvider.Open` ouvre alors un `.rpf` imbriqué à signature RPF7 **en place**, comme une plage du fichier hôte, au lieu de le copier dans le cache. Garanties testées : les décalages de l'index imbriqué sont relatifs à la plage et rien n'est lu au-delà (une entrée qui vise un octet situé après la fin de l'archive imbriquée, mais encore dans l'hôte, est refusée) ; l'identifiant de cache contient la plage ; `SourceDirectory` reste le dossier de l'hôte, donc un export ne peut pas viser le dossier du jeu ; un hôte tronqué après ouverture donne une erreur prévue. Les entrées compressées, les ZIP et les RPF9 imbriqués sont toujours extraits dans le cache.

## Bornes mémoire des lecteurs

Règle : **aucune allocation proportionnelle à une valeur lue dans le fichier sans borne indépendante du fichier**. Chaque borne ci-dessous est née d'un défaut mesuré (chiffres dans `docs/STATUT.md`) :
- **RPF7** : au plus 1 million d'entrées, 64 niveaux, 256 Mio d'index ; un nom visé par plusieurs entrées n'est décodé qu'une fois ; l'index est refusé si ses chemins cumulés dépassent 64 millions de caractères (un fichier de 1,5 Mo faisait épuiser plus de 2 Go).
- **RPF9** : l'indexeur réutilise sa fenêtre de lecture et son tampon de décompression (26 Go lus et 6 Go alloués pour une archive de 791 Mio avant) ; un flux décompressé est borné à 256 Mio.
- **TTPF** : un bloc zlib n'est ni préalloué à sa taille virtuelle annoncée ni décompressé au-delà ; une mip de plus de 768 Mio est refusée.
- **Images** : 768 Mio décodés au plus (`ImageLimits`).

`tools/fuzz-readers` rejoue ces cas : il abîme les fichiers de référence au hasard et signale exceptions imprévues, lenteurs, grosses allocations et blocages.

## Cache

`ResourceCache` : LRU à budget d'octets, thread-safe, commun à tous les modules. Clé d'aperçu = conteneur + chemin + taille (un fichier modifié donne une autre entrée). Un élément plus gros que le budget n'est pas mémorisé. S'y ajoutent l'index RPF9 sur disque et le cache de blocs TTPF (voir README).

## Fils d'exécution

Les ViewModels sont lancés depuis le thread d'interface ; tout accès disque, archive ou décodage passe par `Task.Run`, et les continuations reviennent sur le thread d'interface. Les ouvertures d'archive et chargements d'arbre **en cours sont partagés** (jamais lancés deux fois). Les tests rejouent ce modèle avec un faux thread d'interface (`PumpContext`).

## Règles
- **Core ne dépend d'aucun module** (testé). Un module ne dépend que de Core (et de `Imaging` pour les pixels).
- `Presentation` ne dépend pas de WPF : compilable et testable partout.
- Sources en lecture seule ; sorties hors du dossier des sources (`SafeFileAccess`).
- Un correctif de lecteur s'accompagne d'un test qui **échoue sans lui** (le vérifier en retirant le correctif) et d'un passage de `tools/fuzz-readers`.
- Erreurs d'E/S : converties en message affichable et écrites dans `%LOCALAPPDATA%\GTAALL-tool\logs`.
- Les namespaces historiques (`GtaAll.Core.Formats`, `GtaAll.Core.Search`…) sont conservés pour ne rien casser.

## Tests

| Projet | Contenu |
|---|---|
| `tests/GtaAll.Core.SmokeTests` | Noyau d'origine (formats, réglages, apparence, RPF9, TTPF) |
| `tests/GtaAll.Viewer.Tests` | Décodeurs contre fichiers de référence indépendants (`TestData/make_fixtures.py` les régénère), conteneurs (ZIP, RPF7 dont l'imbrication en place, RPF9, TTPF, AWC), ressources RAGE, modèles 3D, export, cache, ViewModels, **XAML** (liaisons, ressources, gestionnaires), extensibilité, performances, fichiers abîmés |
| `tools/fuzz-readers` | Fuzz par mutation de tous les lecteurs (hors solution) |

Ce que chaque format a prouvé, et ce qu'il n'a jamais prouvé (aucun fichier réel du jeu) : `docs/STATUT.md`.
