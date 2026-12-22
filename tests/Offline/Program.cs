// offline <REPOPresents.dll> <REPOPresentsFix.dll> <REPOPresentsFix.Preloader.dll> <reference dir> <patched copy to write>
// Checks the rewrite and that the shipped DLLs hold nothing of REPOPresents. Exit code 1 on any failure.
using System;
using System.IO;
using System.Linq;
using Mono.Cecil;
using REPOPresentsFix.Preloader;

int failures = 0;
void Check(string what, bool ok, string detail = "") { Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what} {detail}"); if (!ok) failures++; }

using var resolver = new Overlay();
resolver.AddSearchDirectory(args[3]);
var read = new ReaderParameters { AssemblyResolver = resolver };
using var plugin = ModuleDefinition.ReadModule(args[0], read);
using var standIns = ModuleDefinition.ReadModule(args[1], read);
using var preloader = ModuleDefinition.ReadModule(args[2], read);
resolver.Add(standIns.Assembly);

// ---- shipped DLLs vs the original, before the rewrite edits the module ----
static string Shape(MethodDefinition m) => string.Join(" ", m.Body.Instructions.Where(i => i.OpCode.Code != Mono.Cecil.Cil.Code.Nop)
    .Select(i => i.OpCode.Name.Replace(".s", "") + (i.Operand is MemberReference r ? ":" + r.Name : "")));
// Not the attributes every C# compiler embeds in its output.
static bool Written(TypeDefinition t) { while (t.IsNested) t = t.DeclaringType; return !t.Namespace.StartsWith("System.") && !t.Namespace.StartsWith("Microsoft."); }
var methods = plugin.GetTypes().Where(Written).SelectMany(t => t.Methods).Where(m => m.HasBody).ToList();
var shapes = methods.Where(m => m.Body.Instructions.Count(i => i.OpCode.Code != Mono.Cecil.Cil.Code.Nop) >= 6).ToLookup(Shape);
var strings = methods.SelectMany(m => m.Body.Instructions).Select(i => i.Operand).OfType<string>().Where(s => s.Length >= 6 && s != "REPOPresents").ToHashSet();
var names = plugin.GetTypes().Where(t => t.Namespace.StartsWith("REPOPresents")).Select(t => t.FullName).ToHashSet();
foreach (var shipped in new[] { standIns, preloader })
{
    var own = shipped.GetTypes().Where(Written).SelectMany(t => t.Methods).Where(m => m.HasBody).ToList();
    var copied = own.Where(m => shapes.Contains(Shape(m))).Select(m => $"{m.FullName} == {shapes[Shape(m)].First().FullName}").ToList();
    var literals = own.SelectMany(m => m.Body.Instructions).Select(i => i.Operand).OfType<string>().Where(strings.Contains).ToList();
    Check($"{shipped.Name}: no reference to REPOPresents", shipped.AssemblyReferences.All(a => a.Name != "REPOPresents"));
    Check($"{shipped.Name}: no type of REPOPresents", !shipped.GetTypes().Any(t => names.Contains(t.FullName)));
    Check($"{shipped.Name}: none of {own.Count} method bodies matches one of REPOPresents' {methods.Count}", copied.Count == 0, string.Join("; ", copied));
    Check($"{shipped.Name}: no string literal of REPOPresents", literals.Count == 0, string.Join("; ", literals));
}

// ---- the rewrite ----
var untouched = methods.ToDictionary(m => m.FullName, Shape);
var result = Rewriter.Rewrite(plugin, standIns, resolver);
Console.WriteLine($"-- before: {result.Before.Count}"); result.Before.ForEach(x => Console.WriteLine("   " + x));
Console.WriteLine($"-- changes: {result.Changes.Count}"); result.Changes.ForEach(x => Console.WriteLine("   " + x));
Check("21 incompatibilities found", result.Before.Count == 21, result.Before.Count.ToString());
Check("none left", result.After.Count == 0, string.Join("; ", result.After));
File.WriteAllBytes(args[4], result.Bytes);

using var patched = ModuleDefinition.ReadModule(new MemoryStream(result.Bytes), read);
var after = patched.GetTypes().Where(Written).SelectMany(t => t.Methods).Where(m => m.HasBody).ToDictionary(m => m.FullName, Shape);
Check("no method added or removed", after.Keys.ToHashSet().SetEquals(untouched.Keys));
var edited = untouched.Keys.Where(m => result.Changes.Any(c => c.StartsWith(m + ": ") || c.EndsWith(" registered from " + m))).ToHashSet();
Check($"the other {untouched.Count - edited.Count} of {untouched.Count} methods are as they were", untouched.All(kv => edited.Contains(kv.Key) || after[kv.Key] == kv.Value));
Check("rewriting the result again finds nothing to do", Rewriter.Rewrite(patched, standIns, resolver).Before.Count == 0);
return failures == 0 ? 0 : 1;

class Overlay : DefaultAssemblyResolver { public void Add(AssemblyDefinition a) => RegisterAssembly(a); }
