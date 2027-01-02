using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using Havok;
using Sandbox.Engine.Physics;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Torch.Managers.PatchManager;
using Torch.Managers.PatchManager.MSIL;
using VRage.ModAPI;
using VRageMath.Spatial;

namespace PhysicsOptimizer.Modules
{
    /// <summary>
    /// The physics part of a server cost run: clocks on each part of MyPhysics.Simulate, on the pieces of the Havok step,
    /// on each cluster stepped on its own, on the contact callbacks and on moving each body after the step. Applied and
    /// removed with the rest of the run's hooks; nothing here is patched while no run is measuring.
    ///
    /// Havok steps all clusters at once on its threads, so a cluster's own time does not exist there. One tick in
    /// <see cref="SampleEvery"/>, one cluster is stepped on its own first with the game's own StepSingleWorld (what its
    /// measured and one-by-one steps use) and left out of the joint step that follows, so each cluster is still stepped
    /// exactly once a tick.
    /// </summary>
    internal static class PhysicsHooks
    {
        public const int SampleEvery = 5;

        private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private const BindingFlags AnyStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        private static Func<MyPhysics, int, int, bool> _isActive;
        private static Action<MyPhysics, HkWorld> _stepOne;
        private static int _activeCalls, _initCalls, _finishCalls, _jobCalls;
        private static bool _canStepAlone;

        /// <summary>The clusters stepped on their own this tick, which the joint step must pass over.</summary>
        private static readonly HashSet<int> SteppedAlone = new();

        [ThreadStatic] private static long _contactStart;
        [ThreadStatic] private static PhysicsRun.GridCount _contactOpen;

        private static long _moveStart;
        private static long _oneStart;

        /// <summary>The run's physics part, or null: every hook reads this first. It goes null at once when a hook fails.</summary>
        private static PhysicsRun Run => CostHooks.Run?.Physics;

        /// <summary>For Grid Defender's contact prefix, which times itself while physics is measured.</summary>
        public static bool Measuring => CostHooks.Run?.Physics != null;

        public static void AddDefenderTime(long ticks) => Run?.AddDefender(ticks);

