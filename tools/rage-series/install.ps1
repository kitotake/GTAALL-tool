# =====================================================================================================================
# tools/rage-series/install.ps1   (Windows PowerShell 5.1 ou PowerShell 7)
#
# À lancer depuis la RACINE du dépôt (là où se trouve GtaAllTool.sln), APRÈS avoir extrait le zip à cet endroit :
#   powershell -ExecutionPolicy Bypass -File tools\rage-series\install.ps1 -Check     (vérifie seulement)
#   powershell -ExecutionPolicy Bypass -File tools\rage-series\install.ps1            (applique sur feature/rage-series, sans commit)
#
# Même logique que install.sh. ATTENTION : ce script PowerShell n'a PAS pu être exécuté par son auteur (aucun PowerShell dans son
# environnement) ; install.sh, lui, a été testé sur un dépôt factice. Sous Windows, "bash tools/rage-series/install.sh" via Git Bash
# est l'option la mieux vérifiée.
# =====================================================================================================================
param([switch]$Check)
$ErrorActionPreference = 'Continue'   # les erreurs de git sont testées via $LASTEXITCODE
$Branch = 'feature/rage-series'
$Here = Split-Path -Parent $MyInvocation.MyCommand.Path
function Fail($m) { Write-Host "ARRÊT : $m" -ForegroundColor Red; exit 1 }
function Git { & git @args 2>&1 }

$root = (& git rev-parse --show-toplevel 2>$null)
if (-not $root) { Fail "pas dans un dépôt Git." }
Set-Location $root

$New = @(
  'src/GtaAll.Rage/GtaAll.Rage.csproj','src/GtaAll.Rage/Resources/RagePointer.cs','src/GtaAll.Rage/Resources/RageResourcePages.cs',
  'src/GtaAll.Rage/Resources/RageResourceSplitter.cs','src/GtaAll.Rage/Resources/Rpf9EntryStreams.cs',
  'tests/GtaAll.Viewer.Tests/RageResourceTests.cs','tests/GtaAll.Viewer.Tests/Rpf9RobustnessTests.cs',
  'tests/GtaAll.Viewer.Tests/Rpf9EntryInfoTests.cs','tests/GtaAll.Viewer.Tests/Rpf9ConformanceTests.cs','tests/GtaAll.Viewer.Tests/RageHardeningTests.cs')
# Avant, Après, Chemin
$Exist = @(
  @('7495633','350e8a9','GtaAllTool.sln'),
  @('51cdbd9','6943f57','tests/GtaAll.Viewer.Tests/GtaAll.Viewer.Tests.csproj'),
  @('44b304a','c134f52','tests/GtaAll.Viewer.Tests/Program.cs'),
  @('ec20eb0','465e209','src/GtaAll.Archives/Formats/Rpf9Index.cs'),
  @('2d66524','aac729c','src/GtaAll.Archives/Rpf9Container.cs'),
  @('0b14c67','d89be85','src/GtaAll.Archives/Formats/Rpf9Indexer.cs'))
function Hash7($p) { ((& git hash-object $p) | Select-Object -First 1).Substring(0,7) }

Write-Host "=== 1. Fichiers du zip ==="
foreach ($f in $New) {
  if (-not (Test-Path $f)) { Fail "fichier manquant : $f (zip extrait ailleurs qu'à la racine du dépôt ?)" }
  & git ls-files --error-unmatch $f *> $null
  if ($LASTEXITCODE -eq 0) { Fail "$f est déjà suivi par git : la série semble déjà appliquée, ou le zip a écrasé un fichier existant. Rien n'a été modifié." }
}
Write-Host "OK : $($New.Count) fichiers à leur place, tous nouveaux pour git."

Write-Host "=== 2. État Git ==="
Write-Host ("Branche : " + (& git branch --show-current) + "   HEAD : " + (& git rev-parse --short HEAD))
$dirty = & git status --porcelain -- ($Exist | ForEach-Object { $_[2] })
if ($dirty) { $dirty; Fail "des fichiers à modifier ont des changements locaux : committez-les ou mettez-les de côté vous-même." }
& git rev-parse --verify --quiet $Branch *> $null
if ($LASTEXITCODE -eq 0) { Fail "la branche $Branch existe déjà." }
Write-Host "OK : fichiers à modifier propres, branche $Branch libre."

Write-Host "=== 3. Empreintes de base des fichiers existants ==="
$bad = $false
foreach ($e in $Exist) {
  if (-not (Test-Path $e[2])) { Write-Host "ABSENT  $($e[2])"; $bad = $true; continue }
  $got = Hash7 $e[2]
  if ($got -eq $e[0]) { Write-Host "OK      $($e[2]) ($got)" } else { Write-Host "DIFFÈRE $($e[2]) attendu=$($e[0]) obtenu=$got"; $bad = $true }
}
if ($bad) { Fail "la base de votre dépôt n'est pas celle des correctifs. Rien n'a été modifié. Collez-moi cette sortie (fins de ligne CRLF possibles pour le .sln)." }
if ($Check) { Write-Host "`nVérification seule terminée : tout est compatible. Relancez sans -Check pour appliquer."; exit 0 }

