# Textures TTPF non décodables : causes, corrections, état de vérification

## 1. Pourquoi une texture est « non décodable »

Le décodeur (`TtpfImages.Diagnose`) range chaque refus dans une catégorie, avec un message précis :

| Catégorie (`TextureIssue`) | Cause | État |
|---|---|---|
| `BcPack` | données en blocs BCPack (codec Xbox Series 0x04/0x0C/0x10/0x14/0x18/0x1C) | **toujours non décodé** (point d'accroche `IBcPackDecoder`) |
| `Volume3D` | texture 3D (type 6) | non géré |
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
