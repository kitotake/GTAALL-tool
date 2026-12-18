# Bilan du travail réalisé

Ce document décrit **ce qui a été fait**, par ordre logique, avec ce qui est **testé** et ce qui ne l'est pas. Contexte et reprise : `HANDOFF.md`.

## Demande initiale
Regrouper en un seul logiciel WPF propre et moderne : images (PNG, DDS…), audio (WAV, OGG, Opus), archives ZIP, fichiers RPF et TTPF, explorateur avec filtres, visionneuse intégrée, export individuel et en lot, cache — avec une architecture propre et des modules indépendants. Puis : commencer le module des modèles 3D.

## Phase 1 — Analyse de l'existant
Dépôt cloné (le téléchargement web était bloqué, GitHub accessible en `git`). Existant solide : noyau de modules (`IFormatModule`), indexeur RPF9 par repérage de flux zlib, décodeurs BC, cache de blocs TTPF, thèmes. Manquaient : explorateur, visionneuse unifiée, audio, ZIP, export en lot. Suite d'origine : 130 vérifications vertes (base de non-régression).

## Phase 2 — Noyau (`GtaAll.Core`)
Contrat de ressources : conteneurs virtuels, fournisseurs, gestionnaires, registre activable à chaud, cache LRU à budget d'octets, export en lot (écriture atomique `.part`, conflits, annulation, assainissement des noms, `SafeCombine` contre l'évasion de dossier), types de données partagés. Réglages : version 4 avec migrations (modules ajoutés activés une fois, choix de l'utilisateur respectés).

## Phase 3 — Codecs et modules
- **Imaging** (nouveau) : PNG complet (tous types, 1–16 bits, Adam7, tRNS), DDS (BC1–BC7 dont BC2 ajouté, formats non compressés, DX10), BMP, TGA ; garde-fous de taille.
- **Images** : aperçu + conversion PNG/BMP/TGA ; point d'extension pour décodeurs hôte (WIC dans l'App).
- **Archives** : ZIP (arborescence, imbriqué, grosses entrées en flux, chemins d'évasion ignorés), RPF9 navigable (index en cache disque).
- **Textures** : TTPF navigable (chaque texture = `.dds` virtuel ; textures indécodables listées en grisé avec la raison).
- **Audio** : WAV (PCM, flottant, A/µ-law), Vorbis (NVorbis), Opus (séparateur Ogg maison + Concentus) ; export WAV.
- **Texte/données**, **Vidéo (en-tête)** : gestionnaires ajoutés aux modules existants.
- **BuiltIn** : racine de composition unique.

## Phase 4 — Présentation (MVVM sans WPF) et interface WPF
ViewModels : explorateur (arbre, liste, tri naturel, filtres, recherche récursive plafonnée, historique, ouverture d'archives avec progression/annulation), aperçu (annulation, sélections rapides), lecteur audio, visionneuse d'image (zoom, canaux, fonds), boîte d'export. WPF : fenêtre principale à trois volets, vues par type de contenu (DataTemplates), fenêtre d'export, styles/icônes vectoriels, services (NAudio, WIC, dialogues), réglages « Visionneuse ».

## Phase 5 — Module Modèles 3D (dernier chantier)
- `MeshData` (Core) : maillage **validé à la construction** (indices, valeurs finies, limites 8 M), normales lissées, ombrage à facettes, `ExtractPart`, surface/volume.
- `GtaAll.Models` : OBJ (n-gones en éventail, indices négatifs, groupes, commentaires de fin de ligne), STL binaire/ASCII (détection par la taille, soudure des sommets), PLY (ASCII, LE, BE, propriétés/éléments inconnus ignorés), glTF/GLB (accesseurs avec pas, types normalisés, hiérarchie de nœuds, miroir, couleur de matériau, bandes/éventails) ; **écrivains** OBJ/STL/PLY/GLB. Refus explicites : Draco/meshopt, `sparse`, plus de 2 M triangles en aperçu. **glTF à tampons externes** : lus via `SiblingFiles` (même dossier ou même archive, références strictement relatives) ; tentatives d'évasion (`../`, `%2e%2e/`, `..\`, absolu, `C:`, `file:`) testées, y compris dans un ZIP ; protections vérifiées par mutation.
- `ModelViewerViewModel` : caméra orbitale (orbite, zoom borné, panoramique, six vues, axe Y/Z, ajustement tenant compte du champ **horizontal** de WPF), ombrage lisse/facettes, parties masquables.
- `ModelViewerView` (WPF `Viewport3D`) : lampe frontale suivant la caméra, souris (gauche tourner, droite/milieu déplacer, molette zoom, double-clic recadrer), parties.
- Famille « 3D » dans filtres, icône, boîte d'export, formats d'export, migration réglages v4.

## Défauts réels trouvés par les tests (et corrigés)
Décodeur : alpha BMP 32 bits mal interprété ; exceptions `ArgumentException` de NVorbis sur flux corrompu ; export en lot avec jeton déjà annulé (exception hors `Run`) ; commentaires de fin de ligne OBJ. ViewModels : état de sélection dépendant de la vue ; ouverture d'archive lancée deux fois (la seconde annulait la première) ; chargement concurrent de l'arbre (double-clic juste après l'ouverture ignoré) ; liste périmée affichée pendant l'ouverture d'une archive. Packaging : fichiers périmés après copie par-dessus un ancien dépôt (script de nettoyage ajouté). **Tests faux corrigés** (le code avait raison) : référence flottante libsndfile, normales supposées chez trimesh, invariant de colinéarité, sens de l'ajustement de fenêtre.

## Phase 6 — Série RAGE, durcissement et mesures (décembre 2026)
Travail fait dans un bac à sable Linux (aucun accès à Windows, à WPF ni à une archive réelle), livré en commits sur `feature/rage-series` puis `feature/rage-series-4`.
- **RPF9 / RAGE** : projet `GtaAll.Rage` (pointeurs `0x5…`/`0x6…`, pages système et graphique, lecteur de flux durci), cache d'index non fatal et archive tronquée annoncée comme telle, avertissements de couverture, index v3 (règle de jointure et nom interne par entrée), rapport de conformité sur archive réelle (`GTAALL_SAMPLES_DIR`).
- **RPF7** : lecture sans troncature silencieuse, entrée anormale isolée au lieu de refuser l'archive, fuzz de 200 archives ; archive imbriquée stockée **lue en place** (fiche P7-6) ; mémoire bornée face aux index piégés (fiche P7-7).
- **Mesures** : voir `docs/STATUT.md` (RPF7 de 500 000 entrées, indexeur RPF9 sur 791 Mio : de 9,3 s et 6,4 Go alloués à 6,2 s et 107 Mio, index identique).
- **Fuzz** : `tools/fuzz-readers` a signalé six cas réels dans les lecteurs BMP, TGA et TTPF ; leur correction a fait trouver quatre cas voisins à la lecture du code. Chacun a un test qui échoue sans le correctif.
- **Statut honnête** : `docs/STATUT.md` sépare « référence indépendante », « synthétique » et « fichier réel du jeu ». Aucun format du jeu n'est encore dans la troisième colonne.

## Validation actuelle
- `dotnet run -c Release --project tests/GtaAll.Viewer.Tests` : **911 vérifications** (917 avec `GTAALL_HEAVY_TESTS=1`), `dotnet run --project tests/GtaAll.Core.SmokeTests` : réussi, 0 avertissement. Exécutés sous Linux, SDK .NET 10.0.116. Les 633 vérifications de la validation précédente (Windows) ont été largement dépassées ; la compilation de `GtaAll.App` sous Windows n'a pas été refaite depuis.
- La validation visuelle de l'application, la lecture audio réelle, WIC et les archives du jeu restent à faire.

## Ce qui reste à valider (non fait)
Lancement réel et rendu de l'application ; vue 3D à l'écran ; lecture audio ; décodage WIC ; vraies archives du jeu. Détails et backlog : `HANDOFF.md` §6 et §8.

## État Git
Les travaux ci-dessus sont des commits ; les modifications locales des sous-modules `sous-tool/*` ne font pas partie du dépôt principal et n'ont pas été touchées. Voir `HANDOFF.md` §1 pour les branches.
