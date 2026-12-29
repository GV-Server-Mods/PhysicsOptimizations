using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using System.Text;
using Torch.Managers.PatchManager;
using Torch.Managers.PatchManager.MSIL;

namespace PhysicsOptimizer.Modules
{
    /// <summary>
    /// Finds Water Mod (Workshop 2200451495) among the world's mod scripts and tells whether the code WaterTrim depends on
    /// is the code it was written for. The mod is compiled anew at every world load, so its bytes differ each time: the
    /// fingerprint is made of what the code uses, in order (members, numbers, arithmetic).
    /// </summary>
    internal static class WaterModCode
    {
        public const string GridClass = "Jakaria.Components.WaterPhysicsComponentGrid";

        /// <summary>Water Mod 3.25.</summary>
        public const string KnownFingerprint = "713edbc8931952ed";

        /// <summary>Water Mod 3.25, <see cref="FastCheckMethods"/> with their conditions.</summary>
        public const string KnownFastCheckFingerprint = "e850cdcd20c9501d";

        private const BindingFlags Declared = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        /// <summary>Everything the station and dry land rules rest on: when a check runs, what it does, and how high the water is.</summary>
        private static readonly string[][] Methods =
        {
            new[] { GridClass, "UpdateAfter1", "IGrid_OnBlockAdded", "IGrid_OnBlockRemoved", "IGrid_OnBlockIsWorkingChanged", "UpdateAfter60" },
            new[] { "Jakaria.Components.WaterPhysicsComponentBase", "UpdateAfter1", "UpdateAfter60", "UpdateClosestWater", "UpdateWaveModifier" },
            new[] { "Jakaria.Components.WaterComponent", "Simulate", "GetDepthGlobal", "GetDepthLocal", "GetDepthSquaredGlobal", "GetDepthSquaredLocal", "GetClosestSurfacePointFromNormalLocal" },
            new[] { "Jakaria.SessionComponents.WaterModComponent", "UpdateAfterSimulation", "GetClosestWater" },
            new[] { "Jakaria.Utils.WaterUtils", "CalculateUpdateFrequency" }
        };

        /// <summary>What WaterFastCheck does in Water Mod's place. A change that only shows here stops only that.</summary>
        internal static readonly string[][] FastCheckMethods =
        {
            new[] { GridClass, "UpdateAfter1", "CanCrushBlock", "RecalculateAirtightness" },
            new[] { "Jakaria.Components.WaterComponent", "GetDepthGlobal", "GetDepthLocal", "GetDepthSquaredGlobal", "GetDepthSquaredLocal", "GetClosestSurfacePointFromNormalLocal", "NormalizeFixed" },
            new[] { "Jakaria.SessionComponents.BlockDamageComponent", "DoDamage" },
            new[] { "FastNoiseLite", "GetNoise" }
        };

        public static Type FindGridClass(IEnumerable<Assembly> modAssemblies) =>
            modAssemblies.Select(a => a?.GetType(GridClass, false)).FirstOrDefault(t => t != null);

        public static string Fingerprint(Assembly mod) => Fingerprint(mod, Methods, false);

        public static string FastCheckFingerprint(Assembly mod) => Fingerprint(mod, FastCheckMethods, true);