        /// <summary>Applies what can be applied; each part that fails leaves a note and the rest still runs.</summary>
        public static void Apply(PatchManager patches, CostRun run, Func<string, Action<PatchContext>, bool> tryApply)
        {
            var physics = new PhysicsRun(run);
            run.Physics = physics;
            _stepOne = null;
            _isActive = null;
            Type type = typeof(MyPhysics);

            bool parts = tryApply("The parts of the physics", ctx =>
            {
                Pair(ctx, type.GetMethod("Simulate", AnyInstance, null, Type.EmptyTypes, null), "MyPhysics.Simulate", nameof(WholeStart), nameof(WholeStop));
                Pair(ctx, type.GetMethod("ProcessCollisionFilterRefreshes", AnyStatic, null, Type.EmptyTypes, null), "MyPhysics.ProcessCollisionFilterRefreshes", nameof(FiltersStart), nameof(FiltersStop));
                Pair(ctx, type.GetMethod("ExecuteParallelRayCasts", AnyInstance, null, Type.EmptyTypes, null), "MyPhysics.ExecuteParallelRayCasts", nameof(RaysStart), nameof(RaysStop));
                Pair(ctx, type.GetMethod("StepWorlds", AnyInstance, null, Type.EmptyTypes, null), "MyPhysics.StepWorlds", nameof(StepStart), nameof(StepStop));
                Pair(ctx, type.GetMethod("UpdateActiveRigidBodies", AnyInstance, null, Type.EmptyTypes, null), "MyPhysics.UpdateActiveRigidBodies", nameof(MovingStart), nameof(MovingStop));
                Pair(ctx, type.GetMethod("UpdateCharacters", AnyInstance, null, Type.EmptyTypes, null), "MyPhysics.UpdateCharacters", nameof(CharactersStart), nameof(CharactersStop));
                Pair(ctx, type.GetMethod("EnsureClusterSpace", AnyInstance, null, Type.EmptyTypes, null), "MyPhysics.EnsureClusterSpace", nameof(UpkeepStart), nameof(UpkeepStop));
            });
            if (!parts)
            {
                run.Physics = null;
                run.Data.PhysicsStatus = "The physics could not be split, see NOTES.";
                return;
            }

            tryApply("Each cluster's step", ctx =>
            {
                MethodInfo one = type.GetMethod("StepSingleWorld", AnyInstance, null, new[] { typeof(HkWorld) }, null);
                Pair(ctx, one, "MyPhysics.StepSingleWorld", nameof(OneStart), nameof(OneStop));
                _stepOne = (Action<MyPhysics, HkWorld>)Delegate.CreateDelegate(typeof(Action<MyPhysics, HkWorld>), one);
            });

            _canStepAlone = false;
            bool joint = tryApply("The joint step of all clusters", ctx =>
            {
                MethodInfo active = type.GetMethod("IsClusterActive", AnyInstance, null, new[] { typeof(int), typeof(int) }, null)
                    ?? throw new MissingMethodException("MyPhysics.IsClusterActive was not found");
                _isActive = (Func<MyPhysics, int, int, bool>)Delegate.CreateDelegate(typeof(Func<MyPhysics, int, int, bool>), active);
                _activeCalls = _initCalls = _finishCalls = _jobCalls = 0;
                MethodInfo parallel = type.GetMethod("StepWorldsParallel", AnyInstance, null, Type.EmptyTypes, null);
                MethodRewritePattern pattern = CostHooks.Pattern(ctx, parallel, "MyPhysics.StepWorldsParallel");
                pattern.Transpilers.Add(Hook(nameof(WrapJointStep)));
                pattern.Prefixes.Add(Hook(nameof(StepOneAlone)));
                pattern.Suffixes.Add(Hook(nameof(JointStepDone)));
            });
            if (joint)
            {
                // Without both cluster checks replaced, a cluster stepped alone would be stepped twice
                if (_activeCalls != 2 || _initCalls != 1 || _finishCalls != 1)
                    physics.Data.Notes.Add($"The joint step is not the one this plugin knows ({_activeCalls} cluster checks, {_initCalls} starts, {_finishCalls} finishes), so no cluster is stepped alone.");
                else if (_stepOne == null)
                    physics.Data.Notes.Add("StepSingleWorld could not be timed, so no cluster is stepped alone.");
                else if (ForeignSkip(patches, type.GetMethod("StepWorldsParallel", AnyInstance, null, Type.EmptyTypes, null)) is string owner)
                    physics.Data.Notes.Add($"{owner} can replace the joint step, so no cluster is stepped alone.");
                else _canStepAlone = true;
            }

            tryApply("Contact points", ctx =>
            {
                MethodInfo contact = typeof(MyGridPhysics).GetMethod("RigidBody_ContactPointCallback", AnyInstance, null, new[] { typeof(HkContactPointEvent).MakeByRefType() }, null);
                Pair(ctx, contact, "MyGridPhysics.RigidBody_ContactPointCallback", nameof(ContactStart), nameof(ContactStop));
            });

            tryApply("Moving bodies after the step", ctx =>
            {
                MethodInfo move = typeof(MyPhysicsBody).GetMethod("OnMotionDynamic", AnyInstance, null, Type.EmptyTypes, null);
                Pair(ctx, move, "MyPhysicsBody.OnMotionDynamic", nameof(MoveStart), nameof(MoveStop));
            });
        }

        public static void Reset()
        {
            SteppedAlone.Clear();
            _canStepAlone = false;
        }

        private static void Pair(PatchContext ctx, MethodInfo target, string name, string start, string stop)
        {
            MethodRewritePattern pattern = CostHooks.Pattern(ctx, target, name);
            pattern.Prefixes.Add(Hook(start));
            pattern.Suffixes.Add(Hook(stop));
        }

        private static MethodInfo Hook(string name) => typeof(PhysicsHooks).GetMethod(name, AnyStatic) ?? throw new MissingMethodException(name);

        /// <summary>Another plugin's prefix that can skip the joint step, or null.</summary>
        private static string ForeignSkip(PatchManager patches, MethodBase target)
        {
            MethodRewritePattern pattern = patches.GetPattern(target);
            MethodInfo foreign = pattern.Prefixes.FirstOrDefault(p => p.DeclaringType?.Assembly != typeof(PhysicsHooks).Assembly && p.ReturnType == typeof(bool));
            return foreign == null ? null : foreign.DeclaringType?.Assembly.GetName().Name ?? "another plugin";
        }

        private static bool OnGameThread(PhysicsRun run) => Thread.CurrentThread.ManagedThreadId == run.GameThread;

        private static void Guard(Action<PhysicsRun, long> action)
        {
            PhysicsRun run = Run;
            if (run == null || !OnGameThread(run)) return;
            try
            {
                action(run, Stopwatch.GetTimestamp());
            }
            catch (Exception ex)
            {
                CostHooks.Fail(ex);
            }
        }

