using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using Havok;
using PhysicsOptimizer.Utils;
using Sandbox.Engine.Physics;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.World;
using VRage.Game;
using VRage.Game.Entity;
using VRage.Game.ModAPI;
using VRage.Groups;
using VRage.ModAPI;
using VRageMath;
using VRageMath.Spatial;

namespace PhysicsOptimizer.Modules
{
    /// <summary>What the physics hooks collect during one server cost run. Game thread, except where a method says otherwise.</summary>
    internal sealed class PhysicsRun
    {
        private const int MaxSamples = 50_000;

        /// <summary>One grid's contact points on one thread since the last merge.</summary>
        internal sealed class GridCount
        {
            public long Grid;
            public int Voxel, Grids, Other, Toi;
            public long Ticks;
            public Bucket Owner;
        }

        /// <summary>One thread's counts. Locked by that thread while counting and by the game thread while merging.</summary>
        internal sealed class Bucket
        {
            public readonly Dictionary<long, GridCount> Grids = new();
            public long Defender, Counting;
        }

        private sealed class StepCount
        {
            public int Voxel, Grids, Other, Toi;
            public long Ticks;
        }

        private sealed class GridTotal
        {
            public long Contacts, Ticks, Moved;
        }

        [ThreadStatic] private static Bucket _threadBucket;
        [ThreadStatic] private static PhysicsRun _threadBucketRun;

        public readonly PhysicsCosts Data = new() { SampleEvery = PhysicsHooks.SampleEvery };
        public readonly int GameThread;
        private readonly double _clockPerMs;
        private readonly List<Bucket> _buckets = new();
        private readonly Dictionary<long, GridTotal> _grids = new();
        private readonly Dictionary<long, StepCount> _stepContacts = new();
        private readonly Dictionary<int, long> _lastTimed = new();
        private readonly Dictionary<HkWorld, int> _clusterIds = new();
        private readonly Dictionary<int, Vector3D> _clusterCenters = new();
        private readonly Dictionary<long, long> _shipOfGrid = new();
        private readonly Dictionary<long, string> _shipNames = new();
        private readonly Dictionary<long, int> _shipCluster = new();
        private readonly long[] _tick = new long[(int)PhysicsPart.Count];
        private readonly long[] _open = new long[(int)PhysicsPart.Count];

        private long _tickStart;
        private long _stepEnd;
        private bool _stepRan;
        private long _tickIndex;
        private long _reads;
        private HkWorld _forced;

        public PhysicsRun(CostRun run)
        {
            GameThread = run.GameThread;
            _clockPerMs = run.Data.ClockPerMs;
        }

        /// <summary>After the warm-up: what is counted from now on goes in the report.</summary>
        public bool Measuring { get; private set; }

        public int JointSteps;

        /// <summary>This tick a cluster was stepped on its own, so its parts are kept apart from the normal ticks.</summary>
        public bool SampledTick;

        public void StartMeasuring()
        {
            Measuring = true;
            Data.Samples.Clear();
            Data.Clusters.Clear();
            Array.Clear(Data.Plain, 0, Data.Plain.Length);
            Array.Clear(Data.Sampled, 0, Data.Sampled.Length);
            Data.PlainTicks = Data.SampledTicks = 0;
            Data.ContactTicks = Data.DefenderTicks = Data.CountingTicks = Data.Contacts = Data.OtherMoveTicks = Data.Timings = 0;
            _grids.Clear();
            _lastTimed.Clear();
            _reads = 0;
        }

        public void TickStarts(long now)
        {
            _tickIndex++;
            _tickStart = now;
            _stepEnd = 0;
            _stepRan = false;
            SampledTick = false;
            _forced = null;
            Array.Clear(_tick, 0, _tick.Length);
            Array.Clear(_open, 0, _open.Length);
            _reads++;
        }

        public void TickEnds(long now)
        {
            _reads++;
            if (!Measuring || !_stepRan || _tickStart == 0) return;
            _tick[(int)PhysicsPart.Whole] = now - _tickStart;
            long[] into = SampledTick ? Data.Sampled : Data.Plain;
            for (int i = 0; i < _tick.Length; i++) into[i] += _tick[i];
            if (SampledTick) Data.SampledTicks++;
            else Data.PlainTicks++;
            Data.Timings = _reads;
        }

