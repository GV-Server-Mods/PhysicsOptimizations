using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;

namespace PhysicsOptimizer.Modules
{
    /// <summary>A grid's speed when it was held, given back when it is let go.</summary>
    public readonly struct HeldMotion
    {
        public readonly float LinearX, LinearY, LinearZ, AngularX, AngularY, AngularZ;

        public HeldMotion(float linearX, float linearY, float linearZ, float angularX, float angularY, float angularZ)
        {
            LinearX = linearX;
            LinearY = linearY;
            LinearZ = linearZ;
            AngularX = angularX;
            AngularY = angularY;
            AngularZ = angularZ;
        }
    }

    /// <summary>What happens to a group Concealment has just concealed.</summary>
    public enum GroupVerdict
    {
        Hold,
        /// <summary>Joined to a station: the station holds it already.</summary>
        LeaveToStation,
        /// <summary>No grid with physics: nothing to hold.</summary>
        NothingToHold
    }

    /// <summary>What a held grid gets back when it is let go.</summary>
    public enum ReleaseKind
    {
        /// <summary>Gravity, a wake, and the speed and spin it had.</summary>
        Full,
        /// <summary>Gravity and a wake, at rest.</summary>
        Still,
        /// <summary>Gravity only: a station does not move.</summary>
        GravityOnly
    }

    /// <summary>Whether to ask Concealment to reveal a held grid that was hit, now.</summary>
    public enum SavedVerdict
    {
        Keep,
        LetGo,
        LetGoAtRest
    }

    public enum RevealAsk
    {
        Ask,
        /// <summary>Asked less than a second ago: try again later.</summary>
        Wait,
        /// <summary>Asked every time allowed, or no longer held: stop asking.</summary>
        GiveUp
    }

    /// <summary>How held craft afloat are kept still.</summary>
    public enum WaterHold
    {
        /// <summary>No Water Mod in the world.</summary>
        None,
        /// <summary>A Water Mod version this plugin knows: its update is skipped for held grids.</summary>
        UpdateSkipped,
        /// <summary>A version it does not know: Water Mod runs, but no push it makes reaches a held grid.</summary>
        PushBlocked
    }

    /// <summary>A held grid as a save keeps it, to be held again after a restart.</summary>
    public readonly struct SavedHold
    {
        public readonly long Id;
        public readonly HeldMotion Motion;
        public readonly double X, Y, Z;
        public readonly int Blocks;

        public SavedHold(long id, HeldMotion motion, double x, double y, double z, int blocks)
        {
            Id = id;
            Motion = motion;
            X = x;
            Y = y;
            Z = z;
            Blocks = blocks;
        }
    }

    /// <summary>
    /// The text a save keeps for the held grids. It carries the save's own game clock, so a value left from another save
    /// (an older save restored, a save made while the hold was off) is never used.
    /// </summary>
    public static class HoldSave
    {
        public const string Variable = "PhysicsOptimizer.ConcealedHold";
        private const string Version = "hold1";

        /// <summary>Game time from the save to the hold's start that still counts as the same load: 10 s.</summary>
        public const long LoadWindowTicks = 10L * 10_000_000L;

        public static string Encode(long saveClock, IEnumerable<SavedHold> holds)
        {
            var text = new StringBuilder(Version).Append(';').Append(saveClock.ToString(CultureInfo.InvariantCulture));
            foreach (SavedHold hold in holds)
            {
                HeldMotion m = hold.Motion;
                text.Append(';').Append(hold.Id.ToString(CultureInfo.InvariantCulture));
                foreach (float value in new[] { m.LinearX, m.LinearY, m.LinearZ, m.AngularX, m.AngularY, m.AngularZ })
                    text.Append(',').Append(value.ToString("R", CultureInfo.InvariantCulture));
                foreach (double value in new[] { hold.X, hold.Y, hold.Z })
                    text.Append(',').Append(value.ToString("R", CultureInfo.InvariantCulture));
                text.Append(',').Append(hold.Blocks.ToString(CultureInfo.InvariantCulture));
            }
            return text.ToString();
        }

