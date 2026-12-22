# REPOPresentsCompat

Makes [REPOPresents](https://thunderstore.io/c/repo/p/dig/REPOPresents/) 1.3.0 by dig work with REPOLib 4.x and the current R.E.P.O.

Without it, REPOPresents fails to load with:

```
MissingMethodException: Method not found: void REPOLib.Modules.Valuables.RegisterValuable(UnityEngine.GameObject)
```

Install it next to the original REPOPresents. You don't need to replace or edit any file.

## What it fixes

REPOLib 3.0 and R.E.P.O. 0.3 switched valuables from `GameObject` to `PrefabRef`, and REPOPresents 1.3.0 was built before that. This package fixes every incompatibility it finds, not only the first error:

| Area | Problem | Fix |
|---|---|---|
| Registering presents | `RegisterValuable` now returns `PrefabRef` | Registration ported; the returned `PrefabRef` is kept and used |
| Presents turning into valuables at level start | `ValuableDirector.Spawn` no longer exists, so the Harmony patch failed | Re-implemented on `ValuableDirector.SpawnValuable(PrefabRef, ValuableVolume)` |
| Opening a present | `SpawnValuable(ValuableObject)` was removed; `GetValuableByName` is now a stub that returns nothing | Ported to `SpawnValuable(PrefabRef)` |
| Valuable pools | `LevelValuables` lists are now `List<PrefabRef>` | Ported |
| Chance present: "spawn random valuable" | Same as above | Ported |
| Chance present: "spawn mini enemy" | `GetEnemyThatContainsName` is now a stub that always returns null, so this outcome silently never happened | Same name matching as REPOLib 1.x, reading enemies through `PrefabRef` |
| `testchanceentry` / `testchance` / `tce` debug command | REPOLib's command attributes were removed | Registered through REPOLib 4's `Commands.RegisterCommand`; the delayed part now runs on Unity's main thread |
| Chat lines, enemy present sounds, breaking valuables, hurting players | Game methods gained optional parameters | Every call site passes the game's declared defaults, as a recompile would |

## How it works

* `REPOPresentsCompat.Preloader.dll` (installed under `BepInEx/patchers/`) is a BepInEx 5 preloader patcher. Before plugins load, it reads `REPOPresents.dll`, rewrites it in memory and gives the rewritten copy to BepInEx's chainloader. **Nothing on disk is changed.**
* `REPOPresentsCompat.dll` (same folder) holds the re-implemented logic. It doesn't contain any of REPOPresents' or the game's assemblies.
* Before loading, the patcher checks that every reference resolves against your installed REPOLib and game. If anything fails, it logs why and loads the original REPOPresents unchanged, so it never makes things worse.
* If a future REPOPresents update already works with REPOLib 4, the patcher detects that and leaves it alone.

The log shows `[Info :REPOPresentsCompat] ... fixed N incompatibilities` when it's working.

## Compatibility

* Tested offline against REPOPresents 1.3.0, REPOLib 4.5.2, BepInEx 5.4.23.5 and the R.E.P.O. build that pairs with REPOLib 4.5.2.
* All hosts and clients should use the same set of mods.
* Don't combine it with other packs that also patch REPOPresents.

## Uninstall

Remove the package. Nothing was changed on disk, so the original REPOPresents is back as it was.

## Credits

REPOPresents is by dig; all gameplay content and assets belong to its author. This package is an unofficial compatibility layer and is not affiliated with dig, Zehs (REPOLib) or semiwork.