        /// <summary><paramref name="fromWhole"/>: the time since the tick began is the queued forces, which run first.</summary>
        public void Open(PhysicsPart part, long now, bool fromWhole)
        {
            _reads++;
            if (fromWhole && _tickStart != 0) _tick[(int)PhysicsPart.Forces] += now - _tickStart;
            _open[(int)part] = now;
        }

        public void Close(PhysicsPart part, long now)
        {
            _reads++;
            long start = _open[(int)part];
            if (start == 0) return;
            _open[(int)part] = 0;
            _tick[(int)part] += now - start;
        }

        public void AddPart(PhysicsPart part, long ticks)
        {
            _reads += 2;
            _tick[(int)part] += ticks;
        }

        public void StepEnds(long now)
        {
            Close(PhysicsPart.Step, now);
            _stepEnd = now;
            _stepRan = true;
            Merge(null);
        }

        public void MovingStarts(long now)
        {
            if (_stepEnd != 0) _tick[(int)PhysicsPart.Actions] += now - _stepEnd;
            Open(PhysicsPart.Moving, now, false);
        }

        public long LastTimed(int cluster) => _lastTimed.TryGetValue(cluster, out long tick) ? tick : long.MinValue;

        public void ForceTiming(HkWorld world) => _forced = world;

        /// <summary>A cluster stepped on its own, by this plugin or by the game (its one-by-one and measured steps).</summary>
        public void ClusterStepped(HkWorld world, long took, long now)
        {
            _reads += 2;
            _tick[(int)PhysicsPart.Alone] += took;
            // A game step that times its clusters one by one on a server that steps them together is no normal tick either
            if (Data.Parallel) SampledTick = true;
            int id = ClusterOf(world);
            bool due = Measuring && id >= 0 && (ReferenceEquals(world, _forced) || !_lastTimed.TryGetValue(id, out long last) || _tickIndex - last >= PhysicsHooks.SampleEvery);
            Merge(due ? _stepContacts : null);
            if (!due) return;
            _lastTimed[id] = _tickIndex;
            if (Data.Samples.Count >= MaxSamples)
            {
                if (Data.Samples.Count == MaxSamples) Data.Notes.Add($"Only the first {MaxSamples:N0} cluster timings are shared out.");
                return;
            }
            Data.Samples.Add(Sample(world, id, took / _clockPerMs));
        }

        public void ClusterFinished(HkWorld world, long ticks)
        {
            _reads += 2;
            _tick[(int)PhysicsPart.FinishClusters] += ticks;
            if (!Measuring || SampledTick) return;
            int id = ClusterOf(world);
            if (id < 0) return;
            if (!Data.Clusters.TryGetValue(id, out PhysicsCluster cluster)) Data.Clusters[id] = cluster = new PhysicsCluster { Id = id };
            cluster.FinishTicks += ticks;
        }

        public void BodyMoved(MyPhysicsBody body, long took)
        {
            _reads += 2;
            if (!Measuring) return;
            IMyEntity entity = body.Entity;
            MyCubeGrid grid = entity as MyCubeGrid ?? entity?.GetTopMostParent() as MyCubeGrid;
            if (grid == null)
            {
                Data.OtherMoveTicks += took;
                return;
            }
            Total(grid.EntityId).Moved += took;
        }

        private GridTotal Total(long grid)
        {
            if (!_grids.TryGetValue(grid, out GridTotal total)) _grids[grid] = total = new GridTotal();
            return total;
        }

        /// <summary>Any thread.</summary>
        public GridCount CountContact(long grid, int kind, bool toi, long start)
        {
            Bucket bucket = BucketHere();
            lock (bucket)
            {
                if (!bucket.Grids.TryGetValue(grid, out GridCount count)) bucket.Grids[grid] = count = new GridCount { Grid = grid, Owner = bucket };
                if (kind == 0) count.Voxel++;
                else if (kind == 1) count.Grids++;
                else count.Other++;
                if (toi) count.Toi++;
                bucket.Counting += Stopwatch.GetTimestamp() - start;
                return count;
            }
        }

