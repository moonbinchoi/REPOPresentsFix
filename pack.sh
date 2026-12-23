#!/bin/sh
# pack.sh [refs dir] [out dir]: builds the Thunderstore zip.
set -e
here=$(cd "$(dirname "$0")" && pwd); refs=$(cd "${1:-$here/refs}" && pwd); out=${2:-$here/out}
mkdir -p "$out"; out=$(cd "$out" && pwd)
version=$(sed -n 's/.*"version_number": "\(.*\)".*/\1/p' "$here/package/manifest.json")
stage=$(mktemp -d); mkdir "$stage/patchers"
for p in Runtime Preloader; do dotnet build "$here/src/$p" -c Release -o "$out/$p" -v q --nologo -p:Refs="$refs" -p:Version="$version"; done
cp "$here"/package/* "$here/README.md" "$here/CHANGELOG.md" "$stage/"
cp "$out/Runtime/REPOPresentsFix.dll" "$out/Preloader/REPOPresentsFix.Preloader.dll" "$stage/patchers/"
rm -f "$out/REPOPresentsFix-$version.zip"
(cd "$stage" && zip -q -r -X -D "$out/REPOPresentsFix-$version.zip" .)
unzip -l "$out/REPOPresentsFix-$version.zip"
