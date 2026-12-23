# Changelog

## 1.0.0

- Fixed: chance presents that lower or raise the worth of all valuables could stop partway with a `NullReferenceException`, so only some valuables changed and the chat line was missing. The game's list of valuables can hold empty slots, and REPOPresents didn't expect them. It now gets the valuables that are still in the level, without empty slots or broken ones. The effects that pick one random valuable use the same list, so they now always pick one that is still there.
- Tested in multiplayer: a host and one friend played two levels with 0.9.0. That is where the error above showed up.
- The author, moonbinchoi, and the source code are linked from the package.

## 0.9.0 (beta)

- First release. Fixes the 21 breaks that stop REPOPresents 1.3.0 on REPOLib 4.x and the current R.E.P.O.
- An error in REPOPresents while a level is being filled is logged and no longer stops the level from loading.
