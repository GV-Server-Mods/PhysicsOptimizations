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
        HoveringOrLockedToShip,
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
        Station,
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
                case AwakeReason.HoveringOrLockedToShip: return "thrust in gravity, or landing gear on a ship";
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
                case AwakeKind.Station: return "station grids";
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
}
