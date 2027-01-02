using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace PhysicsOptimizer.Modules
{
    /// <summary>What keeps a grid awake, as the last sleep check found it. One per grid, recorded once a second.</summary>
    public enum AwakeReason : byte
    {
        /// <summary>Nothing: the grid may sleep (or Havok has it asleep).</summary>
        None,
        NotCheckedYet,
        SleepOff,
        Piloted,
        Moving,
        ThrustInGravity,
        LockedToShip,
        ThrustOverride,
        AfloatWithThrust,
        TerrainContact,
        DeepTerrainContact,
        MovingTerrainContact,
        Clanging,
        BeingPushedApart,
        HandbrakeReleased,
        CountingDown,
        PausedAfterRewakes,
        NotHeldUp,
        Wheel,
        ConcealedHold,
    }

    /// <summary>What an awake body is.</summary>
    public enum AwakeKind : byte
    {
        LargeShip,
        SmallShip,
        Wheel,
        Part,
        Character,
        FloatingObject,
        Debris,
        Other,
    }

    /// <summary>
    /// Game-free rules for letting craft that rest quietly on terrain sleep, while deep or moving contact keeps them awake
    /// so push-apart can still free them (GVK-Settings#977).
    /// </summary>
    public static class SleepContactRules
    {
        /// <summary>The old rule: after terrain contact this recent the plugin does not put a grid to sleep.</summary>
        public const ulong AnyContactFrames = 30;

        /// <summary>Deep or moving contact this recent keeps a grid awake: a whole sleep check apart, so none slips between two.</summary>
        public const ulong HardContactFrames = 60;

        /// <summary>A push-apart this recent keeps the grid awake while it settles.</summary>
        public const ulong RecentPushFrames = 120;

        public const float DefaultMaxDepth = 0.05f;
        public const float DefaultMaxSpeed = 0.10f;

        /// <summary>
        /// Penetration that counts as deep. Never deeper than what push-apart acts on (its embedded depth, and the depth a
        /// grid with its centre in rock needs), so every grid push-apart could rescue stays awake.
        /// </summary>
        public static float DeepMeters(float configured, float pushApartEmbeddedDepth)
        {
            float limit = Math.Min(Math.Max(0f, configured), PushApartRules.EmbeddedMinPenetrationMeters);
            // Embedded depth 0 makes push-apart treat any penetration over 1 mm as wedged
            return Math.Min(limit, pushApartEmbeddedDepth > 0f ? pushApartEmbeddedDepth : 0.001f);
        }

        /// <summary>Stamped at <paramref name="last"/>, and no more than <paramref name="window"/> frames before <paramref name="now"/>.</summary>
        public static bool IsWithin(ulong last, ulong now, ulong window) => now >= last && now - last <= window;

        /// <summary>Pressed in at least <paramref name="deepMeters"/>. Havok distance below 0 is penetration.</summary>
        public static bool IsDeep(float havokDistance, float deepMeters) => havokDistance < 0f && -havokDistance >= deepMeters;

        /// <summary>Hitting, scraping off or bouncing on the terrain, not resting on it.</summary>
        public static bool IsMoving(float separatingVelocity, float maxSpeed) => Math.Abs(separatingVelocity) >= Math.Max(0.001f, maxSpeed);

        /// <summary>
        /// What the terrain does to the sleep decision. With the quiet rule off, any recent touch blocks sleep, as before.
        /// With it on, only deep or moving contact, clanging, or a push-apart in progress does.
        /// </summary>
        public static AwakeReason TerrainVerdict(bool quietRule, bool anyContact, bool deepContact, bool movingContact, bool clanging, bool beingPushed)
        {
            if (!quietRule) return anyContact ? AwakeReason.TerrainContact : AwakeReason.None;
            if (deepContact) return AwakeReason.DeepTerrainContact;
            if (movingContact) return AwakeReason.MovingTerrainContact;
            if (clanging) return AwakeReason.Clanging;
            if (beingPushed) return AwakeReason.BeingPushedApart;
            return AwakeReason.None;
        }

        /// <summary>True for the reasons the terrain gives, the ones the quiet rule decides.</summary>
        public static bool IsTerrainReason(AwakeReason reason) =>
            reason == AwakeReason.TerrainContact || reason == AwakeReason.DeepTerrainContact || reason == AwakeReason.MovingTerrainContact
            || reason == AwakeReason.Clanging || reason == AwakeReason.BeingPushedApart;

        public static string Describe(AwakeReason reason)
        {
            switch (reason)
            {
                case AwakeReason.None: return "free to sleep (Havok decides)";
                case AwakeReason.NotCheckedYet: return "not checked yet";
                case AwakeReason.SleepOff: return "Rigid Body Sleep is off";
                case AwakeReason.Piloted: return "piloted or on autopilot";
                case AwakeReason.Moving: return "moving";
                case AwakeReason.ThrustInGravity: return "thrusters holding it up in gravity";
                case AwakeReason.LockedToShip: return "landing gear locked to a ship";
                case AwakeReason.ThrustOverride: return "thrust override set";
                case AwakeReason.AfloatWithThrust: return "afloat, thrusters firing";
                case AwakeReason.TerrainContact: return "touching terrain (quiet terrain sleep off)";
                case AwakeReason.DeepTerrainContact: return "pressed deep into terrain";
                case AwakeReason.MovingTerrainContact: return "grinding or bouncing on terrain";
                case AwakeReason.Clanging: return "clanging";
                case AwakeReason.BeingPushedApart: return "push-apart is freeing it";
                case AwakeReason.HandbrakeReleased: return "handbrake released";
                case AwakeReason.CountingDown: return "still, counting down to sleep";
                case AwakeReason.PausedAfterRewakes: return "kept waking, sleep paused";
                case AwakeReason.NotHeldUp: return "nothing found holding it up";
                case AwakeReason.Wheel: return "wheel, sleeps with its vehicle";
                case AwakeReason.ConcealedHold: return "concealed craft hold";
                default: return reason.ToString();
            }
        }

        public static string Describe(AwakeKind kind)
        {
            switch (kind)
            {
                case AwakeKind.LargeShip: return "large ship grids";
                case AwakeKind.SmallShip: return "small ship grids";
                case AwakeKind.Wheel: return "wheels";
                case AwakeKind.Part: return "rotor, hinge and piston parts";
                case AwakeKind.Character: return "characters";
                case AwakeKind.FloatingObject: return "floating objects";
                case AwakeKind.Debris: return "debris";
                default: return "other";
            }
        }
    }

    /// <summary>
    /// Deep and moving contact is noted only while the switches allow it. Until they have allowed it for a whole contact
    /// window, a ship stuck in the rock has no such notes yet, so the old any-contact rule decides. Told every frame whether
    /// noting is on; a gap in the frames (the master switch off) starts the wait over. Game thread.
    /// </summary>
    public sealed class QuietWarmUp
    {
        /// <summary>Frames the game may skip between two updates without it counting as a gap.</summary>
        public const ulong AllowedGapFrames = 10;

        private ulong _since;
        private ulong _seen;

        public void Observe(bool noting, ulong now)
        {
            if (!noting || now == 0)
            {
                _since = 0;
                return;
            }
            if (_since == 0 || !SleepContactRules.IsWithin(_seen, now, AllowedGapFrames)) _since = now;
            _seen = now;
        }

        /// <summary>Deep and moving contact has been noted for a whole window, up to now.</summary>
        public bool Ready(ulong now) =>
            _since != 0 && SleepContactRules.IsWithin(_seen, now, AllowedGapFrames) && now - _since >= SleepContactRules.HardContactFrames;
    }

    /// <summary>One awake grid in the awake list.</summary>
    public sealed class AwakeGrid
    {
        public string Name;
        public long Id;
        public int Blocks;
        public AwakeKind Kind;
        public AwakeReason Reason;
    }

    /// <summary>Counts awake bodies by kind and awake grids by reason, and writes the awake list. Game-free.</summary>
    public sealed class AwakeTally
    {
        private readonly int[] _bodies = new int[Enum.GetValues(typeof(AwakeKind)).Length];
        private readonly HashSet<long> _seen = new HashSet<long>();

        public int Bodies { get; private set; }
        public int Clusters;
        public readonly List<AwakeGrid> Grids = new List<AwakeGrid>();

        public int BodiesOf(AwakeKind kind) => _bodies[(int)kind];

        public void AddBody(AwakeKind kind)
        {
            Bodies++;
            _bodies[(int)kind]++;
        }

        /// <summary>A grid with two awake bodies is listed once. Returns false if it was already listed.</summary>
        public bool AddGrid(long id, string name, int blocks, AwakeKind kind, AwakeReason reason)
        {
            if (!_seen.Add(id)) return false;
            // Player names go into the Server Costs report and chat: the report's cleaning keeps them on one line
            string clean = CostReport.Clean(name);
            Grids.Add(new AwakeGrid { Id = id, Name = clean.Length > 0 ? clean : "(no name)", Blocks = blocks, Kind = kind, Reason = reason });
            return true;
        }

        /// <summary>The list: totals, bodies by kind, grids by reason, then the largest grids with their reason.</summary>
        public List<string> Lines(int maxGrids)
        {
            var lines = new List<string>();
            lines.Add(string.Format(CultureInfo.InvariantCulture, "{0:N0} awake bodies in {1:N0} physics clusters, {2:N0} of them grids", Bodies, Clusters, Grids.Count));
            foreach (AwakeKind kind in Enum.GetValues(typeof(AwakeKind)))
            {
                if (_bodies[(int)kind] > 0) lines.Add(string.Format(CultureInfo.InvariantCulture, "  {0,6:N0}  {1}", _bodies[(int)kind], SleepContactRules.Describe(kind)));
            }
            if (Grids.Count == 0) return lines;

            lines.Add("Awake grids by what keeps them awake:");
            foreach (var group in Grids.GroupBy(g => g.Reason).OrderByDescending(g => g.Count()).ThenBy(g => g.Key))
            {
                lines.Add(string.Format(CultureInfo.InvariantCulture, "  {0,6:N0}  {1}", group.Count(), SleepContactRules.Describe(group.Key)));
            }

            int shown = Math.Min(Math.Max(0, maxGrids), Grids.Count);
            if (shown == 0) return lines;
            lines.Add(string.Format(CultureInfo.InvariantCulture, "Largest {0} awake grids:", shown));
            foreach (AwakeGrid grid in Grids.OrderByDescending(g => g.Blocks).ThenBy(g => g.Id).Take(shown))
            {
                lines.Add(string.Format(CultureInfo.InvariantCulture, "  {0,6:N0} blocks  {1} ({2}), {3}: {4}", grid.Blocks, grid.Name, grid.Id, SleepContactRules.Describe(grid.Kind).TrimEnd('s'), SleepContactRules.Describe(grid.Reason)));
            }
            return lines;
        }
    }
}
