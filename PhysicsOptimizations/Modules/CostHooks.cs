using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using Sandbox.Game.World;
using Torch.Managers.PatchManager;
using Torch.Managers.PatchManager.MSIL;
using VRage;
using VRage.Game.Components;
using VRage.Game.Entity.EntityComponents.Interfaces;
using VRage.Library.Utils;
using PhysicsOptimizer.Utils;

namespace PhysicsOptimizer.Modules
{
    /// <summary>
    /// The patches behind a server cost measurement: applied when a run starts, removed when it ends. They only read
    /// the clock. Each part has its own patch context, so one the game or another plugin makes impossible costs that
    /// part of the report, not the run.
    /// Names here must stay clear of the words the Profiler plugin looks for in MySession.UpdateComponents (Update...,
    /// Simulate, RunCallbacks): it wraps every static call with a matching name.
    /// </summary>
    internal static class CostHooks
    {
        private const string LogSource = "CostMeter";
        private const BindingFlags AnyStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private static readonly List<PatchContext> Contexts = new();
        private static volatile CostRun _run;
        private static volatile string _failure;
        private static MySessionComponentBase _component;
        private static int _componentCallsFound;
        private static FieldInfo _gameTimers;
        private static Func<object, int> _gameTimerTime;

        /// <summary>The run being measured, or null. Every hook reads this first.</summary>
        internal static CostRun Run => _run;

        /// <summary>Set when a hook threw. The hooks go quiet at once, and the next tick ends the run.</summary>
        public static string Failure => _failure;

        public static bool GameTimersRead { get; private set; }

        /// <summary>Applies the hooks. Returns false when not even the ticks can be timed.</summary>
        public static bool Apply(PatchManager patches, CostRun run)
        {
            _failure = null;
            _component = null;
            CostData data = run.Data;

            bool ticks = TryApply(patches, data, "The world update", ctx =>
            {
                MethodInfo update = typeof(MySession).GetMethod("Update", AnyInstance, null, new[] { typeof(MyTimeSpan) }, null);
                MethodRewritePattern pattern = Pattern(ctx, update, "MySession.Update");
                pattern.Prefixes.Add(Hook(nameof(TickStart)));
                pattern.Suffixes.Add(Hook(nameof(TickStop)));
            });
            if (!ticks) return false;

            data.SessionMeasured = TryApply(patches, data, "Session components", ctx =>
            {
                _componentCallsFound = 0;
                MethodInfo loop = typeof(MySession).GetMethod("UpdateComponents", AnyInstance, null, Type.EmptyTypes, null);
                Pattern(ctx, loop, "MySession.UpdateComponents").Transpilers.Add(Hook(nameof(WrapComponentCalls)));
            });
            if (data.SessionMeasured && _componentCallsFound == 0)
            {
                data.SessionMeasured = false;
                data.Notes.Add("Session components could not be timed: this game version calls them another way.");
            }

            data.LogicMeasured = TryApply(patches, data, "Mod logic on blocks and entities", ctx =>
            {
                InterfaceMapping map = typeof(MyGameLogicComponent).GetInterfaceMap(typeof(IMyGameLogicComponent));
                MethodInfo[] updates = map.TargetMethods.Where((_, i) => IsLogicUpdate(map.InterfaceMethods[i])).ToArray();
                if (updates.Length == 0) throw new MissingMethodException("IMyGameLogicComponent has no update methods");
                foreach (MethodInfo update in updates)
                {
                    MethodRewritePattern pattern = Pattern(ctx, update, "MyGameLogicComponent");
                    pattern.Prefixes.Add(Hook(nameof(LogicStart)));
                    pattern.Suffixes.Add(Hook(nameof(LogicStop)));
                }
            });

            GameTimersRead = false;
            if (!MySimpleProfiler.ENABLE_SIMPLE_PROFILER)
            {
                data.Notes.Add("The game's own timers are off (ENABLE_SIMPLE_PROFILER), so there is no total per mod.");
            }
            else
            {
                GameTimersRead = TryApply(patches, data, "The game's own timers", ctx =>
                {
                    _gameTimers = typeof(MySimpleProfiler).GetField("m_profilingBlocks", AnyStatic) ?? throw new MissingFieldException("MySimpleProfiler.m_profilingBlocks");
                    FieldInfo time = typeof(MySimpleProfiler.MySimpleProfilingBlock).GetField("m_tickTime", AnyInstance) ?? throw new MissingFieldException("MySimpleProfilingBlock.m_tickTime");
                    _gameTimerTime = CostRun.Getter<int>(time);
                    MethodInfo commit = typeof(MySimpleProfiler).GetMethod("Commit", AnyStatic, null, Type.EmptyTypes, null);
                    Pattern(ctx, commit, "MySimpleProfiler.Commit").Prefixes.Add(Hook(nameof(ReadTimers)));
                });
            }

            PhysicsHooks.Apply(patches, run, (what, register) => TryApply(patches, data, what, register));

            Type waterGrid = WaterModHooks.FindGridClass(run);
            if (waterGrid != null && !TryApply(patches, data, "Water Mod's grids", ctx => WaterModHooks.Register(ctx, run, waterGrid)))
            {
                data.Water = null;
                data.WaterStatus = "Its grids could not be read, see NOTES. Its session component is in the list above.";
            }

            _run = run;
            return true;
        }

