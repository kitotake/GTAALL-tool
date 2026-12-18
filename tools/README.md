# tools/ — outils de développement (non distribués, hors solution)

| Fichier | Rôle |
|---|---|
| `sandbox-setup.sh` | Prépare un environnement **Linux** pour compiler/tester sans WPF : SDK .NET 8, flux NuGet local (NVorbis 0.10.5, Concentus 2.2.2 construits depuis leurs sources officielles, commits épinglés). |
| `RoslynCheck/` | Compile le code de `GtaAll.App` avec Roslyn **sans** assemblies WPF. Les types WPF sont « non résolus » (attendu) ; toute erreur sur les API du projet (ViewModels, Core, services) reste visible. **Limite** : ne détecte pas tous les mauvais appels quand un argument vient d'un type WPF. Chemin Roslyn du SDK Ubuntu en dur dans le `.csproj`. Usage : `dotnet build tools/RoslynCheck -c Release` puis `dotnet tools/RoslynCheck/bin/Release/net8.0/roslyncheck.dll src/GtaAll.App <dossier des dll Presentation+BuiltIn>`. |
| `validate-glb.js` | Valide des `.glb` avec le validateur officiel du Khronos (`npm install gltf-validator`). |
| `fuzz-readers/` | Fuzz des lecteurs : abîme au hasard les fichiers de référence de la suite (images, sons, modèles, ZIP, RPF7 imbriqués, RPF9, TTPF, AWC, RBF, PSO), puis les traite comme l'application (ouverture récursive des conteneurs, aperçu, exports). Signale les exceptions imprévues, les cas lents, les grosses allocations et les blocages ; plafond mémoire de 1,5 Gio intégré. `dotnet run -c Release --project tools/fuzz-readers -- --rounds 300` (options décrites en tête de `Program.cs`). À relancer après toute modification d'un lecteur. Il a signalé six cas réels (BMP, TGA, TTPF), corrigés avec quatre cas voisins trouvés à la lecture du code ; il ne prouve la conformité à aucun format du jeu, seulement la robustesse face à un fichier abîmé. |

Ce n'est **pas** une compilation WPF : seule une compilation sous Windows valide `GtaAll.App`. Le test `XamlTests` (dans `tests/GtaAll.Viewer.Tests`) vérifie en plus, sur toute plateforme, liaisons, ressources et gestionnaires du XAML.
