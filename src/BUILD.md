# Building REPOPresentsCompat

Build-time references go in /home/user/buildrefs (never shipped):
- REPOPresents.dll: publicized copy (`dotnet Harness.dll publicize <REPOPresents.dll> <out>`)
- Assembly-CSharp.dll: publicized copy of the game's (R.E.P.O._Data/Managed)
- REPOLib.dll 4.5.2 (NuGet Zehs.REPOLib), BepInEx.dll + 0Harmony.dll (BepInEx/core 5.4.23.5)
- UnityEngine*.dll / Photon*.dll (NuGet UnityEngine.Modules 2021.3.33, R.E.P.O.GameLibs.Steam)

Projects:
- Preloader/  netstandard2.1, Mono.Cecil 0.10.4 (same identity as BepInEx 5) - Patcher.cs (BepInEx hook), Rewriter.cs (pure Cecil)
- Runtime/    netstandard2.1 - Hooks.cs, PrefabRef ports of the affected REPOPresents methods
- Harness/    net8.0 - runs Rewriter offline: `rewrite <REPOPresents.dll> <out.dll> <ref dirs...>` prints problems before/after
- E2E/        net8.0 - runs the real Patcher.Prepare/Activate against a fake profile folder
