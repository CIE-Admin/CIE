#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
stage="$(mktemp -d)"
trap 'rm -rf "$stage"' EXIT
version="${CIE_RELEASE_VERSION:-$(dotnet msbuild Mac/CIE.Mac.csproj -getProperty:Version)}"
dotnet publish Mac/CIE.Mac.csproj -c Release -r linux-x64 --self-contained true \
    -p:Version="$version" -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
    -p:DebugType=None -o "$stage"
mv "$stage/CIE.Mac" "$stage/CIE-Launcher"
chmod 755 "$stage/CIE-Launcher"
mkdir -p dist
archive=CIE-Linux-x64.tar.gz
tar -czf "dist/$archive" -C "$stage" CIE-Launcher
(cd dist && sha256sum "$archive" > "$archive.sha256")
