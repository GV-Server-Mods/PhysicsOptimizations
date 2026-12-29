using System;

namespace PhysicsOptimizer.Modules
{
    /// <summary>What a station's Water Mod update does on this tick.</summary>
    public enum StationStep
    {
        /// <summary>Nothing runs.</summary>
        Skip,

        /// <summary>Water Mod's light maths only: depth, pressure, which water.</summary>
        Light,

        /// <summary>The light maths and the block check.</summary>
        Check
    }

    /// <summary>
    /// Hands each station its own place in the interval, so no two of the first <see cref="IntervalTicks"/> stations are
    /// checked on the same tick, however they were loaded.
    /// </summary>
    public sealed class StationSchedule
    {
        /// <summary>Between two light updates. Also the longest a request (blocks lost or added) waits.</summary>
        public const int LightTicks = 60;

        private readonly int _step;
        private int _next;

        public StationSchedule(int seconds)
        {
            IntervalTicks = Math.Max(1, seconds) * LightTicks;
            _step = SpreadStep(IntervalTicks);
        }

        public int IntervalTicks { get; }

        public StationPace Add(long now)
        {
            int phase = (int)((long)_next * _step % IntervalTicks);
            _next = (_next + 1) % IntervalTicks;
            return new StationPace(now, phase, IntervalTicks);
        }

        /// <summary>
        /// Near the golden ratio of the interval, so neighbours land far apart, and sharing no factor with it, so every
        /// tick is used once before any is used twice. The interval is a multiple of 60, so that holds within a second too.
        /// </summary>
        private static int SpreadStep(int interval)
        {
            int step = (int)Math.Round(interval * 0.618);
            while (CommonFactor(step, interval) != 1) step++;
            return step;
        }

        private static int CommonFactor(int a, int b) => b == 0 ? a : CommonFactor(b, a % b);
    }

    /// <summary>One station's place in the schedule.</summary>
    public sealed class StationPace
    {
        private readonly int _phase;
        private readonly int _interval;
        private long _second;
        private long _turn;
        private long _checkedAt;

        internal StationPace(long now, int phase, int interval)
        {
            _phase = phase;
            _interval = interval;
            _second = (now + phase) / StationSchedule.LightTicks;
            _turn = (now + phase) / interval;
            _checkedAt = now;
        }

        /// <summary>Ticks the latest check stands for, so damage that Water Mod deals per check keeps its rate.</summary>
        public int TicksCovered { get; private set; } = 1;

        /// <param name="now">The world's tick.</param>
        /// <param name="asked">Water Mod wants a check: blocks were lost or added, or one must be switched on or off.</param>
        public StationStep Next(long now, bool asked)
        {
            long second = (now + _phase) / StationSchedule.LightTicks;
            if (second == _second) return StationStep.Skip;
            _second = second;

            long turn = (now + _phase) / _interval;
            if (turn == _turn && !asked) return StationStep.Light;
            _turn = turn;
            TicksCovered = (int)Math.Max(1, Math.Min(_interval, now - _checkedAt));
            _checkedAt = now;
            return StationStep.Check;
        }
    }

    /// <summary>What becomes of a ship's block check on this tick.</summary>
    public enum ShipStep
    {
        /// <summary>Water Mod decides, as without the plugin.</summary>
        AsIs,

        /// <summary>A check that lost or added blocks asked for early is left to the next scheduled one.</summary>
        HoldRequest,

        /// <summary>The scheduled check is put off by one more interval.</summary>
        Wait,

        /// <summary>The check that was put off runs, and stands for two intervals.</summary>
        LateCheck
    }

    /// <summary>
    /// When a ship's blocks are checked. Water Mod works out lift, drag and centre of lift afresh from the blocks at each
    /// check and applies them every tick in between, so a later check delays a change and never loses one.
    /// </summary>
    public static class ShipRules
    {
        /// <summary>From this size on, Water Mod itself spaces a large grid's checks 4 ticks or more apart.</summary>
        public const int HalfRateBlocks = 500;

        /// <summary>
        /// True when a check was asked for although the scheduled one is still to come. The scheduled one sees the same
        /// blocks, at most one interval later. A grid that just appeared has no countdown yet, so its first check is never early.
        /// </summary>
        public static bool IsEarly(bool asked, int countdown) => asked && countdown > 1;
    }

    /// <summary>One large ship at half rate, for as long as it is in or near the water.</summary>
    public sealed class ShipPace
    {
        private bool _waited;
        private bool _asked;

        // The first check after reaching the water is not put off
        private bool _ready = true;

        /// <param name="asked">Water Mod wants a check now: blocks were lost or added.</param>
        /// <param name="countdown">Ticks to Water Mod's own scheduled check. At 1 or less it is due.</param>
        /// <param name="limitRequests">Early checks wait for Water Mod's own interval, never for the doubled one.</param>
        public ShipStep Next(bool asked, int countdown, bool limitRequests)
        {
            bool due = countdown <= 1;
            if (!asked && !due) return ShipStep.AsIs;
            if (!_ready && !_waited)
            {
                if (!due && limitRequests)
                {
                    _asked = true;
                    return ShipStep.HoldRequest;
                }
                if (!asked && !_asked)
                {
                    _waited = true;
                    return ShipStep.Wait;
                }
            }

            bool late = _waited;
            _ready = _waited = _asked = false;
            return late ? ShipStep.LateCheck : ShipStep.AsIs;
        }
    }

    /// <summary>
    /// Which grids no water can reach. Water Mod knows no terrain: to it the sea is a sphere with waves and a tide, also
    /// under the hills. So the height of a grid's lowest point is all that counts, not what is below it.
    /// </summary>
    public static class DryLandRules
    {
        /// <summary>A dry grid still gets one update in this many ticks, so its depth reading stays fresh for parachutes and displays.</summary>
        public const int RefreshTicks = 10;

        /// <summary>Water Mod's wave noise stays within -1 to 1; this leaves room.</summary>
        internal const double NoiseLimit = 1.25;
        private const double Margin = 1.0;

        /// <summary>Distance from the planet's centre that no wave can pass.</summary>
        public static double HighestWater(double radius, double waveHeight, double weatherMultiplier, double tideHeight) =>
            radius + Math.Abs(waveHeight * weatherMultiplier) * NoiseLimit + Math.Abs(tideHeight) + Margin;

        /// <summary>
        /// True when a point set whose centre is <paramref name="centre"/> from the planet's centre, and that reaches at
        /// most <paramref name="reach"/> down from there, is out of the water. False for anything that is not a number.
        /// </summary>
        public static bool IsAbove(double centre, double reach, double highestWater) => centre - reach > highestWater;

        /// <summary>Spreads the refreshes of dry grids over the ticks.</summary>
        public static bool IsRefresh(long now, long entityId) => (now + (uint)entityId.GetHashCode()) % RefreshTicks == 0;
    }
}
