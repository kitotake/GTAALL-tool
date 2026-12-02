# BCPack : état de l'art, licences et feuille de route (consulté le 1er décembre 2026)

Ce document résume les recherches menées pour décoder BCPack (codec matériel de la Xbox Series) le plus fidèlement possible, ce qui est
intégré dans GTAALL-tool, ce qui ne l'est pas et pourquoi. **Rien ici n'a été exécuté en C#** (pas de `dotnet` dans l'environnement de travail) :
voir « Vérifications » en bas.

## 1. Ce que l'on sait aujourd'hui (sources publiques)

| Couche | Statut | Source |
|---|---|---|
| Entropie (rANS, 12 ou 16 voies) | **exacte** : portage cycle par cycle du RTL de Microsoft (`mdu_minirans.v`, MIT, brevet US11234023B2) | bcpack-rs, silicon-rans |
| BC1, couche blocs | références d'endpoints et d'index **exactes** ; fenêtre d'endpoints (256) et codebook d'indices (256) **ajustés sur données** | bcpack-rs `docs/BCPACK_SPEC.md` |
| BC3, BC4, BC5, BC7, couche blocs | règles de reconstruction **exactes** et tables constantes complètes (`data/bc3.json`, `bc4.json`, `bc5.json`, `bc7.json`) ; sortie identique octet pour octet à un décodeur de référence sur 5 612 chunks (85,8 M blocs) | bcpack-rs (dépôt amont, branche `master` récente) |
| BC6H, couche blocs | **entropie seule** résolue ; reconstruction des blocs non publiée sous licence permissive | bcpack-rs ; d'autres projets (GPL) annoncent un décodage complet |

Le dépôt amont (Ahmet-Dedeler/bcpack-rs) a donc nettement dépassé la version contenue dans `sous-tool/` de ton archive (BC1 seul).

### Correction importante découverte pendant cette recherche : voie 1 du BC1

