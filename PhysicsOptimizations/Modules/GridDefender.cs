using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using Havok;
using Sandbox;
using Sandbox.Engine.Multiplayer;
using Sandbox.Engine.Physics;
using Sandbox.Engine.Utils;
using Sandbox.Game;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.GameSystems;
using Torch.Managers.PatchManager;
using VRage.Game;
using VRage.Game.Entity;
using VRage.Game.ModAPI;
using VRage.ModAPI;
using VRageMath;
using PhysicsOptimizer.Config;
using PhysicsOptimizer.Services;
using PhysicsOptimizer.Utils;
using Sandbox.Game.Entities.Blocks;
using Sandbox.Game.World;
using VRage.Collections;
using VRage.Voxels;

namespace PhysicsOptimizer.Modules
{
    /// <summary>
    /// Grid Defender: zero-cost collision defense, kinetic damage interception, player-made missile
    /// tracking, anti-clang damping, push-apart separation, voxel cut-out suppression, and layered
    /// armor occlusion.
    /// </summary>
    public class GridDefender : IPhysicsOptimizer
    {
        private const string LogSource = "GridDefender";

        public string Name => "Grid Defender";
        public string Description => "Collision mitigation, kinetic damage defense, missile tracking, and layered armor occlusion.";
        public bool IsEnabled => _plugin?.Config != null && _plugin.Config.Enabled && _plugin.Config.EnableGridDefender;

        private PhysicsOptimizerPlugin _plugin;

        private class MissileEngagement
        {
            public long GroupId;
            public ulong ExpireFrame;
            public string MissileName;
            public string TargetName;
            public float InitialSpeed;
            public int ImpactCount;
            public bool NotificationSent;
        }

        private struct PushApartAction
        {
            public long GridId;
            public Vector3D SeparationDir;
            public float Distance;
            public Vector3D StartPos;
            public bool VoxelPush;
            public bool ConvertToStatic;
            public bool ConvertToDynamic;
            public bool IsRescue;
            public bool IsAdminRescue;
            /// <summary>Made because of another ship, not terrain.</summary>
            /// <summary>What it is stuck in, for the messages, or null for terrain.</summary>
            public string StuckIn;
        }

        private sealed class EscapeRecord
        {
            public Vector3D Direction;
            public ulong Frame;
            public int Level;
        }

