# REPOPresentsFix

Makes [REPOPresents](https://thunderstore.io/c/repo/p/dig/REPOPresents/) 1.3.0 by dig work with REPOLib 4.x and the current R.E.P.O.

Without it, REPOPresents stops while loading:

```
MissingMethodException: Method not found: void REPOLib.Modules.Valuables.RegisterValuable(UnityEngine.GameObject)
```

Install it next to REPOPresents. This package holds no code or assets from REPOPresents, so the original mod has to be installed too, and nothing of it is replaced on disk.

## What has been tested

In the real game (R.E.P.O. v0.5.4, REPOLib 4.5.2), with version 0.9.0:

* **Multiplayer:** a host and one friend played two levels, with 75 presents spawned by the game. Chance and monster presents were spawned with console commands. One chance effect stopped with an error, which 1.0.0 fixes. Lobbies of more than two haven't been tried.
* **Alone:** all 7 presents spawn in a level. The five ordinary ones leave a valuable when broken, and the chance and monster presents take effect.

The fix that is new in 1.0.0 has only been tested outside the game so far.

If something goes wrong, `BepInEx/LogOutput.log` shows it.

## What it fixes

REPOPresents was built for REPOLib 1.x and an older R.E.P.O. Since then valuables are identified by `PrefabRef` instead of `GameObject`, and several functions were removed or changed. The patcher finds 21 such breaks in REPOPresents 1.3.0:

| What you see in the game | What had changed |
|---|---|
| Presents don't exist at all | `RegisterValuable` returns a `PrefabRef` now |
| Presents never turn into other valuables when a level starts, and debug mode does nothing | `ValuableDirector.Spawn` became `SpawnValuable` |
| Opened presents leave nothing behind | `SpawnValuable` takes a `PrefabRef`, and looking a valuable up by name always returns nothing |
| No replacement can be picked | the level's valuable lists hold `PrefabRef`s |
| Chance presents: "spawn random valuable" and "spawn mini enemy" fail | the same, and looking an enemy up by name always returns nothing |
| Chat lines, monster present sounds, breaking a valuable and hurting a player fail | the game's functions gained optional parameters |
| The `testchanceentry`, `testchance` and `tce` debug commands are missing | REPOLib's command attributes were removed |

One more fix is for an error of REPOPresents' own. Chance presents that change the worth of valuables could stop partway when the game's list of valuables held an empty slot. REPOPresents now gets the list without empty slots and broken valuables, and the game's own list stays as it is.

The delayed half of the test command moves to Unity's main thread. The command spawns a chance present and removes it again without an effect: it doesn't break the present first, and REPOPresents only rolls an effect for a broken one.

## How it works

* `REPOPresentsFix.Preloader.dll` runs before plugins load. It reads your `REPOPresents.dll`, points the references that need fixing at their stand-ins **in memory**, and has BepInEx load that copy. REPOPresents' own logic runs as its author wrote it.
* `REPOPresentsFix.dll` holds the stand-ins: the old REPOLib and game functions, written anew on top of today's.
* The result is checked against the REPOLib and game you have installed before it is used. If anything would still be broken, the log says what, and REPOPresents loads as it is.
* If REPOPresents' own code fails while a level is being filled, the error is logged in full, the game's own valuable stays, and the level keeps loading.
* If a later REPOPresents works by itself, nothing is changed.

It works when the log shows `[Info   :REPOPresentsFix] REPOPresents 1.3.0.0: fixed 21 incompatibilities.`

Changes in each version are in the [changelog](https://github.com/moonbinchoi/REPOPresentsFix/blob/main/package/CHANGELOG.md).

## Notes

* Updating from 0.9.0 by hand: remove the old one first. With both installed, BepInEx only uses one of them, which may be the old one.
* Everyone in the lobby should use the same mods.
* Don't combine it with other packs that also patch REPOPresents.
* To remove it, uninstall the package. Nothing else is left behind.

## Credits

REPOPresentsFix is by moonbinchoi. Its source is at [github.com/moonbinchoi/REPOPresentsFix](https://github.com/moonbinchoi/REPOPresentsFix); report problems there.

REPOPresents and all of its content are by dig. The stand-ins follow the interface of [REPOLib](https://github.com/ZehsTeam/REPOLib) 1.x by Zehs (MIT). This is an unofficial compatibility package, not affiliated with either of them or with semiwork.

## License

MIT, for this package's own code only. REPOPresents is by dig and states no license.
