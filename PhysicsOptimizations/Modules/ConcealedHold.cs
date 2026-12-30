using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading;
using Sandbox;
using Sandbox.Engine.Physics;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using Torch;
using Torch.API.Managers;
using Torch.Managers.PatchManager;
using VRage.Game;
using VRage.Game.Components;
using VRage.Game.Components.Session;
using VRage.Game.Entity;
using VRage.Groups;
using VRage.ModAPI;
using VRage.Serialization;
using VRageMath;
using PhysicsOptimizer.Config;
using PhysicsOptimizer.Services;
using PhysicsOptimizer.Utils;

namespace PhysicsOptimizer.Modules
{
    /// <summary>
    /// Holds every craft Concealment (TorchAPI) conceals where it was: speed kept aside, then stopped, gravity off and asleep,
    /// with every grid joined to it. On reveal the gravity and speed come back in the same tick. Concealment switches a
    /// craft's blocks off but leaves its physics running, so without this a craft in the air falls and one afloat drifts.
    /// The patches exist only while the switch is on in a world with Concealment; a missed release would leave a craft with
    /// no gravity, so the switch, the world unloading, the plugin unloading, an error and any grid Concealment no longer
    /// marks as concealed all let go. Game thread only, except <see cref="IsHeld"/> and <see cref="OnDamaged"/>.
    /// </summary>
    public class ConcealedHold : IPhysicsOptimizer
    {
        private const string LogSource = "ConcealedHold";
        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        // Concealment's mark (ConcealGroup.Conceal sets it, Reveal clears it); the game itself uses no flag 4
        private const EntityFlags ConcealedFlag = (EntityFlags)4;

        private sealed class Held
        {
            public MyCubeGrid Grid;
            public MyPhysicsComponentBase Physics;
            public Action<MyPhysicsComponentBase, bool> OnWake;
            // Where it was held and its blocks then: a grid held from a save that is moved or rebuilt is let go
            public Vector3D Spot;
            public int Blocks;
        }

        private readonly struct Late
        {
            public readonly bool Conceal;
            public readonly object Group;

            public Late(bool conceal, object group)
            {
                Conceal = conceal;
                Group = group;
            }
        }

        private static readonly HoldLedger Ledger = new();
        private static readonly Dictionary<long, Held> Grids = new();
        private static readonly ConcurrentQueue<long> Woken = new();
        private static readonly ConcurrentQueue<long> Hit = new();
        // Concealed or revealed from another thread: handled on the next tick, in the order they came
        private static readonly ConcurrentQueue<Late> LateEvents = new();
        private static readonly List<long> Ids = new();
        private static readonly List<long> GroupIds = new();
        private static readonly List<MyCubeGrid> GroupBuffer = new();
        // Groups already dealt with while the start's adoption window is open
        private static readonly HashSet<object> SeenGroups = new();
        private static int _adoptTicks;
        private static readonly HashSet<long> PendingReveals = new();
        private static readonly List<long> RevealBuffer = new();

        private static PatchManager _patches;
        private static PatchContext _ctx;
        private static volatile bool _on;
        private static object _concealment;
        private static PropertyInfo _groupGrids;
        private static PropertyInfo _groupConcealed;
        private static PropertyInfo _concealedGroups;
        private static MethodInfo _revealGroup;
        private static PhysicsOptimizerPlugin _owner;

        private static int _heldEver, _released, _stationGroups, _reholds, _reveals, _lostTrack, _fromSave;
        private static long _waterSkips, _pushesBlocked;
        private static bool _waterPatched, _gravityPatched;
        private static WaterHold _water;
        // Concealment's own settings, for craft held from a save: when it would conceal them, and how soon
        private static double _concealDistance;
        private static long _concealInterval;
        private static bool _concealmentOn;
        // The session whose saves carry the held craft, and whether its save was read
        private static MySession _hookedSession;
        private static bool _hookedSaved;
        private static MyObjectBuilder_Checkpoint _pendingCheckpoint;
        private static string _pendingText;
        private static bool _saveRead;
        private static readonly HashSet<long> FromSaveIds = new();
        private static readonly List<long> SavedBuffer = new();
        private static readonly List<MyCubeGrid> SavedGroup = new();
        private static readonly List<MyCubeGrid> ReleaseBuffer = new();
        private static long _savedCheckTick;
        private static MethodInfo _isExcluded;
        private static ConstructorInfo _newConcealGroup;
        private static bool _concealmentUnreadable;
        private static int _unloadWait;

        /// <summary>True during the game's own world save, not while it builds a world for a joining player.</summary>
        private static readonly FieldInfo SaveInProgress = typeof(MySession).GetField("m_isSaveInProgress", BindingFlags.Instance | BindingFlags.NonPublic);

        private PhysicsOptimizerPlugin _plugin;
        private bool _looked;
        private volatile bool _worldGone;
        private int _ticks;
        private volatile string _status = "Off.";
        private volatile HoldCounts _counts;

        public string Name => "Concealed Craft Hold";
        public bool IsEnabled => Wanted(_plugin?.Config);
        public string StatusText => _status;
        /// <summary>The numbers in the status line, for the Live Telemetry tab. Null until the first second of a hold.</summary>
        public HoldCounts Counts => _counts;
        public int HeldCount => Ledger.Count;

        private static bool Wanted(PhysicsOptimizerConfig cfg) => cfg != null && cfg.Enabled && cfg.EnablePhysicsOptimizations && cfg.EnableConcealedHold;

        /// <summary>Any thread: whether the grid is held now (push-apart, sleep and the subgrid sync skip it).</summary>
        public static bool IsHeld(long gridId) => Ledger.Count > 0 && Ledger.Contains(gridId);

        /// <summary>Any thread: a held grid took damage, so Concealment is asked to reveal its group.</summary>
        public static void OnDamaged(long gridId)
        {
            if (IsHeld(gridId)) Hit.Enqueue(gridId);
        }

        public void Init(PhysicsOptimizerPlugin plugin)
        {
            _plugin = plugin;
            _owner = plugin;
        }

