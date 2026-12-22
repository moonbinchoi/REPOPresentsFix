using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace REPOPresentsCompat.Preloader
{
    public enum RewriteOutcome { AlreadyPatched, NotNeeded, Unsupported, Patched, Failed }

    public sealed class RewriteResult
    {
        public RewriteOutcome Outcome;
        public readonly List<string> Before = new List<string>();
        public readonly List<string> Changes = new List<string>();
        public readonly List<string> After = new List<string>();
        public byte[] Bytes;
    }

    /// <summary>
    /// Rewrites REPOPresents 1.x so it runs against REPOLib 4.x and the R.E.P.O. 0.5 game API.
    /// Pure Cecil: no BepInEx or Unity types, so it also runs in the offline test harness.
    /// </summary>
    public static class Rewriter
    {
        public const string MarkerKey = "REPOPresentsCompat.Patched";
        public const string CompatAssemblyName = "REPOPresentsCompat";
        const string HooksType = "REPOPresentsCompat.Hooks";
        static readonly string[] CheckedScopes = { "REPOLib", "Assembly-CSharp", CompatAssemblyName };
        static readonly string[] CompatScopes = { "REPOLib", "Assembly-CSharp", "REPOPresents" };

        // Methods whose logic depends on the GameObject-based valuable API that REPOLib 3+/game 0.3+ replaced
        // with PrefabRef. Their bodies are replaced by a call to a hand-ported implementation in REPOPresentsCompat.Hooks.
        sealed class Redirect
        {
            public string Type, Method, Hook; public bool PassLogger;
            public Redirect(string type, string method, string hook, bool passLogger = false) { Type = type; Method = method; Hook = hook; PassLogger = passLogger; }
        }

        static readonly Redirect[] Redirects =
        {
            new Redirect("REPOPresents.Plugin", "Awake", "Plugin_Awake", passLogger: true),
            new Redirect("REPOPresents.ValuableUtil", "GetValuablesByVolumeType", "ValuableUtil_GetValuablesByVolumeType"),
            new Redirect("REPOPresents.ValuablePresent", "Awake", "ValuablePresent_Awake"),
            new Redirect("REPOPresents.ValuablePresent", "FindReplacement", "ValuablePresent_FindReplacement"),
            new Redirect("REPOPresents.ValuablePresent", "OnDestroy", "ValuablePresent_OnDestroy"),
            new Redirect("REPOPresents.Chance.Impl.SpawnRandomValuable", "REPOPresents.Chance.IChanceEntry.Execute", "SpawnRandomValuable_Execute"),
            new Redirect("REPOPresents.Chance.Impl.SpawnMiniEnemy", "REPOPresents.Chance.IChanceEntry.Execute", "SpawnMiniEnemy_Execute"),
            new Redirect("REPOPresents.Chance.TestCommand", "Execute", "TestCommand_Execute"),
        };

        public static RewriteResult Rewrite(ModuleDefinition module, Version compatVersion, IAssemblyResolver resolver)
        {
            var result = new RewriteResult();
            if (module.Assembly.CustomAttributes.Any(IsMarker)) { result.Outcome = RewriteOutcome.AlreadyPatched; return result; }

            result.Before.AddRange(FindProblems(module));
            if (result.Before.Count == 0) { result.Outcome = RewriteOutcome.NotNeeded; return result; }

            var targets = new List<(Redirect r, MethodDefinition m)>();
            foreach (var r in Redirects)
            {
                var m = module.GetType(r.Type)?.Methods.SingleOrDefault(x => x.Name == r.Method && x.HasBody);
                if (m == null) { result.After.Add($"Expected method not found: {r.Type}::{r.Method}"); result.Outcome = RewriteOutcome.Unsupported; return result; }
                targets.Add((r, m));
            }

            Publicize(module);
            result.Changes.Add("Made REPOPresents members public so the compat implementation can reach them (instance fields keep their Unity serialization status).");

            var compatRef = new AssemblyNameReference(CompatAssemblyName, compatVersion);
            module.AssemblyReferences.Add(compatRef);
            var hooks = new TypeReference("REPOPresentsCompat", "Hooks", module, compatRef);
            foreach (var (r, m) in targets)
            {
                RedirectBody(module, m, hooks, r);
                result.Changes.Add($"{r.Type}::{r.Method} -> {HooksType}::{r.Hook}");
            }

            result.Changes.AddRange(RemoveDeadAttributes(module));
            result.Changes.AddRange(FixTrailingOptionalArguments(module));
            AddMarker(module, compatVersion);

            // Verify on a fresh read: an in-memory module still lists the member references it no longer uses.
            using (var ms = new MemoryStream())
            {
                module.Write(ms);
                result.Bytes = ms.ToArray();
            }
            using (var fresh = AssemblyDefinition.ReadAssembly(new MemoryStream(result.Bytes), new ReaderParameters { AssemblyResolver = resolver }))
            {
                result.After.AddRange(FindProblems(fresh.MainModule));
                // The compat assembly was compiled against REPOLib 4 / the current game / publicized REPOPresents:
                // check it against what is actually installed, with "REPOPresents" meaning the rewritten assembly.
                var overlay = new OverlayResolver(resolver, fresh);
                var compatPath = SafeResolveAssembly(resolver, compatRef)?.MainModule.FileName;
                if (compatPath == null) result.After.Add($"{CompatAssemblyName}.dll not found next to the patcher");
                else using (var compat = ModuleDefinition.ReadModule(compatPath, new ReaderParameters { AssemblyResolver = overlay }))
                    result.After.AddRange(FindProblems(compat, CompatScopes).Select(x => "compat: " + x));
            }
            result.Outcome = result.After.Count == 0 ? RewriteOutcome.Patched : RewriteOutcome.Failed;
            return result;
        }

        // ---------- verification ----------

        /// <summary>Every reference into REPOLib / the game / the compat assembly that is missing, points at a
        /// REPOLib stub marked [Obsolete], or is a Harmony patch whose target method no longer exists.</summary>
        public static List<string> FindProblems(ModuleDefinition module) => FindProblems(module, CheckedScopes);

        public static List<string> FindProblems(ModuleDefinition module, string[] scopes)
        {
            var problems = new List<string>();
            foreach (var t in module.GetTypeReferences())
                if (InScope(t, scopes) && SafeResolve(t) == null) problems.Add($"missing type {t.FullName}");

            foreach (var mr in module.GetMemberReferences())
            {
                if (!InScope(mr.DeclaringType, scopes)) continue;
                IMemberDefinition def = mr is MethodReference m ? SafeResolve(m) : mr is FieldReference f ? (IMemberDefinition)SafeResolve(f) : null;
                if (def == null) { problems.Add($"missing member {mr.FullName}"); continue; }
                if (Scope(mr.DeclaringType) == "REPOLib" && def is ICustomAttributeProvider cap && cap.CustomAttributes.Any(a => a.AttributeType.Name == "ObsoleteAttribute")
                    && IsUsedInBody(module, mr))
                    problems.Add($"uses removed REPOLib API (now an [Obsolete] stub that returns nothing) {mr.FullName}");
            }

            foreach (var t in module.GetTypes())
                foreach (var a in HarmonyPatchAttributes(t))
                {
                    if (MissingHarmonyTarget(a, out var desc)) { problems.Add($"Harmony patch {t.FullName} targets missing method {desc}"); continue; }
                    problems.AddRange(HarmonyParameterMismatches(t, a));
                }
            return problems;
        }

        static bool IsUsedInBody(ModuleDefinition module, MemberReference mr) =>
            module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody)
                  .Any(m => m.Body.Instructions.Any(i => i.Operand is MemberReference o && o.FullName == mr.FullName));

        static IEnumerable<CustomAttribute> HarmonyPatchAttributes(ICustomAttributeProvider p) =>
            p.CustomAttributes.Where(a => a.AttributeType.FullName == "HarmonyLib.HarmonyPatch");

        static bool MissingHarmonyTarget(CustomAttribute a, out string desc)
        {
            desc = null;
            var args = a.ConstructorArguments;
            if (args.Count < 2 || !(args[0].Value is TypeReference tr) || !(args[1].Value is string name)) return false;
            var td = SafeResolve(tr);
            desc = $"{tr.FullName}::{name}";
            return td == null || !td.Methods.Any(x => x.Name == name);
        }

        // Harmony injects prefix/postfix arguments by the target's parameter names; a renamed parameter breaks PatchAll.
        static IEnumerable<string> HarmonyParameterMismatches(TypeDefinition patchType, CustomAttribute a)
        {
            var args = a.ConstructorArguments;
            if (args.Count < 2 || !(args[0].Value is TypeReference tr) || !(args[1].Value is string name)) yield break;
            var targets = SafeResolve(tr)?.Methods.Where(x => x.Name == name).ToList();
            if (targets == null || targets.Count != 1) yield break;
            var targetParams = new HashSet<string>(targets[0].Parameters.Select(p => p.Name));
            foreach (var m in patchType.Methods.Where(x => x.Name == "Prefix" || x.Name == "Postfix" || x.Name == "Finalizer"))
                foreach (var p in m.Parameters.Where(p => !p.Name.StartsWith("__") && !targetParams.Contains(p.Name)))
                    yield return $"Harmony {patchType.FullName}.{m.Name} expects parameter '{p.Name}' that {tr.FullName}::{name} no longer has";
        }

        static string Scope(TypeReference t)
        {
            var e = t.GetElementType();
            while (e.IsNested) e = e.DeclaringType;
            return e.Scope?.Name;
        }

        static bool InScope(TypeReference t) => InScope(t, CheckedScopes);

        static bool InScope(TypeReference t, string[] scopes)
        {
            var s = Scope(t) ?? "";
            return scopes.Any(x => s == x || s == x + ".dll");
        }

        static TypeDefinition SafeResolve(TypeReference t) { try { return t.Resolve(); } catch (AssemblyResolutionException) { return null; } }
        static MethodDefinition SafeResolve(MethodReference m) { try { return m.Resolve(); } catch (AssemblyResolutionException) { return null; } }
        static FieldDefinition SafeResolve(FieldReference f) { try { return f.Resolve(); } catch (AssemblyResolutionException) { return null; } }

        static AssemblyDefinition SafeResolveAssembly(IAssemblyResolver r, AssemblyNameReference n)
        {
            try { return r.Resolve(n); } catch (AssemblyResolutionException) { return null; }
        }

        sealed class OverlayResolver : IAssemblyResolver
        {
            readonly IAssemblyResolver inner; readonly AssemblyDefinition overlay;
            public OverlayResolver(IAssemblyResolver inner, AssemblyDefinition overlay) { this.inner = inner; this.overlay = overlay; }
            public AssemblyDefinition Resolve(AssemblyNameReference name) => name.Name == overlay.Name.Name ? overlay : inner.Resolve(name);
            public AssemblyDefinition Resolve(AssemblyNameReference name, ReaderParameters parameters) => name.Name == overlay.Name.Name ? overlay : inner.Resolve(name, parameters);
            public void Dispose() { }
        }

        // ---------- publicize ----------

        public static void Publicize(ModuleDefinition module)
        {
            foreach (var t in module.GetTypes())
            {
                if (t.Name == "<Module>") continue;
                if (t.IsNested) { if (!t.IsNestedPublic) t.IsNestedPublic = true; }
                else if (!t.IsPublic) t.IsPublic = true;

                foreach (var m in t.Methods)
                    if (!m.IsPublic) m.IsPublic = true;

                foreach (var f in t.Fields)
                {
                    if (f.IsPublic) continue;
                    // Unity serializes public instance fields; a private one is only serialized with [SerializeField].
                    if (!f.IsStatic && !f.CustomAttributes.Any(a => a.AttributeType.Name == "SerializeField")) f.IsNotSerialized = true;
                    f.IsPublic = true;
                }
            }
        }

        // ---------- redirects ----------

        static void RedirectBody(ModuleDefinition module, MethodDefinition target, TypeReference hooks, Redirect r)
        {
            var hook = new MethodReference(r.Hook, target.ReturnType, hooks) { HasThis = false };
            if (target.HasThis) hook.Parameters.Add(new ParameterDefinition(target.DeclaringType));
            foreach (var p in target.Parameters) hook.Parameters.Add(new ParameterDefinition(p.ParameterType));

            MethodReference getLogger = null;
            if (r.PassLogger)
            {
                // BaseUnityPlugin.Logger is protected, so the stub (inside Plugin) reads it and hands it over.
                getLogger = target.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>()
                    .FirstOrDefault(x => x.Name == "get_Logger" && x.DeclaringType.FullName == "BepInEx.BaseUnityPlugin")
                    ?? throw new InvalidOperationException("Plugin.Awake no longer reads BaseUnityPlugin.Logger");
                hook.Parameters.Add(new ParameterDefinition(getLogger.ReturnType));
            }

            var body = new MethodBody(target);
            var il = body.GetILProcessor();
            if (target.HasThis) il.Emit(OpCodes.Ldarg_0);
            foreach (var p in target.Parameters) il.Emit(OpCodes.Ldarg, p);
            if (getLogger != null) { il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Call, getLogger); }
            il.Emit(OpCodes.Call, hook);
            il.Emit(OpCodes.Ret);
            target.Body = body;
        }

        // ---------- dead attributes ----------

        static IEnumerable<string> RemoveDeadAttributes(ModuleDefinition module)
        {
            var changes = new List<string>();
            foreach (var t in module.GetTypes())
            {
                foreach (var provider in new ICustomAttributeProvider[] { t }.Concat(t.Methods))
                {
                    foreach (var a in provider.CustomAttributes.ToList())
                    {
                        string why = null;
                        if (InScope(a.AttributeType) && SafeResolve(a.AttributeType) == null)
                            why = $"attribute type {a.AttributeType.FullName} no longer exists";
                        else if (a.AttributeType.FullName == "HarmonyLib.HarmonyPatch" && MissingHarmonyTarget(a, out var desc))
                            why = $"Harmony target {desc} no longer exists (replaced by the compat patch)";
                        if (why == null) continue;
                        provider.CustomAttributes.Remove(a);
                        changes.Add($"Removed attribute on {Describe(provider)}: {why}");
                    }
                }
            }
            return changes;
        }

        static string Describe(ICustomAttributeProvider p) => p is MemberReference m ? m.FullName : p.ToString();

        // ---------- trailing optional parameters ----------

        /// <summary>
        /// The game appended optional parameters to some methods. A recompile would bind to the new overload and pass
        /// the declared defaults; this does exactly that at the IL level, for every call site, generically.
        /// </summary>
        public static List<string> FixTrailingOptionalArguments(ModuleDefinition module)
        {
            var changes = new List<string>();
            foreach (var method in module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody).ToList())
            {
                var instructions = method.Body.Instructions;
                bool touched = false;
                for (int i = 0; i < instructions.Count; i++)
                {
                    var ins = instructions[i];
                    if (!(ins.OpCode == OpCodes.Call || ins.OpCode == OpCodes.Callvirt || ins.OpCode == OpCodes.Newobj)) continue;
                    if (!(ins.Operand is MethodReference mr) || mr is GenericInstanceMethod || mr.DeclaringType is GenericInstanceType) continue;
                    if (!InScope(mr.DeclaringType) || SafeResolve(mr) != null) continue;

                    var td = SafeResolve(mr.DeclaringType);
                    var candidates = td?.Methods.Where(c => IsExtendedOverload(mr, c)).ToList();
                    if (candidates == null || candidates.Count != 1) continue;
                    var target = candidates[0];

                    var pushes = new List<Instruction>();
                    foreach (var p in target.Parameters.Skip(mr.Parameters.Count)) pushes.AddRange(LoadDefault(method, p));
                    var call = Instruction.Create(ins.OpCode, module.ImportReference(target));

                    // Mutate the original call into the first push so branches that target it (e.g. a ternary merge
                    // right before the call) still run the pushes; then append the rest and the call itself.
                    ins.OpCode = pushes[0].OpCode;
                    ins.Operand = pushes[0].Operand;
                    var il = method.Body.GetILProcessor();
                    var after = ins;
                    foreach (var p in pushes.Skip(1).Append(call)) { il.InsertAfter(after, p); after = p; }
                    i = instructions.IndexOf(after);
                    touched = true;
                    changes.Add($"{method.FullName}: {mr.FullName} -> {target.FullName} (declared defaults passed)");
                }
                if (touched) WidenShortBranches(method.Body);
            }
            return changes;
        }

        static bool IsExtendedOverload(MethodReference oldRef, MethodDefinition c)
        {
            if (c.Name != oldRef.Name || c.HasThis != oldRef.HasThis || c.HasGenericParameters) return false;
            if (c.Parameters.Count <= oldRef.Parameters.Count) return false;
            if (c.ReturnType.FullName != oldRef.ReturnType.FullName) return false;
            for (int i = 0; i < oldRef.Parameters.Count; i++)
                if (c.Parameters[i].ParameterType.FullName != oldRef.Parameters[i].ParameterType.FullName) return false;
            return c.Parameters.Skip(oldRef.Parameters.Count).All(p => p.IsOptional);
        }

        static IEnumerable<Instruction> LoadDefault(MethodDefinition inMethod, ParameterDefinition p)
        {
            var type = p.ParameterType;
            var value = p.HasConstant ? p.Constant : null;
            var resolved = SafeResolve(type);
            if (resolved != null && resolved.IsEnum) type = resolved.Fields.First(f => f.Name == "value__").FieldType;

            switch (type.MetadataType)
            {
                case MetadataType.Boolean: return new[] { Instruction.Create(OpCodes.Ldc_I4, value is bool b && b ? 1 : 0) };
                case MetadataType.Char: case MetadataType.SByte: case MetadataType.Byte: case MetadataType.Int16:
                case MetadataType.UInt16: case MetadataType.Int32: case MetadataType.UInt32:
                    return new[] { Instruction.Create(OpCodes.Ldc_I4, value == null ? 0 : unchecked((int)Convert.ToInt64(value))) };
                case MetadataType.Int64: case MetadataType.UInt64:
                    return new[] { Instruction.Create(OpCodes.Ldc_I8, value == null ? 0L : unchecked(Convert.ToInt64(value))) };
                case MetadataType.Single: return new[] { Instruction.Create(OpCodes.Ldc_R4, value == null ? 0f : Convert.ToSingle(value)) };
                case MetadataType.Double: return new[] { Instruction.Create(OpCodes.Ldc_R8, value == null ? 0d : Convert.ToDouble(value)) };
                case MetadataType.String:
                    return new[] { value == null ? Instruction.Create(OpCodes.Ldnull) : Instruction.Create(OpCodes.Ldstr, (string)value) };
            }
            if (!type.IsValueType && value == null) return new[] { Instruction.Create(OpCodes.Ldnull) };
            if (type.IsValueType && value == null)
            {
                // default(struct): zero-initialised temporary.
                var imported = inMethod.Module.ImportReference(p.ParameterType);
                var local = new VariableDefinition(imported);
                inMethod.Body.Variables.Add(local);
                inMethod.Body.InitLocals = true;
                return new[] { Instruction.Create(OpCodes.Ldloca, local), Instruction.Create(OpCodes.Initobj, imported), Instruction.Create(OpCodes.Ldloc, local) };
            }
            throw new NotSupportedException($"Cannot materialise default for parameter {p.Name} of type {p.ParameterType.FullName}");
        }

        static readonly Dictionary<OpCode, OpCode> LongForm = new Dictionary<OpCode, OpCode>
        {
            [OpCodes.Br_S] = OpCodes.Br, [OpCodes.Brfalse_S] = OpCodes.Brfalse, [OpCodes.Brtrue_S] = OpCodes.Brtrue,
            [OpCodes.Beq_S] = OpCodes.Beq, [OpCodes.Bge_S] = OpCodes.Bge, [OpCodes.Bge_Un_S] = OpCodes.Bge_Un,
            [OpCodes.Bgt_S] = OpCodes.Bgt, [OpCodes.Bgt_Un_S] = OpCodes.Bgt_Un, [OpCodes.Ble_S] = OpCodes.Ble,
            [OpCodes.Ble_Un_S] = OpCodes.Ble_Un, [OpCodes.Blt_S] = OpCodes.Blt, [OpCodes.Blt_Un_S] = OpCodes.Blt_Un,
            [OpCodes.Bne_Un_S] = OpCodes.Bne_Un, [OpCodes.Leave_S] = OpCodes.Leave,
        };

        // Inserted instructions can push a short branch out of its +-127 byte range.
        static void WidenShortBranches(MethodBody body)
        {
            foreach (var ins in body.Instructions)
                if (LongForm.TryGetValue(ins.OpCode, out var longOp)) ins.OpCode = longOp;
        }

        // ---------- marker ----------

        static bool IsMarker(CustomAttribute a) =>
            a.AttributeType.FullName == "System.Reflection.AssemblyMetadataAttribute" && a.ConstructorArguments.Count == 2
            && (a.ConstructorArguments[0].Value as string) == MarkerKey;

        static void AddMarker(ModuleDefinition module, Version compatVersion)
        {
            // Build the reference against the module's own core library so the output stays netstandard-clean.
            var coreLib = module.TypeSystem.CoreLibrary;
            var attrType = new TypeReference("System.Reflection", "AssemblyMetadataAttribute", module, coreLib);
            var ctor = new MethodReference(".ctor", module.TypeSystem.Void, attrType) { HasThis = true };
            ctor.Parameters.Add(new ParameterDefinition(module.TypeSystem.String));
            ctor.Parameters.Add(new ParameterDefinition(module.TypeSystem.String));
            var attr = new CustomAttribute(ctor);
            attr.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, MarkerKey));
            attr.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, compatVersion.ToString()));
            module.Assembly.CustomAttributes.Add(attr);
        }
    }
}
