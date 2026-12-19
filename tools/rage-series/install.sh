#!/usr/bin/env bash
# =====================================================================================================================
# tools/rage-series/install.sh   (Git Bash sous Windows, Linux, macOS)
#
# À lancer depuis la RACINE du dépôt (là où se trouve GtaAllTool.sln), APRÈS avoir extrait le zip à cet endroit.
#   bash tools/rage-series/install.sh --check     -> vérifie seulement, ne modifie rien
#   bash tools/rage-series/install.sh             -> applique sur la branche feature/rage-series (rien n'est commité)
#
# Les 10 fichiers CRÉÉS par la série sont déjà à leur place (le zip reproduit l'arborescence du dépôt). Ce script ne s'occupe que des
# 6 fichiers qui existaient déjà : il applique des correctifs minimaux, dans l'ordre, et s'arrête au premier problème en annulant ce
# qu'il a appliqué. Il n'écrase aucun de vos fichiers.
# Non exécuté sur votre dépôt par son auteur (aucun accès au dépôt) : lisez la sortie.
# =====================================================================================================================
set -u
CHECK=0; [ "${1:-}" = "--check" ] && CHECK=1
BRANCH="feature/rage-series"
HERE="$(cd "$(dirname "$0")" && pwd)"
git rev-parse --show-toplevel >/dev/null 2>&1 || { echo "ERREUR : pas dans un dépôt Git."; exit 1; }
cd "$(git rev-parse --show-toplevel)"

# Fichiers créés par la série (déjà extraits par le zip)
NEW=(
  src/GtaAll.Rage/GtaAll.Rage.csproj
  src/GtaAll.Rage/Resources/RagePointer.cs
  src/GtaAll.Rage/Resources/RageResourcePages.cs
  src/GtaAll.Rage/Resources/RageResourceSplitter.cs
  src/GtaAll.Rage/Resources/Rpf9EntryStreams.cs
  tests/GtaAll.Viewer.Tests/RageResourceTests.cs
  tests/GtaAll.Viewer.Tests/Rpf9RobustnessTests.cs
  tests/GtaAll.Viewer.Tests/Rpf9EntryInfoTests.cs
  tests/GtaAll.Viewer.Tests/Rpf9ConformanceTests.cs
  tests/GtaAll.Viewer.Tests/RageHardeningTests.cs
)
# Fichiers existants : empreinte attendue AVANT et APRÈS les correctifs (7 caractères)
EXIST=(
  "7495633 350e8a9 GtaAllTool.sln"
  "51cdbd9 6943f57 tests/GtaAll.Viewer.Tests/GtaAll.Viewer.Tests.csproj"
  "44b304a c134f52 tests/GtaAll.Viewer.Tests/Program.cs"
  "ec20eb0 465e209 src/GtaAll.Archives/Formats/Rpf9Index.cs"
  "2d66524 aac729c src/GtaAll.Archives/Rpf9Container.cs"
  "0b14c67 d89be85 src/GtaAll.Archives/Formats/Rpf9Indexer.cs"
)
fail() { echo "ARRÊT : $*"; exit 1; }

echo "=== 1. Fichiers du zip ==="
for f in "${NEW[@]}"; do
  [ -f "$f" ] || fail "fichier manquant : $f (zip extrait ailleurs qu'à la racine du dépôt ?)"
  git ls-files --error-unmatch "$f" >/dev/null 2>&1 && fail "$f est déjà suivi par git : la série semble déjà appliquée, ou le zip a écrasé un fichier existant. Rien n'a été modifié."
done
echo "OK : ${#NEW[@]} fichiers à leur place, tous nouveaux pour git."

