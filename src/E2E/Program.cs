using System;
using System.IO;
using System.Linq;
using BepInEx;
using BepInEx.Logging;
using Mono.Cecil;
using Mono.Cecil.Cil;

// 1) The chainloader transpiler expects exactly one Assembly.LoadFile(string) call in Chainloader.Start.
var bep = AssemblyDefinition.ReadAssembly("/home/user/bep/BepInEx.dll");
var start = bep.MainModule.GetType("BepInEx.Bootstrap.Chainloader").Methods.Single(m => m.Name == "Start");
int loadFiles = start.Body.Instructions.Count(i => i.OpCode == OpCodes.Call && i.Operand is MethodReference r && r.Name == "LoadFile" && r.DeclaringType.FullName == "System.Reflection.Assembly" && r.Parameters.Count == 1);
Console.WriteLine($"Chainloader.Start LoadFile(string) calls: {loadFiles}");

// 2) Run the real patcher entry point against a fake r2modman profile.
var root = args[0];
typeof(Paths).GetMethod("SetExecutablePath", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
    .Invoke(null, new object[] { Path.Combine(root, "REPO.exe"), Path.Combine(root, "BepInEx"), Path.Combine(root, "REPO_Data", "Managed"), null });
Logger.Listeners.Add(new Echo());
var pending = REPOPresentsCompat.Preloader.Patcher.Prepare();
Console.WriteLine($"Prepared: {pending.Count}");
REPOPresentsCompat.Preloader.Patcher.Activate(pending); // in game Finish() hooks the chainloader first; HarmonyX cannot run on this .NET 8 test host
var target = Directory.GetFiles(Paths.PluginPath, "REPOPresents.dll", SearchOption.AllDirectories).Single();
var asm = REPOPresentsCompat.Preloader.Patcher.LoadPluginAssembly(target);
Console.WriteLine($"Chainloader would get: {asm.FullName}, in-memory={string.IsNullOrEmpty(asm.Location)}");
Console.WriteLine("Marker: " + string.Join(",", asm.GetCustomAttributesData().Where(a => a.AttributeType.Name == "AssemblyMetadataAttribute").Select(a => a.ConstructorArguments[0].Value + "=" + a.ConstructorArguments[1].Value)));
Console.WriteLine("Original file unchanged: " + (File.ReadAllBytes(target).SequenceEqual(File.ReadAllBytes("/home/user/in/REPOPresents.dll"))));

class Echo : ILogListener
{
    public void LogEvent(object sender, LogEventArgs e) => Console.WriteLine($"[{e.Level}:{e.Source.SourceName}] {e.Data}");
    public void Dispose() { }
}
