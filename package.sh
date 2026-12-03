#!/bin/sh
# Builds the plugin and zips it for manual install.
set -e
cd "$(dirname "$0")"
VERSION=${VERSION:-$(cat VERSION)}
rm -rf dist && mkdir -p dist
build() { # framework abi
  out=dist/build-$1
  dotnet publish src/Jellyfin.Plugin.MediaInsights -c Release -f "$1" -o "$out" -p:AssemblyVersion="$VERSION" -p:FileVersion="$VERSION" >/dev/null
  rm -f "$out"/*.pdb
  cat > "$out/meta.json" <<JSON
{
  "category": "Metadata",
  "guid": "6f0c3a1e-8d2b-4b7a-9c55-2e4f1d7a9b31",
  "name": "Media Insights",
  "description": "Generates a short critics' consensus, mood, heads-up, awards summary and trivia for films and series with Claude, and serves them through the Jellyfin API for third-party clients.",
  "overview": "Critics' consensus, mood, awards and trivia for third-party clients",
  "owner": "perlingon",
  "targetAbi": "$2",
  "version": "$VERSION",
  "timestamp": "$(date -u +%Y-%m-%dT%H:%M:%SZ)",
  "changelog": "First version.",
  "status": "Active",
  "autoUpdate": false,
  "imagePath": "",
  "assemblies": []
}
JSON
  (cd "$out" && zip -qr "../MediaInsights_${VERSION}_jellyfin-$3.zip" .)
  rm -rf "$out"
}
build net10.0 12.0.0.0 12
ls dist
