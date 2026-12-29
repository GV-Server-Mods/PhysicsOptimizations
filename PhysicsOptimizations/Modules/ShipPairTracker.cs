using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;

namespace PhysicsOptimizer.Modules
{
    /// <summary>Two grids or builds touching each other, whichever way round they are named.</summary>
    public readonly struct ShipPair : IEquatable<ShipPair>
    {
        public readonly long Low;
        public readonly long High;

        public ShipPair(long a, long b)
        {
            Low = Math.Min(a, b);
            High = Math.Max(a, b);
        }

        public bool Equals(ShipPair other) => Low == other.Low && High == other.High;
        public override bool Equals(object obj) => obj is ShipPair other && Equals(other);
        public override int GetHashCode() => unchecked((Low.GetHashCode() * 397) ^ High.GetHashCode());
    }

    /// <summary>Why a stuck pair is left alone.</summary>
    public enum PairHold
    {
        None,
        /// <summary>The two are held together by a connector, landing gear or a joint.</summary>
        Joined,
        Station,
        /// <summary>One of them is held by a third ship.</summary>
        Docked,
        /// <summary>A ship in a station whose landing gear is locked to the ground.</summary>
        GearLocked
    }

    public enum PairAction
    {
        Hold,
        Push,
        Anchor,
        GiveUp
    }

    public struct PairDecision
    {
        public ShipPair Pair;
        public PairAction Action;
        public PairHold Hold;
        public int Attempt;
        public int ClangRate;
        /// <summary>The first decision of this kind in a row, so a log line is written once.</summary>
        public bool IsNew;
        /// <summary>The build that is a station, or 0: it never moves and is never converted.</summary>
        public long Station;
        public long Ship => Station == Pair.Low ? Pair.High : Pair.Low;
    }

    public struct PairSettings
    {
        public int ContactFrames;
        public int ClangsPerSecond;
        public int MaxAttempts;
        public bool AnchorOnGiveUp;
    }

    /// <summary>What the tracker asks the game about, on the game thread.</summary>
    public interface IShipPairWorld
    {
        /// <summary>The build this grid belongs to, or 0 if it is gone. A station and everything on its joints is one build.</summary>
        long BuildOf(long gridId);
        bool IsStation(long buildId);
        PairHold HoldFor(ShipPair pair);
        /// <summary>True where the game lets either of the two touching grids take damage: the damage hook then counts their clangs.</summary>
        bool DamageReaches(ShipPair grids);
        /// <summary>A drill, grinder or welder arm: it presses into things on purpose.</summary>
        bool IsToolArm(long gridId);
        /// <summary>Lists a pair found from its contacts as clanging, since no damage hook did.</summary>
        void NoteContactClangs(ShipPair pair, int count, int rate);
    }

    /// <summary>
    /// Finds ships stuck in each other. The physics threads only count the clangs between two grids; every decision is
    /// made on the game thread, a few times a second, and only from clangs between those two ships.
    /// Where damage is off (GVK-Settings#949), and for a ship in a station (GVK-Settings#964), the frames in which they
    /// are pressed deep into each other and moving count instead: the game reports no clangs there, or a rough landing pad does too.
    /// </summary>
    public sealed class ShipPairTracker
    {
        private const ulong IdleFrames = 600;

        private sealed class ClangCount
        {
            public int FromLow;
            public int FromHigh;
            public int Frames;
            public long LastFrame;
            public int PressedLow;
            public int PressedHigh;
            public int PressedFrames;
            public int MovingFrames;
            public long LastPressedFrame;
            public long LastMovingFrame;
        }

        private sealed class PairState
        {
            public int Streak;
            public int Attempts;
            public ulong LastClang;
            public PairAction? LastAction;
            public PairHold LastHold;
        }

        private struct Window
        {
            public int FromLow;
            public int FromHigh;
            public int Frames;
            public int PressedLow;
            public int PressedHigh;
            public int PressedFrames;
            public int MovingFrames;
        }

        private readonly ConcurrentDictionary<ShipPair, ClangCount> _clangs = new ConcurrentDictionary<ShipPair, ClangCount>();
        private readonly ConcurrentDictionary<ShipPair, PairState> _states = new ConcurrentDictionary<ShipPair, PairState>();
        private readonly ConcurrentDictionary<long, ulong> _stuck = new ConcurrentDictionary<long, ulong>();
        private readonly Dictionary<ShipPair, Window> _windows = new Dictionary<ShipPair, Window>();
        private ulong _lastCheck;
        private long _stuckFrames = 120;

