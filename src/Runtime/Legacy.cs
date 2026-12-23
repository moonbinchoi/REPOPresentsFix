using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BepInEx.Logging;
using HarmonyLib;
using REPOLib.Modules;
using UnityEngine;

// The API of REPOLib 1.x and of R.E.P.O. before PrefabRef, provided on top of what REPOLib 4 and the current game offer.
// The preloader points a plugin's broken references here by name and exact signature:
//   REPOLib.Modules.<Type>.<Method>(...)   ->  REPOLib_<Type>.<Method>(...)
//   reading <game type>.<field>            ->  Game_<type>.<field>(instance)
//   harmony.PatchAll(typeof(P)), where P targets a removed <game type>.<Method>  ->  Game_<type>.PatchAll_<Method>(harmony, P)
// Nothing here knows about the plugin that calls it.
namespace REPOPresentsFix.Legacy
{
    /// <summary>The old APIs pass prefabs as GameObjects; the new ones need the PrefabRef that a prefab was loaded through.</summary>
    static class Prefabs
    {
        internal static readonly ManualLogSource Log = BepInEx.Logging.Logger.CreateLogSource("REPOPresentsFix");

        static readonly Dictionary<GameObject, PrefabRef> Refs = new Dictionary<GameObject, PrefabRef>();

        internal static void Remember(GameObject prefab, PrefabRef prefabRef)
        {
            if (prefab != null && prefabRef != null) Refs[prefab] = prefabRef;
        }

        /// <summary>Loads the prefab behind a PrefabRef and remembers the pair, so RefOf can translate it back.</summary>
        internal static GameObject Load(PrefabRef prefabRef)
        {
            var prefab = prefabRef?.Prefab;
            Remember(prefab, prefabRef);
            return prefab;
        }

        internal static PrefabRef RefOf(GameObject prefab) => prefab != null && Refs.TryGetValue(prefab, out var known) ? known : null;
    }

    public static class REPOLib_Valuables
    {
        public static void RegisterValuable(GameObject prefab) => Prefabs.Remember(prefab, Valuables.RegisterValuable(prefab));

        public static GameObject SpawnValuable(ValuableObject valuableObject, Vector3 position, Quaternion rotation)
        {
            var prefabRef = valuableObject == null ? null : Prefabs.RefOf(valuableObject.gameObject);
            if (prefabRef == null)
                Prefabs.Log.LogError($"Cannot spawn valuable \"{(valuableObject == null ? "null" : valuableObject.name)}\": no PrefabRef is known for it.");
            return prefabRef == null ? null : Valuables.SpawnValuable(prefabRef, position, rotation);
        }

        public static ValuableObject GetValuableByName(string name) =>
            Find(prefabName => Text.Same(prefabName, name) || Text.Same(prefabName, "Valuable " + name));

        public static bool TryGetValuableThatContainsName(string name, out ValuableObject valuableObject)
        {
            valuableObject = Find(prefabName => Text.Contains(prefabName, name));
            return valuableObject != null;
        }

        // Names are compared before loading, so a lookup only loads the prefab it returns.
        static ValuableObject Find(Func<string, bool> matches) =>
            Valuables.AllValuables.Where(r => r != null && matches(r.PrefabName))
                .Select(r => Prefabs.Load(r)).Where(p => p != null)
                .Select(p => p.GetComponent<ValuableObject>()).FirstOrDefault(v => v != null);
    }

    public static class REPOLib_Enemies
    {
        public static EnemySetup GetEnemyThatContainsName(string name) => Enemies.AllEnemies.FirstOrDefault(setup =>
        {
            if (setup == null) return false;
            if (Text.Contains(setup.name, name)) return true;
            var parent = setup.spawnObjects?.Select(r => r?.Prefab).Where(p => p != null)
                .Select(p => p.GetComponent<EnemyParent>()).FirstOrDefault(p => p != null);
            return parent != null && (Text.Contains(parent.enemyName, name) || Text.Contains(parent.gameObject.name, name));
        });
    }

    public static class REPOLib_Commands
    {
        /// <summary>One [CommandAlias] of a [CommandExecution] method. The preloader reads the attributes and generates the calls.</summary>
        public static void Register(Action<string> execute, string alias, string description, bool enabledByDefault, bool requiresDeveloperMode) =>
            Commands.RegisterCommand(new DebugCommandHandler.ChatCommand(alias, description,
                (isDebugConsole, args) => execute(string.Join(" ", args)), null, () => enabledByDefault, requiresDeveloperMode));
    }

