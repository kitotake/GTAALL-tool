#!/usr/bin/env bash
# Prépare un environnement LINUX pour compiler et tester tout ce qui n'est pas WPF (GtaAll.App ne se compile que sous Windows).
#
#  - SDK .NET 8 et 10 (paquets Ubuntu) s'ils manquent ;
#  - flux NuGet local contenant NVorbis 0.10.5 et Concentus 2.2.2, construits depuis leurs sources officielles (commits épinglés) :
#    utile quand nuget.org est inaccessible ; les csproj du dépôt gardent de vrais <PackageReference> standards ;
#  - flux vide pour les projets sans dépendance.
#
# Usage :  tools/sandbox-setup.sh
# Puis  :  dotnet restore <projet> --source "$FEED"   (ou --source "$EMPTY" pour un projet sans paquet)
#          dotnet build <projet> --no-restore -c Release ; dotnet run --no-build -c Release --project tests/GtaAll.Viewer.Tests
set -euo pipefail
FEED=${FEED:-/tmp/localfeed}; EMPTY=${EMPTY:-/tmp/emptyfeed}; WORK=${WORK:-/tmp/sandbox-build}
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
NVORBIS_TAG=v0.10.5; NVORBIS_SHA=519d4e2aae7d6a4d5bab552ec5c1e517e9c78855
CONCENTUS_SHA=9edc8dcd3ae9f3fa4793c03ff3caeaec1add42c5

# SDK 8 (NVorbis et Concentus se construisent en net8.0) et SDK 10 (le dépôt vise net10.0) : installés si l'un des deux manque.
sdks=$(dotnet --list-sdks 2>/dev/null || true)
need=""
grep -q '^8\.' <<<"$sdks" || need="$need dotnet-sdk-8.0 dotnet-targeting-pack-8.0 dotnet-apphost-pack-8.0"
grep -q '^10\.' <<<"$sdks" || need="$need dotnet-sdk-10.0"
if [ -n "$need" ]; then
  apt-get update -qq
  apt-get install -y $need
fi
mkdir -p "$FEED" "$EMPTY" "$WORK"

pack() {  # pack <dossier-source> <PackageId> <Version> <défines-ou-vide>
  local dir=$1 id=$2 ver=$3 extra=$4
  cat > "$dir/$id.csproj" <<CSPROJ
<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>
  <TargetFramework>net8.0</TargetFramework><LangVersion>latest</LangVersion><Nullable>disable</Nullable><AllowUnsafeBlocks>true</AllowUnsafeBlocks>
  <PackageId>$id</PackageId><Version>$ver</Version><NoWarn>\$(NoWarn);1591;1573;CS0618;CS8632</NoWarn>$extra
</PropertyGroup></Project>
CSPROJ
  (cd "$dir" && dotnet restore --source "$EMPTY" >/dev/null && dotnet pack --no-restore -c Release -o "$FEED" >/dev/null)
  echo "paquet construit : $id $ver"
}

if [ ! -f "$FEED/NVorbis.0.10.5.nupkg" ]; then
  rm -rf "$WORK/nv" && git clone -q https://github.com/NVorbis/NVorbis.git "$WORK/nv"
  git -C "$WORK/nv" checkout -q "$NVORBIS_SHA"
  mkdir -p "$WORK/nv-src" && cp -r "$WORK/nv/NVorbis/." "$WORK/nv-src/" && rm -f "$WORK/nv-src/NVorbis.csproj"
  pack "$WORK/nv-src" NVorbis 0.10.5 "<RootNamespace>NVorbis</RootNamespace>"
fi
if [ ! -f "$FEED/Concentus.2.2.2.nupkg" ]; then
  rm -rf "$WORK/cc" && git clone -q https://github.com/lostromb/concentus.git "$WORK/cc"
  git -C "$WORK/cc" checkout -q "$CONCENTUS_SHA"
  mkdir -p "$WORK/cc-src" && cp -r "$WORK/cc/CSharp/Concentus/." "$WORK/cc-src/" && rm -f "$WORK/cc-src/Concentus.csproj"
  pack "$WORK/cc-src" Concentus 2.2.2 "<DefineConstants>\$(DefineConstants);PARITY</DefineConstants>"
fi
echo "OK. Flux local : $FEED   Flux vide : $EMPTY"
echo "Facultatif : pip install pillow numpy scipy soundfile trimesh --break-system-packages   (régénérer les fichiers de référence)"
echo "Facultatif : npm install gltf-validator   (tools/validate-glb.js)"