        /// <summary>Counts one blocked clang on <paramref name="self"/> from <paramref name="other"/>. Any thread, no locks once the pair is known.</summary>
        public void RecordClang(long self, long other, ulong frame)
        {
            var pair = new ShipPair(self, other);
            if (!_clangs.TryGetValue(pair, out ClangCount count)) count = _clangs.GetOrAdd(pair, _ => new ClangCount());
            if (self == pair.Low) Interlocked.Increment(ref count.FromLow);
            else Interlocked.Increment(ref count.FromHigh);
            long now = (long)frame;
            if (Volatile.Read(ref count.LastFrame) != now && Interlocked.Exchange(ref count.LastFrame, now) != now)
            {
                Interlocked.Increment(ref count.Frames);
            }
        }

        /// <summary>Counts one contact that presses <paramref name="self"/> deep into <paramref name="other"/>. Any thread, no locks once the pair is known.</summary>
        public void RecordPressed(long self, long other, ulong frame, bool moving)
        {
            var pair = new ShipPair(self, other);
            if (!_clangs.TryGetValue(pair, out ClangCount count)) count = _clangs.GetOrAdd(pair, _ => new ClangCount());
            if (self == pair.Low) Interlocked.Increment(ref count.PressedLow);
            else Interlocked.Increment(ref count.PressedHigh);
            long now = (long)frame;
            if (moving && Volatile.Read(ref count.LastMovingFrame) != now && Interlocked.Exchange(ref count.LastMovingFrame, now) != now)
            {
                Interlocked.Increment(ref count.MovingFrames);
            }
            if (Volatile.Read(ref count.LastPressedFrame) != now && Interlocked.Exchange(ref count.LastPressedFrame, now) != now)
            {
                Interlocked.Increment(ref count.PressedFrames);
            }
        }

        /// <summary>True while the build clangs hard against another ship: its clangs then say nothing about terrain. Any thread.</summary>
        public bool IsStuckInShip(long buildId, ulong now) =>
            _stuck.TryGetValue(buildId, out ulong frame) && (now <= frame || now - frame <= (ulong)Volatile.Read(ref _stuckFrames));

        public void Forget(long buildId)
        {
            foreach (var kvp in _states)
            {
                if (kvp.Key.Low == buildId || kvp.Key.High == buildId) _states.TryRemove(kvp.Key, out _);
            }
        }

        public void Clear()
        {
            _clangs.Clear();
            _states.Clear();
            _stuck.Clear();
            _lastCheck = 0;
        }

        /// <summary>Game thread, every tick: fills <paramref name="decisions"/> once per contact window, else leaves it empty.</summary>
        public void Update(ulong now, PairSettings settings, IShipPairWorld world, List<PairDecision> decisions)
        {
            decisions.Clear();
            if (settings.ContactFrames <= 0) return;
            ulong window = (ulong)Math.Max(10, settings.ContactFrames);
            if (now < _lastCheck)
            {
                // Another world was loaded: its frames start at zero again
                Clear();
                _lastCheck = now;
            }
            if (now - _lastCheck < window) return;
            // A long window must not leave the ship to the terrain rule between two checks
            Volatile.Write(ref _stuckFrames, (long)Math.Max(120, 2 * window));
            // Rates use the real time since the last check, so counts from before a pause come out low
            ulong elapsed = now - _lastCheck;
            _lastCheck = now;

            CollectWindows(now, elapsed, world);
            foreach (KeyValuePair<ShipPair, Window> kvp in _windows)
            {
                Decide(kvp.Key, kvp.Value, elapsed, now, settings, world, decisions);
            }
            Trim(now, window);
        }

        private void CollectWindows(ulong now, ulong elapsed, IShipPairWorld world)
        {
            _windows.Clear();
            foreach (KeyValuePair<ShipPair, ClangCount> kvp in _clangs)
            {
                int low = Interlocked.Exchange(ref kvp.Value.FromLow, 0);
                int high = Interlocked.Exchange(ref kvp.Value.FromHigh, 0);
                int frames = Interlocked.Exchange(ref kvp.Value.Frames, 0);
                int pressedLow = Interlocked.Exchange(ref kvp.Value.PressedLow, 0);
                int pressedHigh = Interlocked.Exchange(ref kvp.Value.PressedHigh, 0);
                int pressedFrames = Interlocked.Exchange(ref kvp.Value.PressedFrames, 0);
                int movingFrames = Interlocked.Exchange(ref kvp.Value.MovingFrames, 0);
                if (low == 0 && high == 0 && pressedFrames == 0)
                {
                    ulong last = (ulong)Math.Max(Volatile.Read(ref kvp.Value.LastFrame), Volatile.Read(ref kvp.Value.LastPressedFrame));
                    if (now > last && now - last > IdleFrames) _clangs.TryRemove(kvp.Key, out _);
                    continue;
                }

                long lowBuild = world.BuildOf(kvp.Key.Low);
                long highBuild = world.BuildOf(kvp.Key.High);
                if (lowBuild == 0 || highBuild == 0 || lowBuild == highBuild) continue;

                // Several parts of one ship can touch several parts of the other
                var builds = new ShipPair(lowBuild, highBuild);
                _windows.TryGetValue(builds, out Window sum);
                bool sameOrder = builds.Low == lowBuild;
                sum.FromLow += sameOrder ? low : high;
                sum.FromHigh += sameOrder ? high : low;
                sum.Frames = Math.Max(sum.Frames, frames);
                // Never both counts for two ships: where damage reaches them, only the clangs decide
                if (PushApartRules.IsPressedLongEnough(pressedFrames, elapsed, pushedBefore: true) && (world.IsStation(lowBuild) || world.IsStation(highBuild) || !world.DamageReaches(kvp.Key)) &&
                    !world.IsToolArm(kvp.Key.Low) && !world.IsToolArm(kvp.Key.High))
                {
                    sum.PressedLow += sameOrder ? pressedLow : pressedHigh;
                    sum.PressedHigh += sameOrder ? pressedHigh : pressedLow;
                    sum.PressedFrames = Math.Max(sum.PressedFrames, pressedFrames);
                    sum.MovingFrames = Math.Max(sum.MovingFrames, movingFrames);
                }
                _windows[builds] = sum;
            }
        }