        public static void Init(PatchManager patches) => _patches = patches;

        public void UpdateConfig(PhysicsOptimizerConfig config)
        {
        }

        public void OnEntityAdded(MyEntity entity)
        {
        }

        /// <summary>A grid that leaves the world is forgotten: no gravity or speed to give back.</summary>
        public void OnEntityRemoved(MyEntity entity)
        {
            if (entity is not MyCubeGrid grid || !Grids.TryGetValue(grid.EntityId, out Held held)) return;
            Ledger.TryRelease(grid.EntityId, out _);
            Grids.Remove(grid.EntityId);
            FromSaveIds.Remove(grid.EntityId);
            Unsubscribe(held);
        }

        /// <summary>Every tick, whatever the switches say: off lets every craft go.</summary>
        public void Update(ulong frameCounter)
        {
            HookSaves();
            if (_worldGone)
            {
                // Craft stay held until the world closes, so the unload's own save stores them held. A world that is gone
                // may start the hold again later; one that ticks on without unloading is let go after 5 s.
                if (MySession.Static?.Ready != true) _worldGone = false;
                else if (++_unloadWait == ConcealedHoldRules.UnloadWaitTicks)
                {
                    Stop("the world did not unload");
                    _looked = false;
                    _status = "Waiting for a world.";
                }
                return;
            }
            bool wanted = Wanted(_plugin?.Config);
            if (!wanted || MySession.Static?.Ready != true)
            {
                // Switched on later in this world: the craft of the last save are past holding
                if (!wanted && MySession.Static?.Ready == true) _saveRead = true;
                Stop(wanted ? "the world is not running" : "the switch is off");
                _looked = false;
                _status = wanted ? "Waiting for a world." : "Off.";
                return;
            }

            if (!_looked)
            {
                _looked = true;
                Start();
            }
            if (_ctx == null) return;

            try
            {
                long now = MySession.Static.GameplayFrameCounter;
                // Grids revealed meanwhile carry no mark, so they are not held
                while (LateEvents.TryDequeue(out Late late))
                {
                    if (late.Conceal) HoldGroup(late.Group, now);
                    else ReleaseGroup(late.Group);
                }
                if (_adoptTicks > 0)
                {
                    // Concealment lists a group a few ticks after concealing it (Task.Run, then Torch.Invoke): one
                    // concealed in the tick the hold started is caught as soon as it is listed
                    AdoptConcealed();
                    if (--_adoptTicks == 0) SeenGroups.Clear();
                }
                // A hit asks for the reveal before anything holds the grid again
                ProcessHits(now);
                ProcessWoken(now);
                if (FromSaveIds.Count > 0 && now - _savedCheckTick >= ConcealedHoldRules.SavedCheckTicks)
                {
                    _savedCheckTick = now;
                    CheckFromSave(now);
                }
                if (++_ticks < 60) return;
                _ticks = 0;
                Reconcile(now);
                var c = new HoldCounts
                {
                    Held = Ledger.Count, FromSave = FromSaveIds.Count, HeldEver = _heldEver, Released = _released, StationGroups = _stationGroups,
                    Reholds = _reholds, Reveals = _reveals, WaterSkips = _waterSkips, PushesBlocked = Interlocked.Read(ref _pushesBlocked), Water = _water
                };
                _counts = c;
                _status = ConcealedHoldRules.Status(c.Held, c.FromSave, c.HeldEver, c.Released, c.StationGroups, c.Reholds, c.Reveals, c.WaterSkips, c.PushesBlocked, c.Water);
            }
            catch (Exception ex)
            {
                Fail(ex);
            }
        }

        /// <summary>
        /// The world is going away: nothing new is held, but held craft stay held, since the game may save the world
        /// during its unload (RestartSave), after this. Torch may call this from its own thread while the game still ticks.
        /// </summary>
        public void OnWorldUnloading()
        {
            _unloadWait = 0;
            _worldGone = true;
            _on = false;
        }

        /// <summary>The world is closed: the patches come off. Its grids are gone, so nothing needs gravity back.</summary>
        public void OnWorldUnloaded()
        {
            _on = false;
            OnGameThreadOrNow(() =>
            {
                Stop("the world unloaded");
                _looked = false;
                _status = "Waiting for a world.";
            });
        }

        /// <summary>A world is loaded: the hold may start again.</summary>
        public void OnWorldLoaded() => _worldGone = false;

        public void Dispose()
        {
            _on = false;
            _plugin = null;
            OnGameThreadOrNow(() =>
            {
                Stop("the plugin is unloading");
                if (_hookedSession != null) _hookedSession.OnSavingCheckpoint -= OnSaving;
                _hookedSession = null;
                if (_hookedSaved) MySession.OnSaved -= OnWorldSaved;
                _hookedSaved = false;
                _pendingCheckpoint = null;
                _owner = null;
            });
        }

        /// <summary>Game state is touched on the game thread only: from another thread while the game runs, it is queued.</summary>
        private static void OnGameThreadOrNow(Action work)
        {
            if (PhysicsOptimizerPlugin.GameThreadRouteHere() == GameThreadRoute.Inline) work();
            else MySandboxGame.Static.Invoke(work, "PhysicsOptimizer.ConcealedHold");
        }