    /// <summary>The pools hold PrefabRefs now. Each read returns a new list, which is why the preloader redirects reads only.</summary>
    public static class Game_LevelValuables
    {
        public static List<GameObject> tiny(LevelValuables preset) => Load(preset.tiny);
        public static List<GameObject> small(LevelValuables preset) => Load(preset.small);
        public static List<GameObject> medium(LevelValuables preset) => Load(preset.medium);
        public static List<GameObject> big(LevelValuables preset) => Load(preset.big);
        public static List<GameObject> wide(LevelValuables preset) => Load(preset.wide);
        public static List<GameObject> tall(LevelValuables preset) => Load(preset.tall);
        public static List<GameObject> veryTall(LevelValuables preset) => Load(preset.veryTall);

        static List<GameObject> Load(List<PrefabRef> pool) => pool.Select(r => Prefabs.Load(r)).Where(p => p != null).ToList();
    }

    /// <summary>
    /// Spawn(GameObject _valuable, ValuableVolume _volume, string _path) became SpawnValuable(PrefabRef _valuable, ValuableVolume _volume).
    /// A patch class written for the old method runs unchanged; only its arguments are translated.
    /// </summary>
    public static class Game_ValuableDirector
    {
        /// <summary>
        /// The valuables still in the level. The game's own list keeps broken ones and can hold empty slots; the game checks
        /// every entry it reads, and a plugin that doesn't stops at the first empty one. A copy, so the game's list stays as it is.
        /// </summary>
        public static List<ValuableObject> valuableList(ValuableDirector director) =>
            director.valuableList?.Where(valuable => valuable != null).ToList();

        delegate bool LegacyPrefix(ref GameObject _valuable, ValuableVolume _volume, string _path);
        delegate void LegacyPostfix(GameObject _valuable);

        static LegacyPrefix prefix;
        static LegacyPostfix postfix;

        public static void PatchAll_Spawn(Harmony harmony, Type patchType)
        {
            prefix = AccessTools.MethodDelegate<LegacyPrefix>(AccessTools.Method(patchType, "Prefix"));
            postfix = AccessTools.MethodDelegate<LegacyPostfix>(AccessTools.Method(patchType, "Postfix"));
            harmony.PatchAll(typeof(SpawnValuablePatch));
        }

        [HarmonyPatch(typeof(ValuableDirector), "SpawnValuable")]
        static class SpawnValuablePatch
        {
            // The game fills a level from one coroutine, so an error let through here would leave the level loading forever.
            static bool Prefix(ref PrefabRef _valuable, ValuableVolume _volume)
            {
                try
                {
                    var original = Prefabs.Load(_valuable);
                    if (original == null) return true; // the game reports a missing prefab itself

                    var chosen = original;
                    // The game no longer has a folder path to pass.
                    var keepGoing = prefix(ref chosen, _volume, null);
                    if (chosen == original) return keepGoing;

                    var chosenRef = Prefabs.RefOf(chosen);
                    if (chosenRef != null) _valuable = chosenRef;
                    else Prefabs.Log.LogError($"Cannot replace \"{original.name}\" with \"{(chosen == null ? "null" : chosen.name)}\": no PrefabRef is known for it.");
                    return keepGoing;
                }
                catch (Exception e)
                {
                    LogOnce("choosing what to spawn, so the game's own choice stays", _valuable, e);
                    return true;
                }
            }

            static void Postfix(PrefabRef _valuable)
            {
                try
                {
                    var prefab = Prefabs.Load(_valuable);
                    if (prefab != null) postfix(prefab);
                }
                catch (Exception e) { LogOnce("handling what was spawned", _valuable, e); }
            }

            static readonly HashSet<string> Logged = new HashSet<string>();

            // One bad entry can fail for every volume of every level.
            static void LogOnce(string when, PrefabRef valuable, Exception e)
            {
                if (Logged.Add(e.GetType() + e.StackTrace))
                    Prefabs.Log.LogError($"Error in a plugin while {when}. Valuable: \"{valuable?.PrefabName}\". The same error is not logged again.\n{e}");
            }
        }
    }

    public static class MainThread
    {
        /// <summary>Task.ContinueWith runs its callback on a worker thread, where Unity objects must not be touched.</summary>
        public static Task ContinueWith(Task task, Action<Task> continuation) =>
            task.ContinueWith(continuation, TaskScheduler.FromCurrentSynchronizationContext());
    }

    static class Text
    {
        internal static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        internal static bool Contains(string text, string part) => text != null && text.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;
    }
}