        private static void WholeStart()
        {
            SteppedAlone.Clear();
            Guard((run, now) => run.TickStarts(now));
        }

        private static void WholeStop() => Guard((run, now) => run.TickEnds(now));
        private static void FiltersStart() => Guard((run, now) => run.Open(PhysicsPart.Filters, now, true));
        private static void FiltersStop() => Guard((run, now) => run.Close(PhysicsPart.Filters, now));
        private static void RaysStart() => Guard((run, now) => run.Open(PhysicsPart.RayCasts, now, false));
        private static void RaysStop() => Guard((run, now) => run.Close(PhysicsPart.RayCasts, now));
        private static void StepStart() => Guard((run, now) => run.Open(PhysicsPart.Step, now, false));
        private static void StepStop() => Guard((run, now) => run.StepEnds(now));
        private static void MovingStart() => Guard((run, now) => run.MovingStarts(now));
        private static void MovingStop() => Guard((run, now) => run.Close(PhysicsPart.Moving, now));
        private static void CharactersStart() => Guard((run, now) => run.Open(PhysicsPart.Characters, now, false));
        private static void CharactersStop() => Guard((run, now) => run.Close(PhysicsPart.Characters, now));
        private static void UpkeepStart() => Guard((run, now) => run.Open(PhysicsPart.Upkeep, now, false));
        private static void UpkeepStop() => Guard((run, now) => run.Close(PhysicsPart.Upkeep, now));

        private static void OneStart()
        {
            PhysicsRun run = Run;
            if (run != null && OnGameThread(run)) _oneStart = Stopwatch.GetTimestamp();
        }

        private static void OneStop(HkWorld world)
        {
            PhysicsRun run = Run;
            if (run == null || !OnGameThread(run) || _oneStart == 0) return;
            long now = Stopwatch.GetTimestamp();
            long took = now - _oneStart;
            _oneStart = 0;
            try
            {
                run.ClusterStepped(world, took, now);
            }
            catch (Exception ex)
            {
                CostHooks.Fail(ex);
            }
        }

        /// <summary>One tick in <see cref="SampleEvery"/>: the cluster timed longest ago is stepped alone, before the joint step.</summary>
        private static void StepOneAlone(MyPhysics __instance)
        {
            PhysicsRun run = Run;
            if (run == null || !OnGameThread(run)) return;
            run.Data.Parallel = true;
            if (!_canStepAlone || !run.Measuring || ++run.JointSteps % SampleEvery != 0) return;

            HkWorld world = null;
            int id = -1;
            try
            {
                long oldest = long.MaxValue;
                foreach (MyClusterTree.MyCluster cluster in MyPhysics.Clusters.GetClusters())
                {
                    if (cluster.UserData is not HkWorld candidate || candidate.IsDisposed) continue;
                    if (!_isActive(__instance, cluster.ClusterId, candidate.CharacterRigidBodies.Count)) continue;
                    long last = run.LastTimed(cluster.ClusterId);
                    if (last < oldest || (last == oldest && world != null && candidate.ActiveRigidBodies.Count > world.ActiveRigidBodies.Count))
                    {
                        oldest = last;
                        world = candidate;
                        id = cluster.ClusterId;
                    }
                }
            }
            catch (Exception ex)
            {
                CostHooks.Fail(ex);
                return;
            }
            if (world == null) return;

            // Passed over by the joint step even if its own step throws: stepping it twice would be worse
            SteppedAlone.Add(id);
            run.SampledTick = true;
            run.ForceTiming(world);
            try
            {
                _stepOne(__instance, world);
            }
            catch (Exception ex)
            {
                // The joint step still runs for the others; the measuring ends
                CostHooks.Fail(ex);
            }
        }

        private static void JointStepDone() => SteppedAlone.Clear();

        /// <summary>Puts a clock on the joint step's pieces and lets a cluster stepped alone be passed over. The calls stay the game's own.</summary>
        private static IEnumerable<MsilInstruction> WrapJointStep(IEnumerable<MsilInstruction> instructions)
        {
            foreach (MsilInstruction instruction in instructions)
            {
                MethodInfo wrapper = WrapperFor(instruction);
                if (wrapper == null)
                {
                    yield return instruction;
                    continue;
                }
                var call = new MsilInstruction(OpCodes.Call).InlineValue<MethodBase>(wrapper);
                call.Labels.UnionWith(instruction.Labels);
                call.TryCatchOperations.AddRange(instruction.TryCatchOperations);
                yield return call;
            }
        }