        private void Start()
        {
            PatchContext ctx = null;
            try
            {
                if (FindType("Concealment.ConcealGroup") == null)
                {
                    _status = "Concealment is not installed, so nothing is held.";
                    return;
                }
                if (_patches == null) throw new InvalidOperationException("Torch's patch manager was not found");

                _concealment = FindConcealment() ?? throw new InvalidOperationException("Concealment's plugin is not loaded");
                // From the running plugin's own assembly: after a plugin reload an older copy may still be loaded
                Type group = _concealment.GetType().Assembly.GetType("Concealment.ConcealGroup", true);
                MethodInfo conceal = OneMethod(group, "Conceal", typeof(Action<MyEntity>));
                MethodInfo reveal = OneMethod(group, "Reveal", typeof(MyEntityComponentUpdater));
                _groupGrids = group.GetProperty("Grids", Any) ?? throw new MissingMemberException("ConcealGroup has no Grids");
                if (!typeof(IEnumerable<MyCubeGrid>).IsAssignableFrom(_groupGrids.PropertyType)) throw new MissingMemberException("ConcealGroup.Grids is no longer a list of grids");
                _groupConcealed = group.GetProperty("IsConcealed", Any) ?? throw new MissingMemberException("ConcealGroup has no IsConcealed");
                _concealedGroups = _concealment.GetType().GetProperty("ConcealedGroups", Any) ?? throw new MissingMemberException("ConcealmentPlugin has no ConcealedGroups");
                _revealGroup = _concealment.GetType().GetMethod("RevealGroup", BindingFlags.Instance | BindingFlags.Public, null, new[] { group }, null)
                    ?? throw new MissingMethodException("ConcealmentPlugin has no RevealGroup");

                // Water Mod lifts a ship afloat every tick: held without gravity, it would rise out of the water. Every
                // push it makes goes through the game's AddForce, which is blocked for held grids on any version; a
                // version this plugin knows has its whole update skipped as well, which also saves its block checks.
                Type water = WaterModCode.FindGridClass(MyScriptManager.Static.Scripts.Values);
                MethodInfo waterUpdate = null;
                _water = WaterHold.None;
                if (water != null)
                {
                    string found;
                    try
                    {
                        found = WaterModCode.Fingerprint(water.Assembly);
                    }
                    catch (Exception ex)
                    {
                        // A version that renamed what the fingerprint reads
                        found = "unreadable: " + ex.Message;
                    }
                    if (found == WaterModCode.KnownFingerprint) waterUpdate = water.GetMethod("UpdateAfter1", Any | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
                    _water = waterUpdate != null ? WaterHold.UpdateSkipped : WaterHold.PushBlocked;
                    if (waterUpdate == null) Log.Warn(LogSource, $"Water Mod's code has changed (fingerprint {found}): its update is not skipped, but no push it makes reaches a held craft, so craft afloat are held too.");
                }
                MethodInfo addForce = typeof(MyPhysicsBody).GetMethod(nameof(MyPhysicsBody.AddForce), BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
                    ?? throw new MissingMethodException("MyPhysicsBody has no AddForce");
                // Torch rewrites a method from its original code, which would switch another plugin's Harmony patch off
                string owner = PatchConflictAudit.HarmonyOwners(addForce);
                if (owner != null) throw new InvalidOperationException($"MyPhysicsBody.AddForce is patched by {owner}, which the hold would switch off");
                // A grid held from a save is not concealed yet, so the game would give it its gravity back every 100 ticks
                MethodInfo gravity = typeof(MyCubeGrid).GetMethod("UpdateGravity", BindingFlags.Instance | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
                if (gravity != null && PatchConflictAudit.HarmonyOwners(gravity) is string gravityOwner)
                {
                    Log.Warn(LogSource, $"MyCubeGrid.UpdateGravity is patched by {gravityOwner}, so craft from the last save are not held after a restart.");
                    gravity = null;
                }
                else if (gravity == null) Log.Warn(LogSource, "MyCubeGrid.UpdateGravity was not found, so craft from the last save are not held after a restart.");
                if (SaveInProgress == null) Log.Warn(LogSource, "MySession.m_isSaveInProgress was not found, so saves do not keep the held craft.");
                // Optional: a craft Concealment would not conceal (working refinery, pirates, kept alive) is not held from a save
                _isExcluded = _concealment.GetType().GetMethod("IsExcluded", BindingFlags.Instance | BindingFlags.Public, null, new[] { group }, null);
                _newConcealGroup = group.GetConstructor(new[] { typeof(MyGroups<MyCubeGrid, MyGridPhysicalGroupData>.Group) });
                _concealmentUnreadable = false;
                ReadConcealmentSettings();

                ctx = _patches.AcquireContext();
                ctx.GetPattern(conceal).Suffixes.Add(typeof(ConcealedHold).GetMethod(nameof(ConcealEnds), Any));
                ctx.GetPattern(reveal).Prefixes.Add(typeof(ConcealedHold).GetMethod(nameof(RevealStarts), Any));
                ctx.GetPattern(addForce).Prefixes.Add(typeof(ConcealedHold).GetMethod(nameof(ForceStarts), Any));
                if (gravity != null) ctx.GetPattern(gravity).Prefixes.Add(typeof(ConcealedHold).GetMethod(nameof(GravityStarts), Any));
                if (waterUpdate != null) CostHooks.Pattern(ctx, waterUpdate, "Water Mod's UpdateAfter1").Prefixes.Add(typeof(ConcealedHold).GetMethod(nameof(WaterUpdateStarts), Any));
                _patches.Commit();
                _ctx = ctx;
                _waterPatched = waterUpdate != null;
                _gravityPatched = gravity != null;
                _heldEver = _released = _stationGroups = _reholds = _reveals = _lostTrack = _fromSave = 0;
                _waterSkips = 0;
                Interlocked.Exchange(ref _pushesBlocked, 0);
                _ticks = 0;
                _on = true;
                _counts = null;
                _adoptTicks = (int)ConcealedHoldRules.AdoptTicks;
                _status = "Active.";
                int adopted = AdoptConcealed();
                int fromSave = HoldFromSave(MySession.Static.GameplayFrameCounter);
                Log.Info(LogSource, $"Concealment found and patched{(_waterPatched ? ", Water Mod too" : "")}. Craft already concealed and now held: {adopted}. Held again from the last save: {fromSave}.");
            }
            catch (Exception ex)
            {
                Log.Error(ex, LogSource, "Could not start the concealed craft hold; nothing is held.");
                // Craft held before the failure get their gravity back, and the patches come off once
                bool stopFrees = ctx != null && ReferenceEquals(_ctx, ctx);
                Stop("could not start");
                if (ctx != null && !stopFrees) Free(ctx);
                _status = "Could not start, concealed craft are not held: " + ex.GetBaseException().Message;
            }
        }

        /// <summary>Lets every craft go, then takes the patches off. Safe to call when nothing runs.</summary>
        private static void Stop(string reason)
        {
            _on = false;
            ReleaseAll(reason);
            while (Woken.TryDequeue(out _)) { }
            while (Hit.TryDequeue(out _)) { }
            while (LateEvents.TryDequeue(out _)) { }
            PendingReveals.Clear();
            SeenGroups.Clear();
            _adoptTicks = 0;
            _concealment = null;
            _waterPatched = _gravityPatched = false;
            if (_ctx == null) return;
            Free(_ctx);
            _ctx = null;
            Log.Info(LogSource, $"Patches taken off ({reason}).");
        }

        private void Fail(Exception ex)
        {
            Log.Error(ex, LogSource, "The concealed craft hold failed; every craft is let go and the patches taken off.");
            Stop("after an error");
            _status = "Stopped after an error, concealed craft are not held: " + ex.GetBaseException().Message + " Turn the switch off and on, or reload the world, to try again.";
        }

        private static void Free(PatchContext ctx)
        {
            try
            {
                _patches.FreeContext(ctx);
                _patches.Commit();
            }
            catch (Exception ex)
            {
                Log.Error(ex, LogSource, "Could not take the patches off. They hold nothing now, and a restart removes them.");
            }
        }

        // ---- Concealment's side

        /// <summary>After ConcealGroup.Conceal: the group's updates are off, so hold it.</summary>
        private static void ConcealEnds(object __instance)
        {
            if (!_on) return;
            try
            {
                if (OnGameThread()) HoldGroup(__instance, MySession.Static?.GameplayFrameCounter ?? 0);
                else LateEvents.Enqueue(new Late(true, __instance));
            }
            catch (Exception ex)
            {
                Log.Error(ex, LogSource, "Could not hold a concealed group; it is concealed as without the hold.");
            }
        }

        /// <summary>Before ConcealGroup.Reveal: gravity and speed come back before its blocks run again.</summary>
        private static void RevealStarts(object __instance)
        {
            if (Ledger.Count == 0) return;
            try
            {
                if (OnGameThread()) ReleaseGroup(__instance);
                else LateEvents.Enqueue(new Late(false, __instance));
            }
            catch (Exception ex)
            {
                Log.Error(ex, LogSource, "Could not let a revealed group go; the next check lets it go.");
            }
        }

        /// <summary>Before the game's AddForce, which every mod's push goes through: a held grid is not pushed.</summary>
        private static bool ForceStarts(MyPhysicsBody __instance)
        {
            if (Ledger.Count == 0 || __instance is not MyGridPhysics) return true;
            var entity = __instance.Entity;
            if (entity == null || !Ledger.Contains(entity.EntityId)) return true;
            Interlocked.Increment(ref _pushesBlocked);
            return false;
        }

        /// <summary>Before the game's gravity update of a grid: a held grid gets none until it is let go.</summary>
        private static bool GravityStarts(MyCubeGrid __instance) => Ledger.Count == 0 || !Ledger.Contains(__instance.EntityId);

        /// <summary>Before Water Mod's per-tick update of a grid: a held grid gets no lift or drag.</summary>
        private static bool WaterUpdateStarts(MyCubeGrid __field_Grid)
        {
            if (Ledger.Count == 0 || __field_Grid == null || !Ledger.Contains(__field_Grid.EntityId)) return true;
            _waterSkips++;
            return false;
        }

        private static bool OnGameThread() => Thread.CurrentThread == MySandboxGame.Static?.UpdateThread;

        private static int AdoptConcealed()
        {
            int before = Ledger.Count;
            if (_concealedGroups.GetValue(_concealment) is not IEnumerable groups) return 0;
            long now = MySession.Static.GameplayFrameCounter;
            foreach (object group in groups.Cast<object>().ToArray())
            {
                if (!SeenGroups.Contains(group) && true.Equals(_groupConcealed.GetValue(group))) HoldGroup(group, now);
            }
            return Ledger.Count - before;
        }

        private static void HoldGroup(object group, long now)
        {
            if (group == null || _groupGrids.GetValue(group) is not IEnumerable<MyCubeGrid> grids) return;
            if (_adoptTicks > 0) SeenGroups.Add(group);
            GroupBuffer.Clear();
            int stations = 0;
            foreach (MyCubeGrid grid in grids)
            {
                if (grid == null || grid.MarkedForClose || grid.Closed) continue;
                if (grid.IsStatic) stations++;
                else if (grid.Physics?.RigidBody != null && (grid.Flags & ConcealedFlag) != 0) GroupBuffer.Add(grid);
            }

            switch (ConcealedHoldRules.Judge(stations, GroupBuffer.Count))
            {
                case GroupVerdict.LeaveToStation:
                    _stationGroups++;
                    GroupBuffer.Clear();
                    // Grids held from the save and joined to a station since: the station holds them now
                    foreach (MyCubeGrid grid in grids)
                    {
                        if (grid != null && FromSaveIds.Contains(grid.EntityId)) Release(grid.EntityId, atRest: true);
                    }
                    return;
                case GroupVerdict.NothingToHold:
                    return;
            }

            // Every grid stopped first, then put to sleep: one island holds them all
            foreach (MyCubeGrid grid in GroupBuffer) Hold(grid, group, now);
            foreach (MyCubeGrid grid in GroupBuffer) Sleep(grid);
            GroupBuffer.Clear();
        }

        private static void Hold(MyCubeGrid grid, object group, long now)
        {
            MyPhysicsComponentBase physics = grid.Physics;
            Vector3 linear = physics.LinearVelocity;
            Vector3 angular = physics.AngularVelocity;
            if (Ledger.TryHold(grid.EntityId, new HeldMotion(linear.X, linear.Y, linear.Z, angular.X, angular.Y, angular.Z), group, now))
            {
                Track(grid);
                _heldEver++;
            }
            // Held from the save already: its saved speed stays, and it now belongs to the group Concealment concealed
            else
            {
                Ledger.Concealed(grid.EntityId, group);
                FromSaveIds.Remove(grid.EntityId);
            }
            Freeze(grid);
        }

        private static void Track(MyCubeGrid grid)
        {
            var held = new Held { Grid = grid, Spot = grid.PositionComp.GetPosition(), Blocks = grid.BlocksCount };
            Grids[grid.EntityId] = held;
            Subscribe(held);
            _owner?.RigidBodySleep?.Forget(grid.EntityId);
        }

        private static void ReleaseGroup(object group)
        {
            if (group == null || Ledger.Count == 0 || _groupGrids?.GetValue(group) is not IEnumerable<MyCubeGrid> grids) return;
            foreach (MyCubeGrid grid in grids)
            {
                if (grid != null) Release(grid.EntityId);
            }
        }

        private static void ReleaseAll(string reason)
        {
            if (Ledger.Count == 0 && Grids.Count == 0) return;
            Ledger.CopyIds(Ids);
            int count = 0;
            foreach (long id in Ids)
            {
                try
                {
                    if (Release(id)) count++;
                }
                catch (Exception ex)
                {
                    Log.Error(ex, LogSource, $"Could not give grid {id} its gravity back.");
                }
            }
            Ids.Clear();
            Ledger.Clear();
            FromSaveIds.Clear();
            foreach (Held held in Grids.Values) Unsubscribe(held);
            Grids.Clear();
            if (count > 0) Log.Info(LogSource, $"Let {count} held grids go ({reason}).");
        }

        /// <summary>Gives the grid its gravity back, and as a ship its wake and speed too. False when it was not held.</summary>
        /// <param name="atRest">Gravity and wake only, no speed: a station holds it, or it is not the craft that had it.</param>
        private static bool Release(long id, bool atRest = false)
        {
            if (!Ledger.TryRelease(id, out HeldMotion saved)) return false;
            FromSaveIds.Remove(id);
            _released++;
            if (!Grids.TryGetValue(id, out Held held)) return true;
            Grids.Remove(id);
            Unsubscribe(held);

            MyCubeGrid grid = held.Grid;
            var physics = grid?.Physics;
            var body = physics?.RigidBody;
            if (grid == null || grid.MarkedForClose || grid.Closed || body == null || body.IsDisposed) return true;
            // A station's body keeps its gravity for when it is a ship again, which brings back no gravity of its own
            grid.RecalculateGravity();
            physics.Gravity = grid.NaturalGravity;
            ReleaseKind kind = ConcealedHoldRules.Kind(grid.IsStatic, atRest);
            if (kind == ReleaseKind.GravityOnly) return true;
            body.Activate();
            if (kind == ReleaseKind.Still) return true;
            physics.LinearVelocity = new Vector3(saved.LinearX, saved.LinearY, saved.LinearZ);
            physics.AngularVelocity = new Vector3(saved.AngularX, saved.AngularY, saved.AngularZ);
            return true;
        }

        /// <summary>A grid of a held group became a station: the whole group is let go, the station holds the rest.</summary>
        private static void ReleaseToStation(object group)
        {
            if (group == null) return;
            GroupIds.Clear();
            foreach (long id in Ids)
            {
                if (Ledger.TryGet(id, out HoldLedger.Entry entry) && ReferenceEquals(entry.Group, group)) GroupIds.Add(id);
            }
            foreach (long id in GroupIds) Release(id, atRest: true);
            GroupIds.Clear();
            _stationGroups++;
        }

        private static void Freeze(MyCubeGrid grid)
        {
            MyPhysicsComponentBase physics = grid.Physics;
            physics.LinearVelocity = Vector3.Zero;
            physics.AngularVelocity = Vector3.Zero;
            physics.Gravity = Vector3.Zero;
        }

        /// <summary>The grid's whole island at once: a deactivation request alone rarely sticks on joined grids.</summary>
        private static void Sleep(MyCubeGrid grid)
        {
            var body = grid.Physics?.RigidBody;
            if (body == null || !body.IsActive) return;
            var world = grid.Physics.HavokWorld;
            if (world != null)
            {
                try
                {
                    world.DeactivateSimulationIslandRigidBodies(body);
                }
                catch (Exception)
                {
                    // Falls back to a request, as Rigid Body Sleep does
                }
            }
            if (body.IsActive) body.Deactivate();
        }

        // ---- Checks

        private static void ProcessWoken(long now)
        {
            while (Woken.TryDequeue(out long id))
            {
                if (!Grids.TryGetValue(id, out Held held)) continue;
                try
                {
                    MyCubeGrid grid = held.Grid;
                    var body = grid.Physics?.RigidBody;
                    if (body == null || body.IsDisposed || grid.MarkedForClose || grid.Closed || grid.IsStatic) continue;
                    if (!Ledger.TakeRehold(id, body.IsActive, now)) continue;
                    Freeze(grid);
                    Sleep(grid);
                    _reholds++;
                }
                catch (Exception ex)
                {
                    LetGoAfterError(id, ex);
                }
            }
        }

        /// <summary>One grid's trouble lets that grid go, not every held craft.</summary>
        private static void LetGoAfterError(long id, Exception ex)
        {
            Log.Warn(ex, LogSource, $"Could not hold grid {id} again; it is let go.");
            try
            {
                Release(id);
            }
            catch (Exception)
            {
                Ledger.TryRelease(id, out _);
                if (Grids.TryGetValue(id, out Held held)) Unsubscribe(held);
                Grids.Remove(id);
            }
        }

        /// <summary>Once a second: lets go of grids Concealment no longer marks, and holds again what woke or got gravity back.</summary>
        private static void Reconcile(long now)
        {
            Ledger.CopyIds(Ids);
            foreach (long id in Ids)
            {
                if (!Grids.TryGetValue(id, out Held held))
                {
                    Ledger.TryRelease(id, out _);
                    continue;
                }
                try
                {
                    MyCubeGrid grid = held.Grid;
                    if (grid.MarkedForClose || grid.Closed)
                    {
                        Ledger.TryRelease(id, out _);
                        Grids.Remove(id);
                        Unsubscribe(held);
                        continue;
                    }
                    if (!Ledger.TryGet(id, out HoldLedger.Entry entry)) continue;
                    if (grid.IsStatic)
                    {
                        // Turned into a station while held (an admin, a mod)
                        if (entry.Group != null) ReleaseToStation(entry.Group);
                        else ReleaseSaved(grid, atRest: true);
                        continue;
                    }
                    // Grids held from the save are not concealed yet: CheckFromSave decides for them
                    if (!entry.FromSave && !ConcealedHoldRules.MayStayHeld(_on, (grid.Flags & ConcealedFlag) != 0))
                    {
                        _lostTrack++;
                        Release(id);
                        continue;
                    }
                    if (!ReferenceEquals(held.Physics, grid.Physics))
                    {
                        // The body was rebuilt: hook the new one
                        Unsubscribe(held);
                        Subscribe(held);
                    }
                    var body = grid.Physics?.RigidBody;
                    if (body == null || body.IsDisposed) continue;
                    if (body.IsActive || body.Gravity.LengthSquared() > 0f)
                    {
                        Freeze(grid);
                        Sleep(grid);
                        _reholds++;
                        entry.LastHeld = now;
                    }
                }
                catch (Exception ex)
                {
                    LetGoAfterError(id, ex);
                }
            }
            Ids.Clear();
        }

        /// <summary>
        /// Every tick: asks Concealment to reveal the group of a held grid that was hit, at once, then once a second up to
        /// <see cref="ConcealedHoldRules.RevealTries"/> times. A later hit starts the tries afresh.
        /// </summary>
        private static void ProcessHits(long now)
        {
            while (Hit.TryDequeue(out long hit))
            {
                Ledger.NoteHit(hit, now);
                PendingReveals.Add(hit);
            }
            if (PendingReveals.Count == 0) return;
            RevealBuffer.Clear();
            RevealBuffer.AddRange(PendingReveals);
            foreach (long id in RevealBuffer)
            {
                switch (Ledger.TakeRevealTry(id, now))
                {
                    case RevealAsk.Wait:
                        continue;
                    case RevealAsk.GiveUp:
                        PendingReveals.Remove(id);
                        continue;
                }
                if (!Ledger.TryGet(id, out HoldLedger.Entry entry)) continue;
                if (entry.FromSave)
                {
                    // Not concealed yet, so nothing to reveal: a hit lets the whole craft go
                    if (Grids.TryGetValue(id, out Held hit)) ReleaseSaved(hit.Grid, atRest: false);
                    else Release(id);
                    PendingReveals.Remove(id);
                    continue;
                }
                if (AskReveal(entry.Group))
                {
                    _reveals++;
                    PendingReveals.Remove(id);
                }
            }
            RevealBuffer.Clear();
        }

        /// <summary>True when Concealment revealed the group. Its errors are its own: the grid stays held and is asked again.</summary>
        private static bool AskReveal(object group)
        {
            try
            {
                // A group that is not listed yet would be revealed but listed as concealed afterwards
                return true.Equals(_groupConcealed.GetValue(group)) && Listed(group) && _revealGroup.Invoke(_concealment, new[] { group }) is int revealed && revealed > 0;
            }
            catch (Exception ex)
            {
                Log.Warn(ex, LogSource, "Concealment could not reveal a held craft that was hit; it stays held.");
                return false;
            }
        }

        private static bool Listed(object group)
        {
            if (_concealedGroups.GetValue(_concealment) is not IEnumerable groups) return false;
            foreach (object listed in groups)
            {
                if (ReferenceEquals(listed, group)) return true;
            }
            return false;
        }

        private static void Subscribe(Held held)
        {
            MyPhysicsComponentBase physics = held.Grid.Physics;
            held.Physics = physics;
            if (physics == null) return;
            long id = held.Grid.EntityId;
            // Havok may raise this from its own step: only queue the grid
            held.OnWake = (body, active) =>
            {
                if (active) Woken.Enqueue(id);
            };
            physics.OnBodyActiveStateChanged += held.OnWake;
        }

        private static void Unsubscribe(Held held)
        {
            if (held?.OnWake == null) return;
            try
            {
                if (held.Physics != null) held.Physics.OnBodyActiveStateChanged -= held.OnWake;
            }
            catch (Exception)
            {
                // Body already torn down
            }
            held.OnWake = null;
            held.Physics = null;
        }

        // ---- Through a restart

        /// <summary>Every save of the session gets the held craft, or none when the hold does not run.</summary>
        private static void HookSaves()
        {
            if (!_hookedSaved)
            {
                MySession.OnSaved += OnWorldSaved;
                _hookedSaved = true;
            }
            MySession session = MySession.Static;
            if (ReferenceEquals(session, _hookedSession)) return;
            if (_hookedSession != null) _hookedSession.OnSavingCheckpoint -= OnSaving;
            if (session != null) session.OnSavingCheckpoint += OnSaving;
            _hookedSession = session;
            _saveRead = false;
        }

        /// <summary>
        /// Before a checkpoint is written. The live script variables are never changed, since saves and world downloads write
        /// them from other threads: the checkpoint gets its own copy. A world built for a joining player gets it now, without
        /// the held-craft list. The game's own save gets it in <see cref="OnWorldSaved"/>, once every mod's SaveData has
        /// written its variables, which happens after this.
        /// </summary>
        private static void OnSaving(MyObjectBuilder_Checkpoint checkpoint)
        {
            try
            {
                _pendingCheckpoint = null;
                var live = checkpoint?.ScriptManagerData?.variables?.Dictionary;
                if (live == null) return;
                if (SavingWorld(checkpoint))
                {
                    string text = null;
                    if (_ctx != null && Ledger.Count > 0)
                    {
                        var holds = new List<SavedHold>();
                        foreach (KeyValuePair<long, Held> pair in Grids)
                        {
                            MyCubeGrid grid = pair.Value.Grid;
                            if (grid == null || grid.MarkedForClose || grid.Closed || !Ledger.TryGet(pair.Key, out HoldLedger.Entry entry)) continue;
                            Vector3D at = grid.PositionComp.GetPosition();
                            holds.Add(new SavedHold(pair.Key, entry.Saved, at.X, at.Y, at.Z, grid.BlocksCount));
                        }
                        // The grids' places as the sector snapshot, taken next in the same tick, has them
                        text = HoldSave.Encode(checkpoint.ElapsedGameTime, holds);
                    }
                    if (text == null && !live.ContainsKey(HoldSave.Variable)) return;
                    _pendingCheckpoint = checkpoint;
                    _pendingText = text;
                    return;
                }
                if (live.ContainsKey(HoldSave.Variable)) CopyVariables(checkpoint, null);
            }
            catch (Exception ex)
            {
                Log.Error(ex, LogSource, "Could not put the held craft into the save; after a restart they load at rest, as without the hold.");
            }
        }

        /// <summary>The game's save after every SaveData, before it is written to disk: its copy of the variables, with the list.</summary>
        private static void OnWorldSaved(bool saved, string folder)
        {
            MyObjectBuilder_Checkpoint checkpoint = _pendingCheckpoint;
            _pendingCheckpoint = null;
            if (!saved || checkpoint == null) return;
            try
            {
                CopyVariables(checkpoint, _pendingText);
            }
            catch (Exception ex)
            {
                Log.Error(ex, LogSource, "Could not put the held craft into the save; after a restart they load at rest, as without the hold.");
            }
        }

        /// <summary>Gives the checkpoint its own copy of the variables as they are now, with the list or without it.</summary>
        private static void CopyVariables(MyObjectBuilder_Checkpoint checkpoint, string text)
        {
            var scripts = checkpoint.ScriptManagerData;
            var live = scripts?.variables?.Dictionary;
            if (live == null) return;
            var copy = new Dictionary<string, object>(live);
            if (text == null) copy.Remove(HoldSave.Variable);
            else copy[HoldSave.Variable] = text;
            scripts.variables = new SerializableDictionary<string, object>(copy);
        }

        private static bool SavingWorld(MyObjectBuilder_Checkpoint checkpoint) =>
            checkpoint.Clients == null && SaveInProgress != null && MySession.Static != null && true.Equals(SaveInProgress.GetValue(MySession.Static));

        /// <summary>
        /// Once per world, as the hold starts: the craft the last save held are held again where they are, with the speed
        /// they had, a whole craft (every grid joined to it) or none of it. They are not concealed yet, so
        /// <see cref="CheckFromSave"/> lets them go when Concealment will not conceal them.
        /// </summary>
        private static int HoldFromSave(long now)
        {
            if (_saveRead) return 0;
            _saveRead = true;
            if (MyAPIGateway.Utilities == null || !MyAPIGateway.Utilities.GetVariable(HoldSave.Variable, out string text)) return 0;
            List<SavedHold> holds = HoldSave.Decode(text, MySession.Static.ElapsedGameTime.Ticks, HoldSave.LoadWindowTicks);
            if (holds.Count == 0 || !_gravityPatched) return 0;
            if (!_concealmentOn)
            {
                Log.Info(LogSource, $"The last save held {holds.Count} grids, but Concealment is off, so they are not held.");
                return 0;
            }
            var saved = new Dictionary<long, SavedHold>();
            foreach (SavedHold hold in holds) saved[hold.Id] = hold;
            var seen = new HashSet<long>();
            long deadline = ConcealedHoldRules.SavedDeadline(now, _concealInterval);
            ReadPlayers();
            int count = 0;
            foreach (SavedHold hold in holds)
            {
                if (seen.Contains(hold.Id) || !MyEntities.TryGetEntityById(hold.Id, out MyEntity entity) || entity is not MyCubeGrid grid) continue;
                PhysicalGroup(grid, SavedGroup);
                bool same = true;
                foreach (MyCubeGrid member in SavedGroup)
                {
                    seen.Add(member.EntityId);
                    if (!saved.TryGetValue(member.EntityId, out SavedHold was) || member.MarkedForClose || member.Closed)
                    {
                        same = false;
                        continue;
                    }
                    double metres = Vector3D.Distance(member.PositionComp.GetPosition(), new Vector3D(was.X, was.Y, was.Z));
                    if (!ConcealedHoldRules.MatchesSave(!member.IsStatic && member.Physics?.RigidBody != null, member.BlocksCount, was.Blocks, metres)) same = false;
                }
                if (!same || GroupNear(SavedGroup) || Excluded(grid)) continue;
                foreach (MyCubeGrid member in SavedGroup)
                {
                    if (!Ledger.TryHoldFromSave(member.EntityId, saved[member.EntityId].Motion, now, deadline)) continue;
                    Track(member);
                    Freeze(member);
                    FromSaveIds.Add(member.EntityId);
                    count++;
                }
            }
            foreach (long id in FromSaveIds)
            {
                if (Grids.TryGetValue(id, out Held held)) Sleep(held.Grid);
            }
            SavedGroup.Clear();
            _savedCheckTick = now;
            _fromSave += count;
            _heldEver += count;
            return count;
        }

        /// <summary>
        /// Every few ticks while grids from the save are held: a craft Concealment will not conceal is let go with its old
        /// speed, and one an admin moved or changed at rest. The whole craft goes at once.
        /// </summary>
        private static void CheckFromSave(long now)
        {
            ReadConcealmentSettings();
            ReadPlayers();
            SavedBuffer.Clear();
            SavedBuffer.AddRange(FromSaveIds);
            foreach (long id in SavedBuffer)
            {
                if (!FromSaveIds.Contains(id) || !Grids.TryGetValue(id, out Held held) || !Ledger.TryGet(id, out HoldLedger.Entry entry)) continue;
                MyCubeGrid grid = held.Grid;
                if (grid.MarkedForClose || grid.Closed) continue;
                bool changed = grid.BlocksCount != held.Blocks || Vector3D.DistanceSquared(grid.PositionComp.GetPosition(), held.Spot) > ConcealedHoldRules.SavedSpotMetres * ConcealedHoldRules.SavedSpotMetres;
                PhysicalGroup(grid, SavedGroup);
                SavedVerdict verdict = ConcealedHoldRules.JudgeFromSave(now, entry.SavedDeadline, _concealmentOn, GroupNear(SavedGroup), changed);
                if (verdict == SavedVerdict.Keep) continue;
                _lostTrack++;
                ReleaseSaved(grid, verdict == SavedVerdict.LetGoAtRest);
            }
            SavedBuffer.Clear();
            SavedGroup.Clear();
        }

        /// <summary>Lets go of every grid held from the save that is joined to this one.</summary>
        private static void ReleaseSaved(MyCubeGrid grid, bool atRest)
        {
            PhysicalGroup(grid, ReleaseBuffer);
            foreach (MyCubeGrid member in ReleaseBuffer)
            {
                if (FromSaveIds.Contains(member.EntityId)) Release(member.EntityId, atRest);
            }
            Release(grid.EntityId, atRest);
            ReleaseBuffer.Clear();
        }

        /// <summary>The grid and everything joined to it by rotor, piston, wheel, connector or landing gear.</summary>
        private static void PhysicalGroup(MyCubeGrid grid, List<MyCubeGrid> into)
        {
            into.Clear();
            var group = MyCubeGridGroups.Static?.Physical?.GetGroup(grid);
            if (group?.Nodes != null)
            {
                foreach (var node in group.Nodes)
                {
                    if (node?.NodeData != null) into.Add(node.NodeData);
                }
            }
            if (!into.Contains(grid)) into.Add(grid);
        }

        /// <summary>Whether Concealment's own rule keeps the craft unconcealed (a working refinery, pirates, kept alive).</summary>
        private static bool Excluded(MyCubeGrid grid)
        {
            if (_isExcluded == null || _newConcealGroup == null) return false;
            var group = MyCubeGridGroups.Static?.Physical?.GetGroup(grid);
            if (group == null) return false;
            try
            {
                return true.Equals(_isExcluded.Invoke(_concealment, new[] { _newConcealGroup.Invoke(new object[] { group }) }));
            }
            catch (Exception)
            {
                // The deadline still lets it go
                return false;
            }
        }

        private static readonly List<Vector3D> PlayerSpots = new();

        /// <summary>Where Concealment looks for players: each online player's position.</summary>
        private static void ReadPlayers()
        {
            PlayerSpots.Clear();
            var players = MySession.Static?.Players?.GetOnlinePlayers();
            if (players == null) return;
            foreach (var player in players)
            {
                if (player != null) PlayerSpots.Add(player.GetPosition());
            }
        }

        /// <summary>As Concealment judges it: a player's conceal-distance sphere touches the craft's box.</summary>
        private static bool GroupNear(List<MyCubeGrid> grids)
        {
            if (PlayerSpots.Count == 0) return false;
            BoundingBoxD box = BoundingBoxD.CreateInvalid();
            foreach (MyCubeGrid grid in grids) box.Include(grid.PositionComp.WorldAABB);
            foreach (Vector3D spot in PlayerSpots)
            {
                if (new BoundingSphereD(spot, _concealDistance).Contains(box) != ContainmentType.Disjoint) return true;
            }
            return false;
        }

        /// <summary>Concealment's distance, interval and switch, read again while grids from a save are held. Unreadable: off.</summary>
        private static void ReadConcealmentSettings()
        {
            _concealmentOn = false;
            try
            {
                object data = Member(Member(_concealment, "Settings"), "Data");
                _concealDistance = Convert.ToDouble(Member(data, "ConcealDistance"), CultureInfo.InvariantCulture);
                _concealInterval = Convert.ToInt64(Member(data, "ConcealInterval"), CultureInfo.InvariantCulture);
                _concealmentOn = true.Equals(Member(data, "Enabled")) && _concealDistance > 0;
            }
            catch (Exception ex)
            {
                if (_concealmentUnreadable) return;
                _concealmentUnreadable = true;
                Log.Warn(ex, LogSource, "Could not read Concealment's settings; craft from the last save are not held.");
            }
        }

        private static object Member(object target, string name)
        {
            if (target == null) throw new MissingMemberException("no object for " + name);
            PropertyInfo property = target.GetType().GetProperty(name, Any);
            if (property != null) return property.GetValue(target);
            FieldInfo field = target.GetType().GetField(name, Any) ?? throw new MissingMemberException(target.GetType().Name + " has no " + name);
            return field.GetValue(target);
        }

        // ---- Finding Concealment

        private static Type FindType(string name)
        {
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly.IsDynamic || !string.Equals(assembly.GetName().Name, "Concealment", StringComparison.OrdinalIgnoreCase)) continue;
                Type type = assembly.GetType(name, false);
                if (type != null) return type;
            }
            return null;
        }

        private static object FindConcealment()
        {
            if (_owner?.Torch?.Managers?.GetManager(typeof(IPluginManager)) is IPluginManager plugins)
            {
                foreach (var plugin in plugins.Plugins.Values)
                {
                    if (plugin?.GetType().FullName == "Concealment.ConcealmentPlugin") return plugin;
                }
            }
            // Where Torch lists no plugins (setk's stand-in): the reference Concealment's session manager keeps to it
            object reference = FindType("Concealment.DynamicConcealmentManager")?.GetField("_pluginRef", Any)?.GetValue(null);
            var found = new object[1];
            reference?.GetType().GetMethod("TryGetTarget")?.Invoke(reference, found);
            return found[0];
        }

        private static MethodInfo OneMethod(Type type, string name, Type parameter)
        {
            foreach (MethodInfo method in type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                ParameterInfo[] parameters = method.GetParameters();
                if (method.Name == name && parameters.Length == 1 && parameters[0].ParameterType == parameter) return method;
            }
            throw new MissingMethodException($"ConcealGroup has no {name}({parameter.Name})");
        }
    }
}