        /// <summary>Any thread.</summary>
        public void ContactDone(GridCount count, long took)
        {
            lock (count.Owner) count.Ticks += took;
        }

        /// <summary>Any thread.</summary>
        public void AddDefender(long ticks)
        {
            Bucket bucket = BucketHere();
            lock (bucket) bucket.Defender += ticks;
        }

        private Bucket BucketHere()
        {
            if (_threadBucket != null && ReferenceEquals(_threadBucketRun, this)) return _threadBucket;
            var bucket = new Bucket();
            lock (_buckets) _buckets.Add(bucket);
            _threadBucketRun = this;
            _threadBucket = bucket;
            return bucket;
        }

        /// <summary>Takes the threads' counts since the last merge, once Havok's threads are done with the step.</summary>
        private void Merge(Dictionary<long, StepCount> step)
        {
            step?.Clear();
            lock (_buckets)
            {
                foreach (Bucket bucket in _buckets)
                {
                    lock (bucket)
                    {
                        if (Measuring)
                        {
                            Data.DefenderTicks += bucket.Defender;
                            Data.CountingTicks += bucket.Counting;
                        }
                        bucket.Defender = bucket.Counting = 0;
                        foreach (GridCount c in bucket.Grids.Values)
                        {
                            int contacts = c.Voxel + c.Grids + c.Other;
                            if (contacts == 0 && c.Ticks == 0) continue;
                            if (Measuring)
                            {
                                GridTotal total = Total(c.Grid);
                                total.Contacts += contacts;
                                total.Ticks += c.Ticks;
                                Data.Contacts += contacts;
                                Data.ContactTicks += c.Ticks;
                            }
                            if (step != null)
                            {
                                if (!step.TryGetValue(c.Grid, out StepCount s)) step[c.Grid] = s = new StepCount();
                                s.Voxel += c.Voxel;
                                s.Grids += c.Grids;
                                s.Other += c.Other;
                                s.Toi += c.Toi;
                                s.Ticks += c.Ticks;
                            }
                            c.Voxel = c.Grids = c.Other = c.Toi = 0;
                            c.Ticks = 0;
                        }
                    }
                }
            }
        }

        private int ClusterOf(HkWorld world)
        {
            if (_clusterIds.TryGetValue(world, out int id)) return id;
            foreach (MyClusterTree.MyCluster cluster in MyPhysics.Clusters.GetClusters())
            {
                if (cluster.UserData is not HkWorld known) continue;
                _clusterIds[known] = cluster.ClusterId;
                _clusterCenters[cluster.ClusterId] = cluster.AABB.Center;
            }
            return _clusterIds.TryGetValue(world, out id) ? id : -1;
        }

        /// <summary>What each ship in the cluster made Havok do in the step just timed.</summary>
        private ClusterSample Sample(HkWorld world, int cluster, double ms)
        {
            var sample = new ClusterSample { Cluster = cluster, Ms = ms };
            var ships = new Dictionary<long, ShipSample>();
            var counted = new HashSet<long>();
            foreach (HkRigidBody body in world.ActiveRigidBodies)
            {
                MyPhysicsBody physics = body.GetBody();
                IMyEntity entity = physics?.Entity;
                var grid = entity as MyCubeGrid;
                bool own = grid != null;
                grid ??= entity?.GetTopMostParent() as MyCubeGrid;
                if (grid == null)
                {
                    sample.Other[PhysicsWork.Bodies]++;
                    continue;
                }
                ShipSample ship = ShipFor(grid, ships, cluster);
                ship.Work[PhysicsWork.Bodies]++;
                if (!own || !counted.Add(grid.EntityId)) continue;
                if (physics is MyGridPhysics gridPhysics) ship.Work[PhysicsWork.Shapes] += gridPhysics.Shape?.ShapeCount ?? 0;
                AddContacts(grid, ship);
            }
            // Contacts of grids that fell asleep in the step still cost it
            foreach (long gridId in _stepContacts.Keys)
            {
                if (counted.Contains(gridId) || !MyEntities.TryGetEntityById(gridId, out MyEntity found) || found is not MyCubeGrid grid) continue;
                AddContacts(grid, ShipFor(grid, ships, cluster));
            }
            sample.Ships.AddRange(ships.Values);
            return sample;
        }

