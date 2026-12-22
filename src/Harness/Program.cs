using System;
using System.IO;
using System.Linq;
using Mono.Cecil;
using REPOPresentsCompat.Preloader;

// harness publicize <in> <out>         : publicized copy for compiling the compat assembly against
// harness rewrite <in> <out> <dir>...  : run the preloader's rewrite offline and report
var res = new DefaultAssemblyResolver();
foreach (var d in args.Skip(3)) res.AddSearchDirectory(d);
res.AddSearchDirectory(Path.GetDirectoryName(Path.GetFullPath(args[1])));
var module = ModuleDefinition.ReadModule(args[1], new ReaderParameters { AssemblyResolver = res, InMemory = true });
if (args[0] == "publicize")
{
    Rewriter.Publicize(module);
    module.Write(args[2]);
    return 0;
}
var r = Rewriter.Rewrite(module, new Version(1, 0, 0, 0), res);
Console.WriteLine($"Outcome: {r.Outcome}");
Console.WriteLine($"-- problems before ({r.Before.Count})"); r.Before.ForEach(x => Console.WriteLine("  " + x));
Console.WriteLine($"-- changes ({r.Changes.Count})"); r.Changes.ForEach(x => Console.WriteLine("  " + x));
Console.WriteLine($"-- problems after ({r.After.Count})"); r.After.ForEach(x => Console.WriteLine("  " + x));
if (r.Bytes != null) File.WriteAllBytes(args[2], r.Bytes);
return r.Outcome == RewriteOutcome.Patched ? 0 : 1;
