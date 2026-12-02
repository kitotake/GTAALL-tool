# Fichiers de référence des tests

Générés par `make_fixtures.py` (`pip install pillow numpy soundfile`) avec des outils **indépendants du code C#** :
un encodeur PNG écrit dans le script (tous types de couleur, profondeurs, filtres 0 à 4, Adam7) recoupé avec Pillow ;
BMP, TGA et DDS (DXT1/3/5) écrits et relus par Pillow ; WAV, OGG Vorbis et Opus écrits par libsndfile, avec leur décodage de référence
(`*.ref.pcm`, PCM 16 bits). `manifest.json` associe chaque image à ses dimensions et au SHA-1 de ses pixels RGBA attendus.
Les contenus sont synthétiques (dégradés, sinusoïdes) : aucune ressource du jeu.

## AWC, RBF et PSO

`make_awc_fixtures.py` (Python 3 seul) écrit `awc_*.awc` et `awc_manifest.json` ; `make_rbf_pso_fixtures.py` écrit `rbf_tree.rbf`, `pso_container.pso`,
`pso_fragment.pso` et `structured_manifest.json`. Ils n'utilisent rien du code C# : les AWC emballent de **vrais paquets libopus** (extraits de `opus_stereo.opus` et
`opus_mono.opus`) selon la disposition décrite par AWC_from_RPF9_Extractor ; le RBF et le PSIN suivent la grammaire de gta6-explorer, la somme de contrôle JOOAT du PSIN
est calculée en Python. Les valeurs attendues (SHA-1 des paquets par flux, identifiants, nombre de nœuds, tailles de sections, sommes de contrôle) sont écrites dans les
manifestes par ces scripts. **Ce sont des fichiers synthétiques** : ils prouvent que le code relit ce que la doc décrit, pas que la doc corresponde aux fichiers du jeu.
Régénérer : `python3 make_awc_fixtures.py` puis `python3 make_rbf_pso_fixtures.py` (les fichiers sont déterministes et ne touchent pas aux autres fixtures).
