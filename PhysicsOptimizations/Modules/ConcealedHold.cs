using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using Sandbox;
using Sandbox.Game.Entities;
using Sandbox.Game.World;
using Torch;
using Torch.API.Managers;
using Torch.Managers.PatchManager;
using VRage.Game.Components;
using VRage.Game.Components.Session;
using VRage.Game.Entity;
using VRage.ModAPI;
using VRageMath;
using PhysicsOptimizer.Config;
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
    public class ConcealedHold : ViewModel, IPhysicsOptimizer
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
        }

        private static readonly HoldLedger Ledger = new();
        private static readonly Dictionary<long, Held> Grids = new();
        private static readonly ConcurrentQueue<long> Woken = new();
        private static readonly ConcurrentQueue<long> Hit = new();
        // Concealed or revealed from another thread (a console command): handled on the next tick
        private static readonly ConcurrentQueue<object> LateConceals = new();
        private static readonly ConcurrentQueue<object> LateReveals = new();
        private static readonly List<long> Ids = new();
        private static readonly List<MyCubeGrid> GroupBuffer = new();
        private static readonly HashSet<long> HitBuffer = new();

        private static PatchManager _patches;
        private static PatchContext _ctx;
        private static volatile bool _on;
        private static object _concealment;
        private static PropertyInfo _groupGrids;
        private static PropertyInfo _groupConcealed;
        private static PropertyInfo _concealedGroups;
        private static MethodInfo _revealGroup;
        private static PhysicsOptimizerPlugin _owner;

        private static int _heldEver, _released, _stationGroups, _reholds, _reveals, _lostTrack;
        private static long _waterSkips;
        private static bool _waterPatched;

        private PhysicsOptimizerPlugin _plugin;
        private bool _looked;
        private int _ticks;
        private volatile string _status = "Off.";

        public string Name => "Concealed Craft Hold";
        public bool IsEnabled => Wanted(_plugin?.Config);
        public string StatusText => _status;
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
            Unsubscribe(held);
        }

        public void RefreshStatus() => OnPropertyChanged(nameof(StatusText));

        /// <summary>Every tick, whatever the switches say: off lets every craft go.</summary>
        public void Update(ulong frameCounter)
        {
            bool wanted = Wanted(_plugin?.Config);
            if (!wanted || MySession.Static?.Ready != true)
            {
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
                while (LateConceals.TryDequeue(out object concealed)) HoldGroup(concealed, now);
                while (LateReveals.TryDequeue(out object group)) ReleaseGroup(group);
                ProcessWoken(now);
                if (++_ticks < 60) return;
                _ticks = 0;
                Reconcile(now);
                ProcessHits();
                _status = ConcealedHoldRules.Status(Ledger.Count, _heldEver, _released, _stationGroups, _reholds, _reveals, _waterSkips);
            }
            catch (Exception ex)
            {
                Fail(ex);
            }
        }

        /// <summary>The world is going away: let every craft go and take the patches off.</summary>
        public void OnWorldUnloading()
        {
            Stop("the world is unloading");
            _looked = false;
            _status = "Waiting for a world.";
        }

        public void Dispose()
        {
            Stop("the plugin is unloading");
            _plugin = null;
            _owner = null;
        }

        private void Start()
        {
            PatchContext ctx = null;
            try
            {
                Type group = FindType("Concealment.ConcealGroup");
                if (group == null)
                {
                    _status = "Concealment is not installed, so nothing is held.";
                    return;
                }
                if (_patches == null) throw new InvalidOperationException("Torch's patch manager was not found");

                _concealment = FindConcealment() ?? throw new InvalidOperationException("Concealment's plugin is not loaded");
                MethodInfo conceal = OneMethod(group, "Conceal", typeof(Action<MyEntity>));
                MethodInfo reveal = OneMethod(group, "Reveal", typeof(MyEntityComponentUpdater));
                _groupGrids = group.GetProperty("Grids", Any) ?? throw new MissingMemberException("ConcealGroup has no Grids");
                if (!typeof(IEnumerable<MyCubeGrid>).IsAssignableFrom(_groupGrids.PropertyType)) throw new MissingMemberException("ConcealGroup.Grids is no longer a list of grids");
                _groupConcealed = group.GetProperty("IsConcealed", Any) ?? throw new MissingMemberException("ConcealGroup has no IsConcealed");
                _concealedGroups = _concealment.GetType().GetProperty("ConcealedGroups", Any) ?? throw new MissingMemberException("ConcealmentPlugin has no ConcealedGroups");
                _revealGroup = _concealment.GetType().GetMethod("RevealGroup", BindingFlags.Instance | BindingFlags.Public, null, new[] { group }, null)
                    ?? throw new MissingMethodException("ConcealmentPlugin has no RevealGroup");

                // Water Mod lifts a ship afloat every tick: held without gravity, it would rise out of the water
                Type water = WaterModCode.FindGridClass(MyScriptManager.Static.Scripts.Values);
                MethodInfo waterUpdate = null;
                if (water != null)
                {
                    string found = WaterModCode.Fingerprint(water.Assembly);
                    if (found != WaterModCode.KnownFingerprint)
                    {
                        _status = $"Water Mod's code has changed (fingerprint {found}), so nothing is held: a held ship afloat would rise. It needs a new Physics Optimizer version.";
                        Log.Warn(LogSource, _status);
                        return;
                    }
                    waterUpdate = water.GetMethod("UpdateAfter1", Any | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
                }

                ctx = _patches.AcquireContext();
                ctx.GetPattern(conceal).Suffixes.Add(typeof(ConcealedHold).GetMethod(nameof(ConcealEnds), Any));
                ctx.GetPattern(reveal).Prefixes.Add(typeof(ConcealedHold).GetMethod(nameof(RevealStarts), Any));
                if (waterUpdate != null) CostHooks.Pattern(ctx, waterUpdate, "Water Mod's UpdateAfter1").Prefixes.Add(typeof(ConcealedHold).GetMethod(nameof(WaterUpdateStarts), Any));
                _patches.Commit();
                _ctx = ctx;
                _waterPatched = waterUpdate != null;
                _heldEver = _released = _stationGroups = _reholds = _reveals = _lostTrack = 0;
                _waterSkips = 0;
                _ticks = 0;
                _on = true;
                _status = "Active.";
                int adopted = AdoptConcealed();
                Log.Info(LogSource, $"Concealment found and patched{(_waterPatched ? ", Water Mod too" : "")}. Craft already concealed and now held: {adopted}.");
            }
            catch (Exception ex)
            {
                _status = "Could not start, concealed craft are not held: " + ex.GetBaseException().Message;
                Log.Error(ex, LogSource, "Could not start the concealed craft hold; nothing is held.");
                _on = false;
                if (ctx != null) Free(ctx);
            }
        }

        /// <summary>Lets every craft go, then takes the patches off. Safe to call when nothing runs.</summary>
        private static void Stop(string reason)
        {
            _on = false;
            ReleaseAll(reason);
            while (Woken.TryDequeue(out _)) { }
            while (Hit.TryDequeue(out _)) { }
            while (LateConceals.TryDequeue(out _)) { }
            while (LateReveals.TryDequeue(out _)) { }
            _concealment = null;
            _waterPatched = false;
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
                else LateConceals.Enqueue(__instance);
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
                else LateReveals.Enqueue(__instance);
            }
            catch (Exception ex)
            {
                Log.Error(ex, LogSource, "Could not let a revealed group go; the next check lets it go.");
            }
        }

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
                if (true.Equals(_groupConcealed.GetValue(group))) HoldGroup(group, now);
            }
            return Ledger.Count - before;
        }

        private static void HoldGroup(object group, long now)
        {
            if (group == null || _groupGrids.GetValue(group) is not IEnumerable<MyCubeGrid> grids) return;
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
                var held = new Held { Grid = grid };
                Grids[grid.EntityId] = held;
                Subscribe(held);
                _heldEver++;
                _owner?.RigidBodySleep?.Forget(grid.EntityId);
            }
            Freeze(grid);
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
            foreach (Held held in Grids.Values) Unsubscribe(held);
            Grids.Clear();
            if (count > 0) Log.Info(LogSource, $"Let {count} held grids go ({reason}).");
        }

        /// <summary>Gives the grid its gravity and speed back. False when it was not held.</summary>
        private static bool Release(long id)
        {
            if (!Ledger.TryRelease(id, out HeldMotion saved)) return false;
            _released++;
            if (!Grids.TryGetValue(id, out Held held)) return true;
            Grids.Remove(id);
            Unsubscribe(held);

            MyCubeGrid grid = held.Grid;
            var physics = grid?.Physics;
            if (grid == null || grid.MarkedForClose || grid.Closed || physics?.RigidBody == null || grid.IsStatic) return true;
            grid.RecalculateGravity();
            physics.Gravity = grid.NaturalGravity;
            physics.RigidBody.Activate();
            physics.LinearVelocity = new Vector3(saved.LinearX, saved.LinearY, saved.LinearZ);
            physics.AngularVelocity = new Vector3(saved.AngularX, saved.AngularY, saved.AngularZ);
            return true;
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
                MyCubeGrid grid = held.Grid;
                var body = grid.Physics?.RigidBody;
                if (body == null || grid.MarkedForClose || grid.Closed) continue;
                if (!Ledger.TakeRehold(id, body.IsActive, now)) continue;
                Freeze(grid);
                Sleep(grid);
                _reholds++;
            }
        }

        /// <summary>Once a second: lets go of grids Concealment no longer marks, and holds again what woke or got gravity back.</summary>
        private static void Reconcile(long now)
        {
            bool known = _concealment != null;
            Ledger.CopyIds(Ids);
            foreach (long id in Ids)
            {
                if (!Grids.TryGetValue(id, out Held held))
                {
                    Ledger.TryRelease(id, out _);
                    continue;
                }
                MyCubeGrid grid = held.Grid;
                if (grid.MarkedForClose || grid.Closed)
                {
                    Ledger.TryRelease(id, out _);
                    Grids.Remove(id);
                    Unsubscribe(held);
                    continue;
                }
                if (!ConcealedHoldRules.MayStayHeld(_on, (grid.Flags & ConcealedFlag) != 0 && !grid.IsStatic, known))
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
                if (body == null) continue;
                if (body.IsActive || body.Gravity.LengthSquared() > 0f)
                {
                    Freeze(grid);
                    Sleep(grid);
                    _reholds++;
                    if (Ledger.TryGet(id, out HoldLedger.Entry entry)) entry.LastHeld = now;
                }
            }
            Ids.Clear();
        }

        /// <summary>Asks Concealment to reveal the group of a held grid that was hit; retried once a second for a while.</summary>
        private static void ProcessHits()
        {
            HitBuffer.Clear();
            while (Hit.TryDequeue(out long id)) HitBuffer.Add(id);
            foreach (long id in HitBuffer)
            {
                if (!Ledger.TryGet(id, out HoldLedger.Entry entry) || !Ledger.TakeRevealTry(id)) continue;
                object group = entry.Group;
                // A group that is not listed yet would be revealed but listed as concealed afterwards
                if (true.Equals(_groupConcealed.GetValue(group)) && Listed(group) && _revealGroup.Invoke(_concealment, new[] { group }) is int revealed && revealed > 0)
                {
                    _reveals++;
                    continue;
                }
                Hit.Enqueue(id);
            }
            HitBuffer.Clear();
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