echo "=== 2. État Git ==="
echo "Branche : $(git branch --show-current)   HEAD : $(git rev-parse --short HEAD)"
dirty="$(git status --porcelain -- $(for e in "${EXIST[@]}"; do echo "${e#* * }"; done))"
[ -z "$dirty" ] || { echo "$dirty"; fail "des fichiers à modifier ont des changements locaux : committez-les ou mettez-les de côté vous-même."; }
git rev-parse --verify --quiet "$BRANCH" >/dev/null && fail "la branche $BRANCH existe déjà."
echo "OK : fichiers à modifier propres, branche $BRANCH libre."

echo "=== 3. Empreintes de base des fichiers existants ==="
bad=0
for e in "${EXIST[@]}"; do
  want="${e%% *}"; path="${e#* * }"
  [ -f "$path" ] || { echo "ABSENT  $path"; bad=1; continue; }
  got="$(git hash-object "$path" | cut -c1-7)"
  if [ "$got" = "$want" ]; then echo "OK      $path ($got)"; else echo "DIFFÈRE $path attendu=$want obtenu=$got"; bad=1; fi
done
[ $bad -eq 0 ] || fail "la base de votre dépôt n'est pas celle des correctifs. Rien n'a été modifié. Collez-moi cette sortie (fins de ligne CRLF possibles pour le .sln)."
[ $CHECK -eq 1 ] && { echo; echo "Vérification seule terminée : tout est compatible. Relancez sans --check pour appliquer."; exit 0; }

echo "=== 4. Application des correctifs sur $BRANCH ==="
START_BRANCH="$(git branch --show-current)"; START="$(git rev-parse HEAD)"
git switch -c "$BRANCH" >/dev/null || fail "impossible de créer la branche."
APPLIED=()
for patch in "$HERE"/patches/*.patch; do
  if git apply --ignore-whitespace --whitespace=nowarn "$patch"; then APPLIED+=("$patch"); echo "appliqué  $(basename "$patch")"
  else
    echo "ÉCHEC sur $(basename "$patch") : annulation de ce qui a été appliqué."
    for ((i=${#APPLIED[@]}-1; i>=0; i--)); do git apply -R --ignore-whitespace --whitespace=nowarn "${APPLIED[$i]}" && echo "annulé    $(basename "${APPLIED[$i]}")"; done
    git switch "${START_BRANCH:-$START}" >/dev/null 2>&1; git branch -D "$BRANCH" >/dev/null 2>&1
    fail "aucun fichier existant n'a été modifié. Les fichiers créés restent en place (non suivis par git)."
  fi
done

echo "=== 5. Contrôle des empreintes après correctifs ==="
bad=0
for e in "${EXIST[@]}"; do
  rest="${e#* }"; want="${rest%% *}"; path="${rest#* }"
  [ "$path" = "tests/GtaAll.Viewer.Tests/Program.cs" ] && post_note=" (avant ajout de RageHardeningTests)" || post_note=""
  got="$(git hash-object "$path" | cut -c1-7)"
  if [ "$got" = "$want" ]; then echo "OK      $path$post_note"; else echo "DIFFÈRE $path attendu=$want obtenu=$got (normal si CRLF : le contenu logique peut rester correct)"; bad=1; fi
done

echo "=== 6. Enregistrement de RageHardeningTests dans Program.cs ==="
PROG=tests/GtaAll.Viewer.Tests/Program.cs
if grep -q RageHardeningTests "$PROG"; then echo "déjà enregistré."
else
  sed -i.bak '/RageResourceTests\.Run();/a\
Console.WriteLine("== Ressources RAGE (durcissement) =="); RageHardeningTests.Run();
' "$PROG" && rm -f "$PROG.bak"
  grep -q RageHardeningTests "$PROG" && echo "enregistré." || echo "ATTENTION : ligne non insérée, ajoutez à la main : RageHardeningTests.Run();"
fi

echo "=== 7. TargetFramework de GtaAll.Rage ==="
RAGE=src/GtaAll.Rage/GtaAll.Rage.csproj
if grep -q "<TargetFramework" "$RAGE" || { [ -f Directory.Build.props ] && grep -q "<TargetFramework" Directory.Build.props; }; then
  echo "OK : TargetFramework fourni (csproj ou Directory.Build.props)."
else
  tf="$(grep -o "<TargetFrameworks\{0,1\}>[^<]*</TargetFrameworks\{0,1\}>" src/GtaAll.Archives/GtaAll.Archives.csproj 2>/dev/null | head -1)"
  if [ -n "$tf" ]; then
    sed -i.bak "s|<Nullable>enable</Nullable>|$tf\\
    <Nullable>enable</Nullable>|" "$RAGE" && rm -f "$RAGE.bak"; echo "ajouté à GtaAll.Rage.csproj, copié de GtaAll.Archives : $tf"
  else echo "ATTENTION : aucun TargetFramework trouvé nulle part ; la compilation de GtaAll.Rage échouera tant qu'il n'est pas défini."; fi
fi

git add -- "${NEW[@]}" $(for e in "${EXIST[@]}"; do echo "${e#* * }"; done)
echo
echo "Terminé. Rien n'est commité : relisez avec  git status  et  git diff --cached, puis committez vous-même."
echo "Ensuite :"
echo "  dotnet build GtaAllTool.sln -c Release"
echo "  dotnet run --project tests/GtaAll.Viewer.Tests -c Release"
echo "  GTAALL_HEAVY_TESTS=1 dotnet run --project tests/GtaAll.Viewer.Tests -c Release    # cas lourds, séparément"
[ $bad -eq 0 ] || echo "(Des empreintes diffèrent : voir l'étape 5 ci-dessus et me la transmettre.)"
