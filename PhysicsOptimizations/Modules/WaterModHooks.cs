using System;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using Sandbox.Game.Entities;
using Torch.Managers.PatchManager;
using VRage.Game;
using VRage.Game.Components;

namespace PhysicsOptimizer.Modules
{
    /// <summary>
    /// Times Water Mod's work on each grid and tells its block checks from its light updates. It reads the mod's own
    /// fields before and after and changes none (see <see cref="WaterCheckRules"/> for what they mean).
    /// </summary>
    internal static class WaterModHooks
    {
        private const string GridClass = "Jakaria.Components.WaterPhysicsComponentGrid";
        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        private static Func<object, bool> _asked;
        private static Func<object, int> _countdown;
        private static Func<object, int> _interval;
        private static Func<object, double> _depth;
        private static Func<object, object> _water;
        private static Func<object, object> _blocks;
        private static CostRow _row;
        private static WaterTimer _before;

        /// <summary>Finds the class among the world's mod scripts, and says so in the report when it is not there.</summary>
        public static Type FindGridClass(CostRun run)
        {
            foreach (Assembly assembly in run.ModAssemblies)
            {
                Type type = assembly.GetType(GridClass, false);
                if (type == null) continue;
                run.Data.WaterLabel = run.LabelOf(assembly);
                return type;
            }
            run.Data.WaterStatus = "Not loaded in this world.";
            return null;
        }

        public static void Register(PatchContext ctx, CostRun run, Type type)
        {
            if (!typeof(MyGameLogicComponent).IsAssignableFrom(type)) throw new MissingMemberException(GridClass + " is no longer a game logic component");
            _asked = CostRun.Getter<bool>(Field(type, "NeedsRecalculateBuoyancy"));
            _countdown = CostRun.Getter<int>(Field(type, "_nextRecalculate"));
            _interval = CostRun.Getter<int>(Field(type, "_recalculateFrequency"));
            _depth = CostRun.Getter<double>(Field(type, "FluidDepth"));
            _water = CostRun.Getter<object>(Field(type, "ClosestWater"));
            _blocks = CostRun.Getter<object>(Field(type, "_blockVolumes"));

            MethodInfo update = type.GetMethod("UpdateAfter1", Any | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
            MethodRewritePattern pattern = CostHooks.Pattern(ctx, update, "Water Mod's UpdateAfter1");
            pattern.Prefixes.Add(typeof(WaterModHooks).GetMethod(nameof(GridStart), Any));
            pattern.Suffixes.Add(typeof(WaterModHooks).GetMethod(nameof(GridStop), Any));

            _row = run.Tally.AddRow(run.Data.WaterLabel, GridClass);
            run.Data.Water = new WaterCosts();
        }

        private static FieldInfo Field(Type type, string name) =>
            type.GetField(name, Any) ?? throw new MissingFieldException($"this version has no {name}");

        private static void GridStart(MyGameLogicComponent __instance)
        {
            CostRun run = CostHooks.Run;
            if (run == null || Thread.CurrentThread.ManagedThreadId != run.GameThread) return;
            try
            {
                _before = new WaterTimer(_asked(__instance), _countdown(__instance));
                run.Tally.Open(_row, __instance, Stopwatch.GetTimestamp());
            }
            catch (Exception ex)
            {
                CostHooks.Fail(ex);
            }
        }

        private static void GridStop(MyGameLogicComponent __instance)
        {
            CostRun run = CostHooks.Run;
            if (run == null || Thread.CurrentThread.ManagedThreadId != run.GameThread) return;
            try
            {
                long took = run.Tally.Close(__instance, Stopwatch.GetTimestamp());
                if (took < 0 || __instance.Entity is not MyCubeGrid grid) return;

                WaterCosts water = run.Data.Water;
                if (!water.Grids.TryGetValue(grid.EntityId, out WaterGridCounts counts))
                    water.Grids[grid.EntityId] = counts = new WaterGridCounts { EntityId = grid.EntityId, Name = grid.DisplayName };

                int blocks = grid.BlocksCount;
                bool near = grid.Physics != null && _water(__instance) != null && _depth(__instance) < grid.PositionComp.WorldVolume.Radius;
                var after = new WaterTimer(_asked(__instance), _countdown(__instance));
                WaterCheck check = WaterCheckRules.Classify(_before, after, _interval(__instance), near, counts.Blocks, blocks);
                counts.Kind = WaterCheckRules.KindOf(grid.IsStatic, grid.GridSizeEnum == MyCubeSize.Large);
                counts.Blocks = blocks;
                int looped = check == WaterCheck.None ? 0 : (_blocks(__instance) as Array)?.Length ?? 0;
                water.Add(counts, check, took, looped);
            }
            catch (Exception ex)
            {
                CostHooks.Fail(ex);
            }
        }
    }
}
