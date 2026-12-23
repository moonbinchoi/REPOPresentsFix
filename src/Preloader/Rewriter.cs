using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace REPOPresentsFix.Preloader
{
    public sealed class RewriteResult
    {
        /// <summary>Incompatibilities found in the plugin as installed.</summary>
        public List<string> Before = new List<string>();
        public List<string> Changes = new List<string>();
        /// <summary>Incompatibilities left after the rewrite. Bytes must only be used when this is empty.</summary>
        public List<string> After = new List<string>();
        public byte[] Bytes;
    }

    /// <summary>
    /// Points a plugin built for REPOLib 1.x and R.E.P.O. before PrefabRef at today's APIs. Only references to other
    /// assemblies change (call targets, field reads, attributes); the plugin's own logic stays as its author wrote it.
    /// The stand-ins are in REPOPresentsFix.dll, see Legacy.cs for the naming convention.
    /// Uses Cecil only, so it also runs outside the game.
    /// </summary>
    public static class Rewriter
    {
        public const string StandInAssemblyName = "REPOPresentsFix";
        const string Legacy = "REPOPresentsFix.Legacy.";
        const string CommandExecution = "REPOLib.Commands.CommandExecutionAttribute";
        const string CommandAlias = "REPOLib.Commands.CommandAliasAttribute";

        /// <param name="standIns">REPOPresentsFix.dll, read with <paramref name="resolver"/>.</param>
        public static RewriteResult Rewrite(ModuleDefinition module, ModuleDefinition standIns, IAssemblyResolver resolver)
        {
            var result = new RewriteResult { Before = FindProblems(module) };
            if (result.Before.Count == 0) return result;

            foreach (var method in module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody).ToList())
            {
                foreach (var ins in method.Body.Instructions)
                    if (FindStandIn(ins, standIns) is MethodDefinition standIn)
                    {
                        result.Changes.Add($"{method.FullName}: {ins.Operand} -> {standIn.FullName}");
                        ins.OpCode = OpCodes.Call;
                        ins.Operand = module.ImportReference(standIn);
                    }
                PassNewOptionalArguments(method, result.Changes);
            }
            RegisterLegacyCommands(module, standIns, result.Changes);

            // Verified on a fresh read, because an edited module still lists references it no longer uses.
            using (var stream = new MemoryStream())
            {
                module.Write(stream);
                result.Bytes = stream.ToArray();
            }
            using (var written = ModuleDefinition.ReadModule(new MemoryStream(result.Bytes), new ReaderParameters { AssemblyResolver = resolver }))
                result.After.AddRange(FindProblems(written));
            result.After.AddRange(FindProblems(standIns).Select(p => StandInAssemblyName + ": " + p));
            return result;
        }

        // ---------- what is broken ----------

        /// <summary>
        /// References into REPOLib, the game or REPOPresentsFix that do not resolve, calls to REPOLib members that survive
        /// only as [Obsolete] stubs doing nothing, and Harmony patches whose target or injected parameters are gone.
        /// </summary>
        public static List<string> FindProblems(ModuleDefinition module)
        {
            var problems = new List<string>();
            foreach (var type in module.GetTypeReferences().Where(t => IsChecked(t) && Resolve(t) == null))
                problems.Add($"missing type {type.FullName}");

            foreach (var member in module.GetMemberReferences().Where(m => IsChecked(m.DeclaringType)))
            {
                var definition = Resolve(member);
                if (definition == null) problems.Add($"missing member {member.FullName}");
                else if (IsStub(definition)) problems.Add($"REPOLib member that no longer does anything {member.FullName}");
            }

            foreach (var type in module.GetTypes())
                if (HarmonyTarget(type, out var targetType, out var targetName))
                {
                    var targets = Resolve(targetType)?.Methods.Where(m => m.Name == targetName).ToList();
                    if (targets == null || targets.Count == 0)
                        problems.Add($"Harmony patch {type.FullName} targets missing method {targetType.FullName}::{targetName}");
                    else
                        foreach (var p in type.Methods.Where(m => m.Name == "Prefix" || m.Name == "Postfix").SelectMany(m => m.Parameters))
                            if (!p.Name.StartsWith("__") && !targets.Any(t => t.Parameters.Any(tp => tp.Name == p.Name)))
                                problems.Add($"Harmony patch {type.FullName} needs parameter {p.Name}, which {targetType.FullName}::{targetName} does not have");
                }
            return problems;
        }

        static bool IsChecked(TypeReference type) =>
            ScopeOf(type) == "REPOLib" || ScopeOf(type) == "Assembly-CSharp" || ScopeOf(type) == StandInAssemblyName;

        static string ScopeOf(TypeReference type)
        {
            type = type.GetElementType();
            while (type.IsNested) type = type.DeclaringType;
            return type.Scope is ModuleDefinition own ? own.Assembly.Name.Name : type.Scope?.Name;
        }

        static bool IsStub(IMemberDefinition member) =>
            ScopeOf(member.DeclaringType) == "REPOLib" && member.CustomAttributes.Any(a => a.AttributeType.Name == "ObsoleteAttribute");

        static bool IsBroken(MemberReference member)
        {
            if (!IsChecked(member.DeclaringType)) return false;
            var definition = Resolve(member);
            return definition == null || IsStub(definition);
        }

        static TypeDefinition Resolve(TypeReference type) => (TypeDefinition)Resolve((MemberReference)type);

        static IMemberDefinition Resolve(MemberReference member)
        {
            try
            {
                return member is TypeReference t ? t.Resolve() : member is MethodReference m ? m.Resolve() : (IMemberDefinition)((FieldReference)member).Resolve();
            }
            catch (AssemblyResolutionException) { return null; }
        }

        // [HarmonyPatch(typeof(T), "Method")] on a class. That is the only form handled here.
        static bool HarmonyTarget(TypeDefinition patch, out TypeReference type, out string method)
        {
            var args = patch.CustomAttributes.FirstOrDefault(a => a.AttributeType.FullName == "HarmonyLib.HarmonyPatch")?.ConstructorArguments;
            type = args?.Count == 2 ? args[0].Value as TypeReference : null;
            method = args?.Count == 2 ? args[1].Value as string : null;
            return type != null && method != null;
        }

        // ---------- stand-ins ----------

        static MethodDefinition FindStandIn(Instruction ins, ModuleDefinition standIns)
        {
            if (ins.Operand is MethodReference method && (ins.OpCode == OpCodes.Call || ins.OpCode == OpCodes.Callvirt))
            {
                if (IsBroken(method)) return Find(standIns, method.DeclaringType, method.Name, method);
                if (method.FullName == "System.Threading.Tasks.Task System.Threading.Tasks.Task::ContinueWith(System.Action`1<System.Threading.Tasks.Task>)")
                    return standIns.GetType(Legacy + "MainThread").Methods.Single(m => m.Name == "ContinueWith");
                if (method.FullName == "System.Void HarmonyLib.Harmony::PatchAll(System.Type)")
                    return FindPatchAll(ins, method, standIns);
            }
            // Reads only: a write to a changed field has no stand-in and is reported as still broken.
            // A field that still resolves can have a stand-in too, where what it holds is no longer safe to use as it is.
            if (ins.Operand is FieldReference field && ins.OpCode == OpCodes.Ldfld && IsChecked(field.DeclaringType))
                return Find(standIns, field.DeclaringType, field.Name, new MethodReference(field.Name, field.FieldType, field.DeclaringType) { HasThis = true });
            return null;
        }

        /// <summary>harmony.PatchAll(typeof(P)) where the method P patches is gone. P loses its attribute, since the stand-in applies it.</summary>
        static MethodDefinition FindPatchAll(Instruction ins, MethodReference patchAll, ModuleDefinition standIns)
        {
            // typeof(P) compiles to ldtoken P, call Type.GetTypeFromHandle
            if (!(ins.Previous?.Previous?.Operand is TypeDefinition patch) || !HarmonyTarget(patch, out var target, out var name)) return null;
            if (Resolve(target)?.Methods.Any(m => m.Name == name) == true) return null;
            var standIn = Find(standIns, target, "PatchAll_" + name, patchAll);
            if (standIn != null) patch.CustomAttributes.Remove(patch.CustomAttributes.First(a => a.AttributeType.FullName == "HarmonyLib.HarmonyPatch"));
            return standIn;
        }

        /// <summary>The static stand-in that takes and returns exactly what <paramref name="signature"/> does, instance first.</summary>
        static MethodDefinition Find(ModuleDefinition standIns, TypeReference oldType, string name, MethodReference signature)
        {
            var parameters = signature.Parameters.Select(p => p.ParameterType.FullName);
            if (signature.HasThis) parameters = new[] { signature.DeclaringType.FullName }.Concat(parameters);
            var prefix = ScopeOf(oldType) == "REPOLib" ? "REPOLib_" : "Game_";
            return standIns.GetType(Legacy + prefix + oldType.Name)?.Methods.SingleOrDefault(m =>
                m.IsPublic && m.Name == name && m.ReturnType.FullName == signature.ReturnType.FullName
                && m.Parameters.Select(p => p.ParameterType.FullName).SequenceEqual(parameters));
        }

        // ---------- [CommandExecution] / [CommandAlias] ----------

        /// <summary>REPOLib 1.x found commands by attribute; REPOLib 4 wants them registered, so the plugin's Awake now does that first.</summary>
        static void RegisterLegacyCommands(ModuleDefinition module, ModuleDefinition standIns, List<string> changes)
        {
            var awake = module.GetTypes().Single(t => t.CustomAttributes.Any(a => a.AttributeType.FullName == "BepInEx.BepInPlugin"))
                .Methods.Single(m => m.Name == "Awake");
            var register = module.ImportReference(standIns.GetType(Legacy + "REPOLib_Commands").Methods.Single(m => m.Name == "Register"));
            var newAction = new MethodReference(".ctor", module.TypeSystem.Void, register.Parameters[0].ParameterType) { HasThis = true };
            newAction.Parameters.Add(new ParameterDefinition(module.TypeSystem.Object));
            newAction.Parameters.Add(new ParameterDefinition(module.TypeSystem.IntPtr));

            var il = awake.Body.GetILProcessor();
            var start = awake.Body.Instructions[0];
            foreach (var method in module.GetTypes().SelectMany(t => t.Methods))
            {
                var execution = method.CustomAttributes.FirstOrDefault(a => a.AttributeType.FullName == CommandExecution);
                if (execution == null || Resolve(execution.AttributeType) != null) continue;
                if (!method.IsStatic || method.Parameters.Count != 1 || method.Parameters[0].ParameterType.FullName != "System.String")
                    throw new NotSupportedException($"{method.FullName} is not a command this patcher can register");

                foreach (var alias in method.CustomAttributes.Where(a => a.AttributeType.FullName == CommandAlias).ToList())
                {
                    var name = (string)alias.ConstructorArguments[0].Value;
                    var args = execution.ConstructorArguments; // name, description, enabledByDefault, requiresDeveloperMode
                    foreach (var ins in new[]
                    {
                        il.Create(OpCodes.Ldnull), il.Create(OpCodes.Ldftn, method), il.Create(OpCodes.Newobj, newAction),
                        il.Create(OpCodes.Ldstr, name),
                        il.Create(OpCodes.Ldstr, (string)args[1].Value ?? ""),
                        il.Create((bool)args[2].Value ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0),
                        il.Create((bool)args[3].Value ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0),
                        il.Create(OpCodes.Call, register),
                    }) il.InsertBefore(start, ins);
                    method.CustomAttributes.Remove(alias);
                    changes.Add($"{method.FullName}: command \"{name}\" registered from {awake.FullName}");
                }
                method.CustomAttributes.Remove(execution);
            }
            WidenShortBranches(awake.Body);
        }

        // ---------- optional parameters added at the end ----------

        /// <summary>
        /// Where a method only gained optional parameters, passes their declared defaults, as compiling the plugin again would.
        /// </summary>
        static void PassNewOptionalArguments(MethodDefinition method, List<string> changes)
        {
            var il = method.Body.GetILProcessor();
            var changesBefore = changes.Count;
            foreach (var ins in method.Body.Instructions.ToList())
            {
                if (!(ins.Operand is MethodReference old) || ins.OpCode != OpCodes.Call && ins.OpCode != OpCodes.Callvirt || !IsBroken(old)) continue;
                var target = Resolve(old.DeclaringType)?.Methods.SingleOrDefault(m => OnlyAddsOptionalParameters(old, m));
                if (target == null) continue;
                changes.Add($"{method.FullName}: {old} -> {target.FullName}");

                var added = target.Parameters.Skip(old.Parameters.Count).Select(LoadDefault).ToList();
                added.Add(Instruction.Create(ins.OpCode, method.Module.ImportReference(target)));
                // The old call becomes the first push, so that branches to it still pass every argument.
                ins.OpCode = added[0].OpCode;
                ins.Operand = added[0].Operand;
                var last = ins;
                foreach (var next in added.Skip(1)) { il.InsertAfter(last, next); last = next; }
            }
            if (changes.Count > changesBefore) WidenShortBranches(method.Body);
        }

        static bool OnlyAddsOptionalParameters(MethodReference old, MethodDefinition current) =>
            current.Name == old.Name && current.HasThis == old.HasThis && current.ReturnType.FullName == old.ReturnType.FullName
            && !current.HasGenericParameters && current.Parameters.Count > old.Parameters.Count
            && current.Parameters.Take(old.Parameters.Count).Select(p => p.ParameterType.FullName).SequenceEqual(old.Parameters.Select(p => p.ParameterType.FullName))
            && current.Parameters.Skip(old.Parameters.Count).All(p => p.IsOptional);

        static Instruction LoadDefault(ParameterDefinition parameter)
        {
            switch (parameter.Constant)
            {
                case bool b: return Instruction.Create(b ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
                case int i: return Instruction.Create(OpCodes.Ldc_I4, i);
                case float f: return Instruction.Create(OpCodes.Ldc_R4, f);
                case string s: return Instruction.Create(OpCodes.Ldstr, s);
                case null when !parameter.ParameterType.IsValueType: return Instruction.Create(OpCodes.Ldnull);
                default: throw new NotSupportedException($"No way to pass the default of {parameter.ParameterType.FullName} {parameter.Name}");
            }
        }

        // Inserted instructions can push the target of a one-byte branch out of reach, and Cecil does not widen it.
        static void WidenShortBranches(MethodBody body)
        {
            foreach (var ins in body.Instructions.Where(i => i.OpCode.OperandType == OperandType.ShortInlineBrTarget))
                ins.OpCode = LongBranches[ins.OpCode.Name.Substring(0, ins.OpCode.Name.Length - 2)]; // "brtrue.s" -> "brtrue"
        }

        static readonly Dictionary<string, OpCode> LongBranches = typeof(OpCodes).GetFields().Select(f => (OpCode)f.GetValue(null))
            .Where(o => o.OperandType == OperandType.InlineBrTarget).ToDictionary(o => o.Name);
    }
}