        private void Decide(ShipPair pair, Window sum, ulong elapsed, ulong now, PairSettings settings, IShipPairWorld world, List<PairDecision> decisions)
        {
            // Each contact is reported to both ships: the larger side is the clang rate of one of them
            int rate = (int)(Math.Max(sum.FromLow, sum.FromHigh) * 60L / (long)elapsed);
            bool clanging = settings.ClangsPerSecond > 0 && rate >= settings.ClangsPerSecond && MostFrames(sum.Frames, elapsed);
            bool lowIsStation = world.IsStation(pair.Low), highIsStation = world.IsStation(pair.High);
            if (lowIsStation && highIsStation) return;
            bool inStation = lowIsStation || highIsStation;
            if (inStation && clanging) _stuck[lowIsStation ? pair.High : pair.Low] = now;
            bool byContact = inStation || !clanging;
            if (byContact)
            {
                bool pushedBefore = _states.TryGetValue(pair, out PairState before) && before.Attempts > 0;
                if (!PushApartRules.IsPressedLongEnough(sum.PressedFrames, elapsed, pushedBefore) || !PushApartRules.IsMovingEnough(sum.MovingFrames, elapsed)) return;
                int contacts = Math.Max(sum.PressedLow, sum.PressedHigh);
                rate = (int)(contacts * 60L / (long)elapsed);
                world.NoteContactClangs(pair, contacts, rate);
            }

            PairState state = _states.GetOrAdd(pair, _ => new PairState { LastClang = now });
            if (now - state.LastClang > elapsed) state.Streak = 0; // a calm window in between
            if (now - state.LastClang >= PushApartRules.StandDownReleaseFrames(settings.ContactFrames))
            {
                state.Attempts = 0;
                state.LastAction = null;
            }
            state.LastClang = now;
            // Held pairs too: clangs with a ship never say anything about the terrain
            _stuck[pair.Low] = now;
            _stuck[pair.High] = now;

            var decision = new PairDecision { Pair = pair, ClangRate = rate, Station = lowIsStation ? pair.Low : highIsStation ? pair.High : 0 };
            decision.Hold = world.HoldFor(pair);
            if (decision.Hold != PairHold.None)
            {
                state.Streak = 0;
                state.Attempts = 0;
                decision.Action = PairAction.Hold;
            }
            else
            {
                // One window can be a single hard bump
                if (++state.Streak < (byContact ? PushApartRules.ContactChecks(settings.ContactFrames) : 2)) return;
                state.Streak = 0;
                if (settings.MaxAttempts <= 0 || state.Attempts < settings.MaxAttempts)
                {
                    state.Attempts = Math.Min(state.Attempts + 1, 1000);
                    decision.Action = PairAction.Push;
                }
                else
                {
                    // Whoever owns them: a stuck pair is never left clanging over ownership (owner, 2026-12-27)
                    decision.Action = settings.AnchorOnGiveUp ? PairAction.Anchor : PairAction.GiveUp;
                }
            }

            decision.Attempt = state.Attempts;
            decision.IsNew = state.LastAction != decision.Action || state.LastHold != decision.Hold;
            state.LastAction = decision.Action;
            state.LastHold = decision.Hold;
            decisions.Add(decision);
        }

        private static bool MostFrames(int frames, ulong elapsed) => frames > 0 && frames * 2 >= (int)elapsed;

        private void Trim(ulong now, ulong window)
        {
            ulong keep = Math.Max(IdleFrames, 4 * window);
            foreach (KeyValuePair<ShipPair, PairState> kvp in _states)
            {
                if (now - kvp.Value.LastClang > keep) _states.TryRemove(kvp.Key, out _);
            }
            foreach (KeyValuePair<long, ulong> kvp in _stuck)
            {
                if (now - kvp.Value > IdleFrames) _stuck.TryRemove(kvp.Key, out _);
            }
        }
    }
}
