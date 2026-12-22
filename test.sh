#!/bin/sh
# test.sh <refs dir> <BepInEx deps dir>: builds the package and runs every check on it.
set -e
here=$(cd "$(dirname "$0")" && pwd); refs=$(cd "$1" && pwd); deps=$(cd "$2" && pwd); out="$here/out"
"$here/pack.sh" "$refs" "$out"
dotnet build "$here/tests/Offline" -c Release -o "$out/Offline" -v q --nologo
dotnet "$out/Offline/Offline.dll" "$refs/REPOPresents.dll" "$out/Runtime/REPOPresentsCompat.dll" "$out/Preloader/REPOPresentsCompat.Preloader.dll" "$refs" "$out/REPOPresents.rewritten.dll"
"$here/tests/Mono/run.sh" "$refs" "$deps" "$out/Runtime" "$out/Preloader" "$out/e2e"
echo "ALL CHECKS PASSED"
