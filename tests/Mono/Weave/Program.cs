// weave <reference dir> <FakeUnity.dll> <out dir>: gives every member of the bodiless Unity and Photon reference assemblies a body.
using System;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

var resolver = new Overlay();
resolver.AddSearchDirectory(args[0]);
var read = new ReaderParameters { AssemblyResolver = resolver };
var fakes = ModuleDefinition.ReadModule(args[1], read);
var used = new System.Collections.Generic.HashSet<MethodDefinition>();
// Cecil 0.10.4 cannot create an assembly on .NET 8, so a renamed copy of the smallest one serves.
ModuleDefinition Blank(string name)
{
    var m = ModuleDefinition.ReadModule(Path.Combine(args[0], "UnityEngine.HotReloadModule.dll"), read);
    m.Assembly.Name.Name = name;
    m.Name = name + ".dll";
    resolver.Add(m.Assembly);
    return m;
}

var modules = Directory.GetFiles(args[0], "*.dll").Where(f => Path.GetFileName(f).StartsWith("UnityEngine") || Path.GetFileName(f).StartsWith("Photon")).ToDictionary(Path.GetFileNameWithoutExtension, f => ModuleDefinition.ReadModule(f, read));

// The game is built on a newer Unity than the reference assemblies: add empty versions of what it uses and they lack.
int addedCount = 0;
foreach (var file in new[] { "Assembly-CSharp.dll", "REPOLib.dll", "REPOPresents.dll" })
{
    var user = ModuleDefinition.ReadModule(Path.Combine(args[0], file), read);
    foreach (var a in user.AssemblyReferences.Where(a => a.Name.StartsWith("UnityEngine") && !modules.ContainsKey(a.Name)))
        modules[a.Name] = Blank(a.Name);
    foreach (var t in user.GetTypeReferences().Where(t => !t.IsNested && modules.ContainsKey(t.Scope.Name)))
    {
        var home = modules[t.Scope.Name];
        if (home.GetType(t.FullName) != null) continue;
        var added = new TypeDefinition(t.Namespace, t.Name, TypeAttributes.Public, home.ImportReference(t.IsValueType ? typeof(ValueType) : typeof(object)));
        added.BaseType.Scope = home.TypeSystem.CoreLibrary;
        for (int i = t.Name.Contains('`') ? int.Parse(t.Name.Split('`')[1]) : 0; i > 0; i--) added.GenericParameters.Add(new GenericParameter("T" + i, added));
        home.Types.Add(added);
        addedCount++;
    }
    foreach (var m in user.GetMemberReferences().OfType<MethodReference>().Where(m => !m.HasGenericParameters && !(m.DeclaringType is GenericInstanceType) && modules.ContainsKey(m.DeclaringType.Scope.Name)))
    {
        var home = modules[m.DeclaringType.Scope.Name];
        var owner = home.GetType(m.DeclaringType.FullName);
        if (owner == null || owner.Methods.Any(x => x.FullName == m.FullName) || m.Resolve() != null) continue;
        var added = new MethodDefinition(m.Name, MethodAttributes.Public | (m.HasThis ? 0 : MethodAttributes.Static) | (m.Name == ".ctor" ? MethodAttributes.SpecialName | MethodAttributes.RTSpecialName : 0), home.ImportReference(m.ReturnType));
        foreach (var p in m.Parameters) added.Parameters.Add(new ParameterDefinition(home.ImportReference(p.ParameterType)));
        owner.Methods.Add(added);
        addedCount++;
    }
}

foreach (var (name, module) in modules)
{
    foreach (var m in module.GetTypes().SelectMany(t => t.Methods).Where(m => !m.IsAbstract && !m.IsRuntime).ToList())
    {
        m.ImplAttributes = MethodImplAttributes.IL | MethodImplAttributes.Managed | MethodImplAttributes.NoInlining;
        m.IsPInvokeImpl = false;
        m.Body = new MethodBody(m) { InitLocals = true };
        var il = m.Body.GetILProcessor();

        var wanted = (m.HasThis ? new[] { m.DeclaringType.FullName } : Array.Empty<string>()).Concat(m.Parameters.Select(p => p.ParameterType.FullName));
        var fake = fakes.GetType("FakeUnity." + m.DeclaringType.FullName.Replace('.', '_'))?.Methods.SingleOrDefault(f =>
            f.Name == m.Name.TrimStart('.') && f.GenericParameters.Count == m.GenericParameters.Count && f.Parameters.Select(p => p.ParameterType.FullName).SequenceEqual(wanted));
        if (fake != null)
        {
            used.Add(fake);
            if (m.HasThis) il.Emit(OpCodes.Ldarg_0);
            foreach (var p in m.Parameters) il.Emit(OpCodes.Ldarg, p);
            var call = module.ImportReference(fake);
            if (m.HasGenericParameters)
            {
                var g = new GenericInstanceMethod(call);
                foreach (var p in m.GenericParameters) g.GenericArguments.Add(p);
                call = g;
            }
            il.Emit(OpCodes.Call, call);
        }
        else if (m.ReturnType.FullName != "System.Void")
        {
            if (m.ReturnType.IsByReference) { il.Emit(OpCodes.Ldnull); il.Emit(OpCodes.Throw); continue; }
            var v = new VariableDefinition(m.ReturnType);
            m.Body.Variables.Add(v);
            il.Emit(OpCodes.Ldloc, v);
        }
        il.Emit(OpCodes.Ret);
    }
    module.Write(Path.Combine(args[2], name + ".dll"));
}
var unused = fakes.Types.Where(t => t.Name.StartsWith("UnityEngine_")).SelectMany(t => t.Methods).Except(used).ToList();
Console.WriteLine($"members added: {addedCount}, fakes used: {used.Count}" + string.Concat(unused.Select(m => "\nUNUSED " + m.FullName)));
return unused.Count;

class Overlay : DefaultAssemblyResolver { public void Add(AssemblyDefinition a) => RegisterAssembly(a); }