        private void AddContacts(MyCubeGrid grid, ShipSample ship)
        {
            if (!_stepContacts.TryGetValue(grid.EntityId, out StepCount c)) return;
            bool wheel = GridDefender.IsWheelSubgrid(grid, out _);
            ship.Work[wheel ? PhysicsWork.WheelTerrain : PhysicsWork.HullTerrain] += c.Voxel;
            ship.Work[PhysicsWork.GridContacts] += c.Grids;
            ship.Work[PhysicsWork.OtherContacts] += c.Other;
            ship.Work[PhysicsWork.Toi] += c.Toi;
            ship.Work[PhysicsWork.ContactCode] += c.Ticks / _clockPerMs;
        }

        private ShipSample ShipFor(MyCubeGrid grid, Dictionary<long, ShipSample> ships, int cluster)
        {
            MyCubeGrid main = GridUtils.GetMainGrid(grid) ?? grid;
            long id = main.EntityId;
            _shipOfGrid[grid.EntityId] = id;
            if (ships.TryGetValue(id, out ShipSample ship)) return ship;
            ship = new ShipSample { Ship = id };
            var group = MyCubeGridGroups.Static?.Mechanical?.GetGroup(main);
            ship.Work[PhysicsWork.Joints] = group?.Nodes == null ? 0 : Math.Max(0, group.Nodes.Count - 1);
            ships[id] = ship;
            _shipNames[id] = main.DisplayName ?? "";
            _shipCluster[id] = cluster;
            return ship;
        }

        /// <summary>Turns what was counted into ships, players and factions. Call once, after the hooks are off.</summary>
        public void Finish(CostData data)
        {
            data.Physics = Data;
            if (!Measuring || Data.Ticks == 0) return;
            try
            {
                var ships = new Dictionary<long, PhysicsShip>();
                PhysicsShip Of(long shipId)
                {
                    if (!ships.TryGetValue(shipId, out PhysicsShip ship)) ships[shipId] = ship = Describe(shipId);
                    return ship;
                }

                foreach (KeyValuePair<long, GridTotal> grid in _grids)
                {
                    PhysicsShip ship = Of(ShipOfGrid(grid.Key));
                    ship.ContactTicks += grid.Value.Ticks;
                    ship.Contacts += grid.Value.Contacts;
                    ship.MoveTicks += grid.Value.Moved;
                }
                foreach (ClusterSample sample in Data.Samples)
                    foreach (ShipSample ship in sample.Ships) Of(ship.Ship);

                Data.Ships = ships.Values.ToList();
                Data.Share(PhysicsCalibration.Weights());
                foreach (KeyValuePair<int, ClusterShare> share in Data.ClusterShares)
                {
                    if (!Data.Clusters.TryGetValue(share.Key, out PhysicsCluster cluster)) Data.Clusters[share.Key] = cluster = new PhysicsCluster { Id = share.Key };
                    PhysicsShip top = Data.Ships.Where(s => s.Cluster == share.Key && s.Share != null).OrderByDescending(s => s.Share.AloneMs).FirstOrDefault();
                    if (top != null) cluster.Gps = top.Gps;
                    else if (_clusterCenters.TryGetValue(share.Key, out Vector3D center)) cluster.Gps = Gps("Cluster " + share.Key, center);
                }
                data.PhysicsCsv = PhysicsReport.Csv(Data, _shipNames);
            }
            catch (Exception ex)
            {
                Data.Notes.Add("The ships could not all be named: " + CostReport.Clean(ex.Message));
            }
        }

