using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using FakeUnity;
using HarmonyLib;
using REPOLib.Modules;
using UnityEngine;

// Loads the plugins through BepInEx's own chainloader, then plays through what REPOPresents does in a level.
// REPOPresents is reached by reflection only, as the game would run it.
public static class Scenario
{
    [System.Runtime.InteropServices.DllImport("__Internal")] static extern IntPtr mono_image_loaded(string name);
    [System.Runtime.InteropServices.DllImport("__Internal")] static extern IntPtr mono_class_from_name(IntPtr image, string space, string name);

    static int failures;
    static void Check(string what, bool ok, object detail = null) { Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what} {detail}"); if (!ok) failures++; }
    static void Try(string what, Action body) { try { body(); } catch (Exception e) { Check(what, false, e is TargetInvocationException ? e.InnerException : e); } }

    static T New<T>(string name) where T : UnityEngine.Object
    {
        var o = (T)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(T));
        World.SetName(o, name);
        return o;
    }

    static GameObject Prefab(string name, ValuableVolume.Type volume, params Type[] extra)
    {
        var g = World.NewObject(name);
        var v = (ValuableObject)World.AddToPrefab(g, typeof(ValuableObject));
        v.volumeType = volume;
        AccessTools.Field(typeof(ValuableObject), "dollarValueOverride").SetValue(v, 1000);
        World.AddToPrefab(g, typeof(PhysGrabObject));
        World.AddToPrefab(g, typeof(PhysGrabObjectImpactDetector));
        World.AddToPrefab(g, typeof(Photon.Pun.PhotonView));
        foreach (var t in extra) World.AddToPrefab(g, t);
        return g;
    }

    static PrefabRef InResources(GameObject g)
    {
        World.ResourceFolder["Valuables/" + g.name] = g;
        var r = new PrefabRef();
        r.SetPrefab(g, "Valuables/" + g.name);
        return r;
    }

    // expected: "fixed" with the patcher installed, "broken" for the control run without it, "both" with REPOPresentsCompat installed too
    public static int Run(string expected)
    {
        try { Play(expected); }
        catch (Exception e) { Check("scenario ran", false, e); }
        Console.WriteLine(failures == 0 ? "PASS" : $"{failures} FAILED");
        foreach (var log in BepInEx.Logging.Logger.Listeners.ToList()) { log.Dispose(); GC.SuppressFinalize(log); } // its finalizer throws on exit outside Unity
        return failures == 0 ? 0 : 1;
    }

    static void Play(string expected)
    {
        var mainThread = Thread.CurrentThread.ManagedThreadId;
        var pump = new Pump();
        SynchronizationContext.SetSynchronizationContext(pump); // Unity installs one on its main thread
        Assembly presents = null;
        Type P(string name) => presents.GetType(name, true);

        World.BundleContents = name =>
        {
            presents ??= AppDomain.CurrentDomain.GetAssemblies().Last(a => a.GetName().Name == "REPOPresents");
            var volume = (ValuableVolume.Type)Enum.Parse(typeof(ValuableVolume.Type), name.Split(' ')[2]);
            return name.Contains("Enemy") ? Prefab(name, volume, P("REPOPresents.ValuablePresentEnemy"))
                : name.Contains("Chance") ? Prefab(name, volume, P("REPOPresents.ValuablePresentChanceNetwork"), P("REPOPresents.ValuablePresentChance"))
                : Prefab(name, volume, P("REPOPresents.ValuablePresent"));
        };
        _ = Application.productName; // runs Application's static constructor, where BepInEx starts the chainloader

        // ---- start-up ----
        Check("REPOLib loaded", Chainloader.PluginInfos.ContainsKey("REPOLib"));
        var loaded = AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name == "REPOPresents").ToList();
        Check("exactly one REPOPresents is loaded", loaded.Count == 1, loaded.Count);
        presents = loaded.Last();
        var commands = (List<DebugCommandHandler.ChatCommand>)AccessTools.Field(typeof(Commands), "_commandsToRegister").GetValue(null);
        if (expected == "broken")
        {
            Check("control: without the patcher nothing is registered", NetworkPrefabs.Prefabs.Count == 0 && commands.Count == 0);
            return;
        }
        Check("it is the rewritten copy, and BepInEx still knows its folder", presents.Location == "" && Chainloader.PluginInfos["REPOPresents"].Location.EndsWith("REPOPresents.dll"));
        Check("7 presents registered", NetworkPrefabs.Prefabs.Count == 7, string.Join(", ", NetworkPrefabs.Prefabs.Keys));
        Check("3 command names registered", string.Join(" ", commands.Select(c => c.Name).OrderBy(n => n)) == "tce testchance testchanceentry" && commands.All(c => c.IsDebug && c.IsEnabled()));
        Check("SpawnValuable is patched", Harmony.GetPatchInfo(AccessTools.Method(typeof(ValuableDirector), "SpawnValuable"))?.Owners.Contains("REPOPresents") == true);

        if (expected == "both") return;

        // Unity connects a prefab's scripts to their classes by asking Mono for the assembly by name.
        Check("Mono finds the rewritten assembly by name, as it finds one loaded from a file", mono_image_loaded("REPOLib") != IntPtr.Zero && mono_image_loaded("REPOPresents") != IntPtr.Zero
            && mono_class_from_name(mono_image_loaded("REPOPresents"), "REPOPresents", "ValuablePresent") != IntPtr.Zero);

        // Compiling a method fails on any reference or IL the runtime rejects, so this covers what the scenario does not reach.
        var rejected = new List<string>();
        var bodies = presents.GetTypes().SelectMany(t => t.GetMembers((BindingFlags)62)).OfType<MethodBase>().Where(m => m.GetMethodBody() != null).ToList();
        foreach (var m in bodies)
            try { System.Runtime.CompilerServices.RuntimeHelpers.PrepareMethod(m.MethodHandle); } catch (Exception e) { rejected.Add($"{m.DeclaringType}.{m.Name}: {e.Message}"); }
        Check($"all {bodies.Count} methods of the rewritten plugin compile", rejected.Count == 0, string.Join("; ", rejected));

        // ---- a level ----
        World.GetsMessages = t => t.Assembly == presents;
        var vanilla = Enum.GetValues(typeof(ValuableVolume.Type)).Cast<ValuableVolume.Type>().ToDictionary(v => v, v => InResources(Prefab($"Valuable Test {v}", v)));
        LevelValuables Preset(string name, bool filled)
        {
            var preset = New<LevelValuables>(name);
            foreach (var volume in vanilla.Keys)
                AccessTools.Field(typeof(LevelValuables), char.ToLower(volume.ToString()[0]) + volume.ToString().Substring(1))
                    .SetValue(preset, filled ? new List<PrefabRef> { vanilla[volume] } : new List<PrefabRef>());
            return preset;
        }
        var level = New<Level>("Level - Test");
        level.ValuablePresets = new List<LevelValuables> { Preset("Valuables - Test", true), Preset("Valuables - Generic", false) };
        var run = RunManager.instance = New<RunManager>("Run Manager");
        run.levels = new List<Level> { level };
        run.levelArena = new List<Level>();
        run.levelCurrent = level;
        AccessTools.Field(typeof(RunManager), "singleplayerPool").SetValue(run, new Dictionary<string, UnityEngine.Object>());
        AccessTools.Field(typeof(RunManager), "multiplayerPool").SetValue(run, new MultiplayerPool());
        GameManager.instance = New<GameManager>("Game Manager"); // gameMode 0: single player
        AccessTools.Method(typeof(ValuablePresets), "Initialize").Invoke(null, null);
        AccessTools.Method(typeof(Valuables), "RegisterInitialValuables").Invoke(null, null);
        Check("presents joined the level's pools", level.ValuablePresets[1].big.Count == 2 && level.ValuablePresets[1].tall.Count == 2);

        var director = ValuableDirector.instance = New<ValuableDirector>("Valuable Director");
        var spawnValuable = AccessTools.Method(typeof(ValuableDirector), "SpawnValuable");
        string Spawn(PrefabRef valuable, ValuableVolume.Type type)
        {
            var volume = (ValuableVolume)World.AddToPrefab(World.NewObject("volume"), typeof(ValuableVolume));
            volume.VolumeType = type;
            return ((ValuableObject)spawnValuable.Invoke(director, new object[] { valuable, volume })).gameObject.name;
        }
        PrefabRef Present(string name) => NetworkPrefabs.PrefabRefs["Valuables/" + name];
        void Config<T>(string field, T value) => ((ConfigEntry<T>)AccessTools.Field(P("REPOPresents.ConfigValues"), field).GetValue(null)).Value = value;

        // ---- choosing what a volume spawns ----
        Check("an ordinary valuable spawns as itself", Spawn(vanilla[ValuableVolume.Type.Big], ValuableVolume.Type.Big) == "Valuable Test Big(Clone)");
        Config("PresentSpawnRate", 100);
        Check("a present stays at spawn rate 100", Spawn(Present("Valuable Present Small"), ValuableVolume.Type.Small) == "Valuable Present Small(Clone)");
        Config("PresentSpawnRate", 0);
        var rolled = Enumerable.Range(0, 30).Select(_ => Spawn(Present("Valuable Present Small"), ValuableVolume.Type.Small)).Distinct().ToList();
        Check("a present is swapped for one from the level's pool at spawn rate 0", rolled.Contains("Valuable Test Small(Clone)"), string.Join(", ", rolled));
        Config("EnableDebug", true);
        Check("debug mode turns a valuable into a present", Spawn(vanilla[ValuableVolume.Type.Medium], ValuableVolume.Type.Medium) == "Valuable Present Medium(Clone)");
        Config("EnableDebug", false);

        // ---- errors in the plugin's patch must not reach the coroutine that fills the level ----
        var log = new ErrorLog();
        BepInEx.Logging.Logger.Listeners.Add(log);
        void Breaks(string part, string configField)
        {
            var field = AccessTools.Field(P("REPOPresents.ConfigValues"), configField);
            var value = field.GetValue(null);
            field.SetValue(null, null); // the plugin reads this setting there, so its own code throws
            log.Errors.Clear();
            var spawned = new List<string>();
            Try($"{part} throwing does not stop the spawning", () => { for (int i = 0; i < 3; i++) spawned.Add(Spawn(vanilla[ValuableVolume.Type.Big], ValuableVolume.Type.Big)); });
            field.SetValue(null, value);
            Check($"{part} throwing leaves the game's own valuable", spawned.Count == 3 && spawned.All(n => n == "Valuable Test Big(Clone)"), string.Join(", ", spawned));
            Check($"{part} throwing is logged once, with where it happened", log.Errors.Count == 1 && log.Errors[0].Contains("NullReferenceException") && log.Errors[0].Contains("ValuableDirectorSpawnPatch") && log.Errors[0].Contains(part), string.Join(" || ", log.Errors));
        }
        Breaks("Prefix", "EnableDebug");
        Breaks("Postfix", "EnableDebugLogs");
        BepInEx.Logging.Logger.Listeners.Remove(log);
        Config("EnableDebug", true);
        Check("the patch works again once the cause is gone", Spawn(vanilla[ValuableVolume.Type.Medium], ValuableVolume.Type.Medium) == "Valuable Present Medium(Clone)");
        Config("EnableDebug", false);

        // ---- opening a present ----
        var opened = UnityEngine.Object.Instantiate(Present("Valuable Present Small").Prefab, Vector3.zero, Quaternion.identity);
        World.Spawned.Clear();
        UnityEngine.Object.Destroy(opened);
        Check("opening a present leaves a valuable of the same size", World.Spawned.Select(g => g.name).SequenceEqual(new[] { "Valuable Test Small(Clone)" }), string.Join(", ", World.Spawned.Select(g => g.name)));

        // ---- chance outcomes ----
        new Harmony("scenario").Patch(AccessTools.Method(typeof(PhysGrabObjectImpactDetector), "DestroyObject"), prefix: new HarmonyMethod(typeof(Scenario), nameof(OnDestroyObject)));
        var chance = UnityEngine.Object.Instantiate(Present("Valuable Present Big (Chance)").Prefab, Vector3.zero, Quaternion.identity);
        var network = AccessTools.Method(typeof(GameObject), "GetComponent", new Type[0], new[] { P("REPOPresents.ValuablePresentChanceNetwork") }).Invoke(chance, null);
        bool Roll(string outcome)
        {
            var entry = Activator.CreateInstance(P("REPOPresents.Chance.Impl." + outcome), true);
            return (bool)P("REPOPresents.Chance.IChanceEntry").GetMethod("Execute").Invoke(entry, new[] { null, network });
        }
        World.Spawned.Clear();
        Check("outcome: spawn random valuable", Roll("SpawnRandomValuable") && World.Spawned.Count == 1, string.Join(", ", World.Spawned.Select(g => g.name)));

        // The game never takes a broken valuable off its list, and in a real game the list has held an empty slot too.
        var worth = AccessTools.Field(typeof(ValuableObject), "dollarValueCurrent");
        ValuableObject Listed(bool broken = false)
        {
            var g = UnityEngine.Object.Instantiate(vanilla[ValuableVolume.Type.Big].Prefab, Vector3.zero, Quaternion.identity);
            var v = (ValuableObject)World.Get(g, typeof(ValuableObject));
            worth.SetValue(v, 1000f);
            if (broken) { World.Destroy(v); World.Destroy(g); }
            return v;
        }
        foreach (var (outcome, expectedWorth) in new[] { ("DecreaseAllValuableWorthTenPercent", 900f), ("IncreaseAllValuableWorthTenPercent", 1100f), ("IncreaseAllValuableWorthTwentyPercent", 1200f) })
        {
            ValuableObject first = Listed(), broken = Listed(broken: true), last = Listed();
            var list = director.valuableList = new List<ValuableObject> { first, null, broken, last };
            Try($"outcome: {outcome} gets past empty slots", () => Check($"outcome: {outcome} gets past empty slots", Roll(outcome)));
            Check($"outcome: {outcome} reaches every valuable left, and only those", (float)worth.GetValue(first) == expectedWorth && (float)worth.GetValue(last) == expectedWorth && (float)worth.GetValue(broken) == 1000f,
                $"{worth.GetValue(first)}, broken {worth.GetValue(broken)}, {worth.GetValue(last)}");
            Check($"outcome: {outcome} leaves the game's list alone", ReferenceEquals(director.valuableList, list) && list.Count == 4 && list[1] is null);
            director.valuableList = new List<ValuableObject> { null, Listed(broken: true) };
            Try($"outcome: {outcome} asks for another roll when nothing is left", () => Check($"outcome: {outcome} asks for another roll when nothing is left", !Roll(outcome)));
        }
        foreach (var outcome in new[] { "BreakRandomValuable", "IncreaseValuableWorth" })
        {
            director.valuableList = new List<ValuableObject> { null, Listed(broken: true), Listed() };
            Try($"outcome: {outcome} always picks a valuable that is left", () => Check($"outcome: {outcome} always picks a valuable that is left", Enumerable.Range(0, 20).All(_ => Roll(outcome))));
        }

        var enemies = EnemyDirector.instance = New<EnemyDirector>("Enemy Director");
        EnemySetup Enemy(string setupName, string enemyName)
        {
            var g = World.NewObject(setupName);
            ((EnemyParent)World.AddToPrefab(g, typeof(EnemyParent))).enemyName = enemyName;
            var setup = New<EnemySetup>(setupName);
            setup.spawnObjects = new List<PrefabRef> { InResources(g) };
            return setup;
        }
        enemies.enemiesDifficulty1 = new List<EnemySetup> { Enemy("Enemy - Duck", "Apex Predator") };
        enemies.enemiesDifficulty2 = new List<EnemySetup>();
        enemies.enemiesDifficulty3 = new List<EnemySetup> { Enemy("Enemy - Head", "Headman"), Enemy("Enemy - Robe", "Robe"), Enemy("Enemy - Hunter", "Huntsman"), Enemy("Enemy - Runner", "Reaper") };
        var find = AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "REPOPresentsFix").GetType("REPOPresentsFix.Legacy.REPOLib_Enemies").GetMethod("GetEnemyThatContainsName");
        string Found(string name) => ((EnemySetup)find.Invoke(null, new object[] { name }))?.name;
        Check("small enemies are found by setup name and by enemy name", Found("head") == "Enemy - Head" && Found("Robe") == "Enemy - Robe" && Found("Huntsman") == "Enemy - Hunter" && Found("Reaper") == "Enemy - Runner" && Found("nobody") == null);

        // ---- the test command ----
        PlayerAvatar.instance = New<PlayerAvatar>("Player");
        World.AddToPrefab(World.NewObject("Player object"), typeof(PlayerAvatar));
        PlayerAvatar.instance = (PlayerAvatar)World.AddToPrefab(World.NewObject("Player"), typeof(PlayerAvatar));
        ChatManager.instance = (ChatManager)Activator.CreateInstance(typeof(ChatManager), true);
        World.Spawned.Clear();
        int continuedOn = 0;
        BeforeDestroyObject = () => continuedOn = Thread.CurrentThread.ManagedThreadId;
        commands.Single(c => c.Name == "tce").Execute(false, new[] { "heal", "roller" });
        Check("test command spawns the chance present", World.Spawned.Select(g => g.name).SequenceEqual(new[] { "Valuable Present Big (Chance)(Clone)" }));
        for (int i = 0; i < 40 && continuedOn == 0; i++) { Thread.Sleep(50); pump.Run(); }
        Check("its delayed half runs on the main thread", continuedOn == mainThread, continuedOn);
    }

    sealed class ErrorLog : BepInEx.Logging.ILogListener
    {
        public readonly List<string> Errors = new List<string>();
        public void LogEvent(object sender, BepInEx.Logging.LogEventArgs e) { if (e.Level == BepInEx.Logging.LogLevel.Error) Errors.Add(e.Data.ToString()); }
        public void Dispose() { }
    }

    static Action BeforeDestroyObject;
    static bool OnDestroyObject() { BeforeDestroyObject?.Invoke(); return false; }

    sealed class Pump : SynchronizationContext
    {
        readonly Queue<(SendOrPostCallback, object)> posted = new Queue<(SendOrPostCallback, object)>();
        public override void Post(SendOrPostCallback callback, object state) { lock (posted) posted.Enqueue((callback, state)); }
        public void Run() { while (true) { (SendOrPostCallback c, object s) next; lock (posted) { if (posted.Count == 0) return; next = posted.Dequeue(); } next.c(next.s); } }
    }
}
