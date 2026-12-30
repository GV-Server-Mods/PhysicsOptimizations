using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using PhysicsOptimizer.Modules;

namespace PhysicsOptimizer.Services
{
    /// <summary>One labelled value on the Live Telemetry tab. The row stays and only its value changes, so nothing jumps.</summary>
    public sealed class LiveStatRow : INotifyPropertyChanged
    {
        public const string Disabled = "[Disabled]";
        public const string Unknown = "—";

        public event PropertyChangedEventHandler PropertyChanged;

        public LiveStatRow(string label) => Label = label;

        public string Label { get; }
        public string Value { get; private set; } = Unknown;
        public string Color => Value == Disabled || Value == Unknown ? "#6B7280" : "#E0E0E0";

        public void Set(string value)
        {
            if (value == Value) return;
            Value = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        }
    }

    /// <summary>One feature's rows, and the full sentence of its status when it is not working.</summary>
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
        public string Problem { get; private set; } = "";
        public bool HasProblem => Problem.Length > 0;

        public void SetProblem(string problem)
        {
            if (problem == Problem) return;
            Problem = problem;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        }
    }

    /// <summary>The concealed craft hold's numbers, taken together with its status line.</summary>
    public sealed class HoldCounts
    {
        public int Held, FromSave, HeldEver, Released, StationGroups, Reholds, Reveals;
        public long WaterSkips, PushesBlocked;
        public WaterHold Water;
    }

    /// <summary>What the board is filled from: the live numbers !phys status and !phys stats report. A number below 0 is not measured yet.</summary>
    public sealed class LiveStatsSnapshot
    {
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

        public bool DefenderOn;
        public long Allowed, LowSpeedBlocked, VoxelCrashesBlocked, RammingBlocked, PilotedSaves;

        public bool OreOn;
        public int FloatingObjects;

        public string TrimSkipped = "none";
        public float DensityForcedFrom;
        public long EntitiesNotTracked, TurretSearches, TurretAmmoPulls;

        public bool PaletteOn, ModCheckOn, RefineryOn, TimerOn, ConversionOn;
        public long PaletteRefused, StaleMods, RefinerySkipped, TriggersDropped, ConversionsAllowed;
    }

    /// <summary>
    /// The Live Telemetry tab's feature groups, in three columns. Game-free: <see cref="Apply"/> only turns a snapshot into
    /// text. A switched-off feature reads [Disabled]; one that is on but not running, or not measured yet, reads —.
    /// </summary>
    public sealed class LiveStatsBoard
    {
        private readonly LiveStatRow _holdState = new("State");
        private readonly LiveStatRow _holdHeld = new("Craft held now");
        private readonly LiveStatRow _holdFromSave = new("Of those, from the last save and not concealed yet");
        private readonly LiveStatRow _holdEver = new("Held since the world loaded");
        private readonly LiveStatRow _holdReleased = new("Let go");
        private readonly LiveStatRow _holdStations = new("Groups left to their station");
        private readonly LiveStatRow _holdReholds = new("Held again after something woke them");
        private readonly LiveStatRow _holdReveals = new("Reveals asked for after a hit");
        private readonly LiveStatRow _holdPushes = new("Pushes on held craft blocked");
        private readonly LiveStatRow _holdWater = new("Water Mod on held craft");
        private readonly LiveStatRow _holdWaterSkips = new("Water Mod updates skipped");

        private readonly LiveStatRow _defAllowed = new("Collisions allowed through");
        private readonly LiveStatRow _defLowSpeed = new("Blocked at low speed");
        private readonly LiveStatRow _defVoxel = new("Voxel crashes blocked");
        private readonly LiveStatRow _defRamming = new("Rammings blocked");
        private readonly LiveStatRow _defPiloted = new("Piloted buggy saves");

        private readonly LiveStatRow _waterState = new("State");
        private readonly LiveStatRow _waterWanted = new("Grid updates Water Mod wanted per tick");
        private readonly LiveStatRow _waterSkipped = new("Of those, skipped per tick");
        private readonly LiveStatRow _waterHeld = new("Early ship checks put off, last second");
        private readonly LiveStatRow _waterHeldTotal = new("Early ship checks put off, total");
        private readonly LiveStatRow _waterLarge = new("Large ships in or near water");
        private readonly LiveStatRow _waterHalved = new("Large ship checks skipped, last second");
        private readonly LiveStatRow _fastState = new("Faster block check");
        private readonly LiveStatRow _fastChecks = new("Checks done, last second");
        private readonly LiveStatRow _fastBlocks = new("Blocks checked, last second");
        private readonly LiveStatRow _fastCompared = new("Compared with Water Mod's own, all the same");
        private readonly LiveStatRow _fastLeft = new("Left to Water Mod, last second");

        private readonly LiveStatRow _floating = new("Floating objects now");

        private readonly LiveStatRow _sleepActive = new("Active rigid bodies");
        private readonly LiveStatRow _sleepEvents = new("Sleep events since load");
        private readonly LiveStatRow _quietState = new("Quiet terrain sleep");
        private readonly LiveStatRow _quietNow = new("Asleep on terrain now");
        private readonly LiveStatRow _quietTotal = new("Slept on terrain since load");
        private readonly LiveStatRow _quietDeep = new("Kept awake: pressed deep");
        private readonly LiveStatRow _quietMoving = new("Kept awake: grinding or bouncing");
        private readonly LiveStatRow _quietRescue = new("Kept awake: clanging or pushed apart");

        private readonly LiveStatRow _trimSkipped = new("Components skipped at last world load");
        private readonly LiveStatRow _trimDensity = new("Procedural encounters");
        private readonly LiveStatRow _trimEntities = new("Entities not tracked by the generator");
        private readonly LiveStatRow _trimSearches = new("Turret target searches skipped");
        private readonly LiveStatRow _trimPulls = new("Turret ammo pulls skipped");

        private readonly LiveStatRow _palette = new("Palette changes refused");
        private readonly LiveStatRow _staleMods = new("Stale mods found at world load");
        private readonly LiveStatRow _refinery = new("Refinery queue broadcasts skipped");
        private readonly LiveStatRow _timer = new("Extra Trigger Now presses dropped");
        private readonly LiveStatRow _conversions = new("Server grid conversions allowed");

        private readonly LiveStatGroup _hold;
        private readonly LiveStatGroup _water;

        public LiveStatsBoard()
        {
            _hold = new LiveStatGroup("🧊 Concealed Craft Hold", _holdState, _holdHeld, _holdFromSave, _holdEver, _holdReleased,
                _holdStations, _holdReholds, _holdReveals, _holdPushes, _holdWater, _holdWaterSkips);
            _water = new LiveStatGroup("🌊 Water Mod", _waterState, _waterWanted, _waterSkipped, _waterHeld, _waterHeldTotal,
                _waterLarge, _waterHalved, _fastState, _fastChecks, _fastBlocks, _fastCompared, _fastLeft);
            Column1 = new[] { _hold, new LiveStatGroup("🛡️ Grid Defender Detail", _defAllowed, _defLowSpeed, _defVoxel, _defRamming, _defPiloted) };
            Column2 = new[] { _water, new LiveStatGroup("⛏️ Ore Merge", _floating) };
            Column3 = new[]
            {
                new LiveStatGroup("💤 Rigid Body Sleep", _sleepActive, _sleepEvents, _quietState, _quietNow, _quietTotal, _quietDeep, _quietMoving, _quietRescue),
                new LiveStatGroup("✂️ Vanilla Trim", _trimSkipped, _trimDensity, _trimEntities, _trimSearches, _trimPulls),
                new LiveStatGroup("🛠 Keen Fixes & Server Rules", _palette, _staleMods, _refinery, _timer, _conversions)
            };
        }

        public IReadOnlyList<LiveStatGroup> Column1 { get; }
        public IReadOnlyList<LiveStatGroup> Column2 { get; }
        public IReadOnlyList<LiveStatGroup> Column3 { get; }

        public void Apply(LiveStatsSnapshot s)
        {
            ApplyHold(s);
            ApplyWater(s);

            Put(_defAllowed, s.DefenderOn, s.Allowed);
            Put(_defLowSpeed, s.DefenderOn, s.LowSpeedBlocked);
            Put(_defVoxel, s.DefenderOn, s.VoxelCrashesBlocked);
            Put(_defRamming, s.DefenderOn, s.RammingBlocked);
            Put(_defPiloted, s.DefenderOn, s.PilotedSaves);

            Put(_floating, s.OreOn, s.FloatingObjects);

            Put(_sleepActive, s.SleepOn, s.ActiveBodies);
            Put(_sleepEvents, s.SleepOn, s.SleepEvents);
            bool quiet = s.SleepOn && s.QuietRuleOn;
            _quietState.Set(!s.SleepOn ? LiveStatRow.Disabled : s.QuietRuleOn ? "On" : "Off: the plugin never sleeps a grid touching terrain (Havok still sleeps a truly still one)");
            Put(_quietNow, quiet, s.AsleepOnTerrain);
            Put(_quietTotal, quiet, s.QuietSleeps);
            Put(_quietDeep, quiet, s.KeptDeep);
            Put(_quietMoving, quiet, s.KeptMoving);
            Put(_quietRescue, quiet, s.KeptRescue);

            _trimSkipped.Set(TrimNames(s.TrimSkipped));
            _trimDensity.Set(s.DensityForcedFrom > 0f
                ? string.Format(CultureInfo.InvariantCulture, "Kept off (the world keeps density {0:0.##})", s.DensityForcedFrom)
                : "Not forced");
            Put(_trimEntities, true, s.EntitiesNotTracked);
            Put(_trimSearches, true, s.TurretSearches);
            Put(_trimPulls, true, s.TurretAmmoPulls);

            Put(_palette, s.PaletteOn, s.PaletteRefused);
            Put(_staleMods, s.ModCheckOn, s.StaleMods);
            Put(_refinery, s.RefineryOn, s.RefinerySkipped);
            Put(_timer, s.TimerOn, s.TriggersDropped);
            Put(_conversions, s.ConversionOn, s.ConversionsAllowed);
        }

        private void ApplyHold(LiveStatsSnapshot s)
        {
            string state = ShortState(s.HoldStatus);
            _holdState.Set(state);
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
            _holdWater.Set(off ? LiveStatRow.Disabled : c == null ? LiveStatRow.Unknown
                : c.Water == WaterHold.UpdateSkipped ? "Update skipped"
                : c.Water == WaterHold.PushBlocked ? "Unknown version: runs, pushes blocked"
                : "Not in this world");
        }

        private void ApplyWater(LiveStatsSnapshot s)
        {
            string state = ShortState(s.WaterStatus);
            bool wanted = s.WaterStationOn || s.WaterDryLandOn || s.WaterShipLimitOn || s.WaterHalfRateOn || s.WaterFastOn;
            bool active = state == ActiveState;
            _waterState.Set(state);

            string fast = !s.WaterFastOn ? LiveStatRow.Disabled
                : !active ? LiveStatRow.Unknown
                : s.FastStatus.StartsWith("Active", StringComparison.Ordinal) ? ActiveState : "Switched itself off";
            _fastState.Set(fast);
            _water.SetProblem(state == NotRunning ? s.WaterStatus : fast == "Switched itself off" ? s.FastStatus : "");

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

        /// <summary>The skipped session components by their checkbox names, one a line.</summary>
        private static string TrimNames(string skipped) => skipped
            .Replace("MyPlanetaryEncountersGenerator", "Planetary encounters")
            .Replace("MySessionComponentItemTriggeredContracts", "Item-triggered contracts")
            .Replace("MySessionComponentGridTriggeredContracts", "Grid-triggered contracts")
            .Replace("MyContractRiskSessionComponent", "Contract risk")
            .Replace(", ", "\n");

        private const string ActiveState = "Active";
        private const string OffState = "Off";
        private const string NotRunning = "Not running";

        /// <summary>A module's status line in two words. Every line that is not Active, Off or Waiting says why it does not run.</summary>
        public static string ShortState(string status)
        {
            if (status.StartsWith("Active", StringComparison.Ordinal)) return ActiveState;
            if (status == "Off.") return OffState;
            if (status.StartsWith("Waiting", StringComparison.Ordinal) || status == "Not running.") return "Waiting for a world";
            return NotRunning;
        }

        private static void Put(LiveStatRow row, bool on, long? value) =>
            row.Set(!on ? LiveStatRow.Disabled : value is >= 0 ? value.Value.ToString("N0", CultureInfo.InvariantCulture) : LiveStatRow.Unknown);

        private static void PutRate(LiveStatRow row, bool on, double value) =>
            row.Set(!on ? LiveStatRow.Disabled : value >= 0 ? value.ToString("N0", CultureInfo.InvariantCulture) : LiveStatRow.Unknown);
    }
}
