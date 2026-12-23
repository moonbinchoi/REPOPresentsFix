# REPOPresentsFix

BepInEx 5 patcher that lets REPOPresents 1.3.0 run on REPOLib 4.x and the current R.E.P.O. By moonbinchoi. What it does for players is in [package/README.md](package/README.md), and what changed in each version in [package/CHANGELOG.md](package/CHANGELOG.md).

- `src/Preloader`: `Patcher.cs` feeds BepInEx the rewritten plugin, `Rewriter.cs` does the rewriting (Mono.Cecil only).
- `src/Runtime`: `Legacy.cs`, the stand-ins for the old REPOLib and game functions, and for the game's valuable list.
- `tests/Offline`: runs the rewrite and checks that the built DLLs hold nothing of REPOPresents.
- `tests/Mono`: starts the real BepInEx on a throwaway profile with a stand-in Unity and plays through a level.

## Rule

Nothing of REPOPresents may enter this repository: no DLL, no decompiled source, no logic carried over from it. It states no license. The same goes for the game's and BepInEx's DLLs. `.gitignore` keeps out every DLL and zip.

## Build

Put these in `refs/` (never committed):

- from the game's `REPO_Data/Managed`: all DLLs. Without the game, NuGet's `R.E.P.O.GameLibs.Steam` and `UnityEngine.Modules` 2021.3.33 plus the current `Assembly-CSharp.dll`.
- from `BepInEx/core`: `BepInEx.dll`, `BepInEx.Preloader.dll`, `0Harmony.dll`
- `REPOLib.dll` 4.5.2 (NuGet `Zehs.REPOLib`) and `REPOPresents.dll` 1.3.0

Then, with the .NET 8 SDK:

```
./pack.sh                # out/REPOPresentsFix-<version>.zip
./test.sh refs deps      # needs Mono; deps: Mono.Cecil 0.10.4 (net40), MonoMod.Utils and MonoMod.RuntimeDetour 22.1.29.1 (net35) from NuGet
```

The version comes from `package/manifest.json`.

## License

[MIT](LICENSE). It covers this project's own code only, not REPOPresents, which is by dig and states no license.
