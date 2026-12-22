#!/bin/sh
# pack.sh [refs dir] [out dir]: builds the Thunderstore zip.
set -e
here=$(cd "$(dirname "$0")" && pwd); refs=$(cd "${1:-$here/refs}" && pwd); out=${2:-$here/out}
mkdir -p "$out"; out=$(cd "$out" && pwd)
version=$(sed -n 's/.*"version_number": "\(.*\)".*/\1/p' "$here/package/manifest.json")
stage=$(mktemp -d); mkdir "$stage/patchers"
for p in Runtime Preloader; do dotnet build "$here/src/$p" -c Release -o "$out/$p" -v q --nologo -p:Refs="$refs" -p:Version="$version"; done
cp "$here"/package/* "$stage/"
cp "$out/Runtime/REPOPresentsCompat.dll" "$out/Preloader/REPOPresentsCompat.Preloader.dll" "$stage/patchers/"
rm -f "$out/REPOPresentsCompat-$version.zip"
(cd "$stage" && zip -q -r -X -D "$out/REPOPresentsCompat-$version.zip" .)
unzip -l "$out/REPOPresentsCompat-$version.zip"
