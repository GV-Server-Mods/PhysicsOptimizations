using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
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
    public enum RevealAsk
    {
        Ask,
        /// <summary>Asked less than a second ago: try again later.</summary>
        Wait,
        /// <summary>Asked every time allowed, or no longer held: stop asking.</summary>
        GiveUp
    }

    public static class ConcealedHoldRules
    {
        /// <summary>Ticks between two re-holds of one grid after something woke it.</summary>
        public const long ReholdTicks = 60;

        /// <summary>How often a reveal is asked for after a hit before the grid is left held.</summary>
        public const int RevealTries = 10;

        /// <summary>Ticks between two reveal requests for one grid.</summary>
        public const long RevealRetryTicks = 60;

        /// <summary>A hit this long after the last reveal request starts the tries afresh.</summary>
        public const long RevealRestTicks = 600;

        public static GroupVerdict Judge(int stations, int withPhysics) =>
            stations > 0 ? GroupVerdict.LeaveToStation : withPhysics == 0 ? GroupVerdict.NothingToHold : GroupVerdict.Hold;

        /// <summary>A held grid is let go as soon as either fails.</summary>
        public static bool MayStayHeld(bool switchOn, bool stillConcealed) => switchOn && stillConcealed;

        /// <summary>
        /// How a held grid is let go. A grid that became a station gets its gravity back but no speed or wake: its body
        /// keeps the gravity it had for when it is a ship again. The rest of its group is let go standing still, since
        /// the station now holds it.
        /// </summary>
        public static ReleaseKind Kind(bool isStatic, bool groupHasStation) =>
            isStatic ? ReleaseKind.GravityOnly : groupHasStation ? ReleaseKind.Still : ReleaseKind.Full;

        /// <summary>A woken grid is held again only when it is awake now and was not just held again.</summary>
        public static bool ShouldRehold(bool awake, long now, long lastHeld) => awake && now - lastHeld >= ReholdTicks;

        public static string Status(int held, int heldEver, int released, int stationGroups, int reholds, int reveals, long waterSkips) =>
            string.Format(CultureInfo.InvariantCulture,
                "Active. Craft held now: {0:N0}. Since the world loaded: {1:N0} held, {2:N0} let go, {3:N0} groups left to their station, {4:N0} held again after something woke them, {5:N0} reveals asked for after a hit, {6:N0} Water Mod updates skipped.",
                held, heldEver, released, stationGroups, reholds, reveals, waterSkips);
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
