# A lancer UNE FOIS a la racine du depot, si vous avez copie cette version PAR-DESSUS une ancienne :
#   .\nettoyer-ancienne-version.ps1
# Une copie par-dessus laisse en place les fichiers qui ont ete deplaces ou supprimes, d'ou des erreurs
# de compilation du type "CS0104 'ImageFiles' est une reference ambigue". Ce script supprime ces fichiers
# perimes (s'ils existent) puis vide les dossiers bin/ et obj/ pour repartir d'une compilation propre.
# Il ne touche a rien d'autre.
$ErrorActionPreference = "Stop"
if (-not (Test-Path ".\GtaAllTool.sln")) { throw "A lancer depuis la racine du depot (GtaAllTool.sln introuvable)." }

$obsoletes = @(
  "src\GtaAll.Textures\Decoding\BcDecoder.cs",       # deplace vers src\GtaAll.Imaging
  "src\GtaAll.Textures\Decoding\ImageFiles.cs",      # deplace vers src\GtaAll.Imaging
  "src\GtaAll.App\TextureViewerWindow.xaml",         # remplace par la visionneuse integree
  "src\GtaAll.App\TextureViewerWindow.xaml.cs",
  "appliquer.ps1",                                   # ancien mode de livraison par correctifs
  "LISEZMOI-INSTALLATION.txt"
)
foreach ($f in $obsoletes) {
  if (Test-Path $f) { Remove-Item $f -Force; Write-Host "supprime  $f" } else { Write-Host "absent    $f (rien a faire)" }
}

Get-ChildItem -Path .\src, .\tests -Recurse -Directory -Include bin, obj -ErrorAction SilentlyContinue |
  ForEach-Object { Remove-Item $_.FullName -Recurse -Force -ErrorAction SilentlyContinue }
Write-Host "bin/ et obj/ vides."
Write-Host "Termine. Lancez maintenant :  dotnet build GtaAllTool.sln"