        /// <param name="conditions">Tell "and" from "or" and "less" from "more" too.</param>
        private static string Fingerprint(Assembly mod, string[][] methods, bool conditions)
        {
            var text = new StringBuilder();
            foreach (string[] entry in methods)
            {
                Type type = mod.GetType(entry[0], false) ?? throw new MissingMemberException("this version has no " + entry[0]);
                foreach (string name in entry.Skip(1))
                {
                    MethodBase[] parts = Parts(type, name).ToArray();
                    if (parts.Length == 0) throw new MissingMethodException($"this version has no {type.Name}.{name}");
                    foreach (MethodBase part in parts) Describe(part, text.Append('\n').Append(name).Append(':'), conditions);
                }
            }
            using SHA256 sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text.ToString())), 0, 8).Replace("-", "").ToLowerInvariant();
        }

        /// <summary>The method and the lambdas the compiler moved out of it.</summary>
        private static IEnumerable<MethodBase> Parts(Type type, string name)
        {
            string lambda = "<" + name + ">";
            return type.GetMethods(Declared).Where(m => m.Name == name)
                .Concat(new[] { type }.Concat(type.GetNestedTypes(Declared)).SelectMany(t => t.GetMethods(Declared)).Where(m => m.Name.StartsWith(lambda, StringComparison.Ordinal)))
                .OrderBy(m => m.Name, StringComparer.Ordinal).ThenBy(m => m.GetParameters().Length);
        }

        private static void Describe(MethodBase method, StringBuilder text, bool conditions)
        {
            var uses = new List<string>();
            foreach (MsilInstruction instruction in PatchUtilities.ReadInstructions(method))
            {
                switch (instruction.Operand)
                {
                    case MsilOperandInline<MethodBase> called:
                        // The game's timing calls, each with the mod's number, which differs between worlds
                        if (called.Value.DeclaringType?.FullName?.StartsWith("VRage.Scripting", StringComparison.Ordinal) == true)
                        {
                            if (uses.Count > 0 && uses[uses.Count - 1][0] == '#') uses.RemoveAt(uses.Count - 1);
                        }
                        else uses.Add(Member(called.Value));
                        continue;
                    case MsilOperandInline<FieldInfo> field:
                        uses.Add(Member(field.Value));
                        continue;
                }

                string op = instruction.OpCode.Name;
                if (op.StartsWith("ldc.", StringComparison.Ordinal)) uses.Add("#" + Number(instruction));
                else if (Arithmetic.Contains(instruction.OpCode)) uses.Add(op);
                // A long and a short jump are the same condition
                else if (conditions && (instruction.OpCode.FlowControl == FlowControl.Cond_Branch || Logic.Contains(instruction.OpCode))) uses.Add(op.EndsWith(".s", StringComparison.Ordinal) ? op.Substring(0, op.Length - 2) : op);
            }
            foreach (string use in uses) text.Append(use).Append(' ');
        }

        private static readonly HashSet<OpCode> Arithmetic = new() { OpCodes.Add, OpCodes.Sub, OpCodes.Mul, OpCodes.Div, OpCodes.Rem, OpCodes.Neg };

        private static readonly HashSet<OpCode> Logic = new()
        {
            OpCodes.Ceq, OpCodes.Cgt, OpCodes.Cgt_Un, OpCodes.Clt, OpCodes.Clt_Un, OpCodes.And, OpCodes.Or, OpCodes.Xor, OpCodes.Not, OpCodes.Shl, OpCodes.Shr, OpCodes.Shr_Un
        };

        /// <summary>The number a ldc instruction loads.</summary>
        private static string Number(MsilInstruction instruction) => instruction.Operand switch
        {
            // Torch reads the short form without its sign
            MsilOperandInline<int> i when instruction.OpCode == OpCodes.Ldc_I4_S => ((sbyte)i.Value).ToString(CultureInfo.InvariantCulture),
            MsilOperandInline<int> i => i.Value.ToString(CultureInfo.InvariantCulture),
            MsilOperandInline<long> l => l.Value.ToString(CultureInfo.InvariantCulture),
            MsilOperandInline<float> f => ((double)f.Value).ToString("R", CultureInfo.InvariantCulture),
            MsilOperandInline<double> d => d.Value.ToString("R", CultureInfo.InvariantCulture),
            _ => instruction.OpCode == OpCodes.Ldc_I4_M1 ? "-1" : instruction.OpCode.Name.Substring(instruction.OpCode.Name.LastIndexOf('.') + 1)
        };

        /// <summary>Names the compiler made up carry counters that shift with unrelated edits.</summary>
        private static string Member(MemberInfo member) => $"{Plain(member.DeclaringType?.Name)}.{Plain(member.Name)}";

        private static string Plain(string name) => name == null || name.IndexOf('<') < 0 ? name : "<>";
    }
}