        /// <summary>Stops the hooks at once, then takes the patches off. Never throws.</summary>
        public static void Remove(PatchManager patches)
        {
            _run = null;
            _component = null;
            PhysicsHooks.Reset();
            if (Contexts.Count == 0) return;
            try
            {
                foreach (PatchContext ctx in Contexts) patches.FreeContext(ctx);
                Contexts.Clear();
                patches.Commit();
            }
            catch (Exception ex)
            {
                Log.Error(ex, LogSource, "Could not take the measuring patches off. They do nothing now, and a restart removes them.");
            }
        }

        private static bool TryApply(PatchManager patches, CostData data, string what, Action<PatchContext> register)
        {
            PatchContext ctx = null;
            try
            {
                ctx = patches.AcquireContext();
                register(ctx);
                patches.Commit();
                Contexts.Add(ctx);
                return true;
            }
            catch (Exception ex)
            {
                Exception cause = ex.GetBaseException();
                Log.Warn(ex, LogSource, what + " could not be timed.");
                data.Notes.Add($"{what} could not be timed: {CostReport.Clean(cause.Message)}");
                try
                {
                    if (ctx != null) patches.FreeContext(ctx);
                    // Puts back whatever other plugins had on the method that failed
                    patches.Commit();
                }
                catch (Exception undo)
                {
                    Log.Error(undo, LogSource, "Could not undo a failed measuring patch.");
                }
                return false;
            }
        }

        internal static MethodRewritePattern Pattern(PatchContext ctx, MethodInfo target, string name)
        {
            if (target == null) throw new MissingMethodException(name + " was not found");
            // Torch rewrites the method from its original code, which would switch a Harmony patch off for the run
            string harmony = PatchConflictAudit.HarmonyOwners(target);
            if (harmony != null) throw new InvalidOperationException($"{name} is patched by {harmony}, which measuring would switch off");
            return ctx.GetPattern(target);
        }

        private static MethodInfo Hook(string name) => typeof(CostHooks).GetMethod(name, AnyStatic);

        private static bool IsLogicUpdate(MethodInfo method)
        {
            ParameterInfo[] parameters = method.GetParameters();
            return method.Name.StartsWith("Update", StringComparison.Ordinal) && parameters.Length == 1 && parameters[0].ParameterType == typeof(bool);
        }

        internal static void Fail(Exception ex)
        {
            _run = null;
            if (_failure != null) return;
            _failure = CostReport.Clean(ex.Message);
            Log.Error(ex, LogSource, "A measuring hook failed; the run ends.");
        }

