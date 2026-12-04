# tools/ — outils de développement (non distribués, hors solution)

| Fichier | Rôle |
|---|---|
| `sandbox-setup.sh` | Prépare un environnement **Linux** pour compiler/tester sans WPF : SDK .NET 8, flux NuGet local (NVorbis 0.10.5, Concentus 2.2.2 construits depuis leurs sources officielles, commits épinglés). |
| `RoslynCheck/` | Compile le code de `GtaAll.App` avec Roslyn **sans** assemblies WPF. Les types WPF sont « non résolus » (attendu) ; toute erreur sur les API du projet (ViewModels, Core, services) reste visible. **Limite** : ne détecte pas tous les mauvais appels quand un argument vient d'un type WPF. Chemin Roslyn du SDK Ubuntu en dur dans le `.csproj`. Usage : `dotnet build tools/RoslynCheck -c Release` puis `dotnet tools/RoslynCheck/bin/Release/net8.0/roslyncheck.dll src/GtaAll.App <dossier des dll Presentation+BuiltIn>`. |
| `validate-glb.js` | Valide des `.glb` avec le validateur officiel du Khronos (`npm install gltf-validator`). |

Ce n'est **pas** une compilation WPF : seule une compilation sous Windows valide `GtaAll.App`. Le test `XamlTests` (dans `tests/GtaAll.Viewer.Tests`) vérifie en plus, sur toute plateforme, liaisons, ressources et gestionnaires du XAML.
