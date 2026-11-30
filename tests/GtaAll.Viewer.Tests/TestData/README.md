# Fichiers de référence des tests

Générés par `make_fixtures.py` (`pip install pillow numpy soundfile`) avec des outils **indépendants du code C#** :
un encodeur PNG écrit dans le script (tous types de couleur, profondeurs, filtres 0 à 4, Adam7) recoupé avec Pillow ;
BMP, TGA et DDS (DXT1/3/5) écrits et relus par Pillow ; WAV, OGG Vorbis et Opus écrits par libsndfile, avec leur décodage de référence
(`*.ref.pcm`, PCM 16 bits). `manifest.json` associe chaque image à ses dimensions et au SHA-1 de ses pixels RGBA attendus.
Les contenus sont synthétiques (dégradés, sinusoïdes) : aucune ressource du jeu.