        /// <summary>
        /// The holds of this save, or none when the text is from another save, another version or broken. The clock is the
        /// game time now; the save's own must be at most <paramref name="window"/> before it.
        /// </summary>
        public static List<SavedHold> Decode(string text, long clockNow, long window)
        {
            var holds = new List<SavedHold>();
            if (string.IsNullOrEmpty(text)) return holds;
            string[] parts = text.Split(';');
            if (parts.Length < 2 || parts[0] != Version || !long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long clock) || clockNow - clock < 0 || clockNow - clock > window)
                return holds;
            for (int i = 2; i < parts.Length; i++)
            {
                string[] v = parts[i].Split(',');
                if (v.Length != 11 || !long.TryParse(v[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long id)) return new List<SavedHold>();
                var f = new float[6];
                var d = new double[3];
                for (int k = 0; k < 6; k++)
                    if (!float.TryParse(v[1 + k], NumberStyles.Float, CultureInfo.InvariantCulture, out f[k]) || float.IsNaN(f[k]) || float.IsInfinity(f[k])) return new List<SavedHold>();
                for (int k = 0; k < 3; k++)
                    if (!double.TryParse(v[7 + k], NumberStyles.Float, CultureInfo.InvariantCulture, out d[k]) || double.IsNaN(d[k]) || double.IsInfinity(d[k])) return new List<SavedHold>();
                if (!int.TryParse(v[10], NumberStyles.Integer, CultureInfo.InvariantCulture, out int blocks)) return new List<SavedHold>();
                holds.Add(new SavedHold(id, new HeldMotion(f[0], f[1], f[2], f[3], f[4], f[5]), d[0], d[1], d[2], blocks));
            }
            return holds;
        }
    }

    public static class ConcealedHoldRules
    {
        /// <summary>Ticks between two re-holds of one grid after something woke it.</summary>
        public const long ReholdTicks = 60;

        /// <summary>How often a reveal is asked for after a hit before the grid is left held.</summary>
        public const int RevealTries = 10;

        /// <summary>Ticks after the start in which groups Concealment lists late are held (it lists a few ticks after concealing).</summary>
        public const long AdoptTicks = 120;

        /// <summary>Ticks between two reveal requests for one grid.</summary>
        public const long RevealRetryTicks = 60;

        /// <summary>A hit this long after the last reveal request starts the tries afresh.</summary>
        public const long RevealRestTicks = 600;

        public static GroupVerdict Judge(int stations, int withPhysics) =>
            stations > 0 ? GroupVerdict.LeaveToStation : withPhysics == 0 ? GroupVerdict.NothingToHold : GroupVerdict.Hold;

        /// <summary>A held grid is let go as soon as either fails.</summary>
        public static bool MayStayHeld(bool switchOn, bool stillConcealed) => switchOn && stillConcealed;

        /// <summary>How far a grid held from a save may be from where the save had it, in metres.</summary>
        public const double SavedSpotMetres = 0.5;

        /// <summary>Margin after Concealment's own start delay and conceal interval before a grid held from a save is let go.</summary>
        public const long SavedMarginTicks = 600;

        /// <summary>Concealment's start delay: it conceals nothing in its first 30 s.</summary>
        public const long ConcealmentStartTicks = 1800;

        /// <summary>A grid from a save is held again only when it is the same grid, still a ship, where the save had it.</summary>
        public static bool MatchesSave(bool isShip, int blocks, int savedBlocks, double metresFromSave) =>
            isShip && blocks == savedBlocks && metresFromSave <= SavedSpotMetres;

        /// <summary>The tick by which Concealment must have concealed a grid held from a save.</summary>
        public static long SavedDeadline(long now, long concealIntervalTicks) =>
            now + ConcealmentStartTicks + Math.Max(0, concealIntervalTicks) + SavedMarginTicks;

        /// <summary>
        /// A grid held from a save is not concealed yet. It is let go with its old speed when Concealment will not conceal
        /// it (switched off, a player near, the deadline past), and at rest when it is no longer the grid that was saved
        /// (moved by an admin, blocks added or lost): that speed no longer belongs to it.
        /// </summary>
        public static SavedVerdict JudgeFromSave(long now, long deadline, bool concealmentOn, bool playerNear, bool changed) =>
            changed ? SavedVerdict.LetGoAtRest
            : !concealmentOn || playerNear || now >= deadline ? SavedVerdict.LetGo
            : SavedVerdict.Keep;

        /// <summary>Ticks between two checks of the grids held from a save, so a player arriving frees them at once.</summary>
        public const long SavedCheckTicks = 10;

        /// <summary>Ticks the hold keeps its craft after Torch said the world unloads, waiting for the unload's own save.</summary>
        public const long UnloadWaitTicks = 300;

        /// <summary>
        /// How a held grid is let go. A grid that became a station gets its gravity back but no speed or wake: its body
        /// keeps the gravity it had for when it is a ship again. The rest of its group is let go standing still, since
        /// the station now holds it.
        /// </summary>
        public static ReleaseKind Kind(bool isStatic, bool groupHasStation) =>
            isStatic ? ReleaseKind.GravityOnly : groupHasStation ? ReleaseKind.Still : ReleaseKind.Full;

        /// <summary>A woken grid is held again only when it is awake now and was not just held again.</summary>
        public static bool ShouldRehold(bool awake, long now, long lastHeld) => awake && now - lastHeld >= ReholdTicks;

