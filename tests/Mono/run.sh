#!/bin/sh
# run.sh <refs dir> <BepInEx deps dir> <built Runtime dir> <built Preloader dir> <work dir> [folder of a REPOPresentsCompat build]
# Builds a throwaway profile and runs it on Mono, once without the patcher (control) and once with it. Given a build under
# the old name, also with both installed.
set -e
[ -z "$6" ] || old=$(cd "$6" && pwd)
here=$(cd "$(dirname "$0")" && pwd); refs=$(cd "$1" && pwd); deps=$(cd "$2" && pwd); runtime=$(cd "$3" && pwd); preloader=$(cd "$4" && pwd)
mkdir -p "$5"; work=$(mktemp -d "$5/run.XXXX"); export DOTNET_ROLL_FORWARD=Major
dotnet build "$here/Weave" -c Release -o "$work/weave" -v q --nologo -clp:ErrorsOnly
dotnet build "$here/Scenario" -c Release -o "$work/scenario" -v q --nologo -clp:ErrorsOnly -p:Refs="$refs"
mkdir "$work/unity"
dotnet "$work/weave/Weave.dll" "$refs" "$work/scenario/FakeUnity.dll" "$work/unity"
mcs -nologo -out:"$work/Host.exe" "$here/Host.cs"
mcs -nologo -target:library -r:"$deps/Mono.Cecil.dll" -out:"$work/HarmonyXInterop.dll" "$here/Interop/HarmonyXInterop.cs"

for run in broken fixed ${old:+both}; do
  p="$work/$run"
  mkdir -p "$p/REPO_Data/Managed" "$p/BepInEx/core" "$p/BepInEx/patchers/Fix" "$p/BepInEx/plugins/Zehs-REPOLib" "$p/BepInEx/plugins/dig-REPOPresents"
  : > "$p/REPO.exe"; : > "$p/BepInEx/plugins/dig-REPOPresents/presents_assets.file"
  for f in "$refs"/*.dll; do case "$(basename "$f")" in REPOLib.dll|REPOPresents.dll|BepInEx*|0Harmony.dll|UnityEngine*) ;; *) cp "$f" "$p/REPO_Data/Managed/" ;; esac; done
  cp "$work"/unity/*.dll "$work/scenario/FakeUnity.dll" "$work/scenario/Scenario.dll" "$p/REPO_Data/Managed/"
  cp "$refs/BepInEx.dll" "$refs/BepInEx.Preloader.dll" "$refs/0Harmony.dll" "$deps"/*.dll "$work/HarmonyXInterop.dll" "$p/BepInEx/core/"
  cp "$refs/REPOLib.dll" "$p/BepInEx/plugins/Zehs-REPOLib/"; cp "$refs/REPOPresents.dll" "$p/BepInEx/plugins/dig-REPOPresents/"
  [ $run = broken ] || cp "$runtime/REPOPresentsFix.dll" "$preloader/REPOPresentsFix.Preloader.dll" "$p/BepInEx/patchers/Fix/"
  [ $run != both ] || { mkdir "$p/BepInEx/patchers/Old"; cp "$old"/*.dll "$p/BepInEx/patchers/Old/"; }
  echo "==== $run"
  status=0; mono "$work/Host.exe" "$p" $run >"$p/output.txt" 2>&1 || status=$?
  # Mono's complaints come from BepInEx probing for UnityLogWriter, which only the engine has.
  grep -aE '^(.{0,3}ok  |FAIL|PASS|[0-9]+ FAILED|  at |Unhandled)' "$p/output.txt" || true
  [ $status = 0 ]
  cmp "$refs/REPOPresents.dll" "$p/BepInEx/plugins/dig-REPOPresents/REPOPresents.dll"
done
