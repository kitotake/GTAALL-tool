# Textures TTPF non décodables : causes, corrections, état de vérification

## 1. Pourquoi une texture est « non décodable »

Le décodeur (`TtpfImages.Diagnose`) range chaque refus dans une catégorie, avec un message précis :

| Catégorie (`TextureIssue`) | Cause | État |
|---|---|---|
| `BcPack` | données en blocs BCPack (codec Xbox Series 0x04/0x0C/0x10/0x14/0x18/0x1C) | **BC1 (0x04) décodé, rendu APPROCHÉ** ; 0x0C/0x10/0x14/0x18/0x1C toujours non décodés |
| `Volume3D` | texture 3D (type 6) hors du cas mesuré (plusieurs mips, tuilage 0 ou ≥ 4, éléments de 1, 4 ou 16 octets) | **volumes à une mip, tuilage 1-3, éléments de 2 ou 8 octets décodés** (voir 3 ter) ; le reste reste refusé avec la cause précise |
| `UnknownFormat` | DXGI hors BC1-BC7, RGBA8/BGRA8, R8, A8, RG8, R16, R16F, RGBA16, RGBA16F | non géré |
| `TileMode` / `CubeTileMode` / `Layout` | tuilage hors 0-3 (et 9-12 pour les cubes), cube incohérent, disposition impossible | non géré |
| ~~cubes~~, ~~tableaux~~ | tuilage 9-12, tranches multiples | **désormais gérés** |
| ~~BC2, BC6H, RG8, R16, R16F, RGBA16, RGBA16F~~ | formats exclus par `Unavailable` | **désormais gérés** |

Le message « 32 non décodables » ne dit pas lesquelles : il faut lire **ton** fichier TTPF, que je n'ai pas. Après recompilation, le bilan s'affiche
directement (« 32 non décodable(s) (12 en blocs BCPack, 3 textures 3D…) »). Sans recompiler : `gtaall-diag <fichier.ttpf> --liste`.

## 2. Ce qui a changé

- `Gfx10Layout` : tranches (tableaux niveau par niveau ; cubes face par face avec copies et base `CubeBase`), `Addr/Untile/MipSpan` avec tranche (anciennes signatures conservées).
- `TextureLayouts` : nombre de mips des cubes (champ + tile − 9), `LayoutFor` pour cubes et tableaux, `Resolve` sur `Total`.
- `TtpfInspector` : `TtpfTexture.CubeBase` (distance à la copie pleine résolution, lue dans la table de blocs).
- `TtpfImages` : `Diagnose` (catégorie + message), lecture par tranche, BC2, BC6H, RG8, R16, R16F, RGBA16, RGBA16F ; BGRX force l'alpha à 255.
- `Bc6hDecoder` (nouveau) + `BcDecoder`/`DdsReader` : BC6H (aperçu Reinhard + gamma 2,2).
- `ImageFiles.DdsBytes(..., slices, cube)` : DDS cubemap 6 faces ou tableau.
- `TtpfContainer` : cube exposé en DDS cubemap ; tableau : tranche 0 ; bilan chiffré par cause.
- `TextureExporter` : option `allSlices`.
- `BcPackCodecs` / `IBcPackDecoder` (nouveau) : point d'accroche BCPack.

## 3. BCPack : étude

- `sous-tool/bcpack-rs` décode le **BC1** BCPack avec des tables **ajustées statistiquement** (PSNR médian ≈ 35 dB) : le résultat n'est pas exact bit à bit. BC3/4/5/6H/7 n'y sont pas décodés.
- SixNG (GPL-3.0) a des décodeurs pour les 6 codecs, avec le même caractère approché. Y toucher impose de respecter la GPL.
- Les porter en C# représente ~2 400 lignes (rANS 12 voies + tables générées) sans données réelles ni compilateur ici pour les valider : je ne l'ai pas fait.
- **Recommandation** : brancher un décodeur externe (processus `bcpack`/SixNG) via `BcPackCodecs.Decoder`, en affichant que le rendu est approché. Aucun changement du pipeline n'est nécessaire.


## 3 bis. BCPack BC1 : décodeur intégré (approché)

`Decoding/BcPack/BcPackBc1.cs` est un portage C# du décodeur de référence de `sous-tool/bcpack-rs` (MIT OR Apache-2.0, crédit conservé ; tables rANS de
Microsoft silicon-rans, MIT). Il est branché par défaut dans `BcPackCodecs.Decoder` et ne traite que le codec **0x04 (BC1)**.

- **Exact** : la couche entropique (12 voies rANS). Vérifiée sur les deux vecteurs synthétiques de bcpack-rs (symboles identiques).
- **Approché** : la couche « blocs » (fenêtre d'extrémités de 256 emplacements, codebook d'indices de 256 entrées) est ajustée statistiquement ;
  bcpack-rs mesure un PSNR médian ≈ 35 dB. Les textures concernées sont signalées « BCPack BC1 (rendu approché) » dans la liste et dans le bandeau.