Les anciennes versions de bcpack-rs (dont celle de ton archive) et de leur spec disaient que la voie 1 du BC1 est « inutilisée, toujours 0 ». C'est faux :
bcpack-rs issue #10 / PR #11 (26 novembre 2026) : la voie 1 est la **référence d'index** x (blocs en arrière, 0 = aucune) ; la référence d'endpoints
vaut `x + unzigzag(voie 0) mod 256` ; chaque pixel ajoute son résidu d'index **le long de la ligne d'endpoints** (codes 0, 2, 3, 1 = positions 0, 1, 2, 3),
modulo 4, au même pixel du bloc `i − x`. Une référence d'index avant le bloc 0 n'a pas de table connue : le bloc est « non fiable ».
**Mon premier décodeur BC1 (GTAALL-patch-v2) ignorait la voie 1** et aurait produit des blocs faux sur les flux où elle est non nulle. C'est corrigé
dans cette version (`BcPackBc1.Assemble`, test sur le cas chiffré de l'issue #10 : bloc 0 `a1 17 5d f0 50 50 fa af`, résidu « tout code 2 » → indices `0a 0a 5f f5`).

### Tables « exactes » et leur provenance

Plusieurs projets font remarquer que les vraies tables (dictionnaires de 255 entrées, codebooks, mots de contrôle BC7) existent dans le binaire du jeu
(`bcpack-tables.bin`, fourni par l'utilisateur dans FiveStar ; VIctory, sous GPL-3.0, les lit). bcpack-rs a corrigé 75 emplacements de la fenêtre BC1
et 2 paires du codebook après comparaison avec ces tables (PR #6, #11 et suivantes). Avec les tables exactes, un projet indépendant (FiveStar) annonce
357 115 sur 357 115 mips 0 décodées exactement. **Je n'ai aucun moyen légitime d'intégrer ces tables** : elles proviennent du binaire du jeu et d'un outil GPL.
Pour BC1, tu peux récupérer la **version corrigée** de `bc1_window.json` / `bc1_quad_table.json` dans le dépôt bcpack-rs (MIT/Apache) : voir § 3.

### Précisions tirées de la spec amont (docs/BCPACK_SPEC.md, version post-PR #6)

- Chunks de 1 536, 3 072 et 65 536 blocs : **flux uniques** à plus de fragments (pas de flux multiples). Aucun traitement spécial n'est nécessaire.
- Fenêtre BC1 : 256 emplacements ; l'emplacement 0 n'existe pas ; 75 emplacements corrigés contre le dictionnaire de référence (médiane 35,39 → 35,52 dB). Les clés non utilisées (`fitted_value`…) du JSON sont ignorées par mon chargeur.
- Codebook BC1 : 4 paires de miroirs encore incertaines (229/235, 230/231, 247/248, 254/255), jamais comparées à une référence.
- BC7 : 16 voies de largeurs `4,4,8,8,8,8,8,7,7,5,6,8,8,8,8,5`, deux symboles par voie et par bloc de 16 octets, 285 mots de contrôle et un dictionnaire de 255 entrées (bcpack-rs `src/bc7.rs`, `data/bc7.json`).
- Exact pour tous les codecs : les tables viennent d'un fichier `bcpack-tables.bin` (77 982 octets) que l'utilisateur extrait de **son propre** exemplaire du jeu (FiveStar, VIctory). Avec lui, FiveStar annonce que toutes les pages BC1 de son dump (102 725) se décodent exactement ; il déclare ses autres formats BCPack (BC7 en tête) non décodables à ce jour, ce qui tempère les annonces d'exactitude de bcpack-rs pour BC3/4/5/7 : je ne peux pas trancher sans lire les sources. Le format de ce fichier n'est pas documenté dans les sources que j'ai pu lire.

## 2. Licences

| Projet | Licence | Intégrable dans GTAALL-tool ? |
|---|---|---|
| bcpack-rs (Ahmet Dedeler) | MIT OR Apache-2.0, avec demande de conserver l'en-tête et de créditer | **Oui** (fait pour BC1 ; en-têtes conservés) |
| Microsoft silicon-rans (tables rANS) | MIT | **Oui** (tables générées, copyright conservé dans `BcPackTables.cs`) |
| bcpack-decoder (second décodeur indépendant) | MIT | Oui (non utilisé : aucune table livrée) |
| bcpack-gpu-hlsl / bcpack-gpu-sdk | MIT OR Apache-2.0 | Oui en principe (GPU/HLSL : hors périmètre) |
| SixNG | **GPL-3.0** | Non sans passer GTAALL-tool en GPL-3.0 |
| rage-texture, VIctory | **GPL-3.0** | Non (même raison) ; VIctory lit les tables du binaire du jeu |
| FiveStar (`ThatRecompDev/five-star-recomp`) | **GPL-3.0 ou ultérieure** (README, lu le 2 décembre 2026) | Non (même raison) ; il reprend le décodeur de bcpack-rs et précise que les formats BCPack autres que BC1, surtout BC7, ne sont pas encore décodables chez lui |

### Avertissement de licence sur les tables « exactes »

FiveStar (`ThatRecompDev/five-star-recomp`) écrit explicitement que les tables BCPack exactes sont des **données de format de Microsoft**, qu'elles ne peuvent pas
être dérivées du dump du jeu et qu'il ne les distribue sous aucune forme : l'utilisateur fournit lui-même `bcpack-tables.bin`. bcpack-rs publie des tables complètes
sous MIT OR Apache-2.0, mais la licence d'un dépôt ne garantit pas que les données qu'il contient soient libres de droits. **Avant de livrer des tables exactes
(BC1 corrigées, BC3/4/5/7) dans ton application, évalue ce risque.** L'architecture retenue ici est celle de FiveStar : les tables livrées sont uniquement
celles ajustées statistiquement (travail original de bcpack-rs) et les tables rANS publiées par Microsoft sous MIT (silicon-rans) ; des tables plus exactes se
**fournissent à l'exécution** (`GTAALL_BCPACK_TABLES_DIR`, `--bcpack-tables`), jamais embarquées. FiveStar signale aussi que ses fenêtres diffèrent de celles de
bcpack-rs sur 26 emplacements et 2 paires de codebook : les sources de tables ne concordent pas entièrement, d'où l'intérêt de pouvoir les remplacer sans recompiler.

## 3. Mettre à jour les tables BC1 sans recompiler

1. `git clone https://github.com/Ahmet-Dedeler/bcpack-rs` (ou `git pull` dans `sous-tool/bcpack-rs`).
2. Dossier `data/` : `bc1_window.json` et `bc1_quad_table.json`.
3. Au choix : variable d'environnement `GTAALL_BCPACK_TABLES_DIR=<dossier data>` (lue au démarrage), ou `gtaall-diag fichier.ttpf --bcpack-tables <dossier data> --rapport r.csv`,
   ou régénérer les tables intégrées : `python3 tools/gen_bcpack_tables.py`.
4. Le chargeur (`BcPackBc1Tables.FromJson`) refuse tout fichier invalide (nombre d'entrées, bornes, codebook non bijectif) : aucune table à moitié chargée.
   Il accepte les emplacements `null`, `[6 entiers]` ou `{ "value": [...] }` (les clés supplémentaires, comme `fitted_value`, sont ignorées).

## 4. Ce qui reste à faire, et pourquoi je ne l'ai pas fait

| Tâche | Obstacle précis | Comment reprendre |
|---|---|---|
| Porter BC3, BC4, BC5, BC7 (exact) | Je n'ai pas pu lire `src/bcn.rs`, `src/bc7.rs`, `src/format.rs` ni `data/bc{3,4,5,7}.json` : GitHub bloque la lecture automatisée des arborescences et des fichiers, et limite le débit. Recopier des tables de milliers de valeurs à la main, sans pouvoir les tester, serait irresponsable (une seule erreur → blocs faux en silence). | Fournis-moi ces fichiers (upload) depuis un clone récent de bcpack-rs : `src/format.rs`, `src/bcn.rs`, `src/bc7.rs`, `data/bc3.json`, `bc4.json`, `bc5.json`, `bc7.json`. Je les porte en C# avec les mêmes garde-fous (flux refusé plutôt que faux) et un encodeur de test. |
| BC6H | Pas de reconstruction de blocs sous licence permissive. | Attendre une publication MIT/Apache, ou décision de licence GPL-3.0 de ta part. |
| Exactitude BC1 | Tables ajustées, pas exactes (≈ 35 dB). | Voir § 3 pour la version corrigée ; l'exact nécessite les tables du binaire du jeu. |

## 5. Vérifications effectuées (et pas effectuées)

- **Exécuté** : décodeur Python de référence de bcpack-rs (autotest) ; miroir Python du décodeur C# (mêmes symboles que la référence sur ses deux vecteurs) ;
  encodeur de test Python (miroir de `encode.rs`) dont les flux sont relus à l'identique par le décodeur de référence amont (2 flux, voie 1 nulle et non nulle) ;
  règle d'index de la voie 1 contre le cas chiffré de l'issue #10 ; adressage des volumes 3D (injectif, dans les bornes).
- **Non exécuté** : toute compilation ou test C# (`dotnet` absent). Les tests `SmokeTests` ajoutés sont à lancer chez toi.
- **Non vérifié sur données réelles** : le rendu des textures BCPack et des volumes 3D de ton `.ttpf` (je ne l'ai pas).