        private long ShipOfGrid(long grid)
        {
            if (_shipOfGrid.TryGetValue(grid, out long ship)) return ship;
            if (MyEntities.TryGetEntityById(grid, out MyEntity found) && found is MyCubeGrid live) return (GridUtils.GetMainGrid(live) ?? live).EntityId;
            return grid;
        }

        private PhysicsShip Describe(long id)
        {
            var ship = new PhysicsShip { Id = id, Cluster = _shipCluster.TryGetValue(id, out int cluster) ? cluster : -1 };
            ship.Name = _shipNames.TryGetValue(id, out string name) ? name : "";
            if (!MyEntities.TryGetEntityById(id, out MyEntity found) || found is not MyCubeGrid main || main.MarkedForClose)
            {
                ship.Name = (ship.Name.Length == 0 ? "grid " + id.ToString(CultureInfo.InvariantCulture) : ship.Name) + " (gone)";
                return ship;
            }
            ship.Name = main.DisplayName ?? "";
            ship.Small = main.GridSizeEnum == MyCubeSize.Small;
            ship.Station = main.IsStatic;
            ship.Gps = Gps(ship.Name, main.PositionComp.GetPosition());

            var group = MyCubeGridGroups.Static?.Mechanical?.GetGroup(main);
            if (group?.Nodes != null && group.Nodes.Count > 0)
            {
                var nodes = group.Nodes;
                ship.Grids = nodes.Count;
                ship.Joints = nodes.Count - 1;
                ship.Blocks = 0;
                foreach (var node in nodes)
                {
                    MyCubeGrid part = node.NodeData;
                    if (part == null) continue;
                    ship.Blocks += part.BlocksCount;
                    if (part != main && GridDefender.IsWheelSubgrid(part, out _)) ship.Wheels++;
                }
            }
            else ship.Blocks = main.BlocksCount;

            ship.DockedTo = DockedTo(main);
            Owner(main, ship);
            return ship;
        }

        /// <summary>The ship this one is docked to by connector or landing gear: the biggest other ship in its physical group.</summary>
        private static string DockedTo(MyCubeGrid main)
        {
            var group = MyCubeGridGroups.Static?.Physical?.GetGroup(main);
            if (group?.Nodes == null || group.Nodes.Count < 2) return null;
            var nodes = group.Nodes;
            MyCubeGrid host = null;
            int hostBlocks = -1;
            foreach (var node in nodes)
            {
                MyCubeGrid grid = node.NodeData;
                if (grid == null) continue;
                MyCubeGrid other = GridUtils.GetMainGrid(grid) ?? grid;
                int blocks = other.BlocksCount;
                if (blocks > hostBlocks)
                {
                    hostBlocks = blocks;
                    host = other;
                }
            }
            return host == null || host == main ? null : host.DisplayName;
        }

        private static void Owner(MyCubeGrid main, PhysicsShip ship)
        {
            long owner = main.BigOwners != null && main.BigOwners.Count > 0 ? main.BigOwners[0] : 0;
            if (owner == 0)
            {
                ship.OwnerKind = PhysicsOwnerKind.Unowned;
                return;
            }
            MySession session = MySession.Static;
            ship.Owner = session?.Players?.TryGetIdentity(owner)?.DisplayName ?? ("identity " + owner.ToString(CultureInfo.InvariantCulture));
            ship.OwnerKind = session?.Players?.IdentityIsNpc(owner) == true ? PhysicsOwnerKind.Npc : PhysicsOwnerKind.Player;
            if (session?.Factions?.TryGetPlayerFaction(owner) is MyFaction faction)
            {
                ship.Faction = $"[{faction.Tag}] {faction.Name}";
                ship.NpcFaction = faction.IsEveryoneNpc();
            }
        }

        private static string Gps(string name, Vector3D at)
        {
            string label = CostReport.Clean(name).Replace(':', ' ');
            if (label.Length > 32) label = label.Substring(0, 32);
            return string.Format(CultureInfo.InvariantCulture, "GPS:{0}:{1:F0}:{2:F0}:{3:F0}:", label, at.X, at.Y, at.Z);
        }
    }
}
