# Série rage-series : dépôt prêt à déposer

Ce zip reproduit l'arborescence de GTAALL-tool. **Extrayez-le à la racine du dépôt** (là où se trouve `GtaAllTool.sln`).
Si l'extracteur propose de remplacer un fichier, répondez **Ignorer / Ne pas remplacer** : aucun fichier de ce zip n'existe encore dans
un dépôt sain, donc une demande de remplacement signale que la série (ou une partie) est déjà présente.

## Ce que contient le zip

**Fichiers créés (10), déjà à leur place finale** — état après les 5 patchs de la série *plus* les corrections du patch 6 :

| Chemin | Origine |
|---|---|
| `src/GtaAll.Rage/GtaAll.Rage.csproj` | patch 1 |
| `src/GtaAll.Rage/Resources/RagePointer.cs` | patch 1 + corrections |
| `src/GtaAll.Rage/Resources/RageResourcePages.cs` | patch 1 |
| `src/GtaAll.Rage/Resources/RageResourceSplitter.cs` | patch 1 + corrections |
| `src/GtaAll.Rage/Resources/Rpf9EntryStreams.cs` | patch 1 + corrections |
| `tests/GtaAll.Viewer.Tests/RageResourceTests.cs` | patchs 1 et 5 |
| `tests/GtaAll.Viewer.Tests/Rpf9RobustnessTests.cs` | patchs 2, 3, 4 |
| `tests/GtaAll.Viewer.Tests/Rpf9EntryInfoTests.cs` | patch 4 |
| `tests/GtaAll.Viewer.Tests/Rpf9ConformanceTests.cs` | patch 5 |
| `tests/GtaAll.Viewer.Tests/RageHardeningTests.cs` | nouveau (tests des corrections) |

**Fichiers existants à modifier (6)** — je n'ai pas leur contenu complet, donc ils ne peuvent pas être fournis en entier. Ils sont modifiés par de
petits correctifs (`tools/rage-series/patches/`) que le script applique : `GtaAllTool.sln`, `tests/GtaAll.Viewer.Tests/GtaAll.Viewer.Tests.csproj`,
`tests/GtaAll.Viewer.Tests/Program.cs`, `src/GtaAll.Archives/Formats/Rpf9Index.cs`, `src/GtaAll.Archives/Formats/Rpf9Indexer.cs`,
`src/GtaAll.Archives/Rpf9Container.cs`.

## Installation

1. Extrayez le zip à la racine du dépôt.
2. Vérification seule (ne modifie rien) : `bash tools/rage-series/install.sh --check`
   (Windows sans Git Bash : `powershell -ExecutionPolicy Bypass -File tools\rage-series\install.ps1 -Check`)
3. Application : même commande sans `--check` / `-Check`. Le script crée la branche `feature/rage-series`, applique les 6 correctifs dans l'ordre,
   enregistre `RageHardeningTests` dans `Program.cs`, ajoute un `TargetFramework` à `GtaAll.Rage.csproj` s'il n'en reçoit nulle part, et met tout
   en index **sans committer**.
4. En cas de problème, le script annule ce qu'il a appliqué, supprime la branche et laisse vos fichiers existants intacts.
5. Compilation et tests, à lancer chez vous :
   - `dotnet build GtaAllTool.sln -c Release`
   - `dotnet run --project tests/GtaAll.Viewer.Tests -c Release`
   - cas lourds, séparément : `GTAALL_HEAVY_TESTS=1 dotnet run --project tests/GtaAll.Viewer.Tests -c Release`
6. Une fois installé, vous pouvez supprimer `tools/rage-series/`.

## Ce qui a été vérifié, et ce qui ne l'a pas été

- Vérifié : les 9 fichiers créés par la série sont identiques, octet pour octet (empreintes Git), à leur état final annoncé par les patchs.
  Le script `install.sh` a été testé sur un **dépôt factice** (vérification, application, enregistrement, ajout du `TargetFramework`, annulation sur échec).
- **Non vérifié** : l'application sur votre vrai dépôt, la **compilation**, l'exécution des tests (aucun SDK .NET dans l'environnement de l'auteur),
  `install.ps1` (aucun PowerShell), et toute compatibilité avec de vrais fichiers GTA VI. Les tests de `RageHardeningTests.cs` qui doivent échouer
  avant les corrections et réussir après sont une attente tirée de la lecture du code, pas un résultat observé.
