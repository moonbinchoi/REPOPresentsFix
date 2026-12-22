using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Logging;
using HarmonyLib;
using Mono.Cecil;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("E2E")]

namespace REPOPresentsCompat.Preloader
{
    /// <summary>
    /// BepInEx 5 preloader patcher. BepInEx 5 only patches assemblies in the game's Managed folder, so REPOPresents
    /// (a plugin) is rewritten in memory here and handed to the chainloader in place of the file on disk.
    /// Nothing on disk is modified.
    /// </summary>
    public static class Patcher
    {
        const string TargetFileName = "REPOPresents.dll";
        const string TargetAssemblyName = "REPOPresents";

        static readonly ManualLogSource Log = BepInEx.Logging.Logger.CreateLogSource("REPOPresentsCompat");
        static readonly Dictionary<string, Assembly> PatchedByPath = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);

        // Required by the BepInEx patcher contract. No game assembly is targeted.
        public static IEnumerable<string> TargetDLLs { get; } = Array.Empty<string>();
        public static void Patch(AssemblyDefinition assembly) { }

        // Runs after BepInEx has loaded the game assemblies and before the chainloader starts.
        public static void Finish()
        {
            try
            {
                var pending = Prepare();
                if (pending.Count == 0) return;
                // Hook first: if the chainloader cannot be redirected, nothing is loaded, so the original plugin
                // loads alone instead of two copies of REPOPresents ending up in the domain.
                HookChainloader();
                Activate(pending);
            }
            catch (Exception e)
            {
                Log.LogError("REPOPresents was not patched; the original will load as before.\n" + e);
            }
        }

        /// <summary>Rewrites every REPOPresents.dll under plugins in memory. Nothing is loaded yet.</summary>
        internal static Dictionary<string, byte[]> Prepare()
        {
            var pending = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            if (!File.Exists(CompatPath))
            {
                Log.LogError($"{Rewriter.CompatAssemblyName}.dll is missing next to the patcher; REPOPresents will not be patched.");
                return pending;
            }
            var compatVersion = AssemblyName.GetAssemblyName(CompatPath).Version;
            foreach (var path in FindTargets())
            {
                var bytes = TryPatch(path, CompatPath, compatVersion);
                if (bytes != null) pending[path] = bytes;
            }
            return pending;
        }

        internal static void Activate(Dictionary<string, byte[]> pending)
        {
            foreach (var kv in pending) PatchedByPath[kv.Key] = Assembly.Load(kv.Value);
            Assembly.LoadFile(CompatPath); // so BepInEx's resolver finds it among loaded assemblies
        }

        static string CompatPath => Path.Combine(Path.GetDirectoryName(typeof(Patcher).Assembly.Location), Rewriter.CompatAssemblyName + ".dll");

        static IEnumerable<string> FindTargets() =>
            Directory.GetFiles(Paths.PluginPath, TargetFileName, SearchOption.AllDirectories).Select(Path.GetFullPath);

        static byte[] TryPatch(string path, string compatPath, Version compatVersion)
        {
            using (var resolver = new PluginAwareResolver(Path.GetDirectoryName(path), Path.GetDirectoryName(compatPath)))
            using (var assembly = AssemblyDefinition.ReadAssembly(path, new ReaderParameters { AssemblyResolver = resolver, InMemory = true }))
            {
                if (assembly.Name.Name != TargetAssemblyName) return null;
                var result = Rewriter.Rewrite(assembly.MainModule, compatVersion, resolver);
                switch (result.Outcome)
                {
                    case RewriteOutcome.AlreadyPatched:
                    case RewriteOutcome.NotNeeded:
                        Log.LogInfo($"{path}: works with the installed REPOLib and game as is; leaving it untouched.");
                        return null;
                    case RewriteOutcome.Unsupported:
                        Log.LogError($"{path}: this REPOPresents version ({assembly.Name.Version}) is not one REPOPresentsCompat knows how to fix. Left untouched.\n  " + string.Join("\n  ", result.After));
                        return null;
                    case RewriteOutcome.Failed:
                        Log.LogError($"{path}: rewrite did not verify against the installed REPOLib and game; loading the original instead.\n  " + string.Join("\n  ", result.After));
                        return null;
                }

                Log.LogInfo($"{path}: fixed {result.Before.Count} incompatibilities with REPOLib 4.x / the current game.");
                foreach (var c in result.Changes) Log.LogDebug("  " + c);
                return result.Bytes;
            }
        }

        // ---------- chainloader hand-off ----------

        static void HookChainloader()
        {
            LoadFile = typeof(Assembly).GetMethod(nameof(Assembly.LoadFile), new[] { typeof(string) });
            LoadPlugin = typeof(Patcher).GetMethod(nameof(LoadPluginAssembly));
            var start = AccessTools.Method(typeof(Chainloader), nameof(Chainloader.Start));
            new Harmony("REPOPresentsCompat.Preloader").Patch(start, transpiler: new HarmonyMethod(typeof(Patcher), nameof(StartTranspiler)));
        }

        static MethodInfo LoadFile, LoadPlugin;

        static IEnumerable<CodeInstruction> StartTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            int replaced = 0;
            foreach (var ins in instructions)
            {
                if (ins.opcode == OpCodes.Call && ins.operand is MethodInfo m && m == LoadFile) { ins.operand = LoadPlugin; replaced++; }
                yield return ins;
            }
            if (replaced != 1)
                throw new InvalidOperationException($"Expected one plugin Assembly.LoadFile call in Chainloader.Start, found {replaced}; this BepInEx version is not supported.");
        }

        /// <summary>Called by the chainloader in place of Assembly.LoadFile for every plugin DLL.</summary>
        public static Assembly LoadPluginAssembly(string path) =>
            PatchedByPath.TryGetValue(Path.GetFullPath(path), out var patched) ? patched : Assembly.LoadFile(path);

        // ---------- resolution ----------

        /// <summary>Resolves from the plugin's own folder, the patcher folder, BepInEx core, Managed, then anywhere under plugins.</summary>
        sealed class PluginAwareResolver : DefaultAssemblyResolver
        {
            Dictionary<string, string> pluginDlls;

            public PluginAwareResolver(params string[] firstDirs)
            {
                foreach (var d in GetSearchDirectories()) RemoveSearchDirectory(d);
                foreach (var d in firstDirs.Concat(new[] { Paths.BepInExAssemblyDirectory, Paths.ManagedPath })) AddSearchDirectory(d);
            }

            public override AssemblyDefinition Resolve(AssemblyNameReference name)
            {
                try { return base.Resolve(name); }
                catch (AssemblyResolutionException)
                {
                    if (pluginDlls == null)
                    {
                        pluginDlls = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var f in Directory.GetFiles(Paths.PluginPath, "*.dll", SearchOption.AllDirectories))
                        {
                            var key = Path.GetFileNameWithoutExtension(f);
                            if (!pluginDlls.ContainsKey(key)) pluginDlls[key] = f;
                        }
                    }
                    if (pluginDlls.TryGetValue(name.Name, out var file))
                    {
                        var def = AssemblyDefinition.ReadAssembly(file, new ReaderParameters { AssemblyResolver = this });
                        RegisterAssembly(def);
                        return def;
                    }
                    throw;
                }
            }
        }
    }
}
