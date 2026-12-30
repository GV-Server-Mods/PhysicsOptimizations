using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using PhysicsOptimizer.Modules;

namespace PhysicsOptimizer.Services
{
    /// <summary>One labelled value on the Live Telemetry tab. Label and value are each one short line; the rest goes in the tooltip.</summary>
    public sealed class LiveStatRow : INotifyPropertyChanged
    {
        public const string Disabled = "[Disabled]";
        public const string Unknown = "—";

        private readonly string _help;
        private readonly string _accent;
        private string _color, _detail;

        public event PropertyChangedEventHandler PropertyChanged;

        public LiveStatRow(string label, string help = null, string accent = "#E0E0E0", LiveStatBar bar = null)
        {
            Label = label;
            _help = help ?? label;
            _accent = accent;
            Bar = bar;
        }

        public string Label { get; }
        public LiveStatBar Bar { get; }
        public bool HasBar => Bar != null;
        public string Value { get; private set; } = Unknown;
        public string Color => Value == Disabled || Value == Unknown ? "#6B7280" : _color ?? _accent;
        public string Tip => _detail == null ? _help : _help + "\n" + _detail;

        public void Set(string value, string detail = null, string color = null)
        {
            if (value == Value && detail == _detail && color == _color) return;
            Value = value;
            _detail = detail;
            _color = color;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        }
    }

    /// <summary>A thin bar under a row. A second share can be drawn over the first.</summary>
    public sealed class LiveStatBar : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        public LiveStatBar(string color, string background, string tip, string overlayColor = "Transparent")
        {
            Color = color;
            Background = background;
            Tip = tip;
            OverlayColor = overlayColor;
        }

        public string Color { get; }
        public string Background { get; }
        public string OverlayColor { get; }
        public string Tip { get; }
        public double Percent { get; private set; }
        public double OverlayPercent { get; private set; }

