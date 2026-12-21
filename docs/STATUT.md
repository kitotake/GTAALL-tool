# Statut par format

État au 21 décembre 2026, `master` (`fa02a98`, après la PR #4) : **1 075 vérifications** (1 081 avec `GTAALL_HEAVY_TESTS=1`), SmokeTests réussis, 0 avertissement. Mesures faites sous Linux avec le SDK .NET 10.0.116 : rien n'a été exécuté sous Windows ni dans l'application WPF.

## Trois niveaux de preuve, à ne pas confondre

| Niveau | Ce que cela prouve | Ce que cela ne prouve pas |
|---|---|---|
| **Référence indépendante** | Le résultat est comparé à celui d'un outil tiers (Pillow, libsndfile, trimesh, validateur Khronos) sur des fichiers que cet outil a produits. | Rien sur les fichiers du jeu, pour les formats propres au jeu. |
| **Synthétique** | Le fichier de test est fabriqué par ce dépôt d'après une description du format (souvent des notes communautaires, non confirmées par le code du jeu). Le code relit ce que le générateur a écrit. | Que le jeu écrit la même chose. Un générateur et un lecteur écrits d'après la même description se donnent raison même si la description est fausse. |
| **Réel** | Un fichier venant d'une copie du jeu. | — |

**Aucun format propre au jeu n'a encore été vérifié sur un fichier réel.** C'est la limite principale du projet : tant qu'un échantillon n'a pas passé `GTAALL_SAMPLES_DIR` (voir plus bas), « compatible » ne doit être écrit nulle part.

## Formats

| Format | Ce qui fonctionne | Preuve | Fichier réel |
|---|---|---|---|
| PNG, BMP, TGA, DDS (BC1 à BC7, non compressés) | Aperçu, export PNG/BMP/TGA | Référence indépendante (Pillow) ; fuzz | Sans objet (formats ouverts) |
| WAV, Ogg Vorbis, Opus | Lecture, export WAV | Référence indépendante (libsndfile, libvorbis, libopus) ; fuzz | Sans objet |
| OBJ, STL, PLY | Aperçu, conversion de l'un à l'autre. OBJ : coordonnées de texture (`vt`) lues et écrites ; à l'export, un **`.mtl` voisin** (couleur diffuse, opacité) cité par `mtllib` et `usemtl`, nommé d'après l'OBJ sans espace, sans jamais écraser un fichier étranger. Le `.mtl` n'est **pas lu**, ni les textures | Référence indépendante (trimesh relit l'OBJ et son `.mtl`) ; fuzz | Sans objet |
| glTF / GLB | Aperçu, conversion. Lus et écrits : UV, matériaux (couleur, opacité, double face) et une **peau** (un squelette, 4 influences par sommet, matrices de repos inverses, un nœud par os). Tangentes écrites, non lues. Export en **Y vers le haut** : un modèle Z haut (STL, PLY, drawables GTA VI) est tourné à l'écriture GLB. Non lus ni écrits : textures, animations, plus de 4 influences par sommet, plusieurs peaux | Référence indépendante (validateur Khronos : aucune erreur ni avertissement sur les GLB écrits, peaux comprises ; glTF-Transform recalcule les matrices de nœuds d'os) ; fuzz | Sans objet |
| ZIP | Navigation, ZIP imbriqués, ZIP64 | Fichiers produits par .NET : format standard | Sans objet |
| **RPF7** (GTA V) | Index non chiffré : arborescence, entrées stockées, Deflate, ressources ; entrées anormales isolées sans refuser l'archive ; RPF7 imbriqué stocké **lu en place** (sans copie) ; mémoire bornée face aux index piégés ; entrées au **nom interdit sous Windows** (point ou espace final, caractère réservé, `aux.txt`…) lisibles et exportées sous un nom assaini ; signature inconnue : le message donne les octets lus et les signatures reconnues | Synthétique ; fuzz (200 archives dans la suite, 40 000 mutations avec `tools/fuzz-readers`) | **Jamais.** Index ou entrées chiffrés : refusés, aucun déchiffrement |
| **RPF9** (GTA VI) | Récupération partielle par repérage de flux zlib ; noms internes quand ils sont lisibles ; export brut ; cache d'index (version 3) | Synthétique ; mesuré sur 791 Mio et 100 000 flux | **Jamais.** Noms d'origine indisponibles (table des matières chiffrée, non déchiffrée) |
| Ressources RAGE : pages système et graphique | Deux implémentations : `Rpf9RageResourceSource` (Archives, utilisée par l'application) et `RageResourceSplitter` (`GtaAll.Rage`, utilisée par les tests et le rapport de conformité) | Synthétique | **Jamais.** Elles divergent avec un seul pointeur vers le flux suivant (la première exige 2 pointeurs, et 1 de plus par tranche de 64 Kio du flux suivant ; la seconde se contente de 1), avec une cible non alignée et sur une carte de pages invalide : seul un échantillon réel tranche |
| Drawables et fragments GTA VI `.#dr` / `.#ft` | Aperçu statique expérimental : positions flottantes ou quantifiées, indices de meshlets | Synthétique | **Jamais.** Pas de textures, matériaux, squelette ni animations |
| TTPF (magasins de textures) | Chaque texture est un `.dds` virtuel : BC1 à BC7, RGBA8, BGRA8, R8, RG8, R16, cubes, tableaux, volumes à une mip | Synthétique ; fuzz | **Jamais.** BCPack BC1 décodé de façon **approchée** (signalé) ; les autres BCPack restent grisés avec leur cause |
| AWC | Musique Opus : flux lus, exportés en Ogg Opus ou WAV, repères dans `markers.txt` ; flux PCM grisés ; AWC non musique : en-tête seul | Synthétique (paquets identiques octet pour octet à ceux du générateur) | **Jamais** |
| RBF | Arbre lu et mis en forme en texte (attributs, enfants, valeurs brutes signalées de sens inconnu) | Synthétique | **Jamais** |
| PSO | Enveloppe seule : sections, somme de contrôle, table de blocs. Le contenu des blocs n'est pas interprété | Synthétique | **Jamais** |
| Bink | En-tête | Synthétique | **Jamais** |
| JPEG, GIF, TIFF, ICO, WebP | Décodeur Windows (WIC), depuis l'application | Non testé ici (Windows seulement) | Sans objet |
| Modèles GTA V (`.ydr`, `.ydd`, `.yft`, `.wdr`, `.wft`) | Non pris en charge | — | — |

## Jamais vu ni écouté

Rendu de l'application WPF (thèmes, icônes, mise en page), vue 3D (`Viewport3D`), lecture audio (NAudio), décodage WIC. Les ViewModels et la mathématique de caméra sont testés ; l'affichage ne l'a jamais été.

## Mesures (archives synthétiques, Linux, .NET 10)

| Cas | Avant | Après |
|---|---|---|
| RPF7 de 500 000 entrées réalistes (8 Mo) | — | ouverture 1,9 s, 158 Mio retenus, énumération 35 ms |
| RPF7 de 1,5 Mo : 63 dossiers aux noms de 255 caractères, 100 000 fichiers | `OutOfMemoryException` au-delà de 2 Go | refusé en 0,3 s |
| RPF7 de 8 Mo : 500 000 entrées vers un même nom de 1 000 caractères | 9,2 s, 3 Go alloués | refusé, 1,1 Go alloués |
| Indexeur RPF9 : 791 Mio, 100 000 flux zlib | 9,3 s, 26,5 Go lus, 6,4 Go alloués | 6,2 s, 2,4 Go lus, 107 Mio alloués (index identique, entrée par entrée) |
| Même archive : cache d'index relu / conteneur construit | — | 165 à 230 ms / 125 à 280 ms |
| Peau GLB de 65 536 os (le maximum), en chaînes de 100 niveaux | — | écriture 554 ms, relecture 704 ms |
| GLB de 20 000 os au bout d'une chaîne de 20 000 nœuds ordinaires | — | lecture 173 ms |

## Rapport de conformité sur un fichier réel

C'est la seule chose qui puisse faire passer un format de « synthétique » à « réel ». Avec un `.rpf` RPF9 de sa propre copie du jeu, rangé hors du dépôt :

```
set GTAALL_SAMPLES_DIR=D:\chemin\echantillons
set GTAALL_REPORT_DIR=C:\chemin\rapports
dotnet run -c Release --project tests/GtaAll.Viewer.Tests
```

Les lignes `[échantillon réel]` donnent notamment « Concordance avec Rpf9RageResourceSource » et « Découpage en pages RAGE : vérifié / non vérifié ». Par défaut seuls les `.rpf` de 512 Mio ou moins sont examinés (`GTAALL_SAMPLES_MAX_MB`).

## Robustesse face aux fichiers abîmés

`tools/fuzz-readers` abîme au hasard les fichiers de référence de la suite et les traite comme l'application. Plus de 170 000 fichiers abîmés ont été traités, puis environ 94 000 de plus sur le code de la peau GLB, des matériaux et de l'export OBJ (graines synthétiques ajoutées à l'outil : GLB et glTF à peau, GLB à matériaux, OBJ et `.mtl`), sans aucun constat. L'outil a signalé six cas réels : BMP (décalage de données ou taille d'en-tête négatifs : deux exceptions), TGA (profondeur incompatible avec le type d'image, palette de 0 ou 1 octet par entrée), TTPF (bloc préalloué à 1 Gio pour quelques octets ; lecture au-delà d'un bloc plus court que prévu). Leur correction a fait trouver quatre cas voisins à la lecture du code : hauteur BMP `int.MinValue`, flux zlib TTPF non borné, adresses de blocs TTPF décroissantes, mip TTPF de 1 Gio annoncée. Chacun a un test qui échoue sans le correctif. À relancer après toute modification d'un lecteur.
