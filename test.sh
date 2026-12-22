#!/bin/sh
# test.sh <refs dir> <BepInEx deps dir> [folder with REPOPresentsCompat.dll and REPOPresentsCompat.Preloader.dll]: builds the package and runs every check on it.
set -e
here=$(cd "$(dirname "$0")" && pwd); refs=$(cd "$1" && pwd); deps=$(cd "$2" && pwd); out="$here/out"
"$here/pack.sh" "$refs" "$out"
dotnet build "$here/tests/Offline" -c Release -o "$out/Offline" -v q --nologo
dotnet "$out/Offline/Offline.dll" "$refs/REPOPresents.dll" "$out/Runtime/REPOPresentsFix.dll" "$out/Preloader/REPOPresentsFix.Preloader.dll" "$refs" "$out/REPOPresents.rewritten.dll"
"$here/tests/Mono/run.sh" "$refs" "$deps" "$out/Runtime" "$out/Preloader" "$out/e2e" "$3"
echo "ALL CHECKS PASSED"
