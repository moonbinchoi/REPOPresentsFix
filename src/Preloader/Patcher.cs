using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Logging;
using HarmonyLib;
using Mono.Cecil;

namespace REPOPresentsFix.Preloader
{
    /// <summary>
    /// BepInEx 5 lets preloader patchers edit game assemblies only, and REPOPresents is a plugin. So this rewrites it in
    /// memory and has the chainloader load that copy where it would have loaded the file. Nothing on disk changes.
    /// </summary>
    public static class Patcher
    {
        const string PluginName = "REPOPresents";

        static readonly ManualLogSource Log = BepInEx.Logging.Logger.CreateLogSource("REPOPresentsFix");
        static readonly Dictionary<string, byte[]> RewrittenByPath = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        static readonly string StandInPath = Path.Combine(Path.GetDirectoryName(typeof(Patcher).Assembly.Location), Rewriter.StandInAssemblyName + ".dll");

        // The BepInEx patcher contract needs these two; no game assembly is patched.
        public static IEnumerable<string> TargetDLLs => new string[0];
        public static void Patch(AssemblyDefinition assembly) { }

        /// <summary>Called by BepInEx once the game assemblies are loaded, before any plugin is.</summary>
        public static void Finish()
        {
            // Two patchers taking over the same chainloader call would leave the plugin unpatched. BepInEx loads every patcher before it calls any.
            if (AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == "REPOPresentsCompat.Preloader"))
            {
                Log.LogWarning("REPOPresentsCompat, the old name of this mod, is installed too, so it does the patching. Remove it to use REPOPresentsFix.");
                return;
            }
            try
            {
                foreach (var path in Directory.GetFiles(Paths.PluginPath, PluginName + ".dll", SearchOption.AllDirectories))
                    Rewrite(Path.GetFullPath(path));
                if (RewrittenByPath.Count > 0)
                    new Harmony("REPOPresentsFix").Patch(AccessTools.Method(typeof(Chainloader), nameof(Chainloader.Start)),
                        transpiler: new HarmonyMethod(typeof(Patcher), nameof(LoadPluginsThroughPatcher)));
            }
            catch (Exception e)
            {
                Log.LogError($"{PluginName} was not patched and will load as it is.\n{e}");
            }
        }

        static void Rewrite(string path)
        {
            using (var resolver = new Resolver(Path.GetDirectoryName(path)))
            using (var plugin = ModuleDefinition.ReadModule(path, new ReaderParameters { AssemblyResolver = resolver }))
            using (var standIns = ModuleDefinition.ReadModule(StandInPath, new ReaderParameters { AssemblyResolver = resolver }))
            {
                resolver.Add(standIns.Assembly);
                var result = Rewriter.Rewrite(plugin, standIns, resolver);
                foreach (var change in result.Changes) Log.LogDebug(change);

                var version = plugin.Assembly.Name.Version;
                if (result.Before.Count == 0)
                    Log.LogInfo($"{PluginName} {version} already works with this REPOLib and game; nothing to fix.");
                else if (result.After.Count > 0)
                    Log.LogError($"Cannot make {PluginName} {version} work with this REPOLib and game, so it will load as it is. Still broken:\n  " + string.Join("\n  ", result.After));
                else
                {
                    RewrittenByPath[path] = result.Bytes;
                    Log.LogInfo($"{PluginName} {version}: fixed {result.Before.Count} incompatibilities.");
                }
            }
        }

        static IEnumerable<CodeInstruction> LoadPluginsThroughPatcher(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var loadFile = AccessTools.Method(typeof(Assembly), nameof(Assembly.LoadFile), new[] { typeof(string) });
            // Single: with none or several, this is not a chainloader this patcher knows, and Finish reports it.
            code.Single(i => i.Calls(loadFile)).operand = AccessTools.Method(typeof(Patcher), nameof(LoadPlugin));
            return code;
        }

        static Assembly LoadPlugin(string path)
        {
            if (!RewrittenByPath.TryGetValue(Path.GetFullPath(path), out var bytes)) return Assembly.LoadFile(path);
            Assembly.LoadFile(StandInPath); // BepInEx resolves references by name among the loaded assemblies first
            return Assembly.Load(bytes);
        }

        /// <summary>Looks where the plugin will find its references at run time: its own folder, BepInEx, the game, other plugins.</summary>
        sealed class Resolver : DefaultAssemblyResolver
        {
            readonly ILookup<string, string> plugins = Directory.GetFiles(Paths.PluginPath, "*.dll", SearchOption.AllDirectories)
                .ToLookup(Path.GetFileNameWithoutExtension, StringComparer.OrdinalIgnoreCase);

            public Resolver(string pluginFolder)
            {
                foreach (var folder in GetSearchDirectories()) RemoveSearchDirectory(folder);
                foreach (var folder in new[] { pluginFolder, Paths.BepInExAssemblyDirectory, Paths.ManagedPath }) AddSearchDirectory(folder);
            }

            public void Add(AssemblyDefinition assembly) => RegisterAssembly(assembly);

            public override AssemblyDefinition Resolve(AssemblyNameReference name)
            {
                try { return base.Resolve(name); }
                catch (AssemblyResolutionException) when (plugins.Contains(name.Name))
                {
                    var assembly = AssemblyDefinition.ReadAssembly(plugins[name.Name].First(), new ReaderParameters { AssemblyResolver = this });
                    RegisterAssembly(assembly);
                    return assembly;
                }
            }
        }
    }
}