        public static string Status(int held, int fromSave, int heldEver, int released, int stationGroups, int reholds, int reveals, long waterSkips, long pushesBlocked, WaterHold water) =>
            string.Format(CultureInfo.InvariantCulture,
                "Active. Craft held now: {0:N0}, of which {1:N0} from the last save and not concealed yet. Since the world loaded: {2:N0} held, {3:N0} let go, {4:N0} groups left to their station, {5:N0} held again after something woke them, {6:N0} reveals asked for after a hit, {7:N0} Water Mod updates skipped, {8:N0} pushes on held craft blocked. {9}",
                held, fromSave, heldEver, released, stationGroups, reholds, reveals, waterSkips, pushesBlocked, WaterText(water));

        public static string WaterText(WaterHold water) => water switch
        {
            WaterHold.UpdateSkipped => "Water Mod: a version this plugin knows, so its update is skipped for held craft.",
            WaterHold.PushBlocked => "Water Mod: a version this plugin does not know, so it still runs on held craft, but none of its pushes reach them: craft afloat are held too.",
            _ => "No Water Mod found; pushes on held craft are blocked either way."
        };
    }

    /// <summary>
    /// The grids held now, by entity id, with the speed each had. Written on the game thread only; <see cref="Contains"/>
    /// and <see cref="Count"/> may be read from any thread (contact callbacks ask whether a grid is held). Count is kept
    /// apart: ConcurrentDictionary.Count takes every lock of the dictionary, and it is read on every contact.
    /// </summary>
    public sealed class HoldLedger
    {
        public sealed class Entry
        {
            public HeldMotion Saved;
            public object Group;
            public long LastHeld;
            public int RevealTries;
            public long LastRevealAsk = long.MinValue / 2;
            /// <summary>Held from the last save and not concealed yet: let go at this tick unless Concealment conceals it.</summary>
            public long SavedDeadline;
            public bool FromSave;
        }

        private readonly ConcurrentDictionary<long, Entry> _held = new();
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public bool Contains(long id) => _held.ContainsKey(id);

        public bool TryGet(long id, out Entry entry) => _held.TryGetValue(id, out entry);

        /// <summary>False when the grid is held already: its first speed is kept, never the zero it was held at.</summary>
        public bool TryHold(long id, HeldMotion saved, object group, long now)
        {
            if (!_held.TryAdd(id, new Entry { Saved = saved, Group = group, LastHeld = now })) return false;
            Interlocked.Increment(ref _count);
            return true;
        }

        /// <summary>A grid the last save held: held again until Concealment conceals it or the deadline passes.</summary>
        public bool TryHoldFromSave(long id, HeldMotion saved, long now, long deadline)
        {
            if (!_held.TryAdd(id, new Entry { Saved = saved, LastHeld = now, FromSave = true, SavedDeadline = deadline })) return false;
            Interlocked.Increment(ref _count);
            return true;
        }

        /// <summary>Concealment concealed a grid held from the save: from now on it is an ordinary held grid of that group.</summary>
        public void Concealed(long id, object group)
        {
            if (!_held.TryGetValue(id, out Entry entry) || !entry.FromSave) return;
            entry.FromSave = false;
            entry.Group = group;
        }

        public bool TryRelease(long id, out HeldMotion saved)
        {
            if (_held.TryRemove(id, out Entry entry))
            {
                Interlocked.Decrement(ref _count);
                saved = entry.Saved;
                return true;
            }
            saved = default;
            return false;
        }

        /// <summary>Every grid held now, for a release or a check that may take grids out while it runs.</summary>
        public void CopyIds(List<long> into)
        {
            into.Clear();
            foreach (KeyValuePair<long, Entry> pair in _held) into.Add(pair.Key);
        }

        /// <summary>True when the woken grid should be held again now, and notes the time.</summary>
        public bool TakeRehold(long id, bool awake, long now)
        {
            if (!_held.TryGetValue(id, out Entry entry) || !ConcealedHoldRules.ShouldRehold(awake, now, entry.LastHeld)) return false;
            entry.LastHeld = now;
            return true;
        }

        /// <summary>A new hit: once the grid has had no reveal request for a while, the tries start afresh.</summary>
        public void NoteHit(long id, long now)
        {
            if (_held.TryGetValue(id, out Entry entry) && now - entry.LastRevealAsk >= ConcealedHoldRules.RevealRestTicks) entry.RevealTries = 0;
        }

        /// <summary>Whether to ask for a reveal now; an Ask counts the try.</summary>
        public RevealAsk TakeRevealTry(long id, long now)
        {
            if (!_held.TryGetValue(id, out Entry entry) || entry.RevealTries >= ConcealedHoldRules.RevealTries) return RevealAsk.GiveUp;
            if (now - entry.LastRevealAsk < ConcealedHoldRules.RevealRetryTicks) return RevealAsk.Wait;
            entry.RevealTries++;
            entry.LastRevealAsk = now;
            return RevealAsk.Ask;
        }

        public void Clear()
        {
            _held.Clear();
            Volatile.Write(ref _count, 0);
        }
    }
}
