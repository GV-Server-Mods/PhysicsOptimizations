using System.Collections.Generic;

namespace PhysicsOptimizer.Modules
{
    /// <summary>Why Water Mod went through a grid's blocks on this tick, or that it did not.</summary>
    public enum WaterCheck
    {
        /// <summary>Only the light per-tick water maths ran.</summary>
        None,

        /// <summary>The grid's own interval was up.</summary>
        Scheduled,

        /// <summary>Ahead of the interval, after the grid lost blocks.</summary>
        BlocksLost,

        /// <summary>Ahead of the interval, after the grid gained blocks.</summary>
        BlocksAdded,

        /// <summary>Ahead of the interval for another reason, such as a grid that just spawned.</summary>
        OtherForced
    }

    /// <summary>The two fields of Water Mod's grid component that decide when it checks the blocks.</summary>
    public readonly struct WaterTimer
    {
        public WaterTimer(bool asked, int countdown)
        {
            Asked = asked;
            Countdown = countdown;
        }

        /// <summary>NeedsRecalculateBuoyancy: a check was asked for, whatever the countdown says.</summary>
        public bool Asked { get; }

        /// <summary>_nextRecalculate: ticks left to the scheduled check.</summary>
        public int Countdown { get; }
    }

    public enum WaterGridKind
    {
        Station,
        LargeShip,
        SmallGrid
    }

    /// <summary>
    /// Reads Water Mod's decision from outside. WaterPhysicsComponentGrid.UpdateAfter1 (3.25) counts down once per tick
    /// while the grid is near water, checks when the countdown is up or a check was asked for, then restarts the
    /// countdown from the interval and clears the request.
    /// </summary>
    public static class WaterCheckRules
    {
        /// <param name="before">The timer just before the update.</param>
        /// <param name="after">The timer just after it.</param>
        /// <param name="interval">_recalculateFrequency after the update.</param>
        /// <param name="nearWater">The grid's bounding sphere reaches the water surface.</param>
        /// <param name="blocksBefore">Blocks at this grid's previous update, or -1 if it has not been seen yet.</param>
        /// <param name="blocksNow">Blocks now.</param>
        public static WaterCheck Classify(WaterTimer before, WaterTimer after, int interval, bool nearWater, int blocksBefore, int blocksNow)
        {
            bool scheduled = before.Countdown <= 1;
            if (!nearWater || !(scheduled || before.Asked)) return WaterCheck.None;
            // A check always leaves the timer like this. A grid that stopped early keeps its old one.
            if (after.Asked || after.Countdown != interval) return WaterCheck.None;

            if (scheduled) return WaterCheck.Scheduled;
            if (blocksBefore < 0 || blocksNow == blocksBefore) return WaterCheck.OtherForced;
            return blocksNow < blocksBefore ? WaterCheck.BlocksLost : WaterCheck.BlocksAdded;
        }

        public static WaterGridKind KindOf(bool isStation, bool isLargeGrid) =>
            isStation ? WaterGridKind.Station : isLargeGrid ? WaterGridKind.LargeShip : WaterGridKind.SmallGrid;
    }

    /// <summary>Counts for one grid, or for one kind of grid. Times are Stopwatch ticks.</summary>
    public class WaterCounts
    {
        /// <summary>Every update Water Mod asked for, the skipped ones included.</summary>
        public long Updates;
        /// <summary>Updates WaterTrim kept from running. Their time is what deciding that took.</summary>
        public long Skipped;
        /// <summary>Updates that ran without their block check, because WaterTrim put it off.</summary>
        public long Held;
        public long Time;
        public long Checks;
        public long CheckTime;
        public long BlocksChecked;
        public long LostChecks;
        public long LostCheckTime;
        public long AddedChecks;
        public long OtherForcedChecks;

        public void Add(WaterCheck check, long time, int blocks)
        {
            Updates++;
            Time += time;
            if (check == WaterCheck.None) return;

            Checks++;
            CheckTime += time;
            BlocksChecked += blocks;
            if (check == WaterCheck.BlocksLost)
            {
                LostChecks++;
                LostCheckTime += time;
            }
            else if (check == WaterCheck.BlocksAdded) AddedChecks++;
            else if (check == WaterCheck.OtherForced) OtherForcedChecks++;
        }

        public void AddSkipped(long time)
        {
            Updates++;
            Skipped++;
            Time += time;
        }

        public void AddHeld(long time)
        {
            Add(WaterCheck.None, time, 0);
            Held++;
        }

        public virtual void Clear()
        {
            Updates = Skipped = Held = Time = Checks = CheckTime = BlocksChecked = 0;
            LostChecks = LostCheckTime = AddedChecks = OtherForcedChecks = 0;
        }
    }

    public sealed class WaterGridCounts : WaterCounts
    {
        public string Name;
        public long EntityId;
        public WaterGridKind Kind;

        /// <summary>Blocks at the last update, or -1 before the first.</summary>
        public int Blocks = -1;
    }

    /// <summary>Everything the report says about Water Mod's grids.</summary>
    public sealed class WaterCosts
    {
        private readonly WaterCounts[] _kinds = { new(), new(), new() };
        private int _stationChecksThisTick;

        /// <summary>By grid entity ID.</summary>
        public Dictionary<long, WaterGridCounts> Grids { get; } = new();

        /// <summary>The most stations checked on one tick: they load together, so they tend to line up.</summary>
        public int MostStationChecksInOneTick { get; private set; }

        public WaterCounts Kind(WaterGridKind kind) => _kinds[(int)kind];

        public void Add(WaterGridCounts grid, WaterCheck check, long time, int blocksChecked)
        {
            grid.Add(check, time, blocksChecked);
            _kinds[(int)grid.Kind].Add(check, time, blocksChecked);
            if (check != WaterCheck.None && grid.Kind == WaterGridKind.Station) _stationChecksThisTick++;
        }

        public void AddSkipped(WaterGridCounts grid, long time)
        {
            grid.AddSkipped(time);
            _kinds[(int)grid.Kind].AddSkipped(time);
        }

        public void AddHeld(WaterGridCounts grid, long time)
        {
            grid.AddHeld(time);
            _kinds[(int)grid.Kind].AddHeld(time);
        }

        public void EndTick()
        {
            if (_stationChecksThisTick > MostStationChecksInOneTick) MostStationChecksInOneTick = _stationChecksThisTick;
            _stationChecksThisTick = 0;
        }

        /// <summary>Zeroes the counts but keeps the grids, so their block counts carry over the warm-up.</summary>
        public void Clear()
        {
            foreach (WaterCounts kind in _kinds) kind.Clear();
            foreach (WaterGridCounts grid in Grids.Values) grid.Clear();
            _stationChecksThisTick = 0;
            MostStationChecksInOneTick = 0;
        }
    }
}
