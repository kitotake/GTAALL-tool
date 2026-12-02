# Sources de référence

- **SixNG** (holdmysocks/SixNG, GPL-3.0, commit 4a8da271d21305d19388cbc1091e9d6d83a2db24) : description du format TTPF/RDS5 (crates/sixng-core/src/ttpf.rs). `TtpfInspector.cs` est une réécriture C# d'après cette description ; aucun code Rust n'est copié.
- **gta6-explorer** (HolyRoses/gta6-explorer, MIT, commit d78a9a5b7f26739b54c56e198c00204a341ed113) : recoupement des notes de format (RDS5/TTPF).
- **GTA6-Asset-Info** (GPL-3.0) : notes RPF9 citées dans le README ; origine du dépôt non vérifiée (voir docs/SOUS-PROJETS.md).
- **texture2ddecoder** (Python, utilisé uniquement pour valider les décodeurs BC pendant le développement ; non distribué avec GTAALL-tool). Les tables de partition BC7 de `BcDecoder.cs` en ont été dérivées par sondage de blocs ; les autres tables suivent la spécification publique Direct3D.
- **SixNG / gfx10.rs** (GPL-3.0) : description de la disposition Gfx10 (équations de bits, mip tail) réécrite en C# dans `Gfx10Layout.cs`.

- **bcdec.h** (Sergii « iOrange » Kudlai, Unlicense / MIT) : algorithme et tables de décodage BC6H de `Bc6hDecoder.cs`. Transcription C# via le port Python de gta6-explorer (MIT) ; le port C# a été validé sur des blocs aléatoires contre ce port et contre Pillow (voir `docs/TEXTURES-NON-DECODABLES.md`).
- **gta6-explorer / gfx10.py** (MIT) : valeurs de référence indépendantes des tests de disposition des tableaux et des cubes (`tests/GtaAll.Core.SmokeTests`).
- **SixNG / gfx10.rs, ttpf.rs** (GPL-3.0) : description des dispositions de tableaux et de cubes (tile 9-12, copies, nombre de mips), réécrite en C# dans `Gfx10Layout.cs` et `TextureLayouts.cs` d'après la description du format, sans copie de code.

- **bcpack-rs** (Ahmet Dedeler, MIT OR Apache-2.0) : portage C# du décodeur BCPack BC1, y compris la règle de la voie 1 (PR #11) (`Decoding/BcPack/BcPackBc1.cs`, `BcPackBc1Tables.cs`) et tables générées (`BcPackTables.cs`, `tools/gen_bcpack_tables.py`). Tables rANS issues de **silicon-rans** (Microsoft, MIT, © Microsoft Corporation).

# Bibliothèques distribuées avec l'application (paquets NuGet)

- **NAudio 2.2.1** (naudio/NAudio, MIT) : sortie audio Windows (WaveOut). Utilisé uniquement par `GtaAll.App`.
- **NVorbis 0.10.5** (NVorbis/NVorbis, MIT) : décodage Ogg Vorbis, C# managé. Utilisé par `GtaAll.Audio`.
- **Concentus 2.2.2** (lostromb/concentus, BSD-3-Clause ; port C# de libopus, BSD-3-Clause) : décodage Opus, C# managé. Utilisé par `GtaAll.Audio`. Le séparateur de pages Ogg est écrit dans ce dépôt (`OggDemux.cs`).
- **Icônes Material Design** (Google, Apache-2.0) : tracés vectoriels de `Themes/Viewer.xaml` (dossier, fichier, image, son, lecture, etc.).

# Outils de développement (non distribués)

- **Pillow** (HPND), **libsndfile** via **soundfile** (LGPL-2.1+), **numpy** (BSD) : uniquement pour générer les fichiers de référence des tests (`tests/GtaAll.Viewer.Tests/TestData/make_fixtures.py`). Les fichiers produits sont de petits échantillons synthétiques.