        public void Set(double percent, double overlayPercent = 0)
        {
            if (percent == Percent && overlayPercent == OverlayPercent) return;
            Percent = percent;
            OverlayPercent = overlayPercent;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        }
    }

    /// <summary>One box of rows. A box that can fail keeps a fixed space for the reason, so its size never changes.</summary>
    public sealed class LiveStatGroup : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        public LiveStatGroup(string title, params LiveStatRow[] rows)
        {
            Title = title;
            Rows = rows;
        }

        public string Title { get; }
        public IReadOnlyList<LiveStatRow> Rows { get; }
        public bool KeepsProblemSpace { get; set; }
        public string Problem { get; private set; } = "";
        public bool HasProblem => Problem.Length > 0;
        public string ProblemTip => HasProblem ? Problem : null;

        public void SetProblem(string problem)
        {
            if (problem == Problem) return;
            Problem = problem;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        }
    }

    /// <summary>One summary tile: a big number over one short line. The full text goes in the tooltip.</summary>
    public sealed class LiveStatTile : INotifyPropertyChanged
    {
        public const string Plain = "#E0E0E0";

        public event PropertyChangedEventHandler PropertyChanged;

        public LiveStatTile(string caption) => Caption = caption;

        public string Caption { get; }
        public string Value { get; private set; } = LiveStatRow.Unknown;
        public string Under { get; private set; } = "";
        public string Color { get; private set; } = Plain;
        public string Tip { get; private set; }

        public void Set(string value, string under, string color = Plain, string tip = null)
        {
            tip = tip ?? under;
            if (value == Value && under == Under && color == Color && tip == Tip) return;
            Value = value;
            Under = under;
            Color = color;
            Tip = tip;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        }
    }

    /// <summary>A fold-away section: what its header says while closed, and the boxes inside it.</summary>
    public sealed class LiveStatFold : INotifyPropertyChanged
    {
        public const string Muted = "#9CA3AF";
        public const string Warn = "#F59E0B";

        public event PropertyChangedEventHandler PropertyChanged;

        public LiveStatFold(string title, params LiveStatGroup[] groups)
        {
            Title = title;
            Groups = groups;
        }

        public string Title { get; }
        public IReadOnlyList<LiveStatGroup> Groups { get; }
        public string State { get; private set; } = "";
        public string Color { get; private set; } = Muted;

        public void Set(string state, bool warn = false)
        {
            string color = warn ? Warn : Muted;
            if (state == State && color == Color) return;
            State = state;
            Color = color;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        }
    }

    /// <summary>The lowest sim speed of the last minute, however often the panel polls.</summary>
    public sealed class RecentLow
    {
        private const double WindowSeconds = 60;
        private readonly Queue<KeyValuePair<double, float>> _samples = new();

        public void Add(double atSeconds, float value) => _samples.Enqueue(new KeyValuePair<double, float>(atSeconds, value));

        public void Clear() => _samples.Clear();

        /// <summary>-1 when nothing was sampled in the last minute.</summary>
        public float Lowest(double nowSeconds)
        {
            while (_samples.Count > 0 && nowSeconds - _samples.Peek().Key > WindowSeconds) _samples.Dequeue();
            float low = -1f;
            foreach (var sample in _samples)
                if (low < 0f || sample.Value < low) low = sample.Value;
            return low;
        }
    }

    /// <summary>The concealed craft hold's numbers, taken together with its status line.</summary>
    public sealed class HoldCounts
    {
        public int Held, FromSave, HeldEver, Released, StationGroups, Reholds, Reveals;
        public long WaterSkips, PushesBlocked;
        public WaterHold Water;
    }

    /// <summary>What the board is filled from. A number below 0 is not measured yet.</summary>
    public sealed class LiveStatsSnapshot
    {
        public string SimSpeed = LiveStatRow.Unknown;
        public string SimSpeedColor;
        public float SimSpeedLow = -1f;

        public int ClangingShips = -1, TopClangerRate;
        public string TopClanger, LastIncidentTime;
        public bool DebugLoggingOn, ConfigBroken;

        public bool GridCountsOn;
        public long DynamicGrids, StaticGrids, SleepingGrids, ForcedAsleep;

        public bool WheelsOn, JointsOn, ToiOn, ThrustersOn;
        public long Rovers, RoversParked, Wheels, WheelsAsleep, Joints, JointsDampened, ToiDiscrete, ToiContinuous, ToiAsleep, Thrusters;
        public double ToiDiscretePercent, ToiAwakePercent;

        public string HoldStatus = "Off.";
        public HoldCounts Hold;

        public bool SleepOn, QuietRuleOn;
        public int ActiveBodies, AsleepOnTerrain, KeptDeep, KeptMoving, KeptRescue;
        public long SleepEvents, QuietSleeps;

        public string WaterStatus = "Off.";
        public bool WaterStationOn, WaterDryLandOn, WaterShipLimitOn, WaterHalfRateOn, WaterFastOn;
        public double WaterWantedPerTick = -1, WaterSkippedPerTick = -1;
        public long WaterHeldLastSecond = -1, WaterHeldTotal = -1, WaterHalvedLastSecond = -1;
        public int WaterLargeShips = -1;
        public string FastStatus = "Off.";
        public long FastChecks = -1, FastBlocks = -1, FastCompared = -1, FastLeft = -1;

        public bool DefenderOn, MissilesOn, ArmorOn, PushApartOn, RescueOn, ArbitratorOn, CutoutGuardOn;
        public long Evaluated, Blocked, Allowed, LowSpeedBlocked, VoxelCrashesBlocked, RammingBlocked, PilotedSaves;
        public long MissileHits, ArmorSaved, GridsNudged, Pushes, PlayerRescues, AdminRescues, NormalsCorrected, HolesStopped, ThrusterBurns;
        public long CarvedRegions, TerrainCached;
        public double ContactsPerSecond, RaycastsPerSecond;

        public bool OreOn;
        public long FloatingObjects, OreStacksMerged, OreRemoved;

        public string TrimSkipped = "none";
        public float DensityForcedFrom;
        public long EntitiesNotTracked, TurretSearches, TurretAmmoPulls;

        public bool PaletteOn, ModCheckOn, RefineryOn, TimerOn, ConversionOn;
        public long PaletteRefused, StaleMods, RefinerySkipped, TriggersDropped, ConversionsAllowed;
    }

    /// <summary>
    /// The Live Telemetry tab's tiles and fold-away boxes. Game-free: <see cref="Apply"/> only turns a snapshot into text.
    /// A switched-off feature reads [Disabled]; one that is on but not running, or not measured yet, reads —.
    /// </summary>
    public sealed class LiveStatsBoard
    {
        private const string Green = "#10B981";
        private const string Blue = "#38BDF8";
        private const string Pink = "#FB7185";
        private const string Muted = "#9CA3AF";

        private readonly LiveStatRow _simSpeed = new("Sim speed");
        private readonly LiveStatRow _gridsDynamic = new("Dynamic grids", "Grids with simulated Havok bodies.");
        private readonly LiveStatRow _gridsStatic = new("Static grids", "Stations: fixed collision geometry.");
        private readonly LiveStatRow _gridsAsleep = new("Dynamic grids asleep", "Sleeping in Havok (no CPU), this plugin's included.", Green,
            new LiveStatBar(Green, "#B45309", "Green: dynamic grids asleep. Amber: awake."));
        private readonly LiveStatRow _gridsForced = new("Forced asleep now", "Grids this plugin is holding asleep.");
        private readonly LiveStatRow _oreMerged = new("Ore stacks merged", "Floating ore merged into single physics items.");
        private readonly LiveStatRow _oreRemoved = new("Ore items removed", "Floating items removed by merging.");
        private readonly LiveStatRow _floating = new("Floating objects now");
        private readonly LiveStatRow _contacts = new("Havok contacts / s", "Havok contact callbacks per second.");
        private readonly LiveStatRow _raycasts = new("Voxel raycasts / s", "Voxel arbitrator raycasts per second.");

        private readonly LiveStatRow _rovers = new("Tracked rovers");
        private readonly LiveStatRow _roversParked = new("Parked rovers asleep", "Parked rovers whose suspensions are frozen.");
        private readonly LiveStatRow _wheels = new("Tracked wheels", "Wheel suspensions on all tracked rovers.");
        private readonly LiveStatRow _wheelsAsleep = new("Wheels asleep", null, Green,
            new LiveStatBar(Green, "#B45309", "Green: wheels asleep. Amber: awake."));
        private readonly LiveStatRow _joints = new("Subgrid joints", "Pistons, rotors and hinges tracked.");
        private readonly LiveStatRow _jointsDampened = new("Joints dampened", "Joints with velocity dampening applied against jitter.", Blue,
            new LiveStatBar(Blue, "#374151", "Blue: joints dampened. Slate: not dampened."));
        private readonly LiveStatRow _toiDiscrete = new("Discrete collision", "Moving-capable grids on Discrete collision (low CPU).", Blue);
        private readonly LiveStatRow _toiContinuous = new("Continuous collision", "Grids on Continuous collision (stops high-speed tunneling).", Blue);
        private readonly LiveStatRow _toiAsleep = new("Asleep, no checks", "Grids at rest: no collision checks run.", Blue,
            new LiveStatBar("#EA580C", "#4B5563", "Blue: Discrete. Orange: Continuous. Gray: asleep.", Blue));
        private readonly LiveStatRow _thrusters = new("Active thrusters", "Thrusters cleared with nozzle raycasts instead of shape casts.");

        private readonly LiveStatRow _colEvaluated = new("Collisions evaluated", "Deformation collision pairs Grid Defender looked at.");
        private readonly LiveStatRow _colBlocked = new("Clangs blocked", "Collisions stopped from deforming blocks.", Green);
        private readonly LiveStatRow _colShare = new("Share blocked", "Blocked collisions out of those evaluated.", Green);
        private readonly LiveStatRow _colMissiles = new("PMW torpedo impacts", "High-speed kinetic and explosive PMW hits let through.", Pink);
        private readonly LiveStatRow _colArmor = new("Internal blocks saved", "Functional blocks shielded from deformation by outer armor.", Green);
        private readonly LiveStatRow _colNudged = new("Grids nudged apart", "Overlapping grids separated to prevent Clang.", Green);
        private readonly LiveStatRow _colPushes = new("Push-apart pushes", null, Green);
        private readonly LiveStatRow _colRescues = new("Vehicle rescues", "Vehicles rescued from voxel trapping.", Blue);
        private readonly LiveStatRow _colAdminRescues = new("Admin rescues", null, Blue);
        private readonly LiveStatRow _colNormals = new("Normals corrected", "Voxel arbitrator: inverted surface normals clamped.");
        private readonly LiveStatRow _colHoles = new("Cutout holes stopped", "Voxel cutout holes prevented.");
        private readonly LiveStatRow _colBurned = new("Thruster blocks burned", "Obstructions inside a ship's own nozzles removed before they damage it.");
        private readonly LiveStatRow _colCarved = new("Carved regions cached", null, Muted);
        private readonly LiveStatRow _colTerrain = new("Terrain cached", "Macro terrain entries cached.", Muted);

        private readonly LiveStatRow _holdState = new("State");
        private readonly LiveStatRow _holdHeld = new("Craft held now");
        private readonly LiveStatRow _holdFromSave = new("From the last save", "Of the craft held now, those from the last save and not concealed yet.");
        private readonly LiveStatRow _holdEver = new("Held since load", "Held since the world loaded.");
        private readonly LiveStatRow _holdReleased = new("Let go");
        private readonly LiveStatRow _holdStations = new("Left to a station", "Groups left to their station.");
        private readonly LiveStatRow _holdReholds = new("Held again", "Held again after something woke them.");
        private readonly LiveStatRow _holdReveals = new("Reveals after a hit", "Reveals asked for after a hit.");
        private readonly LiveStatRow _holdPushes = new("Pushes blocked", "Pushes on held craft blocked.");
        private readonly LiveStatRow _holdWater = new("Water Mod on held", "What Water Mod does with held craft.");
        private readonly LiveStatRow _holdWaterSkips = new("Water updates skipped", "Water Mod updates skipped on held craft.");

        private readonly LiveStatRow _defAllowed = new("Allowed through", "Collisions allowed through.");
        private readonly LiveStatRow _defLowSpeed = new("Blocked at low speed");
        private readonly LiveStatRow _defVoxel = new("Voxel crashes blocked");
        private readonly LiveStatRow _defRamming = new("Rammings blocked");
        private readonly LiveStatRow _defPiloted = new("Piloted buggy saves");

        private readonly LiveStatRow _waterState = new("State");
        private readonly LiveStatRow _waterWanted = new("Updates wanted / tick", "Grid updates Water Mod wanted per tick.");
        private readonly LiveStatRow _waterSkipped = new("Updates skipped / tick", "Of the updates wanted, those skipped per tick.");
        private readonly LiveStatRow _waterHeld = new("Early checks put off", "Early ship checks put off in the last second.");
        private readonly LiveStatRow _waterHeldTotal = new("Put off in total", "Early ship checks put off, total.");
        private readonly LiveStatRow _waterLarge = new("Large ships in water", "Large ships in or near water.");
        private readonly LiveStatRow _waterHalved = new("Ship checks skipped", "Large ship checks skipped in the last second.");
        private readonly LiveStatRow _fastState = new("Faster block check");
        private readonly LiveStatRow _fastChecks = new("Block checks / s", "Faster block checks done in the last second.");
        private readonly LiveStatRow _fastBlocks = new("Blocks checked / s", "Blocks checked in the last second.");
        private readonly LiveStatRow _fastCompared = new("Matched Water Mod", "Checks compared with Water Mod's own, all the same.");
        private readonly LiveStatRow _fastLeft = new("Left to Water Mod", "Checks left to Water Mod in the last second.");

        private readonly LiveStatRow _sleepActive = new("Active rigid bodies");
        private readonly LiveStatRow _sleepEvents = new("Sleeps since load", "Sleep events since the world loaded.");
        private readonly LiveStatRow _quietState = new("Quiet terrain sleep");
        private readonly LiveStatRow _quietNow = new("Asleep on terrain now");
        private readonly LiveStatRow _quietTotal = new("Terrain sleeps total", "Slept on terrain since the world loaded.");
        private readonly LiveStatRow _quietDeep = new("Awake: pressed deep", "Kept awake because it is pressed deep into the terrain.");
        private readonly LiveStatRow _quietMoving = new("Awake: grinding", "Kept awake because it is grinding or bouncing.");
        private readonly LiveStatRow _quietRescue = new("Awake: clang or push", "Kept awake because it is clanging or being pushed apart.");

        private const string TrimHelp = "Whether Vanilla Trim skipped this component at the last world load.";
        private readonly LiveStatRow _trimPlanetary = new("Planetary encounters", TrimHelp);
        private readonly LiveStatRow _trimItemContracts = new("Item contracts", TrimHelp);
        private readonly LiveStatRow _trimGridContracts = new("Grid contracts", TrimHelp);
        private readonly LiveStatRow _trimRisk = new("Contract risk", TrimHelp);
        private readonly LiveStatRow _trimDensity = new("Procedural encounters");
        private readonly LiveStatRow _trimEntities = new("Entities not tracked", "Entities not tracked by the encounter generator.");
        private readonly LiveStatRow _trimSearches = new("Target searches saved", "Turret target searches skipped.");
        private readonly LiveStatRow _trimPulls = new("Ammo pulls saved", "Turret ammo pulls skipped.");

        private readonly LiveStatRow _palette = new("Palette edits refused", "Palette changes refused.");
        private readonly LiveStatRow _staleMods = new("Stale mods at load", "Stale mods found at world load.");
        private readonly LiveStatRow _refinery = new("Refinery sends saved", "Refinery queue broadcasts skipped.");
        private readonly LiveStatRow _timer = new("Extra triggers dropped", "Extra Trigger Now presses dropped.");
        private readonly LiveStatRow _conversions = new("Conversions allowed", "Server grid conversions allowed.");

        private readonly LiveStatTile _tileSpeed = new("Sim speed");
        private readonly LiveStatTile _tileClang = new("Clanging ships");
        private readonly LiveStatTile _tileAwake = new("Awake grids");
        private readonly LiveStatTile _tileFloating = new("Floating objects");
        private readonly LiveStatTile _tileAttention = new("Needs attention");

        private readonly LiveStatGroup _hold;
        private readonly LiveStatGroup _water;

        public LiveStatsBoard()
        {
            _hold = new LiveStatGroup("🧊 Concealed Craft Hold", _holdState, _holdHeld, _holdFromSave, _holdEver, _holdReleased,
                _holdStations, _holdReholds, _holdReveals, _holdPushes, _holdWater, _holdWaterSkips) { KeepsProblemSpace = true };
            _water = new LiveStatGroup("🌊 Water Mod", _waterState, _waterWanted, _waterSkipped, _waterHeld, _waterHeldTotal,
                _waterLarge, _waterHalved, _fastState, _fastChecks, _fastBlocks, _fastCompared, _fastLeft) { KeepsProblemSpace = true };

            Physics = new LiveStatFold("Physics and sleep",
                new LiveStatGroup("⚡ Havok Health & Sleep", _simSpeed, _gridsDynamic, _gridsStatic, _gridsAsleep, _gridsForced,
                    _oreMerged, _oreRemoved, _floating, _contacts, _raycasts),
                new LiveStatGroup("🚜 Mobility & Subgrids", _rovers, _roversParked, _wheels, _wheelsAsleep, _joints, _jointsDampened,
                    _toiDiscrete, _toiContinuous, _toiAsleep, _thrusters),
                new LiveStatGroup("💤 Rigid Body Sleep", _sleepActive, _sleepEvents, _quietState, _quietNow, _quietTotal, _quietDeep, _quietMoving, _quietRescue));
            Collisions = new LiveStatFold("Collisions and server rules",
                new LiveStatGroup("🛡️ Collision & Armor Defense", _colEvaluated, _colBlocked, _colShare, _colMissiles, _colArmor,
                    _colNudged, _colPushes, _colRescues, _colAdminRescues, _colNormals, _colHoles, _colBurned, _colCarved, _colTerrain),
                new LiveStatGroup("🛡️ Grid Defender Detail", _defAllowed, _defLowSpeed, _defVoxel, _defRamming, _defPiloted),
                new LiveStatGroup("🛠 Keen Fixes & Server Rules", _palette, _staleMods, _refinery, _timer, _conversions));
            Features = new LiveStatFold("Concealment, Water Mod, Vanilla Trim",
                _hold,
                _water,
                new LiveStatGroup("✂️ Vanilla Trim", _trimPlanetary, _trimItemContracts, _trimGridContracts, _trimRisk, _trimDensity,
                    _trimEntities, _trimSearches, _trimPulls));
            Tiles = new[] { _tileSpeed, _tileClang, _tileAwake, _tileFloating, _tileAttention };
        }

        public IReadOnlyList<LiveStatTile> Tiles { get; }
        public LiveStatFold Physics { get; }
        public LiveStatFold Collisions { get; }
        public LiveStatFold Features { get; }
        public LiveStatFold History { get; } = new LiveStatFold("Trend, incidents and clang culprits");
        public LiveStatFold Diagnostics { get; } = new LiveStatFold("Diagnostic switches");

        public void Apply(LiveStatsSnapshot s)
        {
            ApplySummary(s);
            ApplyHavok(s);
            ApplyMobility(s);
            ApplyCollisions(s);
            ApplyHold(s);
            ApplyWater(s);
            ApplySleep(s);
            ApplyTrim(s);

            Put(_palette, s.PaletteOn, s.PaletteRefused);
            Put(_staleMods, s.ModCheckOn, s.StaleMods);
            Put(_refinery, s.RefineryOn, s.RefinerySkipped);
            Put(_timer, s.TimerOn, s.TriggersDropped);
            Put(_conversions, s.ConversionOn, s.ConversionsAllowed);
        }

        private void ApplySummary(LiveStatsSnapshot s)
        {
            string speed = s.SimSpeed.EndsWith(" TPS", StringComparison.Ordinal) ? s.SimSpeed.Substring(0, s.SimSpeed.Length - 4) : s.SimSpeed;
            string low = s.SimSpeedLow >= 0 ? s.SimSpeedLow.ToString("F2", CultureInfo.InvariantCulture) : LiveStatRow.Unknown;
            _tileSpeed.Set(speed, "60 s low: " + low, s.SimSpeedColor ?? LiveStatTile.Plain, "Lowest sim speed this panel saw in the last 60 seconds: " + low);

            if (s.ClangingShips < 0) _tileClang.Set(LiveStatRow.Unknown, "No world yet");
            else if (s.ClangingShips == 0 || s.TopClanger == null) _tileClang.Set(Count(s.ClangingShips), "None right now");
            else _tileClang.Set(Count(s.ClangingShips), s.TopClanger + ", " + Count(s.TopClangerRate) + "/s", "#EF4444",
                $"Worst: {s.TopClanger}, {Count(s.TopClangerRate)} clangs a second.");

            bool noWorld = s.ClangingShips < 0;
            long awake = Math.Max(0, s.DynamicGrids - s.SleepingGrids);
            if (!s.GridCountsOn) _tileAwake.Set(OffState, "Sleep is off");
            else if (noWorld) _tileAwake.Set(LiveStatRow.Unknown, "No world yet");
            else _tileAwake.Set(Count(awake), Count(s.SleepingGrids) + " asleep");

            if (s.OreOn && noWorld) _tileFloating.Set(LiveStatRow.Unknown, "No world yet");
            else if (s.OreOn) _tileFloating.Set(s.FloatingObjects >= 0 ? Count(s.FloatingObjects) : LiveStatRow.Unknown, Count(s.OreRemoved) + " merged", tip: "Ore items removed by merging since load: " + Count(s.OreRemoved));
            else _tileFloating.Set(OffState, "Ore merging is off");

            List<Attention> features = StoppedFeatures(s);
            var all = new List<Attention>(features);
            if (s.ConfigBroken)
                all.Insert(0, new Attention("Config file", "Config file is broken", "The config file is broken, so settings are locked. Fix it, then run !phys reload."));
            if (all.Count == 0) _tileAttention.Set("0", "Nothing to fix", "#4CAF50");
            else _tileAttention.Set(Count(all.Count), all[0].Short + More(all.Count), LiveStatFold.Warn, string.Join("\n", all.ConvertAll(a => a.Reason)));

            Physics.Set(!s.GridCountsOn ? "Rigid body sleep off" : noWorld ? "No world yet" : $"{Count(s.SleepingGrids)} asleep, {Count(awake)} awake");
            Collisions.Set(s.DefenderOn ? Count(s.VoxelCrashesBlocked) + " terrain crashes blocked" : "Grid Defender off");
            if (features.Count > 0) Features.Set(features[0].Title + More(features.Count), warn: true);
            else Features.Set(ShortState(s.HoldStatus) == ActiveState && s.Hold != null ? Count(s.Hold.Held) + " craft held" : "No problems");
            History.Set(s.LastIncidentTime == null ? "No incidents yet" : "Last: " + s.LastIncidentTime);
            Diagnostics.Set(s.DebugLoggingOn ? "Debug logging on" : "Debug logging off");
        }

        private readonly struct Attention
        {
            public Attention(string shortName, string title, string reason)
            {
                Short = shortName;
                Title = title;
                Reason = reason;
            }

            public readonly string Short, Title, Reason;
        }

        /// <summary>Switched-on features that are not doing their job.</summary>
        private static List<Attention> StoppedFeatures(LiveStatsSnapshot s)
        {
            var list = new List<Attention>(3);
            if (ShortState(s.HoldStatus) == NotRunning)
                list.Add(new Attention("Concealment", "Concealed hold not running", s.HoldStatus));
            string water = ShortState(s.WaterStatus);
            if (water == NotRunning)
                list.Add(new Attention("Water Mod", "Water Mod not running", s.WaterStatus));
            else if (s.WaterFastOn && water == ActiveState && !s.FastStatus.StartsWith("Active", StringComparison.Ordinal))
                list.Add(new Attention("Block check", "Faster block check stopped", s.FastStatus));
            return list;
        }

        private static string More(int count) => count > 1 ? $" +{count - 1} more" : "";

        private static string Count(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

        private void ApplyHavok(LiveStatsSnapshot s)
        {
            _simSpeed.Set(s.SimSpeed, color: s.SimSpeedColor);
            Put(_gridsDynamic, s.GridCountsOn, s.DynamicGrids);
            Put(_gridsStatic, s.GridCountsOn, s.StaticGrids);
            Put(_gridsAsleep, s.GridCountsOn, s.SleepingGrids);
            _gridsAsleep.Bar.Set(s.GridCountsOn ? Percent(s.SleepingGrids, s.DynamicGrids) : 0);
            Put(_gridsForced, s.GridCountsOn, s.ForcedAsleep);
            Put(_oreMerged, s.OreOn, s.OreStacksMerged);
            Put(_oreRemoved, s.OreOn, s.OreRemoved);
            Put(_floating, s.OreOn, s.FloatingObjects);
            PutRate(_contacts, s.DefenderOn, s.ContactsPerSecond);
            PutRate(_raycasts, s.ArbitratorOn, s.RaycastsPerSecond, "N1");
        }

        private void ApplyMobility(LiveStatsSnapshot s)
        {
            Put(_rovers, s.WheelsOn, s.Rovers);
            Put(_roversParked, s.WheelsOn, s.RoversParked);
            Put(_wheels, s.WheelsOn, s.Wheels);
            Put(_wheelsAsleep, s.WheelsOn, s.WheelsAsleep);
            _wheelsAsleep.Bar.Set(s.WheelsOn ? Percent(s.WheelsAsleep, s.Wheels) : 0);
            Put(_joints, s.JointsOn, s.Joints);
            Put(_jointsDampened, s.JointsOn, s.JointsDampened);
            _jointsDampened.Bar.Set(s.JointsOn ? Percent(s.JointsDampened, s.Joints) : 0);
            Put(_toiDiscrete, s.ToiOn, s.ToiDiscrete);
            Put(_toiContinuous, s.ToiOn, s.ToiContinuous);
            Put(_toiAsleep, s.ToiOn, s.ToiAsleep);
            _toiAsleep.Bar.Set(s.ToiOn ? s.ToiAwakePercent : 0, s.ToiOn ? s.ToiDiscretePercent : 0);
            Put(_thrusters, s.ThrustersOn, s.Thrusters);
        }

        private void ApplyCollisions(LiveStatsSnapshot s)
        {
            Put(_colEvaluated, s.DefenderOn, s.Evaluated);
            Put(_colBlocked, s.DefenderOn, s.Blocked);
            _colShare.Set(s.DefenderOn ? Percent(s.Blocked, s.Evaluated).ToString("F1", CultureInfo.InvariantCulture) + "%" : LiveStatRow.Disabled);
            Put(_colMissiles, s.MissilesOn, s.MissileHits);
            Put(_colArmor, s.ArmorOn, s.ArmorSaved);
            Put(_colNudged, s.PushApartOn, s.GridsNudged);
            Put(_colPushes, s.PushApartOn, s.Pushes);
            Put(_colRescues, s.RescueOn, s.PlayerRescues);
            Put(_colAdminRescues, true, s.AdminRescues);
            Put(_colNormals, s.ArbitratorOn, s.NormalsCorrected);
            Put(_colHoles, s.CutoutGuardOn, s.HolesStopped);
            Put(_colBurned, s.ThrustersOn, s.ThrusterBurns);
            Put(_colCarved, s.ArbitratorOn, s.CarvedRegions);
            Put(_colTerrain, s.ArbitratorOn, s.TerrainCached);

            Put(_defAllowed, s.DefenderOn, s.Allowed);
            Put(_defLowSpeed, s.DefenderOn, s.LowSpeedBlocked);
            Put(_defVoxel, s.DefenderOn, s.VoxelCrashesBlocked);
            Put(_defRamming, s.DefenderOn, s.RammingBlocked);
            Put(_defPiloted, s.DefenderOn, s.PilotedSaves);
        }

        private void ApplySleep(LiveStatsSnapshot s)
        {
            Put(_sleepActive, s.SleepOn, s.ActiveBodies);
            Put(_sleepEvents, s.SleepOn, s.SleepEvents);
            bool quiet = s.SleepOn && s.QuietRuleOn;
            if (!s.SleepOn) _quietState.Set(LiveStatRow.Disabled);
            else if (s.QuietRuleOn) _quietState.Set("On");
            else _quietState.Set(OffState, "Off: the plugin never sleeps a grid touching terrain (Havok still sleeps a truly still one).");
            Put(_quietNow, quiet, s.AsleepOnTerrain);
            Put(_quietTotal, quiet, s.QuietSleeps);
            Put(_quietDeep, quiet, s.KeptDeep);
            Put(_quietMoving, quiet, s.KeptMoving);
            Put(_quietRescue, quiet, s.KeptRescue);
        }

        private void ApplyTrim(LiveStatsSnapshot s)
        {
            PutSkipped(_trimPlanetary, s.TrimSkipped, "MyPlanetaryEncountersGenerator");
            PutSkipped(_trimItemContracts, s.TrimSkipped, "MySessionComponentItemTriggeredContracts");
            PutSkipped(_trimGridContracts, s.TrimSkipped, "MySessionComponentGridTriggeredContracts");
            PutSkipped(_trimRisk, s.TrimSkipped, "MyContractRiskSessionComponent");
            if (s.DensityForcedFrom > 0f)
                _trimDensity.Set("Kept off", string.Format(CultureInfo.InvariantCulture, "The world keeps its encounter density of {0:0.##}.", s.DensityForcedFrom));
            else
                _trimDensity.Set("Not forced");
            Put(_trimEntities, true, s.EntitiesNotTracked);
            Put(_trimSearches, true, s.TurretSearches);
            Put(_trimPulls, true, s.TurretAmmoPulls);
        }

        private void ApplyHold(LiveStatsSnapshot s)
        {
            string state = ShortState(s.HoldStatus);
            _holdState.Set(state, s.HoldStatus);
            _hold.SetProblem(state == NotRunning ? s.HoldStatus : "");

            bool off = state == OffState;
            HoldCounts c = state == ActiveState ? s.Hold : null;
            Put(_holdHeld, !off, c?.Held);
            Put(_holdFromSave, !off, c?.FromSave);
            Put(_holdEver, !off, c?.HeldEver);
            Put(_holdReleased, !off, c?.Released);
            Put(_holdStations, !off, c?.StationGroups);
            Put(_holdReholds, !off, c?.Reholds);
            Put(_holdReveals, !off, c?.Reveals);
            Put(_holdPushes, !off, c?.PushesBlocked);
            Put(_holdWaterSkips, !off, c?.WaterSkips);

            if (off) _holdWater.Set(LiveStatRow.Disabled);
            else if (c == null) _holdWater.Set(LiveStatRow.Unknown);
            else if (c.Water == WaterHold.UpdateSkipped) _holdWater.Set("Update skipped");
            else if (c.Water == WaterHold.PushBlocked) _holdWater.Set("Pushes only", "Unknown Water Mod version: it runs as normal, pushes are blocked.");
            else _holdWater.Set("Not loaded", "Water Mod is not in this world.");
        }

        private void ApplyWater(LiveStatsSnapshot s)
        {
            string state = ShortState(s.WaterStatus);
            bool wanted = s.WaterStationOn || s.WaterDryLandOn || s.WaterShipLimitOn || s.WaterHalfRateOn || s.WaterFastOn;
            bool active = state == ActiveState;
            _waterState.Set(state, s.WaterStatus);

            string fast = !s.WaterFastOn ? LiveStatRow.Disabled
                : !active ? LiveStatRow.Unknown
                : s.FastStatus.StartsWith("Active", StringComparison.Ordinal) ? ActiveState : FastStopped;
            _fastState.Set(fast, fast == FastStopped ? s.FastStatus : null);
            _water.SetProblem(state == NotRunning ? s.WaterStatus : fast == FastStopped ? s.FastStatus : "");

            PutRate(_waterWanted, wanted, active ? s.WaterWantedPerTick : -1);
            PutRate(_waterSkipped, wanted, active ? s.WaterSkippedPerTick : -1);
            Put(_waterHeld, s.WaterShipLimitOn, active ? s.WaterHeldLastSecond : -1);
            Put(_waterHeldTotal, s.WaterShipLimitOn, active ? s.WaterHeldTotal : -1);
            Put(_waterLarge, s.WaterHalfRateOn, active ? s.WaterLargeShips : -1);
            Put(_waterHalved, s.WaterHalfRateOn, active ? s.WaterHalvedLastSecond : -1);
            bool checking = fast == ActiveState;
            Put(_fastChecks, s.WaterFastOn, checking ? s.FastChecks : -1);
            Put(_fastBlocks, s.WaterFastOn, checking ? s.FastBlocks : -1);
            Put(_fastCompared, s.WaterFastOn, checking ? s.FastCompared : -1);
            Put(_fastLeft, s.WaterFastOn, checking ? s.FastLeft : -1);
        }

        private const string ActiveState = "Active";
        private const string OffState = "Off";
        private const string NotRunning = "Not running";
        private const string FastStopped = "Stopped itself";

        /// <summary>A module's status line in a few words. Every line that is not Active, Off or Waiting says why it does not run.</summary>
        public static string ShortState(string status)
        {
            if (status.StartsWith("Active", StringComparison.Ordinal)) return ActiveState;
            if (status == "Off.") return OffState;
            if (status.StartsWith("Waiting", StringComparison.Ordinal) || status == "Not running.") return "No world yet";
            return NotRunning;
        }

        /// <summary>The graph holds a fixed number of readings, so the time across it follows the refresh rate.</summary>
        public static string GraphSpan(int readings, double intervalMs) =>
            "Past " + Math.Round(readings * intervalMs / 1000.0).ToString("F0", CultureInfo.InvariantCulture) + "s";

        private static double Percent(long part, long whole) => whole > 0 ? 100.0 * part / whole : 0;

        private static void PutSkipped(LiveStatRow row, string skipped, string type) =>
            row.Set(skipped.Contains(type) ? "Skipped" : "Not skipped");

        private static void Put(LiveStatRow row, bool on, long? value) =>
            row.Set(!on ? LiveStatRow.Disabled : value is >= 0 ? value.Value.ToString("N0", CultureInfo.InvariantCulture) : LiveStatRow.Unknown);

        private static void PutRate(LiveStatRow row, bool on, double value, string format = "N0") =>
            row.Set(!on ? LiveStatRow.Disabled : value >= 0 ? value.ToString(format, CultureInfo.InvariantCulture) : LiveStatRow.Unknown);
    }
}