Write-Host "=== 4. Application des correctifs sur $Branch ==="
$startBranch = & git branch --show-current
& git switch -c $Branch *> $null
if ($LASTEXITCODE -ne 0) { Fail "impossible de créer la branche." }
$applied = @()
foreach ($p in (Get-ChildItem (Join-Path $Here 'patches') -Filter *.patch | Sort-Object Name)) {
  & git apply --ignore-whitespace --whitespace=nowarn $p.FullName
  if ($LASTEXITCODE -eq 0) { $applied += $p; Write-Host "appliqué  $($p.Name)" }
  else {
    Write-Host "ÉCHEC sur $($p.Name) : annulation de ce qui a été appliqué."
    for ($i = $applied.Count - 1; $i -ge 0; $i--) {
      & git apply -R --ignore-whitespace --whitespace=nowarn $applied[$i].FullName
      if ($LASTEXITCODE -eq 0) { Write-Host "annulé    $($applied[$i].Name)" }
    }
    & git switch $startBranch *> $null; & git branch -D $Branch *> $null
    Fail "aucun fichier existant n'a été modifié. Les fichiers créés restent en place (non suivis par git)."
  }
}

Write-Host "=== 5. Contrôle des empreintes après correctifs ==="
foreach ($e in $Exist) {
  $got = Hash7 $e[2]
  if ($got -eq $e[1]) { Write-Host "OK      $($e[2])" } else { Write-Host "DIFFÈRE $($e[2]) attendu=$($e[1]) obtenu=$got (normal si CRLF : le contenu logique peut rester correct)" }
}

Write-Host "=== 6. Enregistrement de RageHardeningTests dans Program.cs ==="
$prog = 'tests/GtaAll.Viewer.Tests/Program.cs'
$text = [System.IO.File]::ReadAllText($prog)
if ($text -match 'RageHardeningTests') { Write-Host "déjà enregistré." }
else {
  $nl = if ($text -match "`r`n") { "`r`n" } else { "`n" }
  $lines = [System.Collections.Generic.List[string]]($text -split "\r?\n")
  $idx = $lines.FindIndex({ param($l) $l -match 'RageResourceTests\.Run\(\);' })
  if ($idx -ge 0) {
    $lines.Insert($idx + 1, 'Console.WriteLine("== Ressources RAGE (durcissement) =="); RageHardeningTests.Run();')
    [System.IO.File]::WriteAllText($prog, ($lines -join $nl))
    Write-Host "enregistré."
  } else { Write-Host "ATTENTION : ligne non insérée, ajoutez à la main : RageHardeningTests.Run();" }
}

Write-Host "=== 7. TargetFramework de GtaAll.Rage ==="
$rage = 'src/GtaAll.Rage/GtaAll.Rage.csproj'
$hasTf = ((Get-Content $rage -Raw) -match '<TargetFramework') -or ((Test-Path 'Directory.Build.props') -and ((Get-Content 'Directory.Build.props' -Raw) -match '<TargetFramework'))
if ($hasTf) { Write-Host "OK : TargetFramework fourni (csproj ou Directory.Build.props)." }
else {
  $arch = 'src/GtaAll.Archives/GtaAll.Archives.csproj'
  $m = if (Test-Path $arch) { [regex]::Match((Get-Content $arch -Raw), '<TargetFrameworks?>[^<]*</TargetFrameworks?>') } else { $null }
  if ($m -and $m.Success) {
    $c = [System.IO.File]::ReadAllText($rage)
    $c = $c.Replace('<Nullable>enable</Nullable>', $m.Value + [Environment]::NewLine + '    <Nullable>enable</Nullable>')
    [System.IO.File]::WriteAllText($rage, $c)
    Write-Host "ajouté à GtaAll.Rage.csproj, copié de GtaAll.Archives : $($m.Value)"
  } else { Write-Host "ATTENTION : aucun TargetFramework trouvé nulle part ; la compilation de GtaAll.Rage échouera tant qu'il n'est pas défini." }
}

& git add -- $New ($Exist | ForEach-Object { $_[2] })
Write-Host "`nTerminé. Rien n'est commité : relisez avec  git status  et  git diff --cached, puis committez vous-même."
Write-Host "Ensuite :"
Write-Host "  dotnet build GtaAllTool.sln -c Release"
Write-Host "  dotnet run --project tests/GtaAll.Viewer.Tests -c Release"
Write-Host "  `$env:GTAALL_HEAVY_TESTS='1'; dotnet run --project tests/GtaAll.Viewer.Tests -c Release   # cas lourds, séparément"