- **Voie 1 (référence d'index)** : gérée selon bcpack-rs PR #11 (voir `BCPACK-ETAT-DE-L-ART.md`) ; la première version de ce décodeur l'ignorait, à tort.
- **Refus plutôt que fausse image** : flux tronqué, octets non nuls après la fin, état final illégal, taille non multiple de 8, bloc dépendant d'un
  emplacement de fenêtre non ajusté ou d'une référence d'index avant le bloc 0 : le bloc est « non décodé » (null). Les textures concernées sont
  vérifiées pour de bon au listing (`TextureCatalog.VerifyBcPack`) et grisées si le flux est refusé.
- **Tables remplaçables** : `GTAALL_BCPACK_TABLES_DIR` ou `--bcpack-tables` (voir `BCPACK-ETAT-DE-L-ART.md` § 3).
- **Chunks de 1 536, 3 072 ou 65 536 blocs** : la spec de bcpack-rs établit que ce sont des **flux uniques** dont les voies utilisent simplement plus de fragments (les notes de SixNG parlant de flux multiples sont réfutées : découper un chunk en deux flux échoue sur 36/36 chunks BC1). Le décodeur les gère comme les autres.
  `Diagnose` seul ne lit pas les données ; le conteneur et le rapport utilisent `VerifyBcPack` pour griser les textures réellement refusées.
- **Pas de décodeur** pour BC3/BC4/BC5/BC6H/BC7 : aucun décodeur public (bcpack-rs : « pas encore »). Les décodeurs de SixNG sont GPL-3.0 et approchés.
- Régénérer les tables : `python3 tools/gen_bcpack_tables.py`.
- **Non compilé ici** (pas de `dotnet`) : la logique a été vérifiée par un miroir Python de la structure du code C# sur les vecteurs de bcpack-rs ;
  les tests C# ajoutés (`SmokeTests`, 8 vérifications « BCPack ») sont à exécuter sous Windows.

## 3 ter. Textures 3D (Volume3D)

`Gfx10Layout.Create3D` gère les volumes SW_4KB_S d'après la description de SixNG (`gfx10.rs`, motif « S3 » d'AMD addrlib, MIT) : blocs de 4 Kio faits de
briques x·y·z (R16F : 8×16×16 ; RGBA16F : 8×8×8) avec Z entrelacé dans l'adresse, briques rangées x d'abord, puis y, puis z. Le champ « tranches » du descripteur
est la profondeur. Une seule mip (seul cas mesuré). Chaque plan de profondeur est lu séparément (`ReadMipElements`, tranche = z) ; l'export DDS écrit un
**Texture3D** complet (en-tête DX10, dimension 3D, drapeau volume, profondeur) via `ImageFiles.DdsBytesVolume`, et l'aperçu montre le plan 0.

- Vérifié ici : adressage injectif et dans les bornes sur 32×64×32, 32×32×32 (RGBA16F), 256×32×8 (R16F) et un cas non multiple de la brique ; tailles attendues
  (524 288 / 262 144 / 262 144 octets). **Non vérifié sur tes données réelles** (je n'ai pas ton .ttpf) : la justesse visuelle dépend des équations mesurées par SixNG.
- Refusés (`Volume3D`) : plusieurs mips, tuilage 0 (64 Kio) ou ≥ 4, éléments de 1, 4 ou 16 octets, formats compressés.

## 3 quater. Rapport de diagnostic

`gtaall-diag <fichier.ttpf> --rapport rapport.csv` écrit un CSV (« ; », UTF-8 avec BOM) avec une ligne par texture non décodable (cause, message, codecs de bloc)
ou décodée de façon approchée, et affiche le bilan par cause, par format et les codecs de bloc inconnus. Le bandeau de l'application indique maintenant aussi le
nombre de textures non décodables par format. Aucune texture n'est affichée si elle n'est pas décodée sûrement ; les textures BCPack BC1 approchées sont signalées.

## 4. Vérifications effectuées et limites

**Pas de compilation ni d'exécution de la solution .NET** : l'environnement n'a pas `dotnet`. Les tests C# ajoutés (`SmokeTests/Program.cs`) n'ont pas été exécutés.

| Élément | Comment vérifié | Niveau |
|---|---|---|
| BC6H non signé | version C identique au C# comparée à 24 200 blocs de la référence Python (0 écart) ; référence comparée à Pillow sur les 14 modes (≤ 1/255) | solide |
| BC6H signé (DXGI 96) | identique à la référence ; **Pillow diverge** (probablement un défaut de Pillow, non prouvé) | non vérifié de façon indépendante |
| Dispositions tableaux/cubes | transcription Python du C# comparée à `gfx10.py` sur 2 232 configurations (0 écart) ; valeurs de référence dans les tests | logique vérifiée, **sans données réelles** |
| Nombre de mips des cubes (champ + tile − 9) | règle de SixNG ; `gta6-explorer` utilise une autre formule (champ + bits bas du descripteur) | **à confirmer sur tes fichiers** |
| Ordre des faces d'un cube | supposé = ordre des tranches (+X, −X, +Y, −Y, +Z, −Z) | non vérifié |
| En-tête DDS cube/tableau | identique à l'en-tête de gta6-explorer ; relu par Pillow | solide |
| Formats RG8/R16/R16F/RGBA16/RGBA16F | tests synthétiques (non exécutés) | conversion simple, non testée |
| BC2 | décodeur déjà présent et testé par les fixtures ; seul le refus a été levé | solide |

## 5. Compiler

```
dotnet build GtaAllTool.sln -c Release
dotnet run --project tests/GtaAll.Core.SmokeTests
```
Si une erreur de compilation apparaît, envoie-moi le message exact.
