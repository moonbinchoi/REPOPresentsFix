// Plays the part of Unity and Doorstop: starts the real BepInEx preloader on a profile, then lets a "game" type load.
using System;
using System.IO;
using System.Reflection;

static class Host
{
    static int Main(string[] args)
    {
        var root = Path.GetFullPath(args[0]);
        var managed = Path.Combine(root, "REPO_Data", "Managed");
        Environment.SetEnvironmentVariable("DOORSTOP_INVOKE_DLL_PATH", Path.Combine(root, "BepInEx/core/BepInEx.Preloader.dll"));
        Environment.SetEnvironmentVariable("DOORSTOP_MANAGED_FOLDER_DIR", managed);
        Environment.SetEnvironmentVariable("DOORSTOP_PROCESS_PATH", Path.Combine(root, "REPO.exe"));
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
        {
            var name = new AssemblyName(e.Name).Name;
            foreach (var loaded in AppDomain.CurrentDomain.GetAssemblies()) if (loaded.GetName().Name == name) return loaded;
            foreach (var dir in new[] { managed, Path.Combine(root, "BepInEx/core") })
                if (File.Exists(Path.Combine(dir, name + ".dll"))) return Assembly.LoadFile(Path.Combine(dir, name + ".dll"));
            return null;
        };
        var preloader = Assembly.LoadFile(Path.Combine(root, "BepInEx/core/BepInEx.Preloader.dll"));
        preloader.GetType("Doorstop.Entrypoint").GetMethod("Start").Invoke(null, null);
        var scenario = Assembly.LoadFile(Path.Combine(managed, "Scenario.dll")).GetType("Scenario");
        return (int)scenario.GetMethod("Run").Invoke(null, new object[] { args[1] });
    }
}