        private static void TickStart()
        {
            _run?.WorldUpdateStarts();
        }

        private static void TickStop()
        {
            try
            {
                _run?.WorldUpdateEnds();
            }
            catch (Exception ex)
            {
                Fail(ex);
            }
        }

        /// <summary>Puts a clock around each component call in the loop. The call itself stays, so other plugins still find it.</summary>
        private static IEnumerable<MsilInstruction> WrapComponentCalls(IEnumerable<MsilInstruction> instructions)
        {
            foreach (MsilInstruction instruction in instructions)
            {
                if (!IsComponentUpdate(instruction))
                {
                    yield return instruction;
                    continue;
                }

                _componentCallsFound++;
                var copy = new MsilInstruction(OpCodes.Dup);
                // A jump to the call must land on the copy, or the stack is one short
                copy.Labels.UnionWith(instruction.Labels);
                instruction.Labels.Clear();
                copy.TryCatchOperations.AddRange(instruction.TryCatchOperations);
                instruction.TryCatchOperations.Clear();
                yield return copy;
                yield return new MsilInstruction(OpCodes.Call).InlineValue<MethodBase>(Hook(nameof(MeasureStart)));
                yield return instruction;
                yield return new MsilInstruction(OpCodes.Call).InlineValue<MethodBase>(Hook(nameof(MeasureStop)));
            }
        }

        private static bool IsComponentUpdate(MsilInstruction instruction)
        {
            if (instruction.OpCode != OpCodes.Callvirt || instruction.Operand is not MsilOperandInline<MethodBase> operand) return false;
            MethodBase called = operand.Value;
            return called.DeclaringType == typeof(MySessionComponentBase) && called.GetParameters().Length == 0
                && called.Name is "UpdateBeforeSimulation" or "Simulate" or "UpdateAfterSimulation";
        }

        public static void MeasureStart(MySessionComponentBase component)
        {
            CostRun run = _run;
            if (run == null || component == null) return;
            try
            {
                _component = component;
                run.Tally.Open(run.SessionRow(component.GetType()), component, Stopwatch.GetTimestamp());
            }
            catch (Exception ex)
            {
                Fail(ex);
            }
        }

        public static void MeasureStop()
        {
            CostRun run = _run;
            if (run == null) return;
            try
            {
                run.Tally.Close(_component, Stopwatch.GetTimestamp());
            }
            catch (Exception ex)
            {
                Fail(ex);
            }
        }

        private static void LogicStart(MyGameLogicComponent __instance, bool entityUpdate)
        {
            CostRun run = _run;
            // The game calls each logic twice, once for the block's own schedule and once for its own: only one runs it
            if (run == null || entityUpdate != __instance.EntityUpdate) return;
            try
            {
                if (Thread.CurrentThread.ManagedThreadId != run.GameThread)
                {
                    run.CountLogicOffThread();
                    return;
                }
                run.Tally.Open(run.LogicRow(__instance.GetType()), __instance, Stopwatch.GetTimestamp());
            }
            catch (Exception ex)
            {
                Fail(ex);
            }
        }

        private static void LogicStop(MyGameLogicComponent __instance)
        {
            CostRun run = _run;
            if (run == null || Thread.CurrentThread.ManagedThreadId != run.GameThread) return;
            try
            {
                run.Tally.Close(__instance, Stopwatch.GetTimestamp());
            }
            catch (Exception ex)
            {
                Fail(ex);
            }
        }

        private static void ReadTimers()
        {
            CostRun run = _run;
            if (run == null || Thread.CurrentThread.ManagedThreadId != run.GameThread) return;
            try
            {
                if (_gameTimers.GetValue(null) is Dictionary<string, MySimpleProfiler.MySimpleProfilingBlock> blocks) run.ReadGameTimers(blocks, _gameTimerTime);
            }
            catch (Exception ex)
            {
                Fail(ex);
            }
        }
    }
}