        private static MethodInfo WrapperFor(MsilInstruction instruction)
        {
            if ((instruction.OpCode != OpCodes.Call && instruction.OpCode != OpCodes.Callvirt) || instruction.Operand is not MsilOperandInline<MethodBase> operand) return null;
            MethodBase called = operand.Value;
            if (called.DeclaringType == typeof(MyPhysics) && called.Name == "IsClusterActive")
            {
                _activeCalls++;
                return Hook(nameof(ClusterActive));
            }
            if (called.DeclaringType == typeof(HkWorld) && called.Name == "InitMtStep")
            {
                _initCalls++;
                return Hook(nameof(StartCluster));
            }
            if (called.DeclaringType == typeof(HkWorld) && called.Name == "FinishMtStep")
            {
                _finishCalls++;
                return Hook(nameof(FinishCluster));
            }
            if (called.DeclaringType == typeof(HkJobQueue) && called.Name == "ProcessAllJobs")
            {
                _jobCalls++;
                return Hook(nameof(RunJobs));
            }
            if (called.DeclaringType == typeof(HkJobThreadPool) && called.Name == "WaitForCompletion")
            {
                _jobCalls++;
                return Hook(nameof(WaitJobs));
            }
            return null;
        }

        private static bool ClusterActive(MyPhysics physics, int clusterId, int characters) =>
            !SteppedAlone.Contains(clusterId) && _isActive(physics, clusterId, characters);

        private static bool StartCluster(HkWorld world, HkJobQueue queue, float seconds)
        {
            long start = Stopwatch.GetTimestamp();
            bool started = world.InitMtStep(queue, seconds);
            Run?.AddPart(PhysicsPart.StartClusters, Stopwatch.GetTimestamp() - start);
            return started;
        }

        private static bool FinishCluster(HkWorld world, HkJobQueue queue, HkJobThreadPool pool)
        {
            long start = Stopwatch.GetTimestamp();
            bool finished = world.FinishMtStep(queue, pool);
            Run?.ClusterFinished(world, Stopwatch.GetTimestamp() - start);
            return finished;
        }

        private static void RunJobs(HkJobQueue queue)
        {
            long start = Stopwatch.GetTimestamp();
            queue.ProcessAllJobs();
            Run?.AddPart(PhysicsPart.Jobs, Stopwatch.GetTimestamp() - start);
        }

        private static void WaitJobs(HkJobThreadPool pool)
        {
            long start = Stopwatch.GetTimestamp();
            pool.WaitForCompletion();
            Run?.AddPart(PhysicsPart.Jobs, Stopwatch.GetTimestamp() - start);
        }

        /// <summary>Havok's threads and the game thread: counts the contact point for its grid, by what it touches.</summary>
        private static void ContactStart(MyGridPhysics __instance, ref HkContactPointEvent value)
        {
            PhysicsRun run = Run;
            if (run == null) return;
            long start = Stopwatch.GetTimestamp();
            try
            {
                if (__instance.Entity is not MyCubeGrid grid) return;
                IMyEntity other = value.GetOtherEntity(grid);
                int kind = other is MyVoxelBase ? 0 : other is MyCubeGrid ? 1 : 2;
                _contactOpen = run.CountContact(grid.EntityId, kind, value.IsToi, start);
                _contactStart = Stopwatch.GetTimestamp();
            }
            catch (Exception)
            {
                // A body leaving the world mid-step: that one contact is not counted
                _contactOpen = null;
            }
        }

        private static void ContactStop()
        {
            PhysicsRun.GridCount open = _contactOpen;
            if (open == null) return;
            _contactOpen = null;
            Run?.ContactDone(open, Stopwatch.GetTimestamp() - _contactStart);
        }

        private static void MoveStart()
        {
            PhysicsRun run = Run;
            if (run != null && OnGameThread(run)) _moveStart = Stopwatch.GetTimestamp();
        }

        private static void MoveStop(MyPhysicsBody __instance)
        {
            PhysicsRun run = Run;
            if (run == null || _moveStart == 0 || !OnGameThread(run)) return;
            long took = Stopwatch.GetTimestamp() - _moveStart;
            _moveStart = 0;
            try
            {
                run.BodyMoved(__instance, took);
            }
            catch (Exception ex)
            {
                CostHooks.Fail(ex);
            }
        }
    }
}
