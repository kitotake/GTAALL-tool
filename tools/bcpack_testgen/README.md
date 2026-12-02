# Outils de test BCPack BC1 (Python, bibliothèque standard seule)

Ces scripts ne font pas partie de l'application : ils ont servi à fabriquer et à vérifier les vecteurs de test des `SmokeTests`
(`BcPackBc1`) sans compilateur C#.

- `mirror.py` : miroir ligne à ligne du décodeur C# `BcPackBc1.DecodeSymbols` ; relit les vecteurs de bcpack-rs.
- `enc.py` : encodeur de test (miroir de `encode.rs`) ; `make(n, seed, 'zero'|'index')` produit des symboles dont les références restent dans le chunk.
- `lane1.py` : règle d'index de la voie 1 (PR #11) contre le cas chiffré de l'issue #10.

Dépendance : `sous-tool/bcpack-rs/python` (décodeur de référence et tables). Aucune donnée du jeu n'est utilisée.
