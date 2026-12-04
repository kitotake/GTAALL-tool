# Ajouter un module

Un module ajoute un **type de fichier** (ou un conteneur) sans toucher au noyau ni à l'explorateur. Le code ci-dessous est exécuté par `tests/GtaAll.Viewer.Tests/ExtensibilityTests.cs` : c'est un module réel, pas un schéma.

## 1. Créer le projet
`src/GtaAll.MonModule/GtaAll.MonModule.csproj` (`TargetFramework` hérité de `Directory.Build.props`, `ProjectReference` vers `GtaAll.Core` uniquement) et l'ajouter à `GtaAllTool.sln`.

## 2. Écrire le module

```csharp
// Contenu d'aperçu propre au module (facultatif : on peut réutiliser Text/Hex/Image/Audio/Info)
sealed record NoteContent(IReadOnlyDictionary<string, string> Fields, IReadOnlyList<PropertyEntry> Properties)
    : PreviewContent(Properties)
{
    public override long EstimatedBytes => 512 + Fields.Sum(f => (long)(f.Key.Length + f.Value.Length) * 2);   // budget du cache
}

sealed class NoteHandler : IResourceHandler
{
    public ModuleId Module => ModuleId.MonModule;      // ajouter la valeur À LA FIN de ModuleId
    public string Name => "Notes";
    public bool CanHandle(ResourceItem item, ReadOnlySpan<byte> head) => item.Extension == ".note";   // head peut être vide

    public PreviewContent Preview(PreviewRequest r) { /* lire r.Content (positionnable), renvoyer un PreviewContent */ }
    public IReadOnlyList<ExportFormat> ExportFormats(ResourceItem item) => new[] { new ExportFormat("json", "JSON", "json") };
    public void Export(ExportRequest r) { /* convertir r.Content vers r.Destination */ }
}

sealed class NoteModule : IResourceModule
{
    public ModuleId Id => ModuleId.MonModule;
    public IReadOnlyCollection<string> Extensions => new[] { ".note" };
    public IReadOnlyList<ResourceTypeInfo> KnownTypes => new[] { new ResourceTypeInfo(".note", "Note", ResourceCategory.Data) };
    public IReadOnlyList<IResourceHandler> Handlers => new IResourceHandler[] { new NoteHandler() };
    public SourceClassification Classify(string path, string extension) => new(SourceType.Structured, "Note");
    public InspectionResult? Inspect(SourceFile file) => null;   // utilisé par l'outil en ligne de commande
}
```

Règles du contrat :
- `Preview` et `Export` sont appelés **hors du thread d'interface**. Lancer une exception pour un fichier invalide : elle devient un message affiché. Respecter `request.Ct` pour les traitements longs.
- Ne jamais lire sans borne : utiliser `StreamUtil.ReadAll(stream, limite)` et refuser les dimensions démesurées avant d'allouer (voir `ImageLimits`).
- Ne jamais écrire dans les sources.

## 3. Un conteneur (archive, magasin…)
Implémenter `IResourceContainer` (`GetChildren`, `EnumerateFiles`, `OpenRead`, `Id` stable incluant taille et date de la source) et un `IContainerProvider` (`CanOpen` par extension, `Open` avec progression et annulation). Voir `ZipContainer.cs` (le plus court) ou `TtpfContainer.cs` (éléments « indisponibles » avec raison).

## 4. Enregistrer
- Dans `BuiltInModules.Create` : une ligne `new NoteModule()` (et la référence de projet dans `GtaAll.BuiltIn.csproj`).
- Dans `ModuleCatalog` : une entrée (nom, description, `Implemented = true`) pour qu'il apparaisse dans les Paramètres ; l'ajouter à la migration des réglages (`AppSettings.Normalize`) si les utilisateurs existants doivent l'obtenir activé.

## 5. Un visualiseur dédié (seulement si `PreviewContent` est nouveau)
1. Un ViewModel dans `GtaAll.Presentation` et `PreviewViewModelFactory.Register<NoteContent>(c => new NoteViewModel(c))`.
2. Une vue (UserControl) dans `GtaAll.App/Views` et un `DataTemplate` dans `MainWindow.xaml` :
   `<DataTemplate DataType="{x:Type vm:NoteViewModel}"><views:NoteView/></DataTemplate>`
3. Ajouter la vue à la liste de `XamlTests` : ses liaisons seront vérifiées par réflexion.

## 6. Tester
Copier le motif de `ExtensibilityTests.cs` : classement, filtre, aperçu, conversion, désactivation à chaud, repli sans le module.