        public sealed class ClangOffender : INotifyPropertyChanged
        {
            public event PropertyChangedEventHandler PropertyChanged;
            private void OnPropertyChanged([CallerMemberName] string propName = null)
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propName));
            }

            public long ConstructId { get; set; }
            public string DisplayName { get; set; }
            public int TotalClangs { get; set; }
            public int PeakRate { get; set; }
            public int CurrentRate { get; set; }
            public DateTime LastClangUtc { get; set; }
            public Vector3D LastPosition { get; set; }
            /// <summary>Where the construct was when the list was built (its last clang spot if it is gone).</summary>
            public Vector3D CurrentPosition { get; set; }
            public string LocationDisplay { get; set; }

            private bool _isAnchored;
            public bool IsAnchored
            {
                get => _isAnchored;
                set
                {
                    if (_isAnchored != value)
                    {
                        _isAnchored = value;
                        OnPropertyChanged();
                        OnPropertyChanged(nameof(CanAnchor));
                        OnPropertyChanged(nameof(AnchorButtonText));
                        OnPropertyChanged(nameof(BannerAnchorButtonText));
                    }
                }
            }

            private bool _isDepowered;
            public bool IsDepowered
            {
                get => _isDepowered;
                set
                {
                    if (_isDepowered != value)
                    {
                        _isDepowered = value;
                        OnPropertyChanged();
                        OnPropertyChanged(nameof(CanDepower));
                        OnPropertyChanged(nameof(DepowerButtonText));
                        OnPropertyChanged(nameof(BannerDepowerButtonText));
                    }
                }
            }

            public bool CanAnchor => !IsAnchored;
            public bool CanDepower => !IsDepowered;
            public string AnchorButtonText => IsAnchored ? "⚓ Anchored" : "⚓ Anchor";
            public string DepowerButtonText => IsDepowered ? "🔌 Depowered" : "🔌 Depower";
            public string BannerAnchorButtonText => IsAnchored ? "⚓ ANCHORED" : "⚓ ANCHOR";
            public string BannerDepowerButtonText => IsDepowered ? "🔌 DEPOWERED" : "🔌 DEPOWER";
            public const int ActiveClangThreshold = 5;
            public bool IsActive => CurrentRate >= ActiveClangThreshold;
            public string StatusDisplay
            {
                get
                {
                    if (CurrentRate >= 15) return $"🔥 CRITICAL: {CurrentRate}/s";
                    if (CurrentRate >= ActiveClangThreshold) return $"⚡ CLANG: {CurrentRate}/s";
                    if (CurrentRate > 0) return $"🟢 CONTACT: {CurrentRate}/s";
                    return $"💤 IDLE ({FormatTimeAgo(LastClangUtc)})";
                }
            }
            public string StatusColor
            {
                get
                {
                    if (CurrentRate >= 15) return "#EF4444";
                    if (CurrentRate >= ActiveClangThreshold) return "#F59E0B";
                    if (CurrentRate > 0) return "#10B981";
                    return "#9CA3AF";
                }
            }
            public string SummaryText => $"{TotalClangs:N0} clangs | Peak: {PeakRate:N0}/s | {LocationDisplay}";

            private static string FormatTimeAgo(DateTime dt)
            {
                var diff = DateTime.UtcNow - dt;
                if (diff.TotalSeconds < 60) return $"{Math.Max(1, (int)diff.TotalSeconds)}s ago";
                if (diff.TotalMinutes < 60) return $"{(int)diff.TotalMinutes}m ago";
                return $"{(int)diff.TotalHours}h ago";
            }
        }

        public sealed class PhysicsIncident
        {
            public DateTime UtcTime { get; set; }
            public string Icon { get; set; }
            public string BaseMessage { get; set; }
            public string GroupKey { get; set; }
            public int RepeatCount { get; set; } = 1;

            public string FormattedTime => UtcTime.ToLocalTime().ToString("HH:mm:ss");
            public string DisplayMessage => RepeatCount > 1 ? $"{BaseMessage} (x{RepeatCount})" : BaseMessage;
            public string Message => DisplayMessage;
            public string FullText => $"{FormattedTime} {Icon} {DisplayMessage}";
        }

        private sealed class ConstructClangRecord
        {
            public long ConstructId;
            public string DisplayName;
            public int TotalClangs;
            public int PeakRate;
            public int CurrentSecondClangs;
            public int PreviousSecondClangs;
            public ulong CurrentSecondStartFrame;
            public ulong LastClangFrame;
            public ulong LastClangSurgeIncidentFrame;
            // Clangs found from contacts, where the damage hook never runs
            public int ContactRate;
            public ulong ContactRateUntil;
            public DateTime LastClangUtc;
            public Vector3D LastPosition;
            // Last push-apart decision about this construct, for the heartbeat: swapped whole, since both threads use it
            public volatile PushVerdict Verdict;
            public volatile ClangCause LastCause;
        }

        private sealed class PushVerdict
        {
            public readonly string Text;
            public readonly ulong Frame;

            public PushVerdict(string text, ulong frame)
            {
                Text = text;
                Frame = frame;
            }
        }

        private struct VoxelArbDebugMarker
        {
            public string GridName;
            public Vector3D OldForcePos;
            public Vector3D NewForcePos;
        }

        private static long _nextMissileGroupId = 0;

        private readonly ConcurrentQueue<PushApartAction> _pushQueue = new();
        private static readonly ConcurrentDictionary<long, VoxelArbDebugMarker> _pendingVoxelArbDebugGps = new();
        private static readonly ConcurrentDictionary<long, ConstructClangRecord> _constructClangRecords = new();
        private readonly ConcurrentDictionary<long, MissileEngagement> _activeMissiles = new();
        private readonly ConcurrentDictionary<long, ulong> _lastDeformationFrames = new();
        private readonly ConcurrentDictionary<long, int> _consecutiveContactFrames = new();
        private readonly ConcurrentDictionary<long, ulong> _lastContactFrameTracker = new();
        private readonly ConcurrentDictionary<long, ulong> _lastRammingLogFrames = new();
        private readonly ConcurrentDictionary<long, ulong> _lastVoxelLogFrames = new();
        private readonly ConcurrentDictionary<long, ulong> _lastStationLogFrames = new();
        private readonly ConcurrentDictionary<long, ulong> _lastSubgridLogFrames = new();
        private readonly ConcurrentDictionary<long, ulong> _lastExtremeSpeedLogFrames = new();
        private static readonly ConcurrentDictionary<long, ulong> _lastVoxelArbitratorLogFrames = new();

        private static readonly ConcurrentDictionary<long, ulong> _lastVoxelContactFrames = new();
        // Own-body voxel contact only (excludes wheel contact forwarded to the base grid); gates parked-rover sleep.
        private static readonly ConcurrentDictionary<long, ulong> _lastOwnVoxelContactFrames = new();
        // Quiet terrain sleep (GVK-Settings#977): only deep or moving terrain contact, written while that rule is on.
        // Same split as above: the plain maps include wheel contact forwarded to the vehicle, the own maps do not.
        private static readonly ConcurrentDictionary<long, ulong> _lastDeepVoxelContactFrames = new();
        private static readonly ConcurrentDictionary<long, ulong> _lastOwnDeepVoxelContactFrames = new();
        private static readonly ConcurrentDictionary<long, ulong> _lastMovingVoxelContactFrames = new();
        private static readonly ConcurrentDictionary<long, ulong> _lastOwnMovingVoxelContactFrames = new();
        [ThreadStatic]
        private static List<MyCubeGrid> _verdictGroupBuffer;
        private readonly QuietWarmUp _quietWarmUp = new();
        private readonly ConcurrentDictionary<long, int> _consecutiveVoxelContactFrames = new();
        private readonly ConcurrentDictionary<long, ulong> _lastVoxelContactFrameTracker = new();
        private readonly ConcurrentDictionary<long, Vector3D> _voxelContactStartPositions = new();
        private readonly ConcurrentDictionary<long, ulong> _lastPushApartGateLogFrames = new();
        private readonly ConcurrentDictionary<long, int> _pushApartAttempts = new();
        // Grids that gave up without being stationed: no more pushes until they stop asking for some time (value = last request frame).
        private readonly ConcurrentDictionary<long, ulong> _pushApartStoodDown = new();
        private readonly ConcurrentDictionary<long, EscapeRecord> _lastEscapes = new();
        // Ships stuck in each other: the physics threads count, UpdateStuckShips decides on the game thread.
        private readonly ShipPairTracker _shipPairs = new();
        private readonly StuckShipWorld _stuckShipWorld = new();
        private readonly List<PairDecision> _pairDecisions = new();
        /// <summary>Decisions of the last check still to be acted on, ships in stations first.</summary>
        private readonly Queue<PairDecision> _dueDecisions = new Queue<PairDecision>();
        private readonly List<PairExit> _pairExits = new();
        private readonly StationProbe _stationProbe = new();
        /// <summary>Ships pushed off a station in this check: moved once, not again by a second station or a ship.</summary>
        private readonly HashSet<long> _pushedOffStation = new();
        private const string AnotherShip = "another ship", AStation = "a station";

        // Wheel subgrid cache: key=wheel subgrid id, value=base grid id (negative sentinel = not a wheel).
        private static readonly ConcurrentDictionary<long, long> _wheelBaseGridIds = new();
        /// <summary>A wheel's grid is its wheel block, plus anything welded onto it; more than this is no wheel.</summary>
        private const int MaxWheelGridBlocks = 4;
        private readonly ConcurrentDictionary<long, Vector3D> _contactStartPositions = new();
        private readonly ConcurrentDictionary<long, ulong> _lastPushApartGiveUpLogFrames = new();

        // Layered Armor Occlusion context tracking: Key: Grid EntityId, Value: Global impact position
        private static readonly ConcurrentDictionary<long, Vector3D> _lastImpactPositions = new();

        // Push-apart escape direction source: raw voxel contact normal cached per grid, independent of the arbitrator toggle
        private static readonly ConcurrentDictionary<long, Vector3D> _lastVoxelContactNormals = new();

        // Push-apart context tracking: deepest Havok contact penetration of the latest contact frame per grid (distance < 0
        // means penetrating), with its frame so later contacts in the same frame keep the deepest one (GVK-Settings#916).
        // One map, updated atomically: a second map written after it could be left holding a shallower value by another thread.
        private struct PenetrationSample
        {
            public ulong Frame;
            public float Distance;
        }
        private static readonly ConcurrentDictionary<long, PenetrationSample> _voxelPenetrationSamples = new();

        /// <summary>
        /// Stores a contact's penetration. Havok reports one contact point per callback, so the first contact of a frame
        /// replaces the old value and later ones only keep it if they are deeper. Returns true if this contact is now the
        /// frame's deepest, so its normal is the one push-apart escapes along.
        /// </summary>
        private static bool RecordContactPenetration(long gridId, float distance, ulong frame)
        {
            PenetrationSample sample = _voxelPenetrationSamples.AddOrUpdate(gridId,
                new PenetrationSample { Frame = frame, Distance = distance },
                (k, old) => new PenetrationSample { Frame = frame, Distance = PushApartRules.DeepestThisFrame(frame != 0 && old.Frame == frame, old.Distance, distance) });
            return PushApartRules.IsDeepestContact(sample.Distance, distance);
        }

        private static bool TryGetPenetration(long gridId, out float distance)
        {
            bool found = _voxelPenetrationSamples.TryGetValue(gridId, out PenetrationSample sample);
            distance = found ? sample.Distance : 0f;
            return found;
        }

        // Macroscopic terrain normal and altitude cache per colliding grid per frame: key = grid EntityId
        private struct MacroTerrainCacheEntry
        {
            public ulong Frame;
            public Vector3D SurfaceNormal;
            public Vector3D SurfaceCenter;
            public double CenterAltDiff;
            public bool IsSubmerged;
            public TerrainBurial Burial;
        }

        private static readonly ConcurrentDictionary<long, MacroTerrainCacheEntry> _macroTerrainCache = new();

        // Per-voxel-map coarse modification map: Key: voxel EntityId, Value: set of modified 32m region buckets.
        // Tracked from MyVoxelBase.RangeChanged (fires per carve operation), so a drilled planet only records
        // the carved regions - pristine terrain everywhere else keeps the raycast-free push direction fast path.
        private static readonly ConcurrentDictionary<long, ConcurrentDictionary<long, byte>> _modifiedVoxelRegions = new();
        private static readonly ConcurrentDictionary<long, MyVoxelBase.StorageChanged> _voxelRangeHandlers = new();
        private const int VoxelRegionBucketShift = 5; // 32m buckets (voxel storage cells are 1m)

        private static bool _damageHandlerRegistered;

        // Distance above a terrain contact point at which the terrain contact fix looks for a ceiling.
        private const double CeilingProbeMeters = 1.0;

        private struct CeilingCacheEntry
        {
            public ulong Frame;
            public bool HitAir;
        }
        private static readonly ConcurrentDictionary<(long, Vector3I), CeilingCacheEntry> _ceilingCache = new();

        [ThreadStatic]
        private static List<MyCubeGrid> _wheelResolveBuffer;

        [ThreadStatic]
        private static List<MyCubeGrid> _pushMechanicalGroupBuffer;

        public static void UpdateCollisionContext(long gridId, Vector3D position)
        {
            _lastImpactPositions[gridId] = position;
        }

        public static void RemoveCollisionContext(long gridId)
        {
            _lastImpactPositions.TryRemove(gridId, out _);
            _lastVoxelContactNormals.TryRemove(gridId, out _);
            _voxelPenetrationSamples.TryRemove(gridId, out _);
            _macroTerrainCache.TryRemove(gridId, out _);
            _burialCache.TryRemove(gridId, out _);
        }

        public void Init(PhysicsOptimizerPlugin plugin)
        {
            _plugin = plugin;
            ClearCollections();
            SyncVoxelFakes();
            Log.Info(LogSource, "Initialized successfully.");
        }

        /// <summary>Game thread, master switch on. <paramref name="tick"/> paces the sweep; stamps compare with <paramref name="simFrame"/> (audit C3).</summary>
        public void Update(ulong tick, ulong simFrame)
        {
            // Runs only with the master switch on, as does the contact stamping: the same switches as the callback
            PhysicsOptimizerConfig config = _plugin?.Config;
            _quietWarmUp.Observe(config != null && config.EnableQuietTerrainSleep && config.EnablePhysicsOptimizations && config.EnableRigidBodySleep, simFrame);
            SweepCaches(tick, simFrame);
        }

        public void Update(ulong tick) => Update(tick, MySandboxGame.Static?.SimulationFrameCounter ?? 0);

        public void UpdateConfig(PhysicsOptimizerConfig config)
        {
            SyncVoxelFakes();
            // The queue only drains while the master switch is on: drop everything queued before it went off, player
            // rescues included (the plugin is off, rescue commands too), so none runs late when it comes back on
            if (config != null && !config.Enabled)
            {
                while (_pushQueue.TryDequeue(out _)) { }
            }
        }

        public void OnEntityAdded(MyEntity entity)
        {
            if (entity is MyVoxelBase voxel && voxel.Storage != null) HookVoxelStorage(voxel);
        }

        private static void HookVoxelStorage(MyVoxelBase voxel)
        {
            MyVoxelBase.StorageChanged handler = (v, min, max, flags) => MarkVoxelRange(v, min, max);
            if (_voxelRangeHandlers.TryAdd(voxel.EntityId, handler))
            {
                voxel.RangeChanged += handler;
            }
        }

        private static void MarkVoxelRange(MyVoxelBase voxel, Vector3I min, Vector3I max)
        {
            ConcurrentDictionary<long, byte> buckets = _modifiedVoxelRegions.GetOrAdd(voxel.EntityId, _ => new ConcurrentDictionary<long, byte>());
            int bMinX = min.X >> VoxelRegionBucketShift, bMinY = min.Y >> VoxelRegionBucketShift, bMinZ = min.Z >> VoxelRegionBucketShift;
            int bMaxX = max.X >> VoxelRegionBucketShift, bMaxY = max.Y >> VoxelRegionBucketShift, bMaxZ = max.Z >> VoxelRegionBucketShift;
            long cellCount = (long)(bMaxX - bMinX + 1) * (bMaxY - bMinY + 1) * (bMaxZ - bMinZ + 1);
            if (cellCount > 4096)
            {
                // Huge carve (voxel clear/removal tool) - mark the whole map modified instead of iterating
                buckets[-1L] = 1;
                return;
            }
            for (int x = bMinX; x <= bMaxX; x++)
            {
                for (int y = bMinY; y <= bMaxY; y++)
                {
                    for (int z = bMinZ; z <= bMaxZ; z++)
                    {
                        buckets[PackBucket(x, y, z)] = 1;
                    }
                }
            }
        }

        private static long PackBucket(int x, int y, int z)
        {
            return ((long)(uint)x << 42) | ((long)(uint)y << 21) | (uint)z;
        }

        public static int CachedModifiedVoxelBucketsCount
        {
            get
            {
                int total = 0;
                foreach (var dict in _modifiedVoxelRegions.Values)
                {
                    total += dict.Count;
                }
                return total;
            }
        }

        public static int CachedMacroTerrainCount => _macroTerrainCache.Count;

        /// <summary>True if the 32m region around worldPos was carved/drilled at some point (per RangeChanged tracking).</summary>
        private static bool IsVoxelRegionModified(MyVoxelBase voxel, Vector3D worldPos)
        {
            if (!_modifiedVoxelRegions.TryGetValue(voxel.EntityId, out ConcurrentDictionary<long, byte> buckets) || buckets.IsEmpty) return false;
            if (buckets.ContainsKey(-1L)) return true;
            Vector3D local = (worldPos - voxel.PositionLeftBottomCorner) / voxel.VoxelSize;
            int cx = (int)Math.Floor(local.X), cy = (int)Math.Floor(local.Y), cz = (int)Math.Floor(local.Z);
            long bucket = PackBucket(cx >> VoxelRegionBucketShift, cy >> VoxelRegionBucketShift, cz >> VoxelRegionBucketShift);
            return buckets.ContainsKey(bucket);
        }

        // Per-grid terrain burial, judged from voxel content so digging done before a restart counts (GVK-Settings#916).
        private struct BurialCacheEntry
        {
            public ulong Frame;
            public TerrainBurial Burial;
            public Vector3D SurfacePoint;
            public double AltDiff;
        }

        private static readonly ConcurrentDictionary<long, BurialCacheEntry> _burialCache = new();
        private const ulong BurialCacheFrames = 10;

        [ThreadStatic]
        private static MyStorageData _voxelProbeData;

        /// <summary>
        /// Where the grid centre sits against planet terrain. The heightmap alone ignores digging, so a centre under it
        /// is checked against the voxels: open air means a dug space, rock with air above it means a mine.
        /// </summary>
        private static TerrainBurial GetTerrainBurial(MyCubeGrid grid, MyPlanet planet, ulong currentFrame, out Vector3D surfacePoint, out double altDiff)
        {
            Vector3D center = grid.PositionComp.WorldVolume.Center;
            surfacePoint = center;
            altDiff = 0.0;
            if (planet == null) return TerrainBurial.AboveSurface;

            if (currentFrame > 0 && _burialCache.TryGetValue(grid.EntityId, out BurialCacheEntry cached) &&
                currentFrame >= cached.Frame && currentFrame - cached.Frame < BurialCacheFrames)
            {
                surfacePoint = cached.SurfacePoint;
                altDiff = cached.AltDiff;
                return cached.Burial;
            }

            Vector3D core = planet.PositionComp.WorldVolume.Center;
            surfacePoint = planet.GetClosestSurfacePointGlobal(ref center);
            altDiff = (center - core).Length() - (surfacePoint - core).Length();

            bool inRock = false;
            bool airAbove = false;
            if (altDiff < 0.0)
            {
                inRock = IsPointInRock(planet, center);
                airAbove = inRock && HasAirBetween(planet, center, surfacePoint);
            }

            TerrainBurial burial = PushApartRules.Classify(true, altDiff, inRock, airAbove);
            if (currentFrame > 0)
            {
                _burialCache[grid.EntityId] = new BurialCacheEntry { Frame = currentFrame, Burial = burial, SurfacePoint = surfacePoint, AltDiff = altDiff };
            }
            return burial;
        }

        /// <summary>The planet a voxel contact belongs to (a collision piece's root), or null for an asteroid.</summary>
        private static MyPlanet PlanetOf(MyVoxelBase voxel) => (voxel?.RootVoxel ?? voxel) as MyPlanet;

        private static readonly Vector3D[] EnclosureDirections =
        {
            Vector3D.Up, Vector3D.Down, Vector3D.Left, Vector3D.Right, Vector3D.Forward, Vector3D.Backward
        };

        /// <summary>
        /// True if a grid on an asteroid sits in a cave or tunnel: its centre in open air and rock within reach along
        /// most of the six axis directions. Only at give-up, so the column reads (1 m apart) are rare.
        /// </summary>
        private static bool IsInAsteroidDugSpace(MyVoxelBase voxel, MyCubeGrid grid)
        {
            if (voxel == null || grid == null) return false;
            Vector3D center = grid.PositionComp.WorldVolume.Center;
            bool centerInRock = IsPointInRock(voxel, center);
            int directionsWithRock = 0;
            if (!centerInRock)
            {
                double reach = PushApartRules.EnclosureReachMeters(grid.PositionComp.WorldVolume.Radius);
                foreach (Vector3D dir in EnclosureDirections)
                {
                    for (double d = 1.0; d <= reach; d += 1.0)
                    {
                        if (IsPointInRock(voxel, center + dir * d))
                        {
                            directionsWithRock++;
                            break;
                        }
                    }
                }
            }
            return PushApartRules.IsAsteroidDugSpace(centerInRock, directionsWithRock);
        }

        /// <summary>
        /// True if a point in a planet's rock would count as buried under undug rock (no open air up to the surface),
        /// the class that earns the lift to the surface.
        /// </summary>
        private static bool WouldBeBuried(MyPlanet planet, Vector3D point)
        {
            if (planet == null) return false;
            Vector3D core = planet.PositionComp.WorldVolume.Center;
            Vector3D surface = planet.GetClosestSurfacePointGlobal(ref point);
            double altDiff = (point - core).Length() - (surface - core).Length();
            if (altDiff >= 0.0) return false;
            return PushApartRules.Classify(true, altDiff, centerInRock: true, airAboveCenter: HasAirBetween(planet, point, surface)) == TerrainBurial.Buried;
        }

        /// <summary>True if any point on the line from a buried centre up to the heightmap surface is open air (or the line is too long to check).</summary>
        private static bool HasAirBetween(MyVoxelBase voxel, Vector3D from, Vector3D to)
        {
            Vector3D delta = to - from;
            double length = delta.Length();
            if (length < 1e-3) return false;
            if (PushApartRules.ColumnTooDeepToCheck(length)) return true;
            Vector3D dir = delta / length;
            // Every half metre near the centre (a shallow pit or trench floor), then every 2 m (GVK-Settings#916)
            int samples = PushApartRules.ColumnSampleCount(length);
            for (int i = 0; i < samples; i++)
            {
                if (!IsPointInRock(voxel, from + dir * PushApartRules.ColumnSampleDistance(i))) return true;
            }
            return false;
        }

        /// <summary>
        /// True if voxel content at the world point is solid: the same 8-voxel interpolation as
        /// MyVoxelBase.CountPointsInside, with a per-thread buffer because contact callbacks run off the game thread.
        /// A planet's collision piece is read through the whole planet, so points near the piece's edge are not taken for air.
        /// </summary>
        internal static bool IsPointInRock(MyVoxelBase voxel, Vector3D worldPoint)
        {
            voxel = voxel?.RootVoxel ?? voxel;
            var storage = voxel?.Storage;
            if (storage == null || storage.Closed) return false;

            MatrixD inv = voxel.PositionComp.WorldMatrixInvScaled;
            Vector3D.Transform(ref worldPoint, ref inv, out Vector3D local);
            Vector3D o = local + (Vector3D)(voxel.Size / 2);
            Vector3I cell = new Vector3I((int)Math.Floor(o.X), (int)Math.Floor(o.Y), (int)Math.Floor(o.Z));
            Vector3D f = o - new Vector3D(cell);
            Vector3I size = voxel.Size;
            if (cell.X < 0 || cell.Y < 0 || cell.Z < 0 || cell.X + 1 >= size.X || cell.Y + 1 >= size.Y || cell.Z + 1 >= size.Z) return false;

            Vector3I min = cell + voxel.StorageMin;
            Vector3I max = min + 1;
            _voxelProbeData ??= new MyStorageData();
            _voxelProbeData.Resize(min, max);
            storage.ReadRange(_voxelProbeData, MyStorageDataTypeFlags.Content, 0, min, max);

            double c000 = _voxelProbeData.Content(0, 0, 0), c100 = _voxelProbeData.Content(1, 0, 0);
            double c010 = _voxelProbeData.Content(0, 1, 0), c110 = _voxelProbeData.Content(1, 1, 0);
            double c001 = _voxelProbeData.Content(0, 0, 1), c101 = _voxelProbeData.Content(1, 0, 1);
            double c011 = _voxelProbeData.Content(0, 1, 1), c111 = _voxelProbeData.Content(1, 1, 1);
            double x00 = c000 + (c100 - c000) * f.X, x10 = c010 + (c110 - c010) * f.X;
            double x01 = c001 + (c101 - c001) * f.X, x11 = c011 + (c111 - c011) * f.X;
            double y0 = x00 + (x10 - x00) * f.Y, y1 = x01 + (x11 - x01) * f.Y;
            return y0 + (y1 - y0) * f.Z >= 127.0;
        }

        public void OnEntityRemoved(MyEntity entity)
        {
            if (entity is MyCubeGrid grid)
            {
                EvictGrid(grid.EntityId);
                RemoveCollisionContext(grid.EntityId);
            }
            else if (entity is MyVoxelBase voxel)
            {
                if (_voxelRangeHandlers.TryRemove(voxel.EntityId, out var handler))
                {
                    voxel.RangeChanged -= handler;
                }
                _modifiedVoxelRegions.TryRemove(voxel.EntityId, out _);
            }
        }

        public void Dispose()
        {
            RestoreVoxelFakes();
            UnregisterDamageHandler();
            ClearCollections();
            ClearAllDebugGps();
            _plugin = null;
        }

        private static void UnregisterDamageHandler()
        {
            if (!_damageHandlerRegistered) return;
            try
            {
                if (MyDamageSystem.Static != null)
                {
                    FieldInfo beforeField = typeof(MyDamageSystem).GetField("m_beforeDamageHandlers", BindingFlags.Instance | BindingFlags.NonPublic);
                    if (beforeField?.GetValue(MyDamageSystem.Static) is List<Tuple<int, BeforeDamageApplied>> handlers)
                    {
                        handlers.RemoveAll(t => t.Item2 == OnBeforeDamageApplied);
                        Log.Info(LogSource, "Unregistered Layered Armor Occlusion damage handler on Dispose.");
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn(ex, LogSource, "Failed to unregister damage handler on Dispose.");
            }
            finally
            {
                _damageHandlerRegistered = false;
            }
        }

        private void ClearCollections()
        {
            while (_pushQueue.TryDequeue(out _)) { }
            _pendingVoxelArbDebugGps.Clear();
            _shipPairs.Clear();
            foreach (var id in _activeMissiles.Keys)
            {
                if (MyEntities.TryGetEntityById(id, out MyEntity ent) && ent is MyCubeGrid g)
                {
                    g.OnClose -= OnTrackedGridClosed;
                    g.OnGridSplit -= OnTrackedGridSplit;
                }
            }
            _activeMissiles.Clear();
            _lastDeformationFrames.Clear();
            _consecutiveContactFrames.Clear();
            _lastContactFrameTracker.Clear();
            _lastRammingLogFrames.Clear();
            _lastVoxelLogFrames.Clear();
            _lastStationLogFrames.Clear();
            _lastSubgridLogFrames.Clear();
            _lastExtremeSpeedLogFrames.Clear();
            _lastImpactPositions.Clear();
            _lastVoxelContactNormals.Clear();
            _voxelPenetrationSamples.Clear();
            _macroTerrainCache.Clear();
            _ceilingCache.Clear();
            _burialCache.Clear();
            _pushApartAttempts.Clear();
            _pushApartStoodDown.Clear();
            _lastPushApartGiveUpLogFrames.Clear();
            _wheelBaseGridIds.Clear();
            _lastEscapes.Clear();
            _contactStartPositions.Clear();
            _lastVoxelContactFrames.Clear();
            _lastOwnVoxelContactFrames.Clear();
            ClearHardContacts();
            _consecutiveVoxelContactFrames.Clear();
            _lastVoxelContactFrameTracker.Clear();
            _voxelContactStartPositions.Clear();
            _lastPushApartGateLogFrames.Clear();
            _constructClangRecords.Clear();
            _uiClangers.Clear();
            _lastVoxelArbitratorLogFrames.Clear();
            _pendingVoxelArbDebugGps.Clear();

            foreach (var kvp in _voxelRangeHandlers)
            {
                if (MyEntities.TryGetEntityById(kvp.Key, out MyEntity ent) && ent is MyVoxelBase v)
                {
                    v.RangeChanged -= kvp.Value;
                }
            }
            _voxelRangeHandlers.Clear();
            _modifiedVoxelRegions.Clear();
        }

        // Game value of the voxel cutout fake before suppression took it over; null while suppression is off.
        private static bool? _savedDeformationExplosions;

        /// <summary>
        /// Holds collision-deformation voxel cutouts off while suppression is on, and gives the game its own value
        /// back as soon as suppression or the master switch goes off, so crash craters return without a restart (GVK-Settings#916).
        /// </summary>
        public void SyncVoxelFakes()
        {
            PhysicsOptimizerConfig config = _plugin?.Config;
            if (config != null && FeatureGates.CutoutSuppression(config.Enabled, config.SuppressAllVoxelExplosionDamage))
            {
                _savedDeformationExplosions ??= MyFakes.DEFORMATION_EXPLOSIONS;
                MyFakes.DEFORMATION_EXPLOSIONS = false; // Disables voxel cutouts from collision deformation
            }
            else
            {
                RestoreVoxelFakes();
            }
        }

        public static void RestoreVoxelFakes()
        {
            if (_savedDeformationExplosions.HasValue)
            {
                MyFakes.DEFORMATION_EXPLOSIONS = _savedDeformationExplosions.Value;
                _savedDeformationExplosions = null;
            }
        }

        private static MissileRuleConfig BuildMissileRuleConfig(PhysicsOptimizerConfig config) =>
            new MissileRuleConfig(
                config.AllowMissileDamage,
                config.ExemptPilotedFromMissileStatus,
                config.MissileMinVelocity,
                config.SmallGridMissileMinBlocks,
                config.SmallGridMissileMaxBlocks,
                config.LargeGridMissileMinBlocks,
                config.LargeGridMissileMaxBlocks);

        private static MissileGridSnapshot BuildMissileSnapshot(MyCubeGrid grid, float speedSq) =>
            new MissileGridSnapshot(
                grid.IsStatic,
                grid.IsLargeGrid(),
                grid.GridSystems?.ControlSystem?.IsControlled ?? false,
                grid.BlocksCount,
                speedSq);

        /// <summary>
        /// Evaluates whether a given grid qualifies as a player-made missile based on size and speed.
        /// </summary>
        public bool IsMissile(MyCubeGrid testGrid, float speed)
        {
            if (_plugin?.Config == null) return false;
            PhysicsOptimizerConfig config = _plugin.Config;

            if (testGrid == null || testGrid.MarkedForClose || testGrid.Closed || testGrid.IsStatic) return false;
            bool isLarge = testGrid.IsLargeGrid();
            if (!isLarge && !testGrid.IsSmallGrid()) return false;

            var ruleConfig = BuildMissileRuleConfig(config);
            var snapshot = new MissileGridSnapshot(
                isStatic: false,
                isLargeGrid: isLarge,
                isControlled: testGrid.GridSystems?.ControlSystem?.IsControlled ?? false,
                blocksCount: testGrid.BlocksCount,
                speedSquared: speed * speed);

            bool isMissile = GridDefenderRules.IsMissile(in snapshot, speed, in ruleConfig, out bool pilotedSave);
            if (pilotedSave)
            {
                _plugin?.DefenseStats?.IncrementPilotedBuggySaves();
            }
            return isMissile;
        }

        public static string GetUniversalLocation(Vector3D pos)
        {
            var planet = MyGamePruningStructure.GetClosestPlanet(pos);
            if (planet != null && planet.PositionComp != null)
            {
                Vector3D planetCenter = planet.PositionComp.GetPosition();
                double distCenter = Vector3D.Distance(pos, planetCenter);
                if (distCenter <= planet.MaximumRadius * 1.5)
                {
                    double altKm = Math.Max(0.0, (distCenter - planet.AverageRadius) / 1000.0);
                    string planetName = planet.Generator?.Id.SubtypeName;
                    if (string.IsNullOrEmpty(planetName)) planetName = planet.StorageName ?? "Planet";
                    return $"{planetName} ({altKm:F1} km alt)";
                }
            }

            double distOriginKm = pos.Length() / 1000.0;
            if (distOriginKm < 1.0)
            {
                return "Deep Space (Origin)";
            }
            return $"Deep Space ({distOriginKm:N0} km)";
        }

        private const int MaxIncidentHistory = 50;
        private const int MaxWallOfClangCapacity = 20;
        private static readonly object _incidentLock = new();
        private static readonly List<PhysicsIncident> _incidentHistory = new();

        public static void RecordIncident(string icon, string message, string groupKey = null)
        {
            if (string.IsNullOrEmpty(message)) return;

            string key = groupKey ?? $"{icon}:{message}";
            DateTime now = DateTime.UtcNow;

            lock (_incidentLock)
            {
                if (_incidentHistory.Count > 0)
                {
                    var last = _incidentHistory[_incidentHistory.Count - 1];
                    if (last.GroupKey == key || (last.Icon == icon && last.BaseMessage == message))
                    {
                        if ((now - last.UtcTime).TotalSeconds < 30.0)
                        {
                            last.UtcTime = now;
                            last.RepeatCount++;
                            last.BaseMessage = message;
                            return;
                        }
                    }
                }

                _incidentHistory.Add(new PhysicsIncident
                {
                    UtcTime = now,
                    Icon = icon,
                    BaseMessage = message,
                    GroupKey = key,
                    RepeatCount = 1
                });

                while (_incidentHistory.Count > MaxIncidentHistory)
                {
                    _incidentHistory.RemoveAt(0);
                }
            }
        }

        public static List<PhysicsIncident> GetRecentIncidents(int maxResults = 10)
        {
            lock (_incidentLock)
            {
                int count = Math.Min(maxResults, _incidentHistory.Count);
                var list = new List<PhysicsIncident>(count);
                for (int i = _incidentHistory.Count - 1; i >= 0 && list.Count < maxResults; i--)
                {
                    list.Add(_incidentHistory[i]);
                }
                return list;
            }
        }

        private static void PruneOldestClangRecord()
        {
            if (_constructClangRecords.IsEmpty) return;
            long worstId = 0;
            DateTime oldestUtc = DateTime.MaxValue;
            int lowestPeak = int.MaxValue;

            foreach (var kvp in _constructClangRecords)
            {
                ConstructClangRecord r = kvp.Value;
                if (r == null) continue;
                if (r.LastClangUtc < oldestUtc || (r.LastClangUtc == oldestUtc && r.PeakRate < lowestPeak))
                {
                    oldestUtc = r.LastClangUtc;
                    lowestPeak = r.PeakRate;
                    worstId = kvp.Key;
                }
            }

            if (worstId != 0)
            {
                _constructClangRecords.TryRemove(worstId, out _);
            }
        }

        private static ConstructClangRecord GetOrAddClangRecord(MyCubeGrid topGrid, ulong currentFrame)
        {
            long constructId = topGrid.EntityId;
            // When capacity is reached, the most recent offender kicks off the oldest idle offender
            if (!_constructClangRecords.ContainsKey(constructId))
            {
                while (_constructClangRecords.Count >= MaxWallOfClangCapacity)
                {
                    PruneOldestClangRecord();
                }
            }

            return _constructClangRecords.GetOrAdd(constructId, id => new ConstructClangRecord
            {
                ConstructId = id,
                DisplayName = topGrid.DisplayName,
                CurrentSecondStartFrame = currentFrame,
                LastClangFrame = currentFrame,
                LastClangUtc = DateTime.UtcNow,
                LastPosition = topGrid.PositionComp?.GetPosition() ?? Vector3D.Zero
            });
        }

        /// <summary>Game thread: lists a build whose clangs were found from its contacts, whatever the damage hook saw.</summary>
        internal static void NoteContactClangs(long buildId, int count, int rate, ClangCause cause)
        {
            ulong currentFrame = MySandboxGame.Static?.SimulationFrameCounter ?? 0;
            MyCubeGrid grid = StuckShipWorld.Find(buildId);
            if (grid == null || grid.IsStatic || currentFrame == 0) return;
            ConstructClangRecord record = GetOrAddClangRecord(grid, currentFrame);
            int window = Math.Max(10, PhysicsOptimizerPlugin.Instance?.Config?.PushApartThreshold ?? 0);
            // Listed until two checks have passed without a new one
            record.ContactRateUntil = currentFrame + 2UL * (ulong)window;
            record.ContactRate = rate;
            record.PeakRate = Math.Max(record.PeakRate, rate);
            record.LastCause = cause;
            record.LastClangUtc = DateTime.UtcNow;
            record.LastPosition = grid.PositionComp.GetPosition();
            // A ship in a station can clang with damage on: the hook has counted those already
            if (record.TotalClangs == 0 || !PushApartRules.HookCounted(currentFrame, record.LastClangFrame, (ulong)window)) Interlocked.Add(ref record.TotalClangs, count);
        }

        private static void RecordBlockedClang(MyCubeGrid grid, ulong currentFrame, ClangCause cause)
        {
            if (grid == null || currentFrame == 0 || grid.IsStatic) return;
            MyCubeGrid topGrid = GridUtils.GetMainDynamicGrid(grid) ?? grid;
            if (topGrid.IsStatic) return;
            long constructId = topGrid.EntityId;
            ConstructClangRecord record = GetOrAddClangRecord(topGrid, currentFrame);

            record.DisplayName = topGrid.DisplayName;
            record.LastCause = cause;
            record.LastClangFrame = currentFrame;
            record.LastClangUtc = DateTime.UtcNow;
            if (topGrid.PositionComp != null)
            {
                record.LastPosition = topGrid.PositionComp.GetPosition();
            }
            Interlocked.Increment(ref record.TotalClangs);

            if (currentFrame >= record.CurrentSecondStartFrame + 60)
            {
                if (currentFrame >= record.CurrentSecondStartFrame + 120)
                {
                    record.PreviousSecondClangs = 0;
                    record.CurrentSecondClangs = 1;
                }
                else
                {
                    record.PreviousSecondClangs = record.CurrentSecondClangs;
                    record.CurrentSecondClangs = 1;
                }
                record.CurrentSecondStartFrame = currentFrame;
            }
            else
            {
                record.CurrentSecondClangs++;
            }

            if (record.CurrentSecondClangs > record.PeakRate)
            {
                record.PeakRate = record.CurrentSecondClangs;
            }

            if (record.CurrentSecondClangs >= 10 && currentFrame >= record.LastClangSurgeIncidentFrame + 600)
            {
                record.LastClangSurgeIncidentFrame = currentFrame;
                string loc = GetUniversalLocation(record.LastPosition);
                RecordIncident("🚨", $"Clang surge on '{record.DisplayName}' ({record.CurrentSecondClangs}/s at {loc}).", $"clang:{constructId}");
            }
        }

        private bool BlockDeformation(MyCubeGrid grid, ulong currentFrame, DefenseStatistics stats, bool isRamming = false, bool isVoxel = false, bool isSubgrid = false, bool isCooldown = false, bool isLowSpeed = false, bool isStation = false, bool isDebris = false, MyEntity other = null)
        {
            RecordBlockedClang(grid, currentFrame, CauseOf(grid, other, isSubgrid));
            stats?.IncrementBlocked(isRamming, isVoxel, isSubgrid, isCooldown, isLowSpeed, isStation, isDebris);
            return false;
        }

        private static ClangCause CauseOf(MyCubeGrid grid, MyEntity other, bool isSubgrid)
        {
            if (isSubgrid) return ClangCause.OwnPart;
            if (other is MyCubeGrid otherGrid) return grid.IsStatic || otherGrid.IsStatic ? ClangCause.Station : ClangCause.Ship;
            if (other is MyVoxelBase) return ClangCause.Terrain;
            return other != null ? ClangCause.LooseObject : ClangCause.Unknown;
        }

        /// <summary>A blocked clang on <paramref name="grid"/>; from another moving ship it also counts toward push-apart.</summary>
        private bool BlockShipClang(MyCubeGrid grid, MyEntity other, bool isConnected, ulong currentFrame, DefenseStatistics stats, PhysicsOptimizerConfig config, bool isRamming = false, bool isVoxel = false, bool isCooldown = false, bool isLowSpeed = false)
        {
            if (!isConnected && currentFrame > 0 && other is MyCubeGrid { IsStatic: false } otherGrid && !grid.IsStatic &&
                FeatureGates.PushApart(config.Enabled, config.EnableGridDefender, config.EnablePushApart))
            {
                _shipPairs.RecordClang(grid.EntityId, otherGrid.EntityId, currentFrame);
            }
            return BlockDeformation(grid, currentFrame, stats, isRamming: isRamming, isVoxel: isVoxel, isCooldown: isCooldown, isLowSpeed: isLowSpeed, other: other);
        }

        public static List<(string Name, long Id, int Rate, int Total)> GetActiveClangers(int minRate = 1, int maxResults = 5)
        {
            if (_constructClangRecords.IsEmpty) return null;
            ulong currentFrame = MySandboxGame.Static?.SimulationFrameCounter ?? 0;
            List<(string Name, long Id, int Rate, int Total)> results = null;

            foreach (var kvp in _constructClangRecords)
            {
                ConstructClangRecord rec = kvp.Value;
                if (rec == null) continue;

                int rate = GetConstructClangRate(kvp.Key, currentFrame);
                if (rate >= minRate)
                {
                    results ??= new List<(string Name, long Id, int Rate, int Total)>();
                    results.Add((rec.DisplayName ?? "Unknown", kvp.Key, rate, rec.TotalClangs));
                }
            }

            if (results != null && results.Count > 1)
            {
                results.Sort((a, b) => b.Rate.CompareTo(a.Rate));
                if (results.Count > maxResults)
                {
                    results.RemoveRange(maxResults, results.Count - maxResults);
                }
            }

            return results;
        }

        public const int UiClangerCount = 20;

        // The Torch UI's clanger list. Built on the game thread; the UI thread reads only this copy (audit C2).
        private static readonly GameThreadSnapshot<List<ClangOffender>> _uiClangers = new(new List<ClangOffender>(0));

        /// <summary>The clanger list as of the last game-thread refresh (at most half a second old). Safe from any thread; never change it.</summary>
        public static List<ClangOffender> UiTopClangers => _uiClangers.Latest;

        /// <summary>Rebuilds the Torch UI's clanger list. Game thread only.</summary>
        public static void RefreshUiSnapshot()
        {
            try
            {
                _uiClangers.Publish(GetSessionTopClangers(UiClangerCount));
            }
            catch (Exception ex)
            {
                Log.Warn(LogSource, $"Could not refresh the UI clanger list: {ex.Message}");
            }
        }

        /// <summary>Reads live grids, power and planets: game thread only. The UI uses <see cref="UiTopClangers"/>.</summary>
        public static List<ClangOffender> GetSessionTopClangers(int maxResults = 20)
        {
            if (_constructClangRecords.IsEmpty) return new List<ClangOffender>(0);
            ulong currentFrame = MySandboxGame.Static?.SimulationFrameCounter ?? 0;
            var list = new List<ClangOffender>(_constructClangRecords.Count);

            foreach (var kvp in _constructClangRecords)
            {
                ConstructClangRecord rec = kvp.Value;
                if (rec == null || rec.TotalClangs <= 0) continue;

                int currentRate = GetConstructClangRate(kvp.Key, currentFrame);
                bool isAnchored = false;
                bool isDepowered = false;
                Vector3D currentPosition = rec.LastPosition;
                if (MyEntities.TryGetEntityById(rec.ConstructId, out MyEntity ent) && ent is MyCubeGrid grid && !grid.MarkedForClose && !grid.Closed)
                {
                    MyCubeGrid topGrid = GridUtils.GetMainDynamicGrid(grid) ?? grid;
                    currentPosition = grid.PositionComp.GetPosition();
                    isAnchored = topGrid.IsStatic;
                    var dist = topGrid.GridSystems?.ResourceDistributor;
                    if (dist != null)
                    {
                        isDepowered = dist.ResourceStateByType(Sandbox.Game.EntityComponents.MyResourceDistributorComponent.ElectricityId, withRecompute: false) == VRage.MyResourceStateEnum.NoPower;
                    }
                }

                list.Add(new ClangOffender
                {
                    ConstructId = rec.ConstructId,
                    DisplayName = rec.DisplayName ?? "Unknown Construct",
                    TotalClangs = rec.TotalClangs,
                    PeakRate = Math.Max(rec.PeakRate, currentRate),
                    CurrentRate = currentRate,
                    LastClangUtc = rec.LastClangUtc,
                    LastPosition = rec.LastPosition,
                    CurrentPosition = currentPosition,
                    LocationDisplay = GetUniversalLocation(rec.LastPosition),
                    IsAnchored = isAnchored,
                    IsDepowered = isDepowered
                });
            }

            list.Sort((a, b) =>
            {
                if (a.IsActive != b.IsActive) return a.IsActive ? -1 : 1;
                if (a.IsActive && a.CurrentRate != b.CurrentRate) return b.CurrentRate.CompareTo(a.CurrentRate);
                if (a.PeakRate != b.PeakRate) return b.PeakRate.CompareTo(a.PeakRate);
                if (a.TotalClangs != b.TotalClangs) return b.TotalClangs.CompareTo(a.TotalClangs);
                return b.LastClangUtc.CompareTo(a.LastClangUtc);
            });

            if (list.Count > maxResults)
            {
                list.RemoveRange(maxResults, list.Count - maxResults);
            }

            return list;
        }

        public static void ClearClangRecords()
        {
            _constructClangRecords.Clear();
            _uiClangers.Clear();
        }

        public static bool DampenConstruct(long constructId)
        {
            if (!MyEntities.TryGetEntityById(constructId, out MyEntity ent) || ent is not MyCubeGrid grid)
            {
                return false;
            }

            var group = new List<MyCubeGrid>();
            GridUtils.GetMechanicalGroupMembers(grid, group);

            foreach (var member in group)
            {
                if (member == null || member.MarkedForClose || member.Closed) continue;
                if (member.Physics != null)
                {
                    member.Physics.LinearVelocity = Vector3.Zero;
                    member.Physics.AngularVelocity = Vector3.Zero;
                    if (member.Physics.RigidBody != null)
                    {
                        member.Physics.RigidBody.LinearVelocity = Vector3.Zero;
                        member.Physics.RigidBody.AngularVelocity = Vector3.Zero;
                        member.Physics.RigidBody.Deactivate();
                    }
                }
            }

            ResetConstructClangTracking(constructId, MySandboxGame.Static?.SimulationFrameCounter ?? 0);
            RecordIncident("🛑", $"Dampened construct '{grid.DisplayName}' and deactivated rigid bodies.");
            return true;
        }

        /// <summary>
        /// Dampens all active clangers currently detected by the defense engine.
        /// Must be invoked on the game simulation thread.
        /// </summary>
        public static bool NudgeConstruct(long constructId, float distanceMeters = 0f)
        {
            if (!MyEntities.TryGetEntityById(constructId, out MyEntity ent) || ent is not MyCubeGrid grid)
            {
                RecordIncident("🚀", $"Nudge failed: the ship ({constructId}) is no longer in the world.");
                Log.Warn(LogSource, $"[NUDGE] Failed: no ship with id {constructId} in the world.");
                return false;
            }

            MyCubeGrid topGrid = GridUtils.GetMainGrid(grid) ?? grid;
            Vector3D pos = topGrid.PositionComp.GetPosition();

            Vector3D upDir = Vector3D.Up;
            var planet = MyGamePruningStructure.GetClosestPlanet(pos);
            double altDiff = 0.0;
            if (planet != null)
            {
                Vector3D grav = planet.Components?.Get<MyGravityProviderComponent>()?.GetWorldGravity(pos) ?? Vector3D.Zero;
                if (grav.LengthSquared() > 0.0001)
                {
                    upDir = -Vector3D.Normalize(grav);
                }

                Vector3D closestVoxel = planet.GetClosestSurfacePointGlobal(ref pos);
                altDiff = (pos - planet.PositionComp.GetPosition()).Length() - (closestVoxel - planet.PositionComp.GetPosition()).Length();
            }

            // Adaptive distance: if distanceMeters <= 0, use at least one full block thickness
            // Large grid: 2.5m, Small grid: 0.5m (minimum 1.0m).
            // If subterranean (altDiff < 0), add penetration depth to escape the surface.
            float actualDistance = distanceMeters > 0f ? distanceMeters : Math.Max(topGrid.GridSize, 1.0f);
            if (distanceMeters <= 0f && altDiff < 0.0)
            {
                float surfaceEscape = (float)(-altDiff + topGrid.GridSize);
                actualDistance = Math.Max(actualDistance, surfaceEscape);
            }

            Vector3D offset = upDir * actualDistance;
            var group = new List<MyCubeGrid>();
            GridUtils.GetMechanicalGroupMembers(topGrid, group);

            foreach (var member in group)
            {
                if (member == null || member.MarkedForClose || member.Closed) continue;
                var currentPos = member.PositionComp.GetPosition();
                member.PositionComp.SetPosition(currentPos + offset);
                if (member.Physics != null)
                {
                    member.Physics.LinearVelocity = Vector3.Zero;
                    member.Physics.AngularVelocity = Vector3.Zero;
                    if (member.Physics.RigidBody != null)
                    {
                        member.Physics.RigidBody.LinearVelocity = Vector3.Zero;
                        member.Physics.RigidBody.AngularVelocity = Vector3.Zero;
                    }
                }
            }

            // The id tells two ships of the same name apart; without it their lines merge into one "(x2)"
            RecordIncident("🚀", $"Nudged '{topGrid.DisplayName}' ({topGrid.EntityId}) +{actualDistance:F1}m along gravity up-vector.");
            Log.Info(LogSource, string.Format(CultureInfo.InvariantCulture, "[NUDGE] '{0}' ({1}) +{2:F1} m, station: {3}.", topGrid.DisplayName, topGrid.EntityId, actualDistance, topGrid.IsStatic));
            return true;
        }

        public static bool AnchorConstruct(long constructId)
        {
            if (!MyEntities.TryGetEntityById(constructId, out MyEntity ent) || ent is not MyCubeGrid grid)
            {
                return false;
            }

            MyCubeGrid topGrid = GridUtils.GetMainDynamicGrid(grid) ?? grid;
            if (topGrid.IsStatic) return false;

            var group = new List<MyCubeGrid>();
            GridUtils.GetMechanicalGroupMembers(topGrid, group);
            if (group.Count == 0) group.Add(topGrid);

            // Arrest physics across the entire mechanical group to prevent violent recoil
            foreach (var member in group)
            {
                if (member == null || member.MarkedForClose || member.Closed) continue;
                if (member.Physics != null)
                {
                    member.Physics.LinearVelocity = Vector3.Zero;
                    member.Physics.AngularVelocity = Vector3.Zero;
                    if (member.Physics.RigidBody != null)
                    {
                        member.Physics.RigidBody.LinearVelocity = Vector3.Zero;
                        member.Physics.RigidBody.AngularVelocity = Vector3.Zero;
                        member.Physics.RigidBody.Deactivate();
                    }
                }

                // Force transform update so replication layer marks physics/transform dirty for clients
                var wm = member.WorldMatrix;
                member.PositionComp?.SetWorldMatrix(ref wm, null, forceUpdate: true);
            }

            string targetName = topGrid.DisplayName;

            // 1. Unconditionally execute ConvertToStatic directly on the server
            try
            {
                topGrid.ConvertToStatic();
            }
            catch (Exception ex)
            {
                Log.Warn(LogSource, $"ConvertToStatic local call failed on '{targetName}': {ex.Message}");
            }

            if (!topGrid.IsStatic)
            {
                topGrid.Physics?.ConvertToStatic();
            }

            // 2. Broadcast ConvertToStatic to all connected clients
            if (MyMultiplayer.Static != null)
            {
                try
                {
                    MyMultiplayer.RaiseEvent(topGrid, (MyCubeGrid x) => x.ConvertToStatic);
                }
                catch (Exception ex)
                {
                    Log.Warn(LogSource, $"ConvertToStatic RPC broadcast failed on '{targetName}': {ex.Message}");
                }
            }

            if (topGrid.IsStatic)
            {
                RecordIncident("⚓", $"Converted base grid of '{targetName}' to Static Station.");
                return true;
            }

            return false;
        }

        public static bool DepowerConstruct(long constructId)
        {
            if (!MyEntities.TryGetEntityById(constructId, out MyEntity ent) || ent is not MyCubeGrid grid)
            {
                return false;
            }

            var group = new List<MyCubeGrid>();
            GridUtils.GetMechanicalGroupMembers(grid, group);
            int shutOffCount = 0;
            var touched = new HashSet<Sandbox.Game.EntityComponents.MyResourceDistributorComponent>();

            foreach (var member in group)
            {
                if (member == null || member.MarkedForClose || member.Closed) continue;
                foreach (var block in member.GetFatBlocks<Sandbox.Game.Entities.MyCubeBlock>())
                {
                    if (block is Sandbox.ModAPI.IMyPowerProducer power && power.Enabled)
                    {
                        power.Enabled = false;
                        shutOffCount++;
                        var dist = member.GridSystems?.ResourceDistributor;
                        if (dist != null) touched.Add(dist);
                    }
                }
            }

            // With two or more sources the game only marks power for a recompute on its next update, so the UI copy
            // rebuilt right after this would still read "powered" and flip the Depower button back. These
            // distributors just lost a producer, so they carry electricity and the recompute is safe.
            foreach (var dist in touched)
            {
                try
                {
                    dist.ResourceStateByType(Sandbox.Game.EntityComponents.MyResourceDistributorComponent.ElectricityId);
                }
                catch (Exception ex)
                {
                    Log.Warn(LogSource, $"Could not recompute power after depowering '{grid.DisplayName}': {ex.Message}");
                }
            }

            RecordIncident("🔌", $"Depowered '{grid.DisplayName}' ({shutOffCount} power producers shut off).");
            return true;
        }

        public static int DampenAllClangers()
        {
            var clangers = GetActiveClangers(minRate: 1, maxResults: 50);
            if (clangers == null || clangers.Count == 0) return 0;

            int dampenedCount = 0;
            foreach (var clanger in clangers)
            {
                if (DampenConstruct(clanger.Id))
                {
                    dampenedCount++;
                }
            }
            return dampenedCount;
        }

        private static int GetConstructClangRate(long constructId, ulong currentFrame)
        {
            if (_constructClangRecords.TryGetValue(constructId, out ConstructClangRecord cRec) && cRec != null)
            {
                if (currentFrame == 0 || cRec.LastClangFrame == 0) return 0;
                if (currentFrame <= cRec.ContactRateUntil) return Math.Max(cRec.ContactRate, HookClangRate(cRec, currentFrame));
                return HookClangRate(cRec, currentFrame);
            }
            return 0;
        }

        private static int HookClangRate(ConstructClangRecord cRec, ulong currentFrame)
        {
            // If no clangs occurred in the last 60 frames (1 second), rate drops to 0
            if (currentFrame > cRec.LastClangFrame + 60)
            {
                return 0;
            }

            ulong framesSinceStart = currentFrame - cRec.CurrentSecondStartFrame;
            if (framesSinceStart >= 120)
            {
                return 0;
            }
            if (framesSinceStart >= 60)
            {
                return cRec.CurrentSecondClangs;
            }

            int prevPortion = (int)((cRec.PreviousSecondClangs * (60L - (long)framesSinceStart)) / 60L);
            return prevPortion + cRec.CurrentSecondClangs;
        }

        private static int GetConstructClangTotal(long constructId)
        {
            return _constructClangRecords.TryGetValue(constructId, out ConstructClangRecord cRec) ? cRec.TotalClangs : 0;
        }

        private static void ResetConstructClangTracking(long constructId, ulong currentFrame)
        {
            if (_constructClangRecords.TryGetValue(constructId, out ConstructClangRecord rec) && rec != null)
            {
                rec.CurrentSecondClangs = 0;
                rec.PreviousSecondClangs = 0;
                rec.CurrentSecondStartFrame = currentFrame;
                rec.ContactRateUntil = 0;
            }
        }

        /// <summary>
        /// Main collision decision hook. Filters deformation across the sequential defense pipeline.
        /// </summary>
        public bool ShouldAllowDeformation(MyGridPhysics physics, MyEntity otherEntity, ref float separatingVelocity)
        {
            if (_plugin?.Config == null || !_plugin.Config.Enabled || !_plugin.Config.EnableGridDefender) return true;
            PhysicsOptimizerConfig config = _plugin.Config;
            DefenseStatistics stats = _plugin.DefenseStats;

            if (physics?.Entity is not MyCubeGrid grid || grid.MarkedForClose || grid.Closed) return true;
            if (otherEntity == null || otherEntity.MarkedForClose || otherEntity.Closed) return true;

            stats?.IncrementEvaluated();

            ulong currentFrame = MySandboxGame.Static?.SimulationFrameCounter ?? 0;

            // 1. Subgrid / Mechanicals (Pistons, Rotors, Hinges, Connectors) Protection
            bool isConnectedSubgrid = false;
            if (otherEntity is MyCubeGrid otherGrid)
            {
                isConnectedSubgrid = GridUtils.AreInSameMechanicalGroup(grid, otherGrid) || GridUtils.AreInSameLogicalGroup(grid, otherGrid);
                if (config.ProtectSubgrids && isConnectedSubgrid)
                {
                    if (config.EnableDebugLogging && ShouldLog(_lastSubgridLogFrames, grid.EntityId ^ otherGrid.EntityId, currentFrame, 120))
                    {
                        Log.Info(LogSource, $"[SUBGRID] Protected: Blocked collision between '{grid.DisplayName}' and '{otherGrid.DisplayName}'.");
                    }
                    return BlockDeformation(grid, currentFrame, stats, isSubgrid: true);
                }
            }

            // 2. Floating Objects / Ores / Loose Debris Protection
            if (otherEntity is MyFloatingObject && config.ProtectAgainstFloatingObjects)
            {
                return BlockDeformation(grid, currentFrame, stats, isDebris: true, other: otherEntity);
            }

            // 3. Speed calculations (hoisted after subgrid/debris early exits; pre-squared to minimize sqrt calls)
            float gridSpeedSq = grid.GetSpeedSquared();
            float otherSpeedSq = (otherEntity as MyCubeGrid)?.GetSpeedSquared() ?? 0f;
            float impactSpeed = GridDefenderRules.ComputeImpactSpeed(gridSpeedSq, otherSpeedSq, separatingVelocity);

            // 4. Missile (PMW) Evaluation & Engagement Tracking (Targets grids only, never voxels)
            if (otherEntity is MyCubeGrid targetGrid)
            {
                bool gridInMissile = _activeMissiles.TryGetValue(grid.EntityId, out MissileEngagement gridEngage) && currentFrame <= gridEngage.ExpireFrame;
                bool otherInMissile = _activeMissiles.TryGetValue(targetGrid.EntityId, out MissileEngagement otherEngage) && currentFrame <= otherEngage.ExpireFrame;

                // Friendly-fire shield: Suppress self-damage between splits of the same missile
                if (gridInMissile && otherInMissile && gridEngage.GroupId == otherEngage.GroupId)
                {
                    return BlockDeformation(grid, currentFrame, stats, other: otherEntity);
                }

                // Each grid is classified by its own speed, not the impact speed, so a parked
                // unpiloted grid that is rammed never counts as the missile (GVK-Settings#799).
                var ruleConfig = BuildMissileRuleConfig(config);
                var gridSnap = BuildMissileSnapshot(grid, gridSpeedSq);
                var targetSnap = BuildMissileSnapshot(targetGrid, otherSpeedSq);
                GridDefenderRules.EvaluateCollisionMissiles(
                    in gridSnap, gridInMissile,
                    in targetSnap, otherInMissile,
                    separatingVelocity, in ruleConfig,
                    out bool gridQualifies, out bool otherQualifies,
                    out bool gridPilotedSave, out bool otherPilotedSave);
                if (gridPilotedSave) stats?.IncrementPilotedBuggySaves();
                if (otherPilotedSave) stats?.IncrementPilotedBuggySaves();

                if (gridQualifies || otherQualifies)
                {
                    MyCubeGrid missileObj = gridQualifies ? grid : targetGrid;
                    MyCubeGrid targetObj = ReferenceEquals(missileObj, grid) ? targetGrid : grid;

                    MissileEngagement engagement;
                    if (gridInMissile)
                    {
                        engagement = gridEngage;
                        engagement.ExpireFrame = Math.Max(engagement.ExpireFrame, currentFrame + 30);
                    }
                    else if (otherInMissile)
                    {
                        engagement = otherEngage;
                        engagement.ExpireFrame = Math.Max(engagement.ExpireFrame, currentFrame + 30);
                    }
                    else
                    {
                        long groupId = Interlocked.Increment(ref _nextMissileGroupId);
                        ulong expire = currentFrame + 60; // 60 frames (~1.0s) active penetration window

                        engagement = new MissileEngagement
                        {
                            GroupId = groupId,
                            ExpireFrame = expire,
                            MissileName = missileObj.DisplayName,
                            TargetName = targetObj.DisplayName,
                            InitialSpeed = impactSpeed,
                            ImpactCount = 0
                        };

                        if (config.EnableDebugLogging && config.LogMissileDefense)
                        {
                            if (gridQualifies && otherQualifies)
                            {
                                Log.Info(LogSource, $"[MISSILE] Head-on missile collision ALLOWED: '{grid.DisplayName}' and '{targetGrid.DisplayName}' collided at {impactSpeed:F1} m/s.");
                            }
                            else
                            {
                                Log.Info(LogSource, $"[MISSILE] Impact ALLOWED: '{engagement.MissileName}' struck '{engagement.TargetName}' at {engagement.InitialSpeed:F1} m/s.");
                            }
                        }
                    }

                    if (Interlocked.Increment(ref engagement.ImpactCount) == 1 && !engagement.NotificationSent)
                    {
                        engagement.NotificationSent = true;
                        stats?.IncrementMissileHits();
                        RecordIncident("🎯", $"PMW torpedo '{engagement.MissileName}' struck '{engagement.TargetName}' ({engagement.InitialSpeed:F1} m/s).");
                        ChatNotificationService.SendPmwStrikeNotification(missileObj, targetObj, engagement.InitialSpeed, config);
                    }

                    if (gridQualifies && !gridInMissile) RegisterActiveMissile(grid, engagement);
                    if (otherQualifies && !otherInMissile) RegisterActiveMissile(targetGrid, engagement);

                    return AllowOrScale(grid, ref separatingVelocity, isMissile: true);
                }
            }

            // 5. Safe Docking, Parking, and Slow Driving Check (Low-speed floor)
            if (impactSpeed < config.MinDrivingVelocity)
            {
                if (config.EnableDebugLogging && impactSpeed >= 1.5f && ShouldLog(_lastRammingLogFrames, grid.EntityId, currentFrame, 120))
                {
                    if (otherEntity is MyVoxelBase)
                    {
                        Log.Info(LogSource, $"[VOXEL] Safe Ground Impact: '{grid.DisplayName}' grounded against terrain at {impactSpeed:F1} m/s (damage suppressed).");
                    }
                    else
                    {
                        Log.Info(LogSource, $"[PARKING] Safe Touch: '{grid.DisplayName}' bumped '{otherEntity.DisplayName}' at {impactSpeed:F1} m/s (damage suppressed).");
                    }
                }
                return BlockShipClang(grid, otherEntity, isConnectedSubgrid, currentFrame, stats, config, isLowSpeed: true);
            }

            // 6. Max Deformation Velocity Cap (Supersonic collision protection)
            if (config.MaxDeformationVelocity > 0 && impactSpeed > config.MaxDeformationVelocity)
            {
                if (config.EnableDebugLogging && ShouldLog(_lastExtremeSpeedLogFrames, grid.EntityId, currentFrame, 60))
                {
                    Log.Warn(LogSource, $"[SPEED] Limit: Suppressed collision on '{grid.DisplayName}' ({impactSpeed:F1} m/s > {config.MaxDeformationVelocity:F1} m/s limit).");
                }
                return BlockShipClang(grid, otherEntity, isConnectedSubgrid, currentFrame, stats, config, isRamming: otherEntity is MyCubeGrid, isVoxel: otherEntity is MyVoxelBase);
            }

            // 7. Non-Missile Collisions (Ships, Rovers, Stations, Voxels)
            // A. Static Station Protection
            bool otherIsStaticGrid = otherEntity is MyCubeGrid { IsStatic: true };
            if ((grid.IsStatic || otherIsStaticGrid) && config.ProtectStaticGrids)
            {
                if (config.EnableDebugLogging && ShouldLog(_lastStationLogFrames, grid.EntityId ^ otherEntity.EntityId, currentFrame, 60))
                {
                    string stationName = grid.IsStatic ? grid.DisplayName : otherEntity.DisplayName;
                    string strikingName = grid.IsStatic ? otherEntity.DisplayName : grid.DisplayName;
                    Log.Info(LogSource, $"[STATION] Protected: '{strikingName}' struck static station '{stationName}' at {impactSpeed:F1} m/s (damage suppressed).");
                }
                MyCubeGrid dynamicGrid = !grid.IsStatic ? grid : (otherEntity as MyCubeGrid);
                return BlockDeformation(dynamicGrid ?? grid, currentFrame, stats, isStation: true, other: grid.IsStatic ? grid : otherEntity);
            }

            // B. Ship vs Voxel Protection (Asteroids, terrain, and off-target missiles hitting dirt)
            if (otherEntity is MyVoxelBase)
            {
                if (config.ProtectShipsAgainstVoxels)
                {
                    if (config.EnableDebugLogging && ShouldLog(_lastVoxelLogFrames, grid.EntityId, currentFrame, 60))
                    {
                        Log.Info(LogSource, $"[VOXEL] Terrain Crash Blocked: '{grid.DisplayName}' ({grid.BlocksCount} blocks) hit voxels at {impactSpeed:F1} m/s (damage suppressed).");
                    }
                    return BlockDeformation(grid, currentFrame, stats, isVoxel: true, other: otherEntity);
                }
                return AllowOrScale(grid, ref separatingVelocity, isMissile: false);
            }

            // C. Ship vs Ship Ramming Protection
            if (otherEntity is MyCubeGrid && config.ProtectShipsAgainstRamming)
            {
                if (config.EnableDebugLogging && ShouldLog(_lastRammingLogFrames, grid.EntityId ^ otherEntity.EntityId, currentFrame, 60))
                {
                    Log.Info(LogSource, $"[RAMMING] Blocked: '{grid.DisplayName}' ({grid.BlocksCount} blocks) hit '{otherEntity.DisplayName}' at {impactSpeed:F1} m/s (damage suppressed).");
                }
                return BlockShipClang(grid, otherEntity, isConnectedSubgrid, currentFrame, stats, config, isRamming: true);
            }

            // 8. Rate Limiting / Cooldown for any unprotected continuous deformations
            if (config.DeformationCooldownFrames > 0 && currentFrame > 0)
            {
                if (_lastDeformationFrames.TryGetValue(grid.EntityId, out ulong lastFrame))
                {
                    if (currentFrame >= lastFrame && (currentFrame - lastFrame) < (ulong)config.DeformationCooldownFrames)
                    {
                        return BlockShipClang(grid, otherEntity, isConnectedSubgrid, currentFrame, stats, config, isCooldown: true);
                    }
                }
            }

            return AllowOrScale(grid, ref separatingVelocity, isMissile: false);
        }

        private void RegisterActiveMissile(MyCubeGrid missileGrid, MissileEngagement engagement)
        {
            if (missileGrid == null || missileGrid.MarkedForClose || missileGrid.Closed || engagement == null) return;

            long id = missileGrid.EntityId;
            _activeMissiles[id] = engagement;

            missileGrid.OnClose -= OnTrackedGridClosed;
            missileGrid.OnClose += OnTrackedGridClosed;
            missileGrid.OnGridSplit -= OnTrackedGridSplit;
            missileGrid.OnGridSplit += OnTrackedGridSplit;
        }

        private void EvictGrid(long id)
        {
            if (_activeMissiles.TryRemove(id, out _) && MyEntities.TryGetEntityById(id, out MyEntity ent) && ent is MyCubeGrid grid)
            {
                grid.OnClose -= OnTrackedGridClosed;
                grid.OnGridSplit -= OnTrackedGridSplit;
            }
            _lastDeformationFrames.TryRemove(id, out _);
            _consecutiveContactFrames.TryRemove(id, out _);
            _lastContactFrameTracker.TryRemove(id, out _);
            _lastRammingLogFrames.TryRemove(id, out _);
            _lastVoxelLogFrames.TryRemove(id, out _);
            _lastStationLogFrames.TryRemove(id, out _);
            _lastSubgridLogFrames.TryRemove(id, out _);
            _lastExtremeSpeedLogFrames.TryRemove(id, out _);
            _lastVoxelArbitratorLogFrames.TryRemove(id, out _);
            _lastVoxelContactFrames.TryRemove(id, out _);
            _lastOwnVoxelContactFrames.TryRemove(id, out _);
            _lastDeepVoxelContactFrames.TryRemove(id, out _);
            _lastOwnDeepVoxelContactFrames.TryRemove(id, out _);
            _lastMovingVoxelContactFrames.TryRemove(id, out _);
            _lastOwnMovingVoxelContactFrames.TryRemove(id, out _);
            _lastVoxelContactNormals.TryRemove(id, out _);
            _voxelPenetrationSamples.TryRemove(id, out _);
            _macroTerrainCache.TryRemove(id, out _);
            _pushApartAttempts.TryRemove(id, out _);
            _pushApartStoodDown.TryRemove(id, out _);
            _lastPushApartGiveUpLogFrames.TryRemove(id, out _);
            _wheelBaseGridIds.TryRemove(id, out _);
            _lastEscapes.TryRemove(id, out _);
            _contactStartPositions.TryRemove(id, out _);
            _consecutiveVoxelContactFrames.TryRemove(id, out _);
            _lastVoxelContactFrameTracker.TryRemove(id, out _);
            _voxelContactStartPositions.TryRemove(id, out _);
            _lastPushApartGateLogFrames.TryRemove(id, out _);
            _constructClangRecords.TryRemove(id, out _);
            _pendingVoxelArbDebugGps.TryRemove(id, out _);
        }

        private void OnTrackedGridClosed(IMyEntity entity)
        {
            if (entity == null) return;
            if (entity is MyCubeGrid grid)
            {
                grid.OnClose -= OnTrackedGridClosed;
                grid.OnGridSplit -= OnTrackedGridSplit;
            }
            EvictGrid(entity.EntityId);
        }

        private void OnTrackedGridSplit(MyCubeGrid originalGrid, MyCubeGrid newGrid)
        {
            if (originalGrid == null || newGrid == null || newGrid.MarkedForClose || newGrid.Closed) return;

            if (_activeMissiles.TryGetValue(originalGrid.EntityId, out MissileEngagement engagement))
            {
                RegisterActiveMissile(newGrid, engagement);
            }
        }

        /// <summary>
        /// Cached wheel subgrid test. Wheels are single-block subgrids, so the scan is trivial.
        /// Returns true with baseGridId set when the grid hosts a MyWheel attached to a suspension stator.
        /// </summary>
        internal static bool IsWheelSubgrid(MyCubeGrid grid, out long baseGridId)
        {
            baseGridId = -1L;
            if (grid == null || grid.MarkedForClose || grid.Closed) return false;

            if (_wheelBaseGridIds.TryGetValue(grid.EntityId, out long cached))
            {
                baseGridId = cached > 0L ? cached : -1L;
                return cached > 0L;
            }

            long resolved = TryResolveWheelBaseGrid(grid);
            _wheelBaseGridIds[grid.EntityId] = resolved;
            baseGridId = resolved > 0L ? resolved : -1L;
            return resolved > 0L;
        }

        private static long TryResolveWheelBaseGrid(MyCubeGrid grid)
        {
            bool holdsWheel = false;
            // Only a wheel block's own small grid is a wheel. Without this, a ship with a piston, or with a rotor or hinge
            // part carrying any block, passed the fallback below and was handled as a wheel everywhere.
            if (grid.BlocksCount > MaxWheelGridBlocks) return -1L;
            foreach (MyCubeBlock fat in grid.GetFatBlocks())
            {
                if (fat is not MyWheel wheel) continue;
                holdsWheel = true;
                MyMechanicalConnectionBlockBase stator = wheel.Stator;
                if (stator?.CubeGrid != null && !stator.CubeGrid.MarkedForClose && !stator.CubeGrid.Closed)
                {
                    return stator.CubeGrid.EntityId;
                }
            }
            if (!holdsWheel) return -1L;

            // Fallback: mechanical group scan for the base grid (wheels should always have a stator,
            // but if the stator reference is not yet wired, pick the first non-rotor member).
            _wheelResolveBuffer ??= new List<MyCubeGrid>();
            _wheelResolveBuffer.Clear();
            try
            {
                GridUtils.GetMechanicalGroupMembers(grid, _wheelResolveBuffer);
                foreach (MyCubeGrid member in _wheelResolveBuffer)
                {
                    if (member == null || member.MarkedForClose || member.Closed || member.EntityId == grid.EntityId) continue;
                    foreach (MyCubeBlock fat in member.GetFatBlocks())
                    {
                        if (fat != null && !(fat is MyMotorRotor)) return member.EntityId;
                    }
                }
                return -1L;
            }
            finally
            {
                _wheelResolveBuffer.Clear();
            }
        }

        /// <summary>
        /// Any grid contact, own subgrids included: tells the rescue command that the ship is touching something. Ships
        /// stuck in each other are found from the clangs instead (<see cref="ShipPairTracker"/>), since the game reports
        /// at most 10 contact points per body (MyGridPhysics.UpdateContactCallbackLimit).
        /// </summary>
        public void RecordGridContactFrame(MyCubeGrid grid)
        {
            if (grid == null || grid.MarkedForClose || grid.Closed || grid.IsStatic) return;

            long gridEntityId = grid.EntityId;
            ulong currentFrame = MySandboxGame.Static?.SimulationFrameCounter ?? 0;
            if (currentFrame == 0) return;

            if (_lastContactFrameTracker.TryGetValue(gridEntityId, out ulong lastFrame))
            {
                if (currentFrame == lastFrame + 1)
                {
                    _consecutiveContactFrames.AddOrUpdate(gridEntityId, 1, (k, v) => v + 1);
                    _lastContactFrameTracker[gridEntityId] = currentFrame;
                }
                else if (currentFrame != lastFrame)
                {
                    _consecutiveContactFrames[gridEntityId] = 1;
                    _lastContactFrameTracker[gridEntityId] = currentFrame;
                    _contactStartPositions[gridEntityId] = grid.PositionComp.WorldVolume.Center;
                }
            }
            else
            {
                _consecutiveContactFrames[gridEntityId] = 1;
                _lastContactFrameTracker[gridEntityId] = currentFrame;
                _contactStartPositions[gridEntityId] = grid.PositionComp.WorldVolume.Center;
            }
        }

        /// <summary>Physics threads: a contact deep inside the other grid counts toward "stuck", whatever the damage settings.</summary>
        private void CountPressedContact(MyCubeGrid grid, MyCubeGrid other, ref HkContactPointEvent value, ulong currentFrame)
        {
            bool singleBlock = grid.BlocksCount <= 1 || other.BlocksCount <= 1;
            if (!PushApartRules.IsPressedIn(value.ContactPoint.NormalAndDistance.W, singleBlock)) return;
            if (GridUtils.AreHeldTogether(grid, other)) return;
            _shipPairs.RecordPressed(grid.EntityId, other.EntityId, currentFrame, PushApartRules.IsClangingSpeed(value.SeparatingVelocity));
        }

        public void RecordVoxelContactFrame(MyCubeGrid grid, MyEntity otherEntity, PhysicsOptimizerConfig config, float distance, Vector3 gridForceDir)
        {
            if (grid == null || grid.MarkedForClose || grid.Closed || grid.IsStatic || otherEntity == null) return;

            long gridEntityId = grid.EntityId;
            ulong currentFrame = MySandboxGame.Static?.SimulationFrameCounter ?? 0;
            if (currentFrame == 0) return;

            bool isWheelVoxel = otherEntity is MyVoxelBase && IsWheelSubgrid(grid, out _);

            int contactCount;
            if (_lastVoxelContactFrameTracker.TryGetValue(gridEntityId, out ulong lastFrame))
            {
                if (currentFrame == lastFrame)
                {
                    contactCount = _consecutiveVoxelContactFrames.TryGetValue(gridEntityId, out int c) ? c : 0;
                    if (contactCount == 0) return;
                }
                else if (currentFrame == lastFrame + 1)
                {
                    contactCount = _consecutiveVoxelContactFrames.AddOrUpdate(gridEntityId, 1, (k, v) => v + 1);
                    _lastVoxelContactFrameTracker[gridEntityId] = currentFrame;

                    // Rolling drift window: reset start position every threshold cycle so drift doesn't monotonically accumulate forever
                    if (config.PushApartThreshold > 0 && contactCount % config.PushApartThreshold == 0)
                    {
                        _voxelContactStartPositions[gridEntityId] = grid.PositionComp.WorldVolume.Center;
                    }
                }
                else
                {
                    contactCount = 1;
                    _consecutiveVoxelContactFrames[gridEntityId] = 1;
                    _lastVoxelContactFrameTracker[gridEntityId] = currentFrame;
                    _voxelContactStartPositions[gridEntityId] = grid.PositionComp.WorldVolume.Center;
                }
            }
            else
            {
                contactCount = 1;
                _consecutiveVoxelContactFrames[gridEntityId] = 1;
                _lastVoxelContactFrameTracker[gridEntityId] = currentFrame;
                _voxelContactStartPositions[gridEntityId] = grid.PositionComp.WorldVolume.Center;
            }

            bool pushApartAllowed = !isWheelVoxel || !config.ExcludeWheelSubgridsFromPushApart;

            if (pushApartAllowed && config.EnablePushApart && contactCount >= config.PushApartThreshold)
            {
                MyCubeGrid topGrid = GridUtils.GetMainGrid(grid) ?? grid;
                long constructId = topGrid.EntityId;
                double constructRadius = topGrid.PositionComp.WorldVolume.Radius;
                double effectiveMaxDrift = Math.Max((double)config.PushApartMaxDrift, constructRadius * 0.10);

                Vector3D gridCenter = grid.PositionComp.WorldVolume.Center;
                // An asteroid has no planet: judging it against the nearest planet's heightmap made it always "above ground"
                MyPlanet planet = PlanetOf(otherEntity as MyVoxelBase);

                // Under the heightmap is not buried: a dug pit or tunnel is open air (GVK-Settings#916).
                // Only a centre inside rock counts as submerged.
                TerrainBurial burial = GetTerrainBurial(grid, planet, currentFrame, out _, out _);

                float effectiveDistance = distance;
                if (TryGetPenetration(gridEntityId, out float recordedDist))
                {
                    effectiveDistance = Math.Min(distance, recordedDist);
                }

                // A grid is wedged if Havok reports contact penetration at or beyond the configured threshold (default 0.20m).
                float recordedPenetration = effectiveDistance < -0.001f ? -effectiveDistance : 0f;
                // Centre in rock plus at least some real contact: a resting arch over a rock hump is not embedded
                bool isMacroSubmerged = PushApartRules.IsEmbeddedInRock(burial, recordedPenetration);
                bool isMeshPenetrated = config.PushApartEmbeddedDepth <= 0f
                    ? recordedPenetration > 0.001f
                    : recordedPenetration >= config.PushApartEmbeddedDepth;

                float speed = grid.Physics?.LinearVelocity.Length() ?? 0f;
                int clangTotal = GetConstructClangTotal(constructId);
                int clangRate = GetConstructClangRate(constructId, currentFrame);
                // While it is stuck in another ship the clangs are that ship's doing, not the terrain's
                bool isClanging = config.PushApartClangRateThreshold > 0 && clangRate >= config.PushApartClangRateThreshold && !_shipPairs.IsStuckInShip(constructId, currentFrame);

                // Drift gate: normal driving rovers move across the map (drift > max drift), preventing micro-teleports.
                // However, submerged grids or grids actively clanging bypass the drift gate
                // because stationary/jittering clanging rovers or rovers slowly sliding down slopes need rescue.
                double driftDist = 0.0;
                bool driftGateOpen = config.PushApartMaxDrift <= 0f || isClanging || isMacroSubmerged;
                if (_voxelContactStartPositions.TryGetValue(gridEntityId, out Vector3D startPos))
                {
                    Vector3D drift = grid.PositionComp.WorldVolume.Center - startPos;
                    driftDist = drift.Length();
                    if (!driftGateOpen)
                    {
                        driftGateOpen = driftDist <= effectiveMaxDrift;
                    }
                }
                else if (!driftGateOpen)
                {
                    _voxelContactStartPositions[gridEntityId] = grid.PositionComp.WorldVolume.Center;
                    driftGateOpen = true;
                }

                // Non-wheel chassis body is wedged if experiencing sustained mesh penetration within the drift envelope
                bool isChassisWedged = !isWheelVoxel && isMeshPenetrated && driftGateOpen;
                bool qualifyForRescue = isMacroSubmerged || isClanging || isChassisWedged;

                if (driftGateOpen && qualifyForRescue)
                {
                    // A station, a rig on one or a ship docked to one is never pushed, and neither is a build whose moving part
                    // (drill arm, rotor or piston rig) is the grid in the rock: it works there on purpose (GVK-Settings#916).
                    // Checked only here, once per contact cycle: both walk the grid or its group, too costly per contact point.
                    if (PushApartRules.MayPushForTerrainContact(GridUtils.HasStaticMember(grid), GridUtils.IsToolMovingPart(grid)))
                    {
                        TryPushApart(grid, otherEntity);
                    }
                    else
                    {
                        NotePushVerdict(GridUtils.GetMainDynamicGrid(grid)?.EntityId ?? constructId, "on terrain, but joined to a station or working with a tool arm: never pushed");
                    }
                    _consecutiveVoxelContactFrames[gridEntityId] = 0;
                }
                else if (config.LogPushApartDiagnostics && ShouldLog(_lastPushApartGateLogFrames, gridEntityId, currentFrame, 60))
                {
                    string clangMin = config.PushApartClangRateThreshold > 0 ? string.Format(CultureInfo.InvariantCulture, "{0}/s", config.PushApartClangRateThreshold) : "Off";
                    string closedReason = !driftGateOpen ? "Drift Exceeded" : "No Penetration or Clang";
                    Log.Info(LogSource, string.Format(CultureInfo.InvariantCulture,
                        "[PUSH-APART GATE] '{0}' ({1}) | Contacts: {2}/{3} | Gate: CLOSED ({4}) | Drift: {5:F2}m (Max: {6:F2}m, Radius: {7:F1}m) | Clangs: {8}/s (Min: {9}, Total: {10}) | Penetration: {11:F3}m (Threshold: {12:F2}m) | Speed: {13:F2} m/s | Terrain: {14}",
                        grid.DisplayName, gridEntityId, contactCount, config.PushApartThreshold, closedReason,
                        driftDist, effectiveMaxDrift, constructRadius, clangRate, clangMin, clangTotal,
                        recordedPenetration, config.PushApartEmbeddedDepth, speed, burial));
                }
            }
        }

        /// <summary>True if the grid recorded a voxel contact within the last 30 sim frames.</summary>
        public static bool HadRecentVoxelContact(long gridId) => HadVoxelContactWithin(gridId, 30);

        /// <summary>True if the grid's own body (not its wheels) touched voxels within the last 30 sim frames.</summary>
        public static bool HadRecentOwnVoxelContact(long gridId)
        {
            ulong frame = MySandboxGame.Static?.SimulationFrameCounter ?? 0;
            return frame > 0 && _lastOwnVoxelContactFrames.TryGetValue(gridId, out ulong last) && frame >= last && (frame - last) <= 30;
        }

        /// <summary>True if the grid recorded a voxel contact within the given number of sim frames.</summary>
        private static bool HadVoxelContactWithin(long gridId, ulong frames)
        {
            ulong frame = MySandboxGame.Static?.SimulationFrameCounter ?? 0;
            return frame > 0 && _lastVoxelContactFrames.TryGetValue(gridId, out ulong last) && frame >= last && (frame - last) <= frames;
        }

        private static bool Within(ConcurrentDictionary<long, ulong> frames, long gridId, ulong now, ulong window) =>
            frames.TryGetValue(gridId, out ulong last) && now >= last && (now - last) <= window;

        /// <summary>
        /// Physics threads: notes a terrain contact that is deep or moving. Resting contact writes nothing, so it costs a
        /// comparison per contact point. Wheel contact also counts for the vehicle, like the plain contact stamp.
        /// </summary>
        /// <param name="wheelBaseId">The vehicle's grid when this grid is a wheel, else 0.</param>
        private static void StampHardContact(long gridId, long wheelBaseId, float havokDist, ref HkContactPointEvent value, PhysicsOptimizerConfig config, ulong frame)
        {
            bool deep = SleepContactRules.IsDeep(havokDist, SleepContactRules.DeepMeters(config.QuietContactMaxDepth, config.PushApartEmbeddedDepth));
            bool moving = !deep && SleepContactRules.IsMoving(value.SeparatingVelocity, config.QuietContactMaxSpeed);
            if (!deep && !moving) return;

            var any = deep ? _lastDeepVoxelContactFrames : _lastMovingVoxelContactFrames;
            Stamp(any, gridId, frame);
            if (wheelBaseId > 0L) Stamp(any, wheelBaseId, frame);
            else Stamp(deep ? _lastOwnDeepVoxelContactFrames : _lastOwnMovingVoxelContactFrames, gridId, frame);
        }

        /// <summary>Up to 10 contact points a body each frame: the write, which locks, happens once.</summary>
        private static void Stamp(ConcurrentDictionary<long, ulong> frames, long gridId, ulong frame)
        {
            if (!frames.TryGetValue(gridId, out ulong last) || last != frame) frames[gridId] = frame;
        }

        private static void ClearHardContacts()
        {
            _lastDeepVoxelContactFrames.Clear();
            _lastOwnDeepVoxelContactFrames.Clear();
            _lastMovingVoxelContactFrames.Clear();
            _lastOwnMovingVoxelContactFrames.Clear();
        }

        /// <summary>
        /// Game thread, once a second per grid that is otherwise ready to sleep: what the terrain says about sleep.
        /// With the quiet rule on, deep or moving contact on any grid joined to this one counts, since sleep stops the
        /// whole joined island, as do clanging and a push-apart in progress (GVK-Settings#977).
        /// </summary>
        /// <param name="ownOnly">Parked rovers: the chassis's own contact only, not its wheels'.</param>
        public AwakeReason TerrainSleepVerdict(MyCubeGrid grid, bool ownOnly, bool quietRule)
        {
            ulong now = MySandboxGame.Static?.SimulationFrameCounter ?? 0;
            if (now == 0 || grid == null) return AwakeReason.None;
            long id = grid.EntityId;
            bool anyContact = Within(ownOnly ? _lastOwnVoxelContactFrames : _lastVoxelContactFrames, id, now, SleepContactRules.AnyContactFrames);
            // Just switched on: no deep or moving contact noted yet, so the old rule decides for one more window
            if (!quietRule || !_quietWarmUp.Ready(now)) return SleepContactRules.TerrainVerdict(false, anyContact, false, false, false, false);

            var deepMap = ownOnly ? _lastOwnDeepVoxelContactFrames : _lastDeepVoxelContactFrames;
            var movingMap = ownOnly ? _lastOwnMovingVoxelContactFrames : _lastMovingVoxelContactFrames;
            bool deep = Within(deepMap, id, now, SleepContactRules.HardContactFrames);
            bool moving = !deep && Within(movingMap, id, now, SleepContactRules.HardContactFrames);
            bool clanging = false, beingPushed = false;
            if (deep) return SleepContactRules.TerrainVerdict(true, anyContact, true, false, false, false);

            // Sleep stops the whole joined island: rotor, hinge and piston parts, and ships docked by connector or landing gear.
            // Any of them deep or moving in the rock, clanging on it or being pushed off it keeps this grid awake too.
            var members = _verdictGroupBuffer ??= new List<MyCubeGrid>();
            members.Clear();
            try
            {
                GridUtils.GetPhysicalGroupMembers(grid, members);
                if (members.Count == 0) members.Add(grid);
                foreach (MyCubeGrid member in members)
                {
                    if (member == null) continue;
                    long memberId = member.EntityId;
                    // Deep or moving contact is always noted with a plain contact, so a grid that touched nothing lately is skipped
                    if (!Within(_lastVoxelContactFrames, memberId, now, SleepContactRules.RecentPushFrames)) continue;
                    // A wheel's own contact is the tyre on the ground; only what it forwards to its vehicle counts
                    if (memberId != id && !IsWheelSubgrid(member, out _))
                    {
                        if (Within(_lastDeepVoxelContactFrames, memberId, now, SleepContactRules.HardContactFrames)) deep = true;
                        else if (Within(_lastMovingVoxelContactFrames, memberId, now, SleepContactRules.HardContactFrames)) moving = true;
                        if (deep) break;
                    }
                    if (moving || (clanging && beingPushed)) continue;
                    // Push-apart and clang records sit on the main grid of the construct that touched the terrain
                    long mainId = GridUtils.GetMainGrid(member)?.EntityId ?? memberId;
                    clanging |= GetConstructClangRate(memberId, now) > 0 || (mainId != memberId && GetConstructClangRate(mainId, now) > 0);
                    beingPushed |= IsPushApartBusy(memberId, now) || (mainId != memberId && IsPushApartBusy(mainId, now));
                }
            }
            finally
            {
                members.Clear();
            }
            return SleepContactRules.TerrainVerdict(true, anyContact, deep, moving, clanging, beingPushed);
        }

        /// <summary>Pushed lately, or push-apart gave up and waits for it to come free.</summary>
        private bool IsPushApartBusy(long gridId, ulong now) =>
            _pushApartStoodDown.ContainsKey(gridId)
            || (_lastEscapes.TryGetValue(gridId, out EscapeRecord esc) && now >= esc.Frame && now - esc.Frame <= SleepContactRules.RecentPushFrames);

        /// <summary>
        /// Samples macroscopic terrain normal around the given center on a planet surface using a 5-point cross pattern.
        /// Performs single quadtree elevation sampling to return both the smooth outward normal and heightmap surface center.
        /// </summary>
        private static Vector3D SampleMacroTerrainNormal(MyPlanet planet, Vector3D center, Vector3D up, double sampleRadius, out Vector3D surfaceCenter)
        {
            surfaceCenter = planet.GetClosestSurfacePointGlobal(ref center);
            Vector3D t1 = Vector3D.CalculatePerpendicularVector(up);
            Vector3D t2 = Vector3D.Normalize(Vector3D.Cross(up, t1));

            Vector3D s1 = center + t1 * sampleRadius;
            Vector3D s2 = center - t1 * sampleRadius;
            Vector3D s3 = center + t2 * sampleRadius;
            Vector3D s4 = center - t2 * sampleRadius;

            Vector3D p1 = planet.GetClosestSurfacePointGlobal(ref s1);
            Vector3D p2 = planet.GetClosestSurfacePointGlobal(ref s2);
            Vector3D p3 = planet.GetClosestSurfacePointGlobal(ref s3);
            Vector3D p4 = planet.GetClosestSurfacePointGlobal(ref s4);

            Vector3D v1 = p1 - p2;
            Vector3D v2 = p3 - p4;
            Vector3D cross = Vector3D.Cross(v1, v2);
            Vector3D normal = cross.LengthSquared() > 1e-6 ? Vector3D.Normalize(cross) : up;
            return Vector3D.Dot(normal, up) >= 0.0 ? normal : -normal;
        }

        /// <summary>
        /// Resolves the push-apart escape direction for a grid embedded in or colliding with voxels.
        /// Uses the raw collision impact normal parallel to the surface, aligned away from the voxel face into open air
        /// when above ground, or toward/above the heightmap surface when underground.
        /// Uses universal 5-point macroscopic terrain sampling on planets pointing perpendicularly outward into open air,
        /// or recorded impact normal / local up on asteroids, and in dug ground where the heightmap normal is meaningless
        /// (useHeightmapNormal false: a tunnel's ceiling is not the heightmap, GVK-Settings#916).
        /// </summary>
        private bool TryResolveVoxelEscapeDirection(MyCubeGrid grid, PhysicsOptimizerConfig config, MyVoxelBase contactVoxel, out Vector3D dir, out Vector3D surfaceCenter, bool useHeightmapNormal = true)
        {
            dir = Vector3D.Zero;
            surfaceCenter = Vector3D.Zero;
            Vector3D center = grid.PositionComp.WorldVolume.Center;
            Vector3D up = grid.Physics != null && grid.Physics.Gravity.LengthSquared() > 0.1f
                ? -Vector3D.Normalize(grid.Physics.Gravity)
                : Vector3D.Up;

            MyPlanet planet = PlanetOf(contactVoxel);
            if (planet != null && useHeightmapNormal)
            {
                Vector3D planetCore = planet.PositionComp.WorldVolume.Center;
                if (grid.Physics == null || grid.Physics.Gravity.LengthSquared() <= 0.1f)
                {
                    Vector3D radial = center - planetCore;
                    if (radial.LengthSquared() > 0.001) up = Vector3D.Normalize(radial);
                }

                ulong currentFrame = MySandboxGame.Static?.SimulationFrameCounter ?? 0;
                Vector3D terrainNormal;
                if (_macroTerrainCache.TryGetValue(grid.EntityId, out MacroTerrainCacheEntry cache) && cache.Frame == currentFrame)
                {
                    terrainNormal = cache.SurfaceNormal;
                    surfaceCenter = cache.SurfaceCenter;
                }
                else
                {
                    MyCubeGrid topGrid = GridUtils.GetMainGrid(grid) ?? grid;
                    double sampleRadius = Math.Max(topGrid.PositionComp.WorldVolume.Radius, 3.0);
                    terrainNormal = SampleMacroTerrainNormal(planet, center, up, sampleRadius, out surfaceCenter);
                }
                dir = terrainNormal;

                if (config.LogPushApartDiagnostics || config.EnablePushApartDebugDraw)
                {
                    double centerDist = (center - planetCore).Length();
                    double surfaceDist = (surfaceCenter - planetCore).Length();
                    bool isMacroSubmerged = centerDist < surfaceDist;
                    double dotUp = Vector3D.Dot(dir, up);
                    Log.Info(LogSource, string.Format(CultureInfo.InvariantCulture,
                        "[PUSH-APART DIAG] '{0}' ({1}) [VECTOR] | AltDiff: {2:F2}m | Submerged: {3} | MacroNormal: {4:F3} (SlopeDot: {5:F2}) | ResolvedDir: {6:F3}",
                        grid.DisplayName, grid.EntityId, centerDist - surfaceDist, isMacroSubmerged, terrainNormal, dotUp, dir));
                }
                return true;
            }

            // Non-planet voxels (asteroids) and dug planet ground: use contact normal pointing toward open air or local up
            surfaceCenter = center;
            Vector3D astNormal = Vector3D.Zero;
            if (!_lastVoxelContactNormals.TryGetValue(grid.EntityId, out astNormal) || astNormal.LengthSquared() <= 0.001)
            {
                _pushMechanicalGroupBuffer ??= new List<MyCubeGrid>();
                _pushMechanicalGroupBuffer.Clear();
                try
                {
                    GridUtils.GetMechanicalGroupMembers(grid, _pushMechanicalGroupBuffer);
                    foreach (MyCubeGrid member in _pushMechanicalGroupBuffer)
                    {
                        if (member != null && _lastVoxelContactNormals.TryGetValue(member.EntityId, out Vector3D memberNormal) && memberNormal.LengthSquared() > 0.001)
                        {
                            astNormal = memberNormal;
                            break;
                        }
                    }
                }
                finally
                {
                    _pushMechanicalGroupBuffer.Clear();
                }
            }

            if (astNormal.LengthSquared() > 0.001)
            {
                dir = Vector3D.Normalize(astNormal);
                return true;
            }

            dir = up;
            return true;
        }

        private bool TryResolveVoxelEscapeDirection(MyCubeGrid grid, PhysicsOptimizerConfig config, MyVoxelBase contactVoxel, out Vector3D dir)
        {
            return TryResolveVoxelEscapeDirection(grid, config, contactVoxel, out dir, out _);
        }

        private void TryPushApart(MyCubeGrid grid, MyEntity otherEntity)
        {
            PhysicsOptimizerConfig config = _plugin?.Config;
            if (config == null || grid == null || otherEntity == null || grid.MarkedForClose || grid.Closed || otherEntity.MarkedForClose || otherEntity.Closed) return;
            // Concealed and held where it was: it stays put until Concealment reveals it
            if (ConcealedHold.IsHeld(grid.EntityId)) return;

            // Never move or station a construct that includes a station: GetMainGrid can pick the station itself
            // when a piston or rotor rig is the grid touching terrain (GVK-Settings#916)
            if (!PushApartRules.MayPushConstruct(GridUtils.HasStaticMember(grid), isPlayerRescue: false)) return;

            // Subgrids must delegate to the construct's main grid so the whole construct escapes together along one unified vector
            MyCubeGrid topGrid = GridUtils.GetMainGrid(grid) ?? grid;
            if (topGrid != grid)
            {
                // Suspension wheels never initiate or forward push-apart to the main chassis
                if (otherEntity is MyVoxelBase && IsWheelSubgrid(grid, out _))
                {
                    return;
                }

                if (_lastVoxelContactNormals.TryGetValue(grid.EntityId, out Vector3D subNormal) && subNormal.LengthSquared() > 0.001)
                {
                    if (!_lastVoxelContactNormals.TryGetValue(topGrid.EntityId, out Vector3D topNormal) || topNormal.LengthSquared() <= 0.001)
                    {
                        _lastVoxelContactNormals[topGrid.EntityId] = subNormal;
                    }
                }
                if (_voxelPenetrationSamples.TryGetValue(grid.EntityId, out PenetrationSample subPen))
                {
                    _voxelPenetrationSamples[topGrid.EntityId] = subPen;
                }
                if (_lastImpactPositions.TryGetValue(grid.EntityId, out Vector3D subImpact))
                {
                    _lastImpactPositions[topGrid.EntityId] = subImpact;
                }
                if (_consecutiveVoxelContactFrames.TryGetValue(grid.EntityId, out int subCnt))
                {
                    _consecutiveVoxelContactFrames[topGrid.EntityId] = Math.Max(_consecutiveVoxelContactFrames.TryGetValue(topGrid.EntityId, out int tc) ? tc : 0, subCnt);
                }
                if (_voxelContactStartPositions.TryGetValue(grid.EntityId, out Vector3D subStart))
                {
                    if (!_voxelContactStartPositions.ContainsKey(topGrid.EntityId))
                    {
                        _voxelContactStartPositions[topGrid.EntityId] = subStart;
                    }
                }
                TryPushApart(topGrid, otherEntity);
                return;
            }

            ulong currentFrame = MySandboxGame.Static?.SimulationFrameCounter ?? 0;
            // Cooldown: do not push the same construct more frequently than its contact threshold frames to allow Havok to settle
            int cooldownFrames = Math.Max(10, config.PushApartThreshold);
            if (_lastEscapes.TryGetValue(grid.EntityId, out EscapeRecord recentEsc) && currentFrame < recentEsc.Frame + (ulong)cooldownFrames)
            {
                return;
            }

            Vector3D separationDir;

            if (otherEntity is MyVoxelBase contactVoxel)
            {
                long trackingId = grid.EntityId;

                // Stood down after a give-up that did not station it: no new rounds while it stays stuck (GVK-Settings#916)
                if (_pushApartStoodDown.ContainsKey(trackingId))
                {
                    _pushApartStoodDown[trackingId] = currentFrame;
                    NotePushVerdict(trackingId, "gave up pushing it off terrain, waiting for it to come free");
                    return;
                }
                ulong resetWindow = (ulong)Math.Max(10, config.PushApartThreshold * 2);
                bool hasPriorEscape = _lastEscapes.TryGetValue(grid.EntityId, out EscapeRecord esc) && currentFrame <= esc.Frame + resetWindow;

                if (!hasPriorEscape)
                {
                    _pushApartAttempts.TryRemove(trackingId, out _);
                }

                // Burial is judged from the voxels, not the heightmap alone: a dug pit, trench or tunnel is open air (GVK-Settings#916)
                Vector3D gridCenter = grid.PositionComp.WorldVolume.Center;
                MyPlanet planet = PlanetOf(contactVoxel);
                TerrainBurial burial = GetTerrainBurial(grid, planet, currentFrame, out _, out double altDiff);

                int attempts = _pushApartAttempts.TryGetValue(trackingId, out int a) ? a : 0;
                if (config.PushApartMaxAttempts > 0 && attempts >= config.PushApartMaxAttempts)
                {
                    // Escape-attempt cap: repeated failed pushes mean the direction is wrong (cliff face).
                    // Never stations a grid in dug ground: there the failure says nothing about being stuck in terrain.
                    // An asteroid has no heightmap to tell a dug tunnel from its outside: a centre in open air with rock on
                    // most sides is a cave or tunnel, never stationed (GVK-Settings#916)
                    bool asteroidDugSpace = planet == null && IsInAsteroidDugSpace(contactVoxel, grid);
                    // Stationing one of two ships stuck in each other leaves the other clanging against a station
                    bool stuckInShip = _shipPairs.IsStuckInShip(trackingId, currentFrame);
                    if (config.ConvertToStaticOnPushApartGiveUp && !stuckInShip && PushApartRules.AllowsStationOnGiveUp(burial, altDiff, asteroidDugSpace))
                    {
                        if (config.LogPushApartStationConversion || ShouldLog(_lastPushApartGiveUpLogFrames, trackingId, currentFrame, 300))
                        {
                            Log.Warn(LogSource, $"[PUSH-APART GIVE-UP] '{grid.DisplayName}' ({trackingId}) reached attempt limit ({attempts}/{config.PushApartMaxAttempts}); enqueuing convert-to-station to save server sim.");
                        }
                        _pushQueue.Enqueue(new PushApartAction
                        {
                            GridId = trackingId,
                            ConvertToStatic = true
                        });
                        NotePushVerdict(trackingId, "gave up pushing it off terrain, anchoring it");
                    }
                    else
                    {
                        if (ShouldLog(_lastPushApartGiveUpLogFrames, trackingId, currentFrame, 300))
                        {
                            Log.Warn(LogSource, $"[PUSH-APART GIVE-UP] '{grid.DisplayName}' ({trackingId}) reached attempt limit ({attempts}/{config.PushApartMaxAttempts}); standing down until it leaves the terrain ({(!config.ConvertToStaticOnPushApartGiveUp ? "stationing disabled" : stuckInShip ? "also stuck in another grid, not stationed" : "in dug ground, not stationed")}).");
                        }
                        _pushApartStoodDown[trackingId] = currentFrame;
                    }
                    return;
                }

                // Macroscopic escape direction: heightmap normal on undug terrain, contact normal in dug ground
                if (!TryResolveVoxelEscapeDirection(grid, config, contactVoxel, out Vector3D resolvedDir, out Vector3D surfaceCenter, PushApartRules.UsesHeightmapNormal(burial)))
                {
                    if (hasPriorEscape && esc.Direction.LengthSquared() > 0.001)
                    {
                        resolvedDir = esc.Direction;
                    }
                    else
                    {
                        if (ShouldLog(_lastPushApartGiveUpLogFrames, grid.EntityId, currentFrame, 1200))
                        {
                            Log.Warn(LogSource, $"[PUSH-APART] No escape direction found for '{grid.DisplayName}' (all candidates blocked by voxels); retrying on later contacts.");
                        }
                        NotePushVerdict(trackingId, "on terrain, no clear direction to push");
                        return;
                    }
                }

                TryGetPenetration(trackingId, out float contactDist);
                float recordedPenetration = contactDist < -0.001f ? -contactDist : 0f;

                // Centre in rock with real contact skips the resting guard; only undug rock above allows the uncapped lift to the surface
                bool isMacroSubmerged = PushApartRules.IsEmbeddedInRock(burial, recordedPenetration);
                bool liftToSurface = PushApartRules.AllowsSurfaceLift(burial);
                bool isMeshPenetrated = config.PushApartEmbeddedDepth <= 0f
                    ? recordedPenetration > 0.001f
                    : recordedPenetration >= config.PushApartEmbeddedDepth;

                float pushSpeed = grid.Physics?.LinearVelocity.Length() ?? 0f;

                int clangTotal = GetConstructClangTotal(trackingId);
                int clangRate = GetConstructClangRate(trackingId, currentFrame);
                bool isClanging = config.PushApartClangRateThreshold > 0 && clangRate >= config.PushApartClangRateThreshold && !_shipPairs.IsStuckInShip(trackingId, currentFrame);
                string clangMin = config.PushApartClangRateThreshold > 0 ? string.Format(CultureInfo.InvariantCulture, "{0}/s", config.PushApartClangRateThreshold) : "Off";

                // Peaceful resting guard:
                // If the grid is not submerged underground, not clanging, and has not penetrated the mesh beyond threshold,
                // it is peacefully resting on the surface.
                if (!isMeshPenetrated && !isMacroSubmerged && !isClanging)
                {
                    if (config.LogPushApartDiagnostics && ShouldLog(_lastPushApartGateLogFrames, trackingId, currentFrame, 60))
                    {
                        string restingReason = recordedPenetration <= 0.001f ? "Zero Penetration" : "Shallow Penetration";
                        Log.Info(LogSource, string.Format(CultureInfo.InvariantCulture,
                            "[PUSH-APART DIAG] '{0}' ({1}) [SKIPPED - RESTING] | Reason: {2} | Penetration: {3:F3}m (Threshold: {4:F2}m) | Clangs: {5}/s (Min: {6}, Total: {7}) | Speed: {8:F2} m/s",
                            grid.DisplayName, trackingId, restingReason, recordedPenetration, config.PushApartEmbeddedDepth, clangRate, clangMin, clangTotal, pushSpeed));
                    }
                    return;
                }

                // Subterranean multi-subgrid OBB clearance:
                // Evaluates all mechanical group members (chassis, wheels, plows, tools) along -resolvedDir
                // so the lowest attached subgrid clears the terrain surface.
                double clearance = 0.0;
                if (liftToSurface)
                {
                    double maxClearance = 0.0;
                    _pushMechanicalGroupBuffer ??= new List<MyCubeGrid>();
                    _pushMechanicalGroupBuffer.Clear();
                    try
                    {
                        GridUtils.GetMechanicalGroupMembers(grid, _pushMechanicalGroupBuffer);
                        foreach (MyCubeGrid member in _pushMechanicalGroupBuffer)
                        {
                            if (member == null || member.MarkedForClose || member.Closed) continue;
                            MatrixD worldMatrix = member.WorldMatrix;
                            MatrixD invWorld = member.PositionComp.WorldMatrixNormalizedInv;
                            Vector3D localDir = Vector3D.TransformNormal(-resolvedDir, invWorld);

                            BoundingBox localBox = member.PositionComp.LocalAABB;
                            Vector3D localSupport = new Vector3D(
                                localDir.X > 0 ? localBox.Max.X : localBox.Min.X,
                                localDir.Y > 0 ? localBox.Max.Y : localBox.Min.Y,
                                localDir.Z > 0 ? localBox.Max.Z : localBox.Min.Z);

                            Vector3D deepestPoint = Vector3D.Transform(localSupport, worldMatrix);
                            double pointClearance = Vector3D.Dot(surfaceCenter - deepestPoint, resolvedDir);
                            if (pointClearance > maxClearance) maxClearance = pointClearance;
                        }
                    }
                    finally
                    {
                        _pushMechanicalGroupBuffer.Clear();
                    }
                    clearance = maxClearance + config.PushApartDistance;
                }

                double maxNudge = config.PushApartMaxNudgeDistance > 0f ? config.PushApartMaxNudgeDistance : double.MaxValue;
                double distance;
                if (hasPriorEscape)
                {
                    esc.Level = Math.Min(esc.Level + 1, 1000);
                    esc.Frame = currentFrame;
                    // Further attempts: continue nudging with escalated distance
                    double escalated = config.PushApartDistance * (esc.Level + 1);
                    double surfaceDist = maxNudge < double.MaxValue ? Math.Min(escalated, maxNudge) : escalated;
                    distance = liftToSurface ? Math.Max(clearance, surfaceDist) : surfaceDist;

                    // Rolling blend: 50% prior escape vector + 50% latest resolved vector
                    Vector3D blended = esc.Direction + resolvedDir;
                    separationDir = blended.LengthSquared() > 0.01 ? Vector3D.Normalize(blended) : resolvedDir;
                    esc.Direction = separationDir;
                    _lastEscapes[grid.EntityId] = esc;
                }
                else
                {
                    // First shot: clearance for grids buried under undug rock bypasses maxNudge cap; surface grids use PushApartDistance capped by maxNudge
                    double targetDist = liftToSurface ? Math.Max((double)config.PushApartDistance, clearance) : config.PushApartDistance;
                    distance = liftToSurface ? targetDist : (maxNudge < double.MaxValue ? Math.Min(targetDist, maxNudge) : targetDist);

                    separationDir = resolvedDir;
                    _lastEscapes[grid.EntityId] = new EscapeRecord { Direction = separationDir, Frame = currentFrame, Level = 0 };
                }

                _pushApartAttempts[trackingId] = attempts + 1;
                // A nudge is applied blind. From open air it never ends in rock; from rock (a mine wall, an asteroid) it may,
                // but never where the grid would count as buried under undug rock and earn the lift through it. A skipped
                // attempt still counts toward the give-up (GVK-Settings#916).
                Vector3D nudgeEnd = gridCenter + separationDir * distance;
                bool endInRock = !liftToSurface && IsPointInRock(contactVoxel, nudgeEnd);
                bool startInRock = endInRock && IsPointInRock(contactVoxel, gridCenter);
                bool endBuried = startInRock && WouldBeBuried(planet, nudgeEnd);
                if (!PushApartRules.MayNudgeTo(liftToSurface, startInRock, endInRock, endBuried))
                {
                    if (config.LogPushApartDiagnostics)
                    {
                        Log.Info(LogSource, $"[PUSH-APART DIAG] '{grid.DisplayName}' ({trackingId}) [SKIPPED - END IN ROCK] | Attempt: {attempts + 1}/{config.PushApartMaxAttempts}");
                    }
                    NotePushVerdict(trackingId, "on terrain, push skipped because it would end in rock");
                    return;
                }

                if (config.LogPushApartDiagnostics)
                {
                    string underSurfaceInfo = planet != null
                        ? string.Format(CultureInfo.InvariantCulture, " | Terrain: {0} (AltDiff: {1:F2}m)", burial, altDiff)
                        : "";
                    string lockInfo = hasPriorEscape ? string.Format(CultureInfo.InvariantCulture, "Blended (Lvl {0})", esc.Level) : "Attempt 1";

                    int contacts = _consecutiveVoxelContactFrames.TryGetValue(trackingId, out int vcnt) ? vcnt : (_consecutiveContactFrames.TryGetValue(trackingId, out int cnt) ? cnt : 0);
                    double drift = _voxelContactStartPositions.TryGetValue(trackingId, out Vector3D vsPos)
                        ? (grid.PositionComp.WorldVolume.Center - vsPos).Length()
                        : (_contactStartPositions.TryGetValue(trackingId, out Vector3D sPos) ? (grid.PositionComp.WorldVolume.Center - sPos).Length() : 0.0);

                    double constructRadius = grid.PositionComp.WorldVolume.Radius;
                    double effectiveMaxDrift = Math.Max((double)config.PushApartMaxDrift, constructRadius * 0.10);

                    Log.Info(LogSource, string.Format(CultureInfo.InvariantCulture,
                        "[PUSH-APART DIAG] '{0}' ({1}) [PUSHED] | Attempt: {2}/{3}{4} | Clangs: {5}/s (Min: {6}, Total: {7}) | Contacts: {8}/{9} | Drift: {10:F2}m (Max: {11:F2}m, Radius: {12:F1}m) | Penetration: {13:F3}m (Threshold: {14:F2}m) | OBB Clearance: {15:F2}m | Speed: {16:F2} m/s | Nudge: {17:F2}m (Base: {18:F2}m, Max: {19:F2}m) | Dir: {20:F3} | MacroNormal: {21:F3} | Mode: {22}",
                        grid.DisplayName, trackingId, attempts + 1, config.PushApartMaxAttempts, underSurfaceInfo,
                        clangRate, clangMin, clangTotal, contacts, config.PushApartThreshold, drift, effectiveMaxDrift, constructRadius,
                        recordedPenetration, config.PushApartEmbeddedDepth, clearance, pushSpeed,
                        distance, config.PushApartDistance, config.PushApartMaxNudgeDistance,
                        separationDir, resolvedDir, lockInfo));
                }

                // Reset clang rate tracking so that pre-push violent clanging does not echo into subsequent contacts
                ResetConstructClangTracking(trackingId, currentFrame);
                NotePushVerdict(trackingId, string.Format(CultureInfo.InvariantCulture, "pushed {0:F1} m off terrain (attempt {1})", distance, attempts + 1));

                EnqueuePush(grid, separationDir, true, distance);
                return;
            }
        }

        /// <summary>Game thread, every tick, just before the push queue runs: acts on ships stuck in each other.</summary>
        private void UpdateStuckShips(ulong currentFrame)
        {
            PhysicsOptimizerConfig config = _plugin?.Config;
            if (config == null || currentFrame == 0 || !FeatureGates.PushApart(config.Enabled, config.EnableGridDefender, config.EnablePushApart))
            {
                _dueDecisions.Clear();
                return;
            }

            var settings = new PairSettings
            {
                ContactFrames = config.PushApartThreshold,
                ClangsPerSecond = config.PushApartClangRateThreshold,
                MaxAttempts = config.PushApartMaxAttempts,
                AnchorOnGiveUp = config.ConvertToStaticOnPushApartGiveUp
            };
            try
            {
                _shipPairs.Update(currentFrame, settings, _stuckShipWorld, _pairDecisions);
                if (_pairDecisions.Count > 0 && _dueDecisions.Count == 0) _pushedOffStation.Clear();
                foreach (PairDecision decision in _pairDecisions)
                {
                    if (decision.Station != 0) _dueDecisions.Enqueue(decision);
                }
                foreach (PairDecision decision in _pairDecisions)
                {
                    if (decision.Station == 0) _dueDecisions.Enqueue(decision);
                }
                // One search through a station's blocks a tick, however many ships are stuck in stations
                bool searched = false;
                while (_dueDecisions.Count > 0 && !searched)
                {
                    PairDecision decision = _dueDecisions.Dequeue();
                    if (decision.Station == 0) ApplyPairDecision(decision, config);
                    else ApplyStationDecision(decision, config);
                    searched = decision.Station != 0 && decision.Action == PairAction.Push;
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, LogSource, "Error while handling ships stuck in each other!");
            }
        }

        private void ApplyPairDecision(PairDecision decision, PhysicsOptimizerConfig config)
        {
            MyCubeGrid a = StuckShipWorld.Find(decision.Pair.Low);
            MyCubeGrid b = StuckShipWorld.Find(decision.Pair.High);
            if (a == null || b == null) return;
            string pair = $"'{a.DisplayName}' ({a.EntityId}) and '{b.DisplayName}' ({b.EntityId}), {decision.ClangRate} clangs/s";

            switch (decision.Action)
            {
                case PairAction.Push:
                    string result = PushShipsApart(a, b, config, decision.Attempt);
                    // With a high or no attempt limit this repeats for as long as they stay stuck
                    if (decision.Attempt <= 5 || decision.Attempt % 100 == 0)
                    {
                        Log.Info(LogSource, $"[PUSH-APART PAIR] {pair}: push {decision.Attempt}/{config.PushApartMaxAttempts}: {result}.");
                    }
                    break;

                case PairAction.Anchor:
                    if (decision.IsNew) Log.Warn(LogSource, $"[PUSH-APART GIVE-UP] {pair}: still stuck after {decision.Attempt} pushes; anchoring both.");
                    NotePairVerdict(decision, "stuck in another ship, gave up pushing, anchoring both");
                    _pushQueue.Enqueue(new PushApartAction { GridId = a.EntityId, ConvertToStatic = true, StuckIn = AnotherShip });
                    _pushQueue.Enqueue(new PushApartAction { GridId = b.EntityId, ConvertToStatic = true, StuckIn = AnotherShip });
                    break;

                case PairAction.GiveUp:
                    if (decision.IsNew) Log.Warn(LogSource, $"[PUSH-APART GIVE-UP] {pair}: still stuck after {decision.Attempt} pushes; not anchored because anchoring is switched off.");
                    NotePairVerdict(decision, "stuck in another ship, gave up pushing, not anchored because anchoring is switched off");
                    break;

                default:
                    string hold = PushApartRules.DescribeHold(decision.Hold);
                    if (decision.IsNew) Log.Info(LogSource, $"[PUSH-APART PAIR] {pair}: left alone, {hold}.");
                    NotePairVerdict(decision, "stuck in another ship, left alone because " + hold);
                    break;
            }
        }

        /// <summary>A ship stuck in a station: only the ship is pushed or anchored, the station is left as it is.</summary>
        private void ApplyStationDecision(PairDecision decision, PhysicsOptimizerConfig config)
        {
            MyCubeGrid ship = StuckShipWorld.Find(decision.Ship);
            MyCubeGrid station = StuckShipWorld.Find(decision.Station);
            if (ship == null || station == null) return;
            string pair = $"'{ship.DisplayName}' ({ship.EntityId}) in station '{station.DisplayName}' ({station.EntityId}), {decision.ClangRate} deep contacts/s";

            switch (decision.Action)
            {
                case PairAction.Push:
                    string result = PushOutOfStation(ship, station, config, decision.Attempt);
                    NotePushVerdict(ship.EntityId, $"stuck in a station, {result} (attempt {decision.Attempt})");
                    if (decision.Attempt <= 5 || decision.Attempt % 100 == 0)
                    {
                        Log.Info(LogSource, $"[PUSH-APART PAIR] {pair}: push {decision.Attempt}/{config.PushApartMaxAttempts}: {result}.");
                    }
                    break;

                case PairAction.Anchor:
                    if (decision.IsNew) Log.Warn(LogSource, $"[PUSH-APART GIVE-UP] {pair}: still stuck after {decision.Attempt} pushes; anchoring the ship.");
                    NotePushVerdict(ship.EntityId, "stuck in a station, gave up pushing, anchoring it");
                    _pushQueue.Enqueue(new PushApartAction { GridId = ship.EntityId, ConvertToStatic = true, StuckIn = AStation });
                    break;

                case PairAction.GiveUp:
                    if (decision.IsNew) Log.Warn(LogSource, $"[PUSH-APART GIVE-UP] {pair}: still stuck after {decision.Attempt} pushes; not anchored because anchoring is switched off.");
                    NotePushVerdict(ship.EntityId, "stuck in a station, gave up pushing, not anchored because anchoring is switched off");
                    break;

                default:
                    string hold = PushApartRules.DescribeHold(decision.Hold);
                    if (decision.IsNew) Log.Info(LogSource, $"[PUSH-APART PAIR] {pair}: left alone, {hold}.");
                    NotePushVerdict(ship.EntityId, "stuck in a station, left alone because " + hold);
                    break;
            }
        }

        private string PushOutOfStation(MyCubeGrid ship, MyCubeGrid station, PhysicsOptimizerConfig config, int attempt)
        {
            if (!_pushedOffStation.Add(ship.EntityId)) return "already pushed off another station";
            double width = StuckShipWorld.WidthOf(ship);
            double LengthOf(int push) => PushApartRules.ShipPushMeters(config.PushApartSizePercent, width, FixedPushMeters(config, push), push, alone: true);
            double shortMeters = FixedPushMeters(config, attempt);
            double reach = StationExitRules.ReachMeters(LengthOf, attempt, config.PushApartMaxAttempts);
            Vector3D up = UpAt(ship);
            bool inside = _stationProbe.FindExits(ship, station, up, shortMeters, reach, _pairExits);
            double meters = inside ? LengthOf(attempt) : shortMeters;
            foreach (PairExit exit in _pairExits)
            {
                var direction = new Vector3D(exit.X, exit.Y, exit.Z);
                double step = StationExitRules.StepMeters(exit, meters);
                // A ship that only leans on the station must not end up in it; the search tested a lift already
                MyCubeGrid stuckIn = inside || Vector3D.Dot(direction, up) > 0.9 ? station : null;
                if (_stuckShipWorld.FreeMeters(ship, stuckIn, direction, step, shortMeters) < step) continue;
                EnqueuePush(ship, direction, false, step, AStation);
                return string.Format(CultureInfo.InvariantCulture, double.IsInfinity(exit.Clearance)
                    ? "pushed {0:F1} m where it touches less, no way clears it" : "pushed {0:F1} m, {1:F1} m to clear that way", step, exit.Clearance);
            }
            _pushedOffStation.Remove(ship.EntityId);
            return "not pushed, no free way out of it";
        }

        private static Vector3D UpAt(MyCubeGrid grid)
        {
            Vector3 gravity = grid.Physics?.Gravity ?? Vector3.Zero;
            return gravity.LengthSquared() > 0.1f ? -Vector3D.Normalize(gravity) : Vector3D.Zero;
        }

        private static void NotePairVerdict(PairDecision decision, string verdict)
        {
            NotePushVerdict(decision.Pair.Low, verdict);
            NotePushVerdict(decision.Pair.High, verdict);
        }

        private static double FixedPushMeters(PhysicsOptimizerConfig config, int attempt) =>
            PushApartRules.PairPushMeters(config.PushApartDistance, config.PushApartMaxNudgeDistance, attempt);

        /// <summary>Pushes the two apart the shortest way that has free space, each by a share of its own width, if it can move.</summary>
        private string PushShipsApart(MyCubeGrid a, MyCubeGrid b, PhysicsOptimizerConfig config, int attempt)
        {
            double shortMeters = FixedPushMeters(config, attempt);
            bool stayA = MustStay(a), stayB = MustStay(b);
            double LengthOf(MyCubeGrid grid, bool alone) =>
                PushApartRules.ShipPushMeters(config.PushApartSizePercent, StuckShipWorld.WidthOf(grid), shortMeters, attempt, alone);

            StuckShipWorld.FindExits(a, b, UpAt(a), shortMeters, _pairExits);
            PairMove move = PairExitRules.Choose(_pairExits, stayA ? 0.0 : LengthOf(a, stayB), stayB ? 0.0 : LengthOf(b, stayA),
                (first, way, meters) => _stuckShipWorld.FreeMeters(first ? a : b, first ? b : a, new Vector3D(way.X, way.Y, way.Z), meters, shortMeters));

            PairExit exit = move.Exit;
            var direction = new Vector3D(exit.X, exit.Y, exit.Z);
            bool any = move.First > 0.0 || move.Second > 0.0;
            // A lift moves the upper ship only: nothing to say about the other one
            if (move.First > 0.0 || !any || !exit.IsLift) QueuePushOffShip(a, direction, move.First, stayA, attempt);
            if (move.Second > 0.0 || !any || !exit.IsLift) QueuePushOffShip(b, -direction, move.Second, stayB, attempt);
            if (!any) return "neither, no free space around them or landing gear locked";
            return string.Format(CultureInfo.InvariantCulture, "the first {0:F1} m, the second {1:F1} m {2}, {3:F1} m to clear that way",
                move.First, move.Second, exit.IsLift ? "up" : "sideways or lengthwise", exit.Clearance);
        }

        /// <summary>Its gear would pull it back or tear off, or it was just moved off a station. The other ship can still be moved.</summary>
        private bool MustStay(MyCubeGrid grid) => _pushedOffStation.Contains(grid.EntityId) || GridUtils.HasLockedLandingGear(grid);

        /// <summary>Queues a push of the whole build off the ship it is stuck in.</summary>
        private void QueuePushOffShip(MyCubeGrid grid, Vector3D direction, double meters, bool mustStay, int attempt)
        {
            if (_pushedOffStation.Contains(grid.EntityId)) return;
            if (meters > 0.0)
            {
                NotePushVerdict(grid.EntityId, string.Format(CultureInfo.InvariantCulture, "pushed {0:F1} m off another ship (attempt {1})", meters, attempt));
                EnqueuePush(grid, direction, false, meters, AnotherShip);
                return;
            }
            NotePushVerdict(grid.EntityId, mustStay ? "stuck in another ship, its landing gear is locked, only the other one is pushed" : "stuck in another ship, no free space to push it");
        }

        /// <summary>Keeps the last push-apart decision about a clanging construct for the heartbeat.</summary>
        private static void NotePushVerdict(long constructId, string verdict)
        {
            if (!_constructClangRecords.TryGetValue(constructId, out ConstructClangRecord record)) return;
            record.Verdict = new PushVerdict(verdict, MySandboxGame.Static?.SimulationFrameCounter ?? 0);
        }

        /// <summary>What push-apart last decided about a clanging construct, in words for the log.</summary>
        public static string DescribePushVerdict(long constructId, PhysicsOptimizerConfig config)
        {
            _constructClangRecords.TryGetValue(constructId, out ConstructClangRecord record);
            PushVerdict verdict = record?.Verdict;
            bool on = config != null && FeatureGates.PushApart(config.Enabled, config.EnableGridDefender, config.EnablePushApart);
            return PushApartRules.DescribeVerdict(on, verdict?.Text, verdict?.Frame ?? 0, MySandboxGame.Static?.SimulationFrameCounter ?? 0, record?.LastCause ?? ClangCause.Unknown);
        }

        private void EnqueuePush(MyCubeGrid grid, Vector3D separationDir, bool voxelPush, double distance, string stuckIn = null)
        {
            PhysicsOptimizerConfig config = _plugin?.Config;
            if (config == null || grid == null || grid.MarkedForClose || grid.Closed) return;

            _pushQueue.Enqueue(new PushApartAction
            {
                GridId = grid.EntityId,
                SeparationDir = separationDir,
                Distance = (float)distance,
                StartPos = grid.PositionComp.WorldVolume.Center,
                VoxelPush = voxelPush,
                StuckIn = stuckIn,
                IsRescue = false,
                IsAdminRescue = false
            });

            // Clear cached contact context for the pushed grid so old coordinates cannot poison future frames
            _lastImpactPositions.TryRemove(grid.EntityId, out _);
            _lastVoxelContactNormals.TryRemove(grid.EntityId, out _);
            _voxelPenetrationSamples.TryRemove(grid.EntityId, out _);
            _burialCache.TryRemove(grid.EntityId, out _);

            if (config.EnableDebugLogging)
            {
                Log.Info(LogSource, $"[PUSH-APART] Queued push for '{grid.DisplayName}' {distance:F2}m along separation vector.");
            }
        }

        /// <summary>
        /// Executes a one-shot push-apart rescue on a stuck construct, resolving macroscopic terrain normal
        /// and multi-subgrid subterranean OBB support clearance using the exact same solver pipeline as Push-Apart.
        /// </summary>
        public bool ExecuteRescuePush(MyCubeGrid grid, double distance, bool uprightFlipped, bool isAdmin, out string failureReason)
        {
            failureReason = null;
            if (grid == null || grid.MarkedForClose || grid.Closed)
            {
                failureReason = "Target vehicle is invalid or closed.";
                return false;
            }

            MyCubeGrid topGrid = GridUtils.GetMainGrid(grid) ?? grid;
            if (topGrid.MarkedForClose || topGrid.Closed)
            {
                failureReason = "Target vehicle construct is closed.";
                return false;
            }

            if (ConcealedHold.IsHeld(topGrid.EntityId))
            {
                failureReason = "Target vehicle is concealed and held where it was; it is revealed when a player comes near.";
                return false;
            }

            if (topGrid.IsStatic && !isAdmin && !GridUtils.IsRoverOrAircraftOrVehicle(topGrid))
            {
                failureReason = "Static stations cannot be rescued. Only rovers and aircraft/vehicles can be rescued.";
                return false;
            }

            PhysicsOptimizerConfig config = _plugin?.Config;
            Vector3D gridCenter = topGrid.PositionComp.WorldVolume.Center;
            Vector3D up = topGrid.Physics != null && topGrid.Physics.Gravity.LengthSquared() > 0.1f
                ? -Vector3D.Normalize(topGrid.Physics.Gravity)
                : Vector3D.Up;

            Vector3D separationDir = up;
            double finalDistance = distance > 0 ? distance : (config?.PlayerRescuePushDistance ?? 2.5f);

            MyPlanet planet = MyGamePruningStructure.GetClosestPlanet(gridCenter);
            if (planet != null)
            {
                Vector3D planetCore = planet.PositionComp.WorldVolume.Center;
                if (topGrid.Physics == null || topGrid.Physics.Gravity.LengthSquared() <= 0.1f)
                {
                    Vector3D radial = gridCenter - planetCore;
                    if (radial.LengthSquared() > 0.001) up = Vector3D.Normalize(radial);
                }

                double sampleRadius = Math.Max(topGrid.PositionComp.WorldVolume.Radius, 3.0);
                Vector3D terrainNormal = SampleMacroTerrainNormal(planet, gridCenter, up, sampleRadius, out Vector3D surfaceCenter);
                separationDir = terrainNormal;

                double centerDist = (gridCenter - planetCore).Length();
                double surfaceDist = (surfaceCenter - planetCore).Length();
                bool isMacroSubmerged = centerDist < surfaceDist;

                if (isMacroSubmerged && !isAdmin)
                {
                    failureReason = "Vehicle center is below the terrain heightmap. Please use Faction Hangar to store and re-place it above ground.";
                    return false;
                }

                double maxClearance = 0.0;
                _pushMechanicalGroupBuffer ??= new List<MyCubeGrid>();
                _pushMechanicalGroupBuffer.Clear();
                try
                {
                    GridUtils.GetMechanicalGroupMembers(topGrid, _pushMechanicalGroupBuffer);
                    foreach (MyCubeGrid member in _pushMechanicalGroupBuffer)
                    {
                        if (member == null || member.MarkedForClose || member.Closed) continue;
                        MatrixD worldMatrix = member.WorldMatrix;
                        MatrixD invWorld = member.PositionComp.WorldMatrixNormalizedInv;
                        Vector3D localDir = Vector3D.TransformNormal(-separationDir, invWorld);

                        BoundingBox localBox = member.PositionComp.LocalAABB;
                        Vector3D localSupport = new Vector3D(
                            localDir.X > 0 ? localBox.Max.X : localBox.Min.X,
                            localDir.Y > 0 ? localBox.Max.Y : localBox.Min.Y,
                            localDir.Z > 0 ? localBox.Max.Z : localBox.Min.Z);

                        Vector3D deepestPoint = Vector3D.Transform(localSupport, worldMatrix);
                        double pointClearance = Vector3D.Dot(surfaceCenter - deepestPoint, separationDir);
                        if (pointClearance > maxClearance) maxClearance = pointClearance;
                    }
                }
                finally
                {
                    _pushMechanicalGroupBuffer.Clear();
                }

                if (topGrid.IsStatic && !isAdmin && maxClearance > (config?.PlayerRescueMaxStaticObbDepthMeters ?? 4.0f))
                {
                    failureReason = string.Format(CultureInfo.InvariantCulture,
                        "Vehicle is embedded too deeply in terrain ({0:F1}m > {1:F1}m). Static stations or deeply buried structures cannot be rescued.",
                        maxClearance, config?.PlayerRescueMaxStaticObbDepthMeters ?? 4.0f);
                    return false;
                }

                if (maxClearance > 0 || isMacroSubmerged)
                {
                    finalDistance = Math.Max(finalDistance, maxClearance + (config?.PushApartDistance ?? 0.5f));
                }

                if (uprightFlipped && topGrid.Physics != null && topGrid.Physics.Gravity.LengthSquared() > 0.1f)
                {
                    double orientationDot = Vector3D.Dot(topGrid.WorldMatrix.Up, up);
                    if (orientationDot < 0.2)
                    {
                        UprightConstruct(topGrid, up);
                    }
                }
            }
            else
            {
                if (_lastVoxelContactNormals.TryGetValue(topGrid.EntityId, out Vector3D astNormal) && astNormal.LengthSquared() > 0.001)
                {
                    separationDir = Vector3D.Normalize(astNormal);
                }
                else
                {
                    separationDir = topGrid.WorldMatrix.Up;
                }
            }

            // Clear old contact and penetration caches on all mechanical group members so Havok settles cleanly
            _pushMechanicalGroupBuffer ??= new List<MyCubeGrid>();
            _pushMechanicalGroupBuffer.Clear();
            try
            {
                GridUtils.GetMechanicalGroupMembers(topGrid, _pushMechanicalGroupBuffer);
                foreach (MyCubeGrid member in _pushMechanicalGroupBuffer)
                {
                    if (member == null) continue;
                    _lastImpactPositions.TryRemove(member.EntityId, out _);
                    _lastVoxelContactNormals.TryRemove(member.EntityId, out _);
                    _voxelPenetrationSamples.TryRemove(member.EntityId, out _);
                    _consecutiveContactFrames[member.EntityId] = 0;
                    _consecutiveVoxelContactFrames.TryRemove(member.EntityId, out _);
                    _pushApartAttempts.TryRemove(member.EntityId, out _);
                    _lastEscapes.TryRemove(member.EntityId, out _);
                }
            }
            finally
            {
                _pushMechanicalGroupBuffer.Clear();
            }

            ulong currentFrame = MySandboxGame.Static?.SimulationFrameCounter ?? 0;
            ResetConstructClangTracking(topGrid.EntityId, currentFrame);

            _pushQueue.Enqueue(new PushApartAction
            {
                GridId = topGrid.EntityId,
                SeparationDir = separationDir,
                Distance = (float)finalDistance,
                StartPos = topGrid.PositionComp.WorldVolume.Center,
                VoxelPush = true,
                ConvertToDynamic = topGrid.IsStatic,
                IsRescue = true,
                IsAdminRescue = isAdmin
            });

            return true;
        }

        /// <summary>
        /// Clears all push-apart attempts, consecutive contact counts, and cached contact normals for a grid.
        /// Prevents freshly rescued or dynamic-converted grids from being immediately re-stationed.
        /// </summary>
        public void ResetGridAttempts(long gridEntityId)
        {
            _pushApartAttempts.TryRemove(gridEntityId, out _);
            _shipPairs.Forget(gridEntityId);
            _pushApartStoodDown.TryRemove(gridEntityId, out _);
            _consecutiveContactFrames.TryRemove(gridEntityId, out _);
            _consecutiveVoxelContactFrames.TryRemove(gridEntityId, out _);
            _lastContactFrameTracker.TryRemove(gridEntityId, out _);
            _lastEscapes.TryRemove(gridEntityId, out _);
            _voxelPenetrationSamples.TryRemove(gridEntityId, out _);
            _lastVoxelContactNormals.TryRemove(gridEntityId, out _);
            _lastImpactPositions.TryRemove(gridEntityId, out _);
        }

        private static readonly MethodInfo _landingGearAttachRequest =
            typeof(SpaceEngineers.Game.Entities.Blocks.MyLandingGear).GetMethod("AttachRequest", BindingFlags.Instance | BindingFlags.NonPublic);

        private static void UnlockLandingGears(MyCubeGrid grid)
        {
            if (grid?.GridSystems?.LandingSystem == null || grid.GridSystems.LandingSystem.TotalGearCount == 0) return;

            foreach (var gear in grid.GetFatBlocks<SpaceEngineers.Game.Entities.Blocks.MyLandingGear>())
            {
                if (gear == null || gear.MarkedForClose || gear.Closed) continue;
                try
                {
                    gear.ResetAutoLock();
                    gear.RequestLock(false);
                    _landingGearAttachRequest?.Invoke(gear, new object[] { false });
                }
                catch (Exception ex)
                {
                    Log.Error(ex, LogSource, "Error unlocking landing gear during rescue push.");
                }
            }
        }

        /// <summary>
        /// Smoothly aligns a flipped rover's Up vector with planetary gravity Up while preserving horizontal forward yaw heading.
        /// Transforms all mechanical subgrids synchronously via relative matrix multiplication.
        /// </summary>
        private static void UprightConstruct(MyCubeGrid mainGrid, Vector3D planetUp)
        {
            if (mainGrid == null || mainGrid.MarkedForClose || mainGrid.Closed) return;
            MatrixD oldMain = mainGrid.WorldMatrix;
            Vector3D forward = oldMain.Forward;
            Vector3D horizontalForward = forward - (planetUp * Vector3D.Dot(forward, planetUp));
            if (horizontalForward.LengthSquared() < 0.01)
            {
                Vector3D right = oldMain.Right;
                Vector3D horizontalRight = right - (planetUp * Vector3D.Dot(right, planetUp));
                if (horizontalRight.LengthSquared() > 0.01)
                {
                    horizontalForward = Vector3D.Cross(planetUp, Vector3D.Normalize(horizontalRight));
                }
                else
                {
                    horizontalForward = Vector3D.CalculatePerpendicularVector(planetUp);
                }
            }
            else
            {
                horizontalForward = Vector3D.Normalize(horizontalForward);
            }

            MatrixD newMain = MatrixD.CreateWorld(oldMain.Translation, horizontalForward, planetUp);
            MatrixD delta = MatrixD.Invert(oldMain) * newMain;

            var groupMembers = new List<MyCubeGrid>();
            try
            {
                GridUtils.GetMechanicalGroupMembers(mainGrid, groupMembers);
                foreach (var member in groupMembers)
                {
                    if (member == null || member.MarkedForClose || member.Closed) continue;
                    MatrixD m = member.WorldMatrix * delta;
                    member.PositionComp.SetWorldMatrix(ref m);
                    if (member.Physics != null)
                    {
                        member.Physics.LinearVelocity = Vector3.Zero;
                        member.Physics.AngularVelocity = Vector3.Zero;
                        member.Physics.RigidBody?.Activate();
                    }
                }
            }
            finally
            {
                groupMembers.Clear();
            }
        }

        /// <summary>
        /// Returns true if the construct is actively clanging or suffering Havok solver chatter,
        /// exempting it from velocity limits during rescue requests.
        /// </summary>
        public static bool IsConstructClangingOrJittering(long constructId, ulong currentFrame)
        {
            if (constructId == 0) return false;
            return GetConstructClangRate(constructId, currentFrame) > 0;
        }

        /// <summary>
        /// Returns true if the grid has recorded recent collision or voxel contacts.
        /// </summary>
        public bool HasRecentContacts(long gridId)
        {
            if (_consecutiveVoxelContactFrames.TryGetValue(gridId, out int vc) && vc > 0) return true;
            if (_consecutiveContactFrames.TryGetValue(gridId, out int gc) && gc > 0) return true;
            return HadRecentVoxelContact(gridId);
        }

        private bool AllowOrScale(MyCubeGrid grid, ref float separatingVelocity, bool isMissile)
        {
            if (grid == null) return true;
            PhysicsOptimizerConfig config = _plugin?.Config;
            DefenseStatistics stats = _plugin?.DefenseStats;
            if (config == null) return true;

            ulong currentFrame = MySandboxGame.Static?.SimulationFrameCounter ?? 0;

            if (config.DeformationMultiplier <= 0.0f)
            {
                return BlockDeformation(grid, currentFrame, stats);
            }

            if (config.DeformationMultiplier < 1.0f)
            {
                separatingVelocity *= config.DeformationMultiplier;
            }

            _lastDeformationFrames[grid.EntityId] = currentFrame;

            stats?.IncrementAllowed(isMissile: isMissile);
            if (isMissile)
            {
                RecordIncident("🎯", $"PMW torpedo impact confirmed on '{grid.DisplayName}'.");
            }
            stats?.IncrementAllowed(isMissile: false);
            return true;
        }

        private static bool ShouldLog(ConcurrentDictionary<long, ulong> dict, long key, ulong currentFrame, ulong intervalFrames = 60)
        {
            if (currentFrame == 0) return true;
            if (dict.TryGetValue(key, out ulong lastFrame))
            {
                if (currentFrame >= lastFrame && (currentFrame - lastFrame) < intervalFrames)
                {
                    return false;
                }
            }
            dict[key] = currentFrame;
            return true;
        }

        private static void TrimDictionary(ConcurrentDictionary<long, ulong> dict, ulong currentFrame, ulong maxAge, ConcurrentDictionary<long, int> secondaryDict = null)
        {
            foreach (KeyValuePair<long, ulong> kvp in dict)
            {
                if (SimClockRules.IsOlderThan(kvp.Value, currentFrame, maxAge))
                {
                    if (dict.TryRemove(kvp.Key, out _) && secondaryDict != null)
                    {
                        secondaryDict.TryRemove(kvp.Key, out _);
                    }
                }
            }
        }

        /// <summary>
        /// Cold-path periodic cache sweep. Evicts expired missile engagements and frame trackers.
        /// </summary>
        public void SweepCaches(ulong tick, ulong simFrame)
        {
            if (simFrame != 0 && tick % 600 == 0)
            {
                TrimOldFrames(simFrame);
            }

            ProcessPendingVoxelArbDebugGps();
            UpdateStuckShips(simFrame);
            ProcessPushQueue();
        }

        private void ProcessPendingVoxelArbDebugGps()
        {
            if (_pendingVoxelArbDebugGps.IsEmpty) return;

            if (_plugin?.Config?.EnableVoxelNormalArbitratorDebugDraw != true)
            {
                _pendingVoxelArbDebugGps.Clear();
                return;
            }

            foreach (var kvp in _pendingVoxelArbDebugGps)
            {
                if (_pendingVoxelArbDebugGps.TryRemove(kvp.Key, out VoxelArbDebugMarker marker))
                {
                    AddCappedDebugGps(
                        $"VA {marker.GridName} OLD",
                        "voxel-arb debug: pre-invert force dir",
                        marker.OldForcePos,
                        Color.Orange);
                    AddCappedDebugGps(
                        $"VA {marker.GridName} NEW",
                        "voxel-arb debug: post-invert force dir",
                        marker.NewForcePos,
                        Color.Cyan);
                }
            }
        }

        private void ProcessPushQueue()
        {
            PhysicsOptimizerConfig config = _plugin?.Config;
            while (_pushQueue.TryDequeue(out PushApartAction action))
            {
                try
                {
                    if (!MyEntities.TryGetEntityById(action.GridId, out MyEntity entity) || entity is not MyCubeGrid grid)
                    {
                        continue;
                    }

                    if (grid.MarkedForClose || grid.Closed) continue;

                    // Held while concealed since queueing (rescues too): moving it would leave it hanging somewhere else
                    if (ConcealedHold.IsHeld(grid.EntityId) || ConcealedHold.IsHeld((GridUtils.GetMainGrid(grid) ?? grid).EntityId)) continue;

                    // Push-apart switched off (Grid Defender or its own switch) since queueing: drop it; player rescues still run.
                    // The master switch stops both: UpdateConfig empties the queue when it goes off.
                    if (!action.IsRescue && (config == null || !FeatureGates.PushApart(config.Enabled, config.EnableGridDefender, config.EnablePushApart))) continue;

                    // Re-check at execution: a construct may have joined a station since the push was queued
                    if (!PushApartRules.MayPushConstruct(GridUtils.HasStaticMember(grid), action.IsRescue)) continue;

                    if (action.ConvertToStatic)
                    {
                        _pushMechanicalGroupBuffer ??= new List<MyCubeGrid>();
                        _pushMechanicalGroupBuffer.Clear();
                        try
                        {
                            GridUtils.GetMechanicalGroupMembers(grid, _pushMechanicalGroupBuffer);
                            if (config?.LogPushApartStationConversion == true)
                            {
                                Log.Warn(LogSource, $"[PUSH-APART STATION] Executing station conversion for construct '{grid.DisplayName}' ({_pushMechanicalGroupBuffer.Count} members)...");
                            }
                            RecordIncident("⚓", $"Push-apart limit reached: converted '{grid.DisplayName}' to Static Station.");

                            foreach (MyCubeGrid member in _pushMechanicalGroupBuffer)
                            {
                                if (member == null || member.MarkedForClose || member.Closed) continue;

                                if (member.Physics != null)
                                {
                                    member.Physics.LinearVelocity = Vector3.Zero;
                                    member.Physics.AngularVelocity = Vector3.Zero;
                                    if (member.Physics.RigidBody != null)
                                    {
                                        member.Physics.RigidBody.LinearVelocity = Vector3.Zero;
                                        member.Physics.RigidBody.AngularVelocity = Vector3.Zero;
                                        member.Physics.RigidBody.Deactivate();
                                    }
                                }

                                var wm = member.WorldMatrix;
                                member.PositionComp?.SetWorldMatrix(ref wm, null, forceUpdate: true);

                                try
                                {
                                    member.ConvertToStatic();
                                }
                                catch
                                {
                                }

                                if (MyMultiplayer.Static != null)
                                {
                                    try
                                    {
                                        MyMultiplayer.RaiseEvent(member, (MyCubeGrid x) => x.ConvertToStatic);
                                    }
                                    catch
                                    {
                                    }
                                }

                                if (!member.IsStatic)
                                {
                                    member.Physics?.ConvertToStatic();
                                }

                                if (config?.LogPushApartStationConversion == true)
                                {
                                    if (member.IsStatic)
                                    {
                                        Log.Info(LogSource, $"[PUSH-APART STATION] Member '{member.DisplayName}' ({member.EntityId}) is now STATIC.");
                                    }
                                    else
                                    {
                                        Log.Warn(LogSource, $"[PUSH-APART STATION] Member '{member.DisplayName}' ({member.EntityId}) FAILED to convert to static!");
                                    }
                                }

                                _consecutiveContactFrames.TryRemove(member.EntityId, out _);
                                _lastContactFrameTracker.TryRemove(member.EntityId, out _);
                                _pushApartAttempts.TryRemove(member.EntityId, out _);
                                _lastEscapes.TryRemove(member.EntityId, out _);
                                _plugin?.AdaptiveCollision?.ResetGridQuality(member.EntityId);
                            }

                            ChatNotificationService.SendPushApartNotification(grid, 0, true, config, MySandboxGame.Static?.SimulationFrameCounter ?? 0, stuckIn: action.StuckIn);
                        }
                        finally
                        {
                            _pushMechanicalGroupBuffer.Clear();
                        }
                        continue;
                    }

                    if (config?.EnablePushApartDebugDraw == true)
                    {
                        DrawPushDebugGps(action, grid.DisplayName);
                    }

                    // Apply the same translation to the entire mechanical group (wheels are separate
                    // physics bodies - moving only the main grid leaves wheels buried and clanging)
                    _pushMechanicalGroupBuffer ??= new List<MyCubeGrid>();
                    _pushMechanicalGroupBuffer.Clear();
                    try
                    {
                        GridUtils.GetMechanicalGroupMembers(grid, _pushMechanicalGroupBuffer);

                        if (action.ConvertToDynamic)
                        {
                            foreach (MyCubeGrid member in _pushMechanicalGroupBuffer)
                            {
                                if (member == null || member.MarkedForClose || member.Closed) continue;
                                UnlockLandingGears(member);
                            }
                        }

                        foreach (MyCubeGrid member in _pushMechanicalGroupBuffer)
                        {
                            if (member == null || member.MarkedForClose || member.Closed) continue;

                            MatrixD matrix = member.WorldMatrix;
                            matrix.Translation += action.SeparationDir * action.Distance;
                            member.PositionComp.SetWorldMatrix(ref matrix);

                            if (action.ConvertToDynamic)
                            {
                                if (member.IsStatic)
                                {
                                    try
                                    {
                                        if (MyMultiplayer.Static != null)
                                        {
                                            MyMultiplayer.RaiseEvent(member, (MyCubeGrid x) => x.OnConvertToDynamic);
                                        }
                                        else
                                        {
                                            member.OnConvertToDynamic();
                                        }
                                    }
                                    catch
                                    {
                                        member.OnConvertToDynamic();
                                    }

                                    if (member.IsStatic)
                                    {
                                        member.Physics?.ConvertToDynamic(member.GridSizeEnum == MyCubeSize.Large, member.IsClientPredicted);
                                    }
                                }

                                MyFixedGrids.UnmarkGridRoot(member);
                                MyGridPhysicalHierarchy.Static?.UpdateRoot(member);
                            }

                            if (member.Physics != null)
                            {
                                // Wake the body first - velocity writes on a deactivated rigid body are lost
                                member.Physics.ForceActivate();
                                member.Physics.RigidBody?.Activate();
                                member.Physics.LinearVelocity = Vector3.Zero;
                                member.Physics.AngularVelocity = Vector3.Zero;
                                if (member.Physics.RigidBody != null)
                                {
                                    member.Physics.RigidBody.LinearVelocity = Vector3.Zero;
                                    member.Physics.RigidBody.AngularVelocity = Vector3.Zero;
                                }
                            }

                            if (action.ConvertToDynamic)
                            {
                                _plugin?.AdaptiveCollision?.ResetGridQuality(member.EntityId);
                                _plugin?.RigidBodySleep?.WakeGrid(member, "RescuePush");
                                _plugin?.WheelOptimizer?.WakeRover(member.EntityId, "RescuePush");
                                ResetGridAttempts(member.EntityId);
                            }

                            _consecutiveContactFrames[member.EntityId] = 0;
                        }

                        if (action.IsRescue)
                        {
                            if (action.IsAdminRescue)
                            {
                                PhysicsOptimizerPlugin.Instance?.DefenseStats?.IncrementAdminRescues();
                                RecordIncident("👑", $"Admin crosshairs-rescued '{grid.DisplayName}' +{action.Distance:F1}m out of voxels.");
                                RecordIncident("🛠️", $"Admin crosshairs-rescued '{grid.DisplayName}' +{action.Distance:F1}m out of voxels.");
                            }
                            else
                            {
                                PhysicsOptimizerPlugin.Instance?.DefenseStats?.IncrementPlayerRescues();
                                RecordIncident("🛟", $"Player self-rescue nudged '{grid.DisplayName}' +{action.Distance:F1}m out of voxels.");
                            }
                        }
                        else
                        {
                            RecordIncident("🚨", $"Push-Apart nudged '{grid.DisplayName}' +{action.Distance:F1}m {(action.VoxelPush ? "out of voxels" : "off " + action.StuckIn)}.");
                        }

                        PhysicsOptimizerPlugin.Instance?.DefenseStats?.IncrementGridsSeparated();
                        PhysicsOptimizerPlugin.Instance?.DefenseStats?.IncrementPushApartActionsExecuted();
                        ChatNotificationService.SendPushApartNotification(grid, action.Distance, false, config, MySandboxGame.Static?.SimulationFrameCounter ?? 0, action.IsRescue, action.StuckIn);
                    }
                    finally
                    {
                        _pushMechanicalGroupBuffer.Clear();
                    }
                }
                catch (Exception ex)
                {
                    Log.Error(ex, LogSource, "Error while applying queued push-apart action!");
                }
            }
        }

        // --- Capped Debug GPS Draws ---
        // Dispatched strictly on the game simulation thread to prevent collection concurrency issues.

        private const int MaxLiveDebugGpsMarkers = 10;
        private const int DebugGpsTtlSeconds = 10;

        private struct DebugGpsMarker
        {
            public string Name;
            public DateTime ExpiresUtc;
        }

        private static readonly object _debugGpsLock = new object();
        private static readonly List<DebugGpsMarker> _liveDebugGps = new List<DebugGpsMarker>();

        /// <summary>
        /// Capped debug GPS add visible to all players: at most MaxLiveDebugGpsMarkers live markers
        /// globally (10s TTL), and the previous same-name marker is deleted before re-adding so a
        /// repeatedly-inverting grid holds one marker instead of stacking duplicates.
        /// Must be called from the main game simulation thread.
        /// </summary>
        private static void AddCappedDebugGps(string name, string description, Vector3D pos, Color color)
        {
            try
            {
                DateTime now = DateTime.UtcNow;
                lock (_debugGpsLock)
                {
                    for (int i = _liveDebugGps.Count - 1; i >= 0; i--)
                    {
                        if (_liveDebugGps[i].ExpiresUtc <= now || _liveDebugGps[i].Name == name)
                            _liveDebugGps.RemoveAt(i);
                    }

                    if (_liveDebugGps.Count >= MaxLiveDebugGpsMarkers) return;
                    _liveDebugGps.Add(new DebugGpsMarker { Name = name, ExpiresUtc = now.AddSeconds(DebugGpsTtlSeconds) });
                }

                RemoveDebugGpsForAll(name);
                MyVisualScriptLogicProvider.AddGPSForAll(name, description, pos, color, DebugGpsTtlSeconds);
            }
            catch (Exception ex)
            {
                Log.Warn(LogSource, $"[Debug GPS] Failed adding GPS marker '{name}': {ex.Message}");
            }
        }

        /// <summary>
        /// Bright GPS marker pair at the push origin/end so admins can watch pushes live in the HUD.
        /// One pair per grid via the shared cap: the previous pair is deleted before re-adding, so a
        /// repeatedly-pushed grid holds exactly two markers instead of flooding the GPS list.
        /// </summary>
        private static void DrawPushDebugGps(PushApartAction action, string gridName)
        {
            Color color = action.VoxelPush ? Color.Magenta : Color.Yellow;
            AddCappedDebugGps($"PD {gridName} START", $"push-apart debug: [{(action.VoxelPush ? "VOXEL" : "GRID")}] push origin", action.StartPos, color);
            AddCappedDebugGps($"PD {gridName} END (5m)", $"push-apart debug: pushed {action.Distance:F1}m along vector", action.StartPos + action.SeparationDir * 5.0, color);
        }

        private static void RemoveDebugGpsForAll(string name)
        {
            try
            {
                ICollection<MyPlayer> players = Sandbox.Game.World.MySession.Static?.Players?.GetOnlinePlayers();
                if (players == null) return;

                foreach (MyPlayer player in players)
                {
                    if (player?.Identity == null) continue;
                    IMyGps gps = Sandbox.Game.World.MySession.Static.Gpss?.GetGpsByName(player.Identity.IdentityId, name);
                    if (gps != null)
                    {
                        Sandbox.Game.World.MySession.Static.Gpss.SendDeleteGpsRequest(player.Identity.IdentityId, gps.Hash);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn(LogSource, $"[Debug GPS] Failed removing previous GPS marker '{name}': {ex.Message}");
            }
        }

        private static void ClearAllDebugGps()
        {
            try
            {
                lock (_debugGpsLock)
                {
                    for (int i = 0; i < _liveDebugGps.Count; i++)
                    {
                        RemoveDebugGpsForAll(_liveDebugGps[i].Name);
                    }
                    _liveDebugGps.Clear();
                }
            }
            catch (Exception ex)
            {
                Log.Warn(LogSource, $"[Debug GPS] Error clearing all debug GPS markers: {ex.Message}");
            }
        }


        private void TrimOldFrames(ulong currentFrame)
        {
            try
            {
                foreach (var kvp in _ceilingCache)
                {
                    if (!PushApartRules.CeilingCacheValid(kvp.Value.Frame, currentFrame)) _ceilingCache.TryRemove(kvp.Key, out _);
                }

                foreach (KeyValuePair<long, MissileEngagement> kvp in _activeMissiles)
                {
                    if (SimClockRules.IsOlderThan(kvp.Value.ExpireFrame, currentFrame, 300))
                    {
                        if (_activeMissiles.TryRemove(kvp.Key, out _) && MyEntities.TryGetEntityById(kvp.Key, out MyEntity ent) && ent is MyCubeGrid g)
                        {
                            g.OnClose -= OnTrackedGridClosed;
                            g.OnGridSplit -= OnTrackedGridSplit;
                        }
                    }
                }

                TrimDictionary(_lastContactFrameTracker, currentFrame, 600, _consecutiveContactFrames);
                TrimDictionary(_lastVoxelContactFrameTracker, currentFrame, 600, _consecutiveVoxelContactFrames);
                TrimDictionary(_lastDeformationFrames, currentFrame, 600);
                TrimDictionary(_lastVoxelContactFrames, currentFrame, 1800);
                TrimDictionary(_lastOwnVoxelContactFrames, currentFrame, 1800);
                TrimDictionary(_lastDeepVoxelContactFrames, currentFrame, 600);
                TrimDictionary(_lastOwnDeepVoxelContactFrames, currentFrame, 600);
                TrimDictionary(_lastMovingVoxelContactFrames, currentFrame, 600);
                TrimDictionary(_lastOwnMovingVoxelContactFrames, currentFrame, 600);
                TrimDictionary(_lastPushApartGiveUpLogFrames, currentFrame, 1200);
                TrimDictionary(_lastPushApartGateLogFrames, currentFrame, 1200);

                // Only refund attempt budget and evict contact caches when grid has had no voxel contact for double the contact threshold
                ulong resetFrames = (ulong)Math.Max(10, (_plugin?.Config?.PushApartThreshold ?? 25) * 2);
                foreach (var trackedId in _pushApartAttempts.Keys)
                {
                    if (!HadVoxelContactWithin(trackedId, resetFrames)) _pushApartAttempts.TryRemove(trackedId, out _);
                }
                foreach (var trackedId in _lastEscapes.Keys)
                {
                    if (!HadVoxelContactWithin(trackedId, resetFrames)) _lastEscapes.TryRemove(trackedId, out _);
                }
                ulong standDownFrames = PushApartRules.StandDownReleaseFrames(_plugin?.Config?.PushApartThreshold ?? 25);
                foreach (var kvp in _pushApartStoodDown)
                {
                    if (SimClockRules.IsOlderThan(kvp.Value, currentFrame, standDownFrames)) _pushApartStoodDown.TryRemove(kvp.Key, out _);
                }
                foreach (var trackedId in _contactStartPositions.Keys)
                {
                    if (!HadRecentVoxelContact(trackedId)) _contactStartPositions.TryRemove(trackedId, out _);
                }
                foreach (var trackedId in _voxelContactStartPositions.Keys)
                {
                    if (!HadRecentVoxelContact(trackedId)) _voxelContactStartPositions.TryRemove(trackedId, out _);
                }
                foreach (var trackedId in _lastVoxelContactNormals.Keys)
                {
                    if (!HadVoxelContactWithin(trackedId, resetFrames)) _lastVoxelContactNormals.TryRemove(trackedId, out _);
                }
                foreach (var trackedId in _lastImpactPositions.Keys)
                {
                    if (!HadVoxelContactWithin(trackedId, resetFrames)) _lastImpactPositions.TryRemove(trackedId, out _);
                }
                foreach (var trackedId in _voxelPenetrationSamples.Keys)
                {
                    if (!HadVoxelContactWithin(trackedId, resetFrames))
                    {
                        _voxelPenetrationSamples.TryRemove(trackedId, out _);
                    }
                }
                foreach (var trackedId in _macroTerrainCache.Keys)
                {
                    if (!HadVoxelContactWithin(trackedId, resetFrames)) _macroTerrainCache.TryRemove(trackedId, out _);
                }
                TrimDictionary(_lastRammingLogFrames, currentFrame, 600);
                TrimDictionary(_lastVoxelLogFrames, currentFrame, 600);
                TrimDictionary(_lastStationLogFrames, currentFrame, 600);
                TrimDictionary(_lastSubgridLogFrames, currentFrame, 600);
                TrimDictionary(_lastExtremeSpeedLogFrames, currentFrame, 600);
                TrimDictionary(_lastVoxelArbitratorLogFrames, currentFrame, 600);

                // Decay per-second clang rates, but retain offender history indefinitely until server restart
                foreach (var kvp in _constructClangRecords)
                {
                    ConstructClangRecord rec = kvp.Value;
                    if (rec == null) continue;
                    if (currentFrame > 0 && rec.LastClangFrame > 0 && currentFrame > rec.LastClangFrame + 60)
                    {
                        rec.CurrentSecondClangs = 0;
                        rec.PreviousSecondClangs = 0;
                    }
                }

                while (_constructClangRecords.Count > MaxWallOfClangCapacity)
                {
                    PruneOldestClangRecord();
                }
            }
            catch (Exception ex)
            {
                Log.Warn(ex, LogSource, "Error while trimming expired frame tracking collections.");
            }
        }

        // =========================================================================
        // DISSOLVED PATCHES & ENGINE HOOKS
        // =========================================================================

        public static void RegisterPatches(PatchContext ctx)
        {
            // 1. MyGridPhysics: PerformDeformation & ContactPointCallback
            try
            {
                MethodInfo targetMethod = typeof(MyGridPhysics).GetMethod("PerformDeformation", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (targetMethod != null)
                {
                    MethodInfo prefixMethod = typeof(GridDefender).GetMethod(nameof(Prefix_PerformDeformation), BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                    ctx.GetPattern(targetMethod).Prefixes.Add(prefixMethod);
                    PatchConflictAudit.RegisterTarget(targetMethod);
                    Log.Info(LogSource, "Registered MyGridPhysics.PerformDeformation hook.");
                }

                MethodInfo contactMethod = typeof(MyGridPhysics).GetMethod("RigidBody_ContactPointCallbackImpl", BindingFlags.Instance | BindingFlags.NonPublic);
                if (contactMethod != null)
                {
                    MethodInfo contactPrefix = typeof(GridDefender).GetMethod(nameof(Prefix_RigidBody_ContactPointCallbackImpl), BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                    ctx.GetPattern(contactMethod).Prefixes.Add(contactPrefix);
                    PatchConflictAudit.RegisterTarget(contactMethod);
                    Log.Info(LogSource, "Registered MyGridPhysics.RigidBody_ContactPointCallbackImpl hook.");
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, LogSource, "Failed to patch MyGridPhysics methods!");
            }

            // 2. MyExplosion: Voxel Cutouts
            try
            {
                Type explosionType = typeof(MyExplosions).Assembly.GetType("Sandbox.Game.MyExplosion");
                if (explosionType != null)
                {
                    MethodInfo applyVoxelMethod = explosionType.GetMethod("ApplyExplosionOnVoxel", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                    if (applyVoxelMethod != null)
                    {
                        MethodInfo prefixApply = typeof(GridDefender).GetMethod(nameof(PrefixApplyExplosionOnVoxel), BindingFlags.Static | BindingFlags.NonPublic);
                        ctx.GetPattern(applyVoxelMethod).Prefixes.Add(prefixApply);
                        PatchConflictAudit.RegisterTarget(applyVoxelMethod);
                    }

                    MethodInfo cutOutMethod = explosionType.GetMethod("CutOutVoxelMap", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                    if (cutOutMethod != null)
                    {
                        MethodInfo prefixCutOut = typeof(GridDefender).GetMethod(nameof(PrefixCutOutVoxelMap), BindingFlags.Static | BindingFlags.NonPublic);
                        ctx.GetPattern(cutOutMethod).Prefixes.Add(prefixCutOut);
                        PatchConflictAudit.RegisterTarget(cutOutMethod);
                    }
                    Log.Info(LogSource, "Registered MyExplosion voxel cutout hooks.");
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, LogSource, "Failed to patch MyExplosion voxel cutouts!");
            }

            // 3. Layered Armor Occlusion via MyDamageSystem
            try
            {
                MethodInfo initMethod = typeof(MyDamageSystem).GetMethod("LoadData", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                              ?? typeof(MyDamageSystem).GetMethod("Init", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

                if (initMethod != null)
                {
                    MethodInfo initPostfix = typeof(GridDefender).GetMethod(nameof(DamageSystemInitPostfix), BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                    ctx.GetPattern(initMethod).Suffixes.Add(initPostfix);
                    PatchConflictAudit.RegisterTarget(initMethod);
                    Log.Info(LogSource, "Registered MyDamageSystem hook for Layered Armor Occlusion.");
                }
                else if (MyDamageSystem.Static != null)
                {
                    FieldInfo beforeField = typeof(MyDamageSystem).GetField("m_beforeDamageHandlers", BindingFlags.Instance | BindingFlags.NonPublic);
                    var handlers = beforeField?.GetValue(MyDamageSystem.Static) as List<Tuple<int, BeforeDamageApplied>>;
                    if (handlers == null || !handlers.Exists(t => t.Item2 == OnBeforeDamageApplied))
                    {
                        MyDamageSystem.Static.RegisterBeforeDamageHandler(100, OnBeforeDamageApplied);
                        _damageHandlerRegistered = true;
                        Log.Info(LogSource, "Registered Layered Armor Occlusion damage handler directly.");
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, LogSource, "Failed to patch MyDamageSystem for Layered Armor Occlusion!");
            }
        }

        // --- MyGridPhysics Patches ---
        //
        // NOTE: Keen Software House engine quirk & internal preconditions for PerformDeformation:
        // PerformDeformation is NOT called on every collision. It is exclusively invoked by
        // MyGridPhysics.BreakAtPoint (Havok BreakPartsHandler callback) under the following strict conditions:
        // 1. Havok Break-Off Threshold: Contact force must exceed the rigid body / shape break-off limit.
        // 2. Safezones: MySessionComponentSafeZones.IsActionAllowedFullyInside must allow damage.
        // 3. Collision Momentum Threshold: (separatingVelocity * Math.Min(massA, massB)) > 21,000.
        //    - If momentum <= 21,000, BreakAtPoint returns false immediately and NEVER invokes PerformDeformation.
        //    - Example: A 10,000 kg grid must have separating velocity > 2.1 m/s to qualify. Low-speed wedged or
        //      vibrating grids (< 2.1 m/s) never reach this threshold.
        // 4. AABB Containment: Contact point must lie within the grid's WorldAABB inflated by 0.1m.
        // Therefore, systems requiring per-frame continuous contact detection (anti-clang oscillation arrest,
        // stuck-grid push-apart, resting detection) MUST NOT rely on PerformDeformation; they must be driven
        // from RigidBody_ContactPointCallbackImpl. High-energy kinetic impact features can use this 21,000 gate.
        // Ships stuck in each other are the exception: that rule acts on the clang count itself, which is made here.

        public static bool Prefix_PerformDeformation(MyGridPhysics __instance, MyEntity otherEntity, ref float separatingVelocity)
        {
            PhysicsOptimizerPlugin plugin = PhysicsOptimizerPlugin.Instance;
            if (plugin?.GridDefender == null) return true;

            return plugin.GridDefender.ShouldAllowDeformation(__instance, otherEntity, ref separatingVelocity);
        }

        public static bool Prefix_RigidBody_ContactPointCallbackImpl(MyGridPhysics __instance, ref HkContactPointEvent value)
        {
            // Server Costs reports this plugin's own share of the contact work
            if (!PhysicsHooks.Measuring) return DefendContact(__instance, ref value);
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            bool result = DefendContact(__instance, ref value);
            PhysicsHooks.AddDefenderTime(System.Diagnostics.Stopwatch.GetTimestamp() - start);
            return result;
        }

        private static bool DefendContact(MyGridPhysics __instance, ref HkContactPointEvent value)
        {
            try
            {
                PhysicsOptimizerPlugin.Instance?.DefenseStats?.IncrementContactCallbacks();

                PhysicsOptimizerConfig config = PhysicsOptimizerPlugin.Instance?.Config;

                // Contact context feeds Layered Armor Occlusion and Push-Apart only; skip the per-contact
                // dictionary write when both are disabled.
                if (config != null && config.Enabled && config.EnableGridDefender &&
                    (config.EnableLayeredArmorOcclusion || config.EnablePushApart) &&
                    __instance.Entity is MyCubeGrid gridLocal)
                {
                    UpdateCollisionContext(gridLocal.EntityId, __instance.ClusterToWorld(value.ContactPoint.Position));
                }

                // Master switch off: nothing below runs (GVK-Settings#916)
                if (config == null || !config.Enabled)
                    return true;

                bool arbitratorEnabled = FeatureGates.TerrainContactFix(config.Enabled, config.EnableGridDefender, config.EnableVoxelNormalArbitrator);
                bool pushApartEnabled = FeatureGates.PushApart(config.Enabled, config.EnableGridDefender, config.EnablePushApart);

                if (__instance.Entity is not MyCubeGrid grid || grid.MarkedForClose || grid.Closed)
                    return true;

                MyPhysicsBody rb = value.GetPhysicsBody(0);
                MyPhysicsBody otherRb = value.GetPhysicsBody(1);
                if (rb == null || otherRb == null) return true;

                bool isVoxel = false;
                IMyEntity otherEnt = PushApartRules.OtherBody<IMyEntity>(grid, rb.Entity, otherRb.Entity);
                if (otherEnt is MyVoxelBase)
                {
                    isVoxel = true;
                }
                else
                {
                    IMyEntity selfEnt = rb.Entity;
                    if (selfEnt is MyVoxelBase)
                    {
                        isVoxel = true;
                    }
                }

                if (isVoxel)
                {
                    // Wheel subgrids: stamp both wheel and base grid so sleep guards can
                    // still rescue wheel-only wedges, while anti-clang/push-apart skip driving false positives.
                    ulong currentFrame = MySandboxGame.Static?.SimulationFrameCounter ?? 0;
                    bool isWheel = IsWheelSubgrid(grid, out long wheelBaseId) && wheelBaseId > 0L;
                    if (currentFrame > 0)
                    {
                        _lastVoxelContactFrames[grid.EntityId] = currentFrame;
                        if (isWheel)
                        {
                            _lastVoxelContactFrames[wheelBaseId] = currentFrame;
                        }
                        else
                        {
                            _lastOwnVoxelContactFrames[grid.EntityId] = currentFrame;
                        }
                    }

                    // Havok contact normal points from Body B (index 1) to Body A (index 0).
                    // Separating force on Body A is along +Normal; separating force on Body B is along -Normal.
                    bool gridIsBodyA = rb.Entity == grid;
                    Vector3 gridForceDir = gridIsBodyA ? value.ContactPoint.Normal : -value.ContactPoint.Normal;
                    Vector3 rawForceDir = gridForceDir;

                    // Read Havok's true signed distance directly from NormalAndDistance.W (byte 28).
                    // NOTE: HkContactPoint.Distance property in HavokWrapper.dll has a layout bug with [FieldOffset(20)]
                    // which aliases Normal.Y instead of Distance. Reading NormalAndDistance.W gets the true Havok distance.
                    float havokDist = value.ContactPoint.NormalAndDistance.W;

                    if (currentFrame > 0 && config.EnableQuietTerrainSleep && config.EnablePhysicsOptimizations && config.EnableRigidBodySleep)
                    {
                        StampHardContact(grid.EntityId, isWheel ? wheelBaseId : 0L, havokDist, ref value, config, currentFrame);
                    }

                    // Push-apart escape direction source: record the true force direction and impact position
                    // Suspension wheel subgrids are excluded so tire ground-reaction forces never overwrite chassis normals
                    // The escape normal is the deepest contact's, not the last one Havok delivered: a hull resting on the floor
                    // while wedged into a wall escapes away from the wall (GVK-Settings#916)
                    bool deepestContact = false;
                    if (!isWheel)
                    {
                        Vector3D contactWorldPos = __instance.ClusterToWorld(value.ContactPoint.Position);
                        _lastImpactPositions[grid.EntityId] = contactWorldPos;
                        deepestContact = RecordContactPenetration(grid.EntityId, havokDist, currentFrame);
                        if (deepestContact) _lastVoxelContactNormals[grid.EntityId] = gridForceDir;
                    }

                    // Voxel Normal Arbitrator: inspects all colliding grids (including wheels) in gravity to prevent "Voxel-Vice"
                    // terrain trapping. Reverses downward/inward collision forces on the grid and redirects Havok's native
                    // contact normal outward along the macroscopic voxel surface face normal.
                    // For non-wheel grids, friction is zeroed to prevent chassis snagging; wheel subgrids preserve full tire friction
                    // so driveability, steering, and traction are maintained without artificial velocity kicks.
                    if (arbitratorEnabled)
                    {
                        Vector3 gravity = __instance.Gravity;
                        if (gravity.LengthSquared() > 0.01f)
                        {
                            Vector3 upVector = -Vector3.Normalize((Vector3)gravity);
                            Vector3D contactPos = __instance.ClusterToWorld(value.ContactPoint.Position);
                            // Contacts arrive from a planet's collision pieces: their root planet is free, the pruning lookup is not
                            MyPlanet planet = PlanetOf(otherEnt as MyVoxelBase) ?? PlanetOf(rb.Entity as MyVoxelBase) ?? MyGamePruningStructure.GetClosestPlanet(contactPos);

                            Vector3 newGridForceDir;
                            Vector3D surfaceNormal;
                            double centerAltDiff = 0.0;
                            bool isSubmerged = false;
                            TerrainBurial burial = TerrainBurial.AboveSurface;

                            if (planet != null)
                            {
                                // Per-frame quadtree terrain sampling cache: computes macroscopic surface normal and
                                // submersion status at most once per frame per colliding grid, eliminating repeated
                                // heightmap lookups across multiple contact points.
                                if (!_macroTerrainCache.TryGetValue(grid.EntityId, out MacroTerrainCacheEntry terrainCache) || terrainCache.Frame != currentFrame)
                                {
                                    Vector3D gridCenter = grid.PositionComp.WorldVolume.Center;
                                    double sampleRadius = Math.Max(grid.PositionComp.WorldVolume.Radius, 3.0);
                                    surfaceNormal = SampleMacroTerrainNormal(planet, gridCenter, (Vector3D)upVector, sampleRadius, out Vector3D surfaceCenter);
                                    Vector3D planetCore = planet.PositionComp.WorldVolume.Center;
                                    double centerDist = (gridCenter - planetCore).Length();
                                    double surfaceDist = (surfaceCenter - planetCore).Length();
                                    centerAltDiff = centerDist - surfaceDist;
                                    // Sunk only if the centre is in undug rock: under the heightmap in a tunnel or pit is open air (GVK-Settings#916)
                                    burial = GetTerrainBurial(grid, planet, currentFrame, out _, out _);
                                    isSubmerged = centerAltDiff < -0.3 && PushApartRules.IsSubmergedForContactFix(burial);

                                    terrainCache = new MacroTerrainCacheEntry
                                    {
                                        Frame = currentFrame,
                                        SurfaceNormal = surfaceNormal,
                                        SurfaceCenter = surfaceCenter,
                                        CenterAltDiff = centerAltDiff,
                                        IsSubmerged = isSubmerged,
                                        Burial = burial
                                    };
                                    _macroTerrainCache[grid.EntityId] = terrainCache;
                                }
                                else
                                {
                                    surfaceNormal = terrainCache.SurfaceNormal;
                                    centerAltDiff = terrainCache.CenterAltDiff;
                                    isSubmerged = terrainCache.IsSubmerged;
                                    burial = terrainCache.Burial;
                                }

                                newGridForceDir = (Vector3)surfaceNormal;
                            }
                            else
                            {
                                surfaceNormal = (Vector3D)upVector;
                                newGridForceDir = -gridForceDir;
                            }

                            float upDot = Vector3.Dot(gridForceDir, upVector);
                            float surfaceDot = Vector3.Dot(gridForceDir, (Vector3)surfaceNormal);

                            // Trigger conditions:
                            // 1. Contact is in active contact / penetration (havokDist < 0.05m).
                            // 2. Separating force points inward into the terrain face (surfaceDot < -0.1f) OR downward into the planet (upDot < -0.2f).
                            // 3. Submerged trapping: If the grid is submerged in a steep hill/planet, any contact that does not actively push outward
                            //    towards open air (surfaceDot < 0.2f) is clamping/wedging the grid into the terrain and must be redirected.
                            bool shouldArbitrate = havokDist < 0.05f && (surfaceDot < -0.1f || upDot < -0.2f || (isSubmerged && surfaceDot < 0.2f));

                            if (shouldArbitrate)
                            {
                                // Contact positions arrive in Havok cluster space (origin-offset world); vanilla converts
                                // every consumer via ClusterToWorld - raw values are shifted by the cluster world anchor.
                                // Where there is no ceiling, a gravity-downward normal can only be a Keen compression artifact
                                // pointing into the planet core, so invert it directly.
                                MyVoxelBase voxelEnt = otherEnt as MyVoxelBase ?? rb.Entity as MyVoxelBase;
                                // Ceiling check, in dug ground only (a region dug this session, or a contact more than a metre under
                                // the original surface, dug in any session): read the voxel 1 m above the contact point; rock there is a
                                // cave or tunnel ceiling. Untouched hillsides skip it, as on master (GVK-Settings#916).
                                // Cached per grid and 1 m cell for half a second: a ship scraping a tunnel ceiling arbitrates every
                                // contact point every frame, and each voxel read waits on the storage lock that mining holds while
                                // it writes (GVK-Settings#916)
                                var ceilingKey = (grid.EntityId, Vector3I.Floor(contactPos));
                                bool hitAir;
                                if (currentFrame > 0 && _ceilingCache.TryGetValue(ceilingKey, out CeilingCacheEntry ceilingHit) &&
                                    PushApartRules.CeilingCacheValid(ceilingHit.Frame, currentFrame))
                                {
                                    hitAir = ceilingHit.HitAir;
                                }
                                else
                                {
                                    bool checksCeiling = false;
                                    if (voxelEnt != null)
                                    {
                                        MyVoxelBase rootVoxel = voxelEnt.RootVoxel ?? voxelEnt;
                                        bool dugThisSession = IsVoxelRegionModified(voxelEnt, contactPos) ||
                                            (rootVoxel != voxelEnt && IsVoxelRegionModified(rootVoxel, contactPos));
                                        double contactAltDiff = 0.0;
                                        if (!dugThisSession && planet != null)
                                        {
                                            Vector3D core = planet.PositionComp.WorldVolume.Center;
                                            Vector3D contactSurface = planet.GetClosestSurfacePointGlobal(ref contactPos);
                                            contactAltDiff = (contactPos - core).Length() - (contactSurface - core).Length();
                                        }
                                        checksCeiling = PushApartRules.ContactFixChecksCeiling(dugThisSession, contactAltDiff);
                                    }
                                    bool rockAbove = false;
                                    if (checksCeiling)
                                    {
                                        rockAbove = IsPointInRock(voxelEnt, contactPos + (Vector3D)upVector * CeilingProbeMeters);
                                        PhysicsOptimizerPlugin.Instance?.DefenseStats?.IncrementVoxelArbitratorRaycasts();
                                    }
                                    hitAir = PushApartRules.ContactFixMayRedirect(checksCeiling, rockAbove);
                                    if (currentFrame > 0) _ceilingCache[ceilingKey] = new CeilingCacheEntry { Frame = currentFrame, HitAir = hitAir };
                                }

                                if (hitAir)
                                {
                                    Vector3 oldGridForceDir = gridForceDir;

                                    // Mutate Havok contact normal directly without calling cp.Flip().
                                    // Calling Flip() inverts both Normal and signed Distance in native hkContactPoint;
                                    // when Distance < 0 (penetration), Flip() makes Distance > 0, which tricks Havok's solver
                                    // into treating the bodies as separated and blinds Push-Apart into thinking penetration is 0m.
                                    // To make separating force on grid equal +newGridForceDir:
                                    // Body A separating force is +Normal -> cp.Normal = newGridForceDir.
                                    // Body B separating force is -Normal -> cp.Normal = -newGridForceDir.
                                    var cp = value.ContactPoint;
                                    cp.Normal = gridIsBodyA ? newGridForceDir : -newGridForceDir;

                                    gridForceDir = newGridForceDir;
                                    if (deepestContact) _lastVoxelContactNormals[grid.EntityId] = newGridForceDir;

                                    // Calculate local contact penetration (havokDist < 0 means penetrating into voxel geometry)
                                    float pen = havokDist < 0f ? -havokDist : 0f;
                                    float localBias = 0f;

                                    if (isWheel)
                                    {
                                        // Wheel subgrids: deadzone for normal tire compression (< 5cm); rescue only severe wedges
                                        if (pen > 0.05f)
                                        {
                                            localBias = Math.Min(0.5f, (pen - 0.05f) * 10f);
                                        }
                                    }
                                    else
                                    {
                                        // Chassis hull: proportional Baumgarte contact bias to resolve resting penetration chatter
                                        if (pen > 0.005f)
                                        {
                                            localBias = Math.Min(0.8f, pen * 10f);
                                        }
                                    }

                                    // Reflect inward velocity in Havok's active solver buffer and apply local contact bias
                                    int bodyIndex = gridIsBodyA ? 0 : 1;
                                    value.AccessVelocities(bodyIndex);
                                    HkRigidBody rigidBody = __instance.RigidBody;
                                    if (rigidBody != null)
                                    {
                                        float velNormal = Vector3.Dot((Vector3)rigidBody.LinearVelocity, newGridForceDir);
                                        if (velNormal < 0f)
                                        {
                                            // velNormal < 0 means the body is penetrating inward against the outward surface normal.
                                            // Reflecting the normal component: -(1 + e) * velNormal cancels inward velocity and adds an outward bounce.
                                            float restitution = isSubmerged ? 0.5f : 0.2f;
                                            rigidBody.LinearVelocity -= newGridForceDir * ((1f + restitution) * velNormal);
                                            velNormal = Vector3.Dot((Vector3)rigidBody.LinearVelocity, newGridForceDir);
                                        }

                                        // Local contact bias: enforce small separation velocity proportional to contact penetration
                                        if (localBias > 0f && velNormal < localBias)
                                        {
                                            rigidBody.LinearVelocity += newGridForceDir * (localBias - velNormal);
                                        }
                                    }
                                    value.UpdateVelocities(bodyIndex);

                                    if (isWheel && isSubmerged && IsWheelSubgrid(grid, out long baseGridId) && baseGridId > 0L)
                                    {
                                        if (MyEntities.TryGetEntityById(baseGridId, out MyEntity baseEnt) && baseEnt is MyCubeGrid baseGrid && baseGrid.Physics?.RigidBody != null)
                                        {
                                            HkRigidBody baseRb = baseGrid.Physics.RigidBody;
                                            float baseVelNormal = Vector3.Dot((Vector3)baseRb.LinearVelocity, newGridForceDir);
                                            if (baseVelNormal < 0f)
                                            {
                                                float restitution = 0.5f;
                                                baseRb.LinearVelocity -= newGridForceDir * ((1f + restitution) * baseVelNormal);
                                            }
                                        }
                                    }

                                    // Only zero friction on non-wheel grids (chassis/armor) to prevent friction-snagging against voxels.
                                    // Wheel subgrids strictly retain tire friction so driving, steering, and traction are preserved.
                                    if (!isWheel)
                                    {
                                        var props = value.ContactProperties;
                                        props.Friction = 0f;
                                    }

                                    PhysicsOptimizerPlugin.Instance?.DefenseStats?.IncrementVoxelNormalsInverted();

                                    if ((config.LogVoxelNormals || config.EnableDebugLogging) && ShouldLog(_lastVoxelArbitratorLogFrames, grid.EntityId, currentFrame, 30))
                                    {
                                        float slopeDot = Vector3.Dot(newGridForceDir, upVector);
                                        string subStr = isSubmerged ? " (Submerged)" : "";
                                        Log.Info(LogSource, string.Format(CultureInfo.InvariantCulture,
                                            "[Voxel Arbitrator] '{0}' [{1}] | Depth: {2:F2}m{3} | Pen: {4:F3}m | HavokDot: {5:F2} (SurfDot: {6:F2}) | SurfaceNormal: {7:F2}, {8:F2}, {9:F2} (SlopeDot: {10:F2})",
                                            grid.DisplayName, (isWheel ? "WHEEL" : "HULL"), centerAltDiff, subStr, pen, upDot, surfaceDot, newGridForceDir.X, newGridForceDir.Y, newGridForceDir.Z, slopeDot));
                                    }

                                    if (config.EnableVoxelNormalArbitratorDebugDraw && grid.PositionComp != null)
                                    {
                                        Vector3D startPos = contactPos;
                                        _pendingVoxelArbDebugGps[grid.EntityId] = new VoxelArbDebugMarker
                                        {
                                            GridName = grid.DisplayName,
                                            OldForcePos = startPos + (Vector3D)oldGridForceDir * 0.5,
                                            NewForcePos = startPos + (Vector3D)newGridForceDir * 5.0
                                        };
                                    }
                                }
                            }
                        }
                    }

                    if (currentFrame > 0 && pushApartEnabled && !grid.IsStatic)
                    {
                        MyVoxelBase voxel = (otherRb.Entity as MyVoxelBase) ?? (rb.Entity as MyVoxelBase);
                        if (voxel != null)
                        {
                            // Pass raw un-inverted contact normal and real Havok distance so push-apart recognizes embedding accurately
                            PhysicsOptimizerPlugin.Instance?.GridDefender?.RecordVoxelContactFrame(grid, voxel, config, havokDist, rawForceDir);
                        }
                    }
                }
                else if (otherEnt is MyCubeGrid otherGrid && !(otherGrid.IsStatic && grid.IsStatic))
                {
                    ulong currentFrame = MySandboxGame.Static?.SimulationFrameCounter ?? 0;
                    if (currentFrame > 0 && pushApartEnabled)
                    {
                        if (!otherGrid.IsStatic && !grid.IsStatic) PhysicsOptimizerPlugin.Instance?.GridDefender?.RecordGridContactFrame(grid);
                        PhysicsOptimizerPlugin.Instance?.GridDefender?.CountPressedContact(grid, otherGrid, ref value, currentFrame);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, LogSource, "Unexpected error in Prefix_RigidBody_ContactPointCallbackImpl");
            }

            return true;
        }

        // --- MyExplosion Patches ---

        private static bool PrefixApplyExplosionOnVoxel()
        {
            PhysicsOptimizerConfig config = PhysicsOptimizerPlugin.Instance?.Config;
            if (config != null && FeatureGates.CutoutSuppression(config.Enabled, config.SuppressAllVoxelExplosionDamage))
            {
                PhysicsOptimizerPlugin.Instance?.DefenseStats?.IncrementVoxelCutoutsPrevented();
                return false;
            }
            return true;
        }

        private static bool PrefixCutOutVoxelMap()
        {
            PhysicsOptimizerConfig config = PhysicsOptimizerPlugin.Instance?.Config;
            if (config != null && FeatureGates.CutoutSuppression(config.Enabled, config.SuppressAllVoxelExplosionDamage))
            {
                PhysicsOptimizerPlugin.Instance?.DefenseStats?.IncrementVoxelCutoutsPrevented();
                return false;
            }
            return true;
        }

        // --- Layered Armor Occlusion Patches ---

        public static void DamageSystemInitPostfix(MyDamageSystem __instance)
        {
            if (__instance != null)
            {
                FieldInfo beforeField = typeof(MyDamageSystem).GetField("m_beforeDamageHandlers", BindingFlags.Instance | BindingFlags.NonPublic);
                var handlers = beforeField?.GetValue(__instance) as List<Tuple<int, BeforeDamageApplied>>;
                if (handlers != null && handlers.Exists(t => t.Item2 == OnBeforeDamageApplied))
                {
                    return;
                }

                __instance.RegisterBeforeDamageHandler(100, OnBeforeDamageApplied);
                _damageHandlerRegistered = true;
                Log.Info(LogSource, "Registered Layered Armor Occlusion damage handler via Postfix.");
            }
        }

        public static void OnBeforeDamageApplied(object target, ref MyDamageInformation info)
        {
            if (info.Amount <= 0f || info.Type != MyDamageType.Deformation) return;

            PhysicsOptimizerConfig config = PhysicsOptimizerPlugin.Instance?.Config;
            if (config == null || !FeatureGates.ArmorShielding(config.Enabled, config.EnableGridDefender, config.EnableLayeredArmorOcclusion)) return;

            if (target is MySlimBlock slimBlock && slimBlock.CubeGrid != null)
            {
                MyCubeGrid grid = slimBlock.CubeGrid;

                // Note: Occlusion relies on the most recent contact point recorded in _lastImpactPositions.
                // In simultaneous multi-point impacts from opposing directions, the single recorded position
                // may attribute occlusion to the latest contact point. This design is optimized for rover
                // collisions and frontal impacts without per-contact memory allocations.
                if (!_lastImpactPositions.TryGetValue(grid.EntityId, out Vector3D globalHitPos))
                {
                    return; // Can't determine direction without a collision point
                }

                Vector3D localHitPos = Vector3D.Transform(globalHitPos, grid.PositionComp.WorldMatrixNormalizedInv);
                Vector3D blockCenterLocal = slimBlock.Position * grid.GridSize;
                Vector3D D = localHitPos - blockCenterLocal;

                if (D.LengthSquared() < 0.001f) return;

                Vector3I step = Vector3I.Round(Vector3D.Normalize(D));
                Vector3I neighborCoord = slimBlock.Position + step;

                MySlimBlock occluder = grid.GetCubeBlock(neighborCoord);

                if (occluder == null || ReferenceEquals(occluder, slimBlock)) return;

                // DeformationRatio is the definition's damage multiplier, not the block's state, so it is not used here.
                bool hasFatBlock = occluder.FatBlock != null;
                if (GridDefenderRules.QualifiesAsOccluder(config.ArmorOnlyOcclusion, hasFatBlock, hasFatBlock && occluder.FatBlock.Physics != null,
                        occluder.IsDestroyed, occluder.Integrity, occluder.MaxIntegrity))
                {
                    info.Amount = 0f; // Shielded!
                    PhysicsOptimizerPlugin.Instance?.DefenseStats?.IncrementArmorHitsOccluded();
                }
            }
        }
    }
}
