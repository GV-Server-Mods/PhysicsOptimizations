using System;
using System.Xml.Serialization;
using Torch;
using Torch.Views;

namespace PhysicsOptimizer.Config
{
    public enum ThrusterDamageMode
    {
        Optimized = 0,
        VanillaLike = 1
    }

    public class PhysicsOptimizerConfig : ViewModel
    {
        // --- General Settings ---
        private bool _enabled = true;
        private bool _enablePhysicsOptimizations = true;
        private bool _enableDebugLogging = false;
        private bool _enablePeriodicConsoleTelemetry = true;
        private int _consoleTelemetryIntervalSeconds = 30;

        // Logging specific modules
        private bool _logGridDefender = false;
        private bool _logThrusterClearance = false;
        private bool _logMissileDefense = false;
        private bool _logVoxelNormals = false;

        // --- Chat & Notification Settings ---
        private bool _enableHourlyChatDigest = true;
        private bool _enablePushApartPlayerNotification = true;
        private bool _enablePmwFactionTelemetry = true;
        private int _chatNotificationCooldownSeconds = 30;
        private int _uiRefreshIntervalMs = 500;

        // --- Module 1: Wheel & Suspension ---
        private bool _enableWheelOptimizer = true;
        private bool _enableWheelCollisionFilter = true;
        private bool _sleepParkedRovers = true;
        private float _roverSleepDelaySeconds = 2.0f;
        private float _roverSleepLinearThreshold = 0.3f; // m/s
        private float _roverSleepAngularThreshold = 0.05f; // rad/s
        private float _roverWakeLinearThreshold = 1.0f; // m/s
        private float _roverWakeAngularThreshold = 0.15f; // rad/s
        private int _roverWakeConsecutiveSamples = 2; // 0.5s samples

        // --- Module 2: Rigid Body Sleeping ---
        private bool _enableRigidBodySleep = true;
        private float _sleepLinearVelocityThreshold = 0.05f; // m/s
        private float _sleepAngularVelocityThreshold = 0.01f; // rad/s
        private int _idleSecondsBeforeSleep = 3;
        // Quiet terrain sleep: only deep or moving terrain contact blocks sleep (off until proven on the test server)
        private bool _enableQuietTerrainSleep = false;
        private float _quietContactMaxDepth = 0.05f; // m, capped by push-apart's own depths
        private float _quietContactMaxSpeed = 0.10f; // m/s
        // Thrust sleep: a craft standing on something may sleep while its thrusters carry part of its weight (GVK-Settings#990)
        private bool _enableThrustSleep = false;

        // --- Concealed Craft Hold (needs the Concealment plugin) ---
        private bool _enableConcealedHold = false;

        // --- Module 3: Floating Objects & Ore ---
        private bool _enableOreMerge = true;
        private bool _autoMergeNearbyOre = true;
        private float _oreMergeRadiusMeters = 3.0f;
        private int _oreMergeIntervalTicks = 120;

        // --- Water Mod ---
        private bool _enableWaterStationLimit = true;
        private int _waterStationCheckSeconds = 10;
        private bool _enableWaterDryLandSkip = false;
        private bool _enableWaterShipDamageLimit = true;
        private bool _enableWaterHalfRateShips = false;
        private bool _enableWaterFastCheck = false;

        // --- Module 4: Subgrid Constraints ---
        private bool _enableSubgridStabilizer = true;
        private bool _enableSubgridStabilization = true;
        private float _subgridRestVelocityThreshold = 0.005f;
        private int _subgridRestFramesThreshold = 60;
        private bool _maskSmallUtilitySubgrids = true;
        private int _maskSmallUtilitySubgridMaxBlocks = 10;

        // --- Module 5: Adaptive TOI / Collision Detection ---
        private bool _enableAdaptiveCollision = true;
        private bool _enableSpeedThresholds = true;
        private float _continuousCollisionSpeedThreshold = 40.0f;
        private float _discreteCollisionSpeedThreshold = 15.0f;
        private bool _revertNearOtherDynamicGrids = true;
        private float _dynamicGridProximityRevertDistanceMeters = 500.0f;
        private bool _enableAltitudeTOIReversion = true;
        private float _continuousAltitudeThreshold = 50.0f;
        private bool _enforceDiscreteLargeGrids = false;
        private int _discreteLargeGridMinBlocks = 20;
        private bool _enforceDiscreteSmallGrids = false;
        private int _discreteSmallGridMinBlocks = 40;

        // --- Tree & Flora Physics Optimizer ---
        private bool _disableTreePhysics = true;

        // --- Thruster Clearance Optimizer ---
        private bool _enableThrusterClearance = true;
        private ThrusterDamageMode _thrusterDamageMode = ThrusterDamageMode.Optimized;

        // --- Ship, Rover & Station Protection ---
        private bool _enableGridDefender = true;
        private float _collisionSpeedThreshold = 110.0f;
        private bool _protectAgainstRamming = true;
        private bool _protectAgainstVoxels = true;
        private bool _protectStaticGrids = true;
        private bool _protectSubgrids = true;
        private bool _protectAgainstFloatingObjects = true;
        private bool _suppressVoxelCutoutExplosions = true;

        // --- Player-Made Missiles (PMWs) ---
        private bool _allowPMWDamage = true;
        private bool _exemptPilotedFromMissileStatus = true;
        private int _pmwMinBlocksSmallGrid = 4;
        private int _pmwMaxBlocksSmallGrid = 150;
        private int _pmwMinBlocksLargeGrid = 3;
        private int _pmwMaxBlocksLargeGrid = 50;
        private float _pmwMinVelocity = 20.0f;

        // --- Layered Armor Occlusion ---
        private bool _enableLayeredArmorOcclusion = true;
        private bool _armorOnlyOcclusion = true;
        private float _voxelDeformationScale = 1.0f;

        // --- Group 4: Separation & Voxel Arbitrator ---
        private bool _enableVoxelNormalArbitrator = true;
        private bool _enablePushApartSeparation = true;
        private int _pushApartThreshold = 25;
        private float _pushApartDistance = 0.5f;
        private int _pushApartMaxAttempts = 3;
        private bool _convertToStaticOnPushApartGiveUp = true;
        private bool _enablePushApartDebugDraw = false;
        private int _pushApartClangRateThreshold = 500;
        private float _pushApartEmbeddedDepth = 0.20f;
        private float _pushApartMaxDrift = 1.5f;
        private float _pushApartMaxNudgeDistance = 2.0f;
        private float _pushApartSizePercent = 10.0f; // % of the ship's width, 0 = the fixed distances
        private bool _enableVoxelNormalArbitratorDebugDraw = false;
        private bool _logPushApartDiagnostics = false;
        private bool _logPushApartStationConversion = true;

        private bool _excludeWheelSubgridsFromPushApart = true;
        private bool _excludeWheelSubgridsFromSubgridStabilizer = true;

        // --- Group 5: Player & Admin Vehicle Rescue ---
        private bool _enablePlayerRescue = true;
        private int _playerRescueCooldownSeconds = 300;
        private int _playerRescueCombatCooldownSeconds = 30;
        private int _playerRescueWarmupSeconds = 5;
        private float _playerRescueMaxSpeed = 2.0f;
        private float _playerRescueEnemyProximityMeters = 1000.0f;
        private float _playerRescuePushDistance = 2.5f;
        private bool _playerRescueRequireNearTerrainOrContact = true;
        private bool _playerRescueUprightFlipped = false;
        private float _playerRescueOnFootMaxDistanceMeters = 50.0f;
        private float _playerRescueMaxStaticObbDepthMeters = 4.0f;
        private bool _enableTerminalConvertToShipAutoRescue = true;

        // --- Server Grid Conversion ---
        private bool _enableServerConversionRights = true;

        // --- Keen Fixes & Timer Trigger Limit (moved from DePatch, GVK-Settings#774) ---
        private bool _enableColorPaletteGuard = true;
        private bool _enableModUpdateCheckFix = true;
        private bool _enableRefineryQueueTrim = true;
        private bool _enableTimerTriggerLimit = true;
        private int _timerTriggerMinIntervalTicks = 10;

        // --- Vanilla Trim ---
        private bool _enableVanillaTrim = true;
        private bool _trimPlanetaryEncounters = true;
        private bool _trimItemTriggeredContracts = true;
        private bool _trimGridTriggeredContracts = true;
        private bool _trimContractRisk = true;
        private bool _disableProceduralEncounters = true;
        private bool _trimWcVanillaTurretLogic = true;

        // --- Speed Gates & Rate Limits (Fallback) ---
        private float _minDrivingVelocity = 10.0f;
        private int _deformationCooldownFrames = 30;

        // ==========================================
        // General Properties
        // ==========================================
        public bool Enabled { get => _enabled; set => SetValue(ref _enabled, value); }
        public bool EnablePhysicsOptimizations { get => _enablePhysicsOptimizations; set => SetValue(ref _enablePhysicsOptimizations, value); }
        public bool EnableDebugLogging { get => _enableDebugLogging; set => SetValue(ref _enableDebugLogging, value); }
        public bool EnablePeriodicConsoleTelemetry { get => _enablePeriodicConsoleTelemetry; set => SetValue(ref _enablePeriodicConsoleTelemetry, value); }
        public int ConsoleTelemetryIntervalSeconds { get => _consoleTelemetryIntervalSeconds; set => SetValue(ref _consoleTelemetryIntervalSeconds, value); }

        public bool LogGridDefender { get => _logGridDefender; set => SetValue(ref _logGridDefender, value); }
        public bool LogThrusterClearance { get => _logThrusterClearance; set => SetValue(ref _logThrusterClearance, value); }
        public bool LogMissileDefense { get => _logMissileDefense; set => SetValue(ref _logMissileDefense, value); }
        public bool LogVoxelNormals { get => _logVoxelNormals; set => SetValue(ref _logVoxelNormals, value); }

        public bool EnableHourlyChatDigest { get => _enableHourlyChatDigest; set => SetValue(ref _enableHourlyChatDigest, value); }
        public bool EnablePushApartPlayerNotification { get => _enablePushApartPlayerNotification; set => SetValue(ref _enablePushApartPlayerNotification, value); }
        public bool EnablePmwFactionTelemetry { get => _enablePmwFactionTelemetry; set => SetValue(ref _enablePmwFactionTelemetry, value); }
        public int ChatNotificationCooldownSeconds
        {
            get => _chatNotificationCooldownSeconds;
            set => SetValue(ref _chatNotificationCooldownSeconds, Math.Max(5, Math.Min(3600, value)));
        }
        public int UiRefreshIntervalMs
        {
            get => _uiRefreshIntervalMs;
            set => SetValue(ref _uiRefreshIntervalMs, Math.Max(100, Math.Min(5000, value)));
        }

        public bool EnableWheelOptimizer { get => _enableWheelOptimizer; set => SetValue(ref _enableWheelOptimizer, value); }
        public bool EnableWheelCollisionFilter { get => _enableWheelCollisionFilter; set => SetValue(ref _enableWheelCollisionFilter, value); }
        public bool SleepParkedRovers { get => _sleepParkedRovers; set => SetValue(ref _sleepParkedRovers, value); }
        public float RoverSleepDelaySeconds { get => _roverSleepDelaySeconds; set => SetValue(ref _roverSleepDelaySeconds, value); }
        public float RoverSleepLinearThreshold { get => _roverSleepLinearThreshold; set => SetValue(ref _roverSleepLinearThreshold, value); }
        public float RoverSleepAngularThreshold { get => _roverSleepAngularThreshold; set => SetValue(ref _roverSleepAngularThreshold, value); }
        public float RoverWakeLinearThreshold { get => _roverWakeLinearThreshold; set => SetValue(ref _roverWakeLinearThreshold, value); }
        public float RoverWakeAngularThreshold { get => _roverWakeAngularThreshold; set => SetValue(ref _roverWakeAngularThreshold, value); }
        public int RoverWakeConsecutiveSamples { get => _roverWakeConsecutiveSamples; set => SetValue(ref _roverWakeConsecutiveSamples, value); }

        public bool EnableRigidBodySleep { get => _enableRigidBodySleep; set => SetValue(ref _enableRigidBodySleep, value); }
        public float SleepLinearVelocityThreshold { get => _sleepLinearVelocityThreshold; set => SetValue(ref _sleepLinearVelocityThreshold, value); }
        public float SleepAngularVelocityThreshold { get => _sleepAngularVelocityThreshold; set => SetValue(ref _sleepAngularVelocityThreshold, value); }
        public int IdleSecondsBeforeSleep { get => _idleSecondsBeforeSleep; set => SetValue(ref _idleSecondsBeforeSleep, value); }
        public bool EnableQuietTerrainSleep { get => _enableQuietTerrainSleep; set => SetValue(ref _enableQuietTerrainSleep, value); }
        public bool EnableThrustSleep { get => _enableThrustSleep; set => SetValue(ref _enableThrustSleep, value); }
        public float QuietContactMaxDepth
        {
            get => _quietContactMaxDepth;
            set => SetValue(ref _quietContactMaxDepth, Math.Max(0.0f, Math.Min(0.10f, value)));
        }
        public float QuietContactMaxSpeed
        {
            get => _quietContactMaxSpeed;
            set => SetValue(ref _quietContactMaxSpeed, Math.Max(0.01f, Math.Min(2.0f, value)));
        }

        public bool EnableConcealedHold { get => _enableConcealedHold; set => SetValue(ref _enableConcealedHold, value); }

        public bool EnableOreMerge { get => _enableOreMerge; set => SetValue(ref _enableOreMerge, value); }
        public bool AutoMergeNearbyOre { get => _autoMergeNearbyOre; set => SetValue(ref _autoMergeNearbyOre, value); }
        public float OreMergeRadiusMeters { get => _oreMergeRadiusMeters; set => SetValue(ref _oreMergeRadiusMeters, value); }
        public int OreMergeIntervalTicks { get => _oreMergeIntervalTicks; set => SetValue(ref _oreMergeIntervalTicks, value); }

        public bool EnableSubgridStabilizer { get => _enableSubgridStabilizer; set => SetValue(ref _enableSubgridStabilizer, value); }
        public bool EnableSubgridStabilization { get => _enableSubgridStabilization; set => SetValue(ref _enableSubgridStabilization, value); }
        public float SubgridRestVelocityThreshold { get => _subgridRestVelocityThreshold; set => SetValue(ref _subgridRestVelocityThreshold, value); }
        public int SubgridRestFramesThreshold { get => _subgridRestFramesThreshold; set => SetValue(ref _subgridRestFramesThreshold, value); }
        public bool MaskSmallUtilitySubgrids { get => _maskSmallUtilitySubgrids; set => SetValue(ref _maskSmallUtilitySubgrids, value); }
        public int MaskSmallUtilitySubgridMaxBlocks { get => _maskSmallUtilitySubgridMaxBlocks; set => SetValue(ref _maskSmallUtilitySubgridMaxBlocks, Math.Max(1, value)); }

        public bool EnableAdaptiveCollision { get => _enableAdaptiveCollision; set => SetValue(ref _enableAdaptiveCollision, value); }
        public bool EnableSpeedThresholds { get => _enableSpeedThresholds; set => SetValue(ref _enableSpeedThresholds, value); }
        public float ContinuousCollisionSpeedThreshold { get => _continuousCollisionSpeedThreshold; set => SetValue(ref _continuousCollisionSpeedThreshold, value); }
        public float DiscreteCollisionSpeedThreshold { get => _discreteCollisionSpeedThreshold; set => SetValue(ref _discreteCollisionSpeedThreshold, value); }
        public bool RevertNearOtherDynamicGrids { get => _revertNearOtherDynamicGrids; set => SetValue(ref _revertNearOtherDynamicGrids, value); }
        public float DynamicGridProximityRevertDistanceMeters { get => _dynamicGridProximityRevertDistanceMeters; set => SetValue(ref _dynamicGridProximityRevertDistanceMeters, Math.Max(10.0f, value)); }
        public bool EnableAltitudeTOIReversion { get => _enableAltitudeTOIReversion; set => SetValue(ref _enableAltitudeTOIReversion, value); }
        public float ContinuousAltitudeThreshold { get => _continuousAltitudeThreshold; set => SetValue(ref _continuousAltitudeThreshold, value); }
        public bool EnforceDiscreteLargeGrids { get => _enforceDiscreteLargeGrids; set => SetValue(ref _enforceDiscreteLargeGrids, value); }
        public int DiscreteLargeGridMinBlocks { get => _discreteLargeGridMinBlocks; set => SetValue(ref _discreteLargeGridMinBlocks, Math.Max(0, value)); }
        public bool EnforceDiscreteSmallGrids { get => _enforceDiscreteSmallGrids; set => SetValue(ref _enforceDiscreteSmallGrids, value); }
        public int DiscreteSmallGridMinBlocks { get => _discreteSmallGridMinBlocks; set => SetValue(ref _discreteSmallGridMinBlocks, Math.Max(0, value)); }

        public bool DisableTreePhysics { get => _disableTreePhysics; set => SetValue(ref _disableTreePhysics, value); }
        public bool EnableThrusterClearance { get => _enableThrusterClearance; set => SetValue(ref _enableThrusterClearance, value); }

        public ThrusterDamageMode ThrusterDamageMode
        {
            get => _thrusterDamageMode;
            set
            {
                SetValue(ref _thrusterDamageMode, value);
                OnPropertyChanged(nameof(IsThrusterModeOptimized));
                OnPropertyChanged(nameof(IsThrusterModeVanillaLike));
            }
        }

        [XmlIgnore]
        public bool IsThrusterModeOptimized
        {
            get => _thrusterDamageMode == ThrusterDamageMode.Optimized;
            set { if (value) ThrusterDamageMode = ThrusterDamageMode.Optimized; }
        }

        [XmlIgnore]
        public bool IsThrusterModeVanillaLike
        {
            get => _thrusterDamageMode == ThrusterDamageMode.VanillaLike;
            set { if (value) ThrusterDamageMode = ThrusterDamageMode.VanillaLike; }
        }

        public bool EnableGridDefender { get => _enableGridDefender; set => SetValue(ref _enableGridDefender, value); }
        public float MaxDeformationVelocity { get => _collisionSpeedThreshold; set => SetValue(ref _collisionSpeedThreshold, Math.Max(0.0f, value)); }
        public bool ProtectShipsAgainstRamming
        {
            get => _protectAgainstRamming;
            set
            {
                SetValue(ref _protectAgainstRamming, value);
                OnPropertyChanged(nameof(IsSpeedGatesApplicable));
            }
        }
        public bool ProtectShipsAgainstVoxels
        {
            get => _protectAgainstVoxels;
            set
            {
                SetValue(ref _protectAgainstVoxels, value);
                OnPropertyChanged(nameof(IsSpeedGatesApplicable));
            }
        }
        public bool ProtectStaticGrids
        {
            get => _protectStaticGrids;
            set
            {
                SetValue(ref _protectStaticGrids, value);
                OnPropertyChanged(nameof(IsSpeedGatesApplicable));
            }
        }
        public bool ProtectSubgrids { get => _protectSubgrids; set => SetValue(ref _protectSubgrids, value); }
        public bool ProtectAgainstFloatingObjects { get => _protectAgainstFloatingObjects; set => SetValue(ref _protectAgainstFloatingObjects, value); }
        public bool SuppressAllVoxelExplosionDamage { get => _suppressVoxelCutoutExplosions; set => SetValue(ref _suppressVoxelCutoutExplosions, value); }

        public bool AllowMissileDamage { get => _allowPMWDamage; set => SetValue(ref _allowPMWDamage, value); }
        public bool ExemptPilotedFromMissileStatus { get => _exemptPilotedFromMissileStatus; set => SetValue(ref _exemptPilotedFromMissileStatus, value); }
        public int SmallGridMissileMinBlocks
        {
            get => _pmwMinBlocksSmallGrid;
            set
            {
                SetValue(ref _pmwMinBlocksSmallGrid, Math.Max(1, value));
                if (_pmwMaxBlocksSmallGrid < _pmwMinBlocksSmallGrid)
                {
                    SmallGridMissileMaxBlocks = _pmwMinBlocksSmallGrid;
                }
            }
        }
        public int SmallGridMissileMaxBlocks
        {
            get => _pmwMaxBlocksSmallGrid;
            set => SetValue(ref _pmwMaxBlocksSmallGrid, Math.Max(_pmwMinBlocksSmallGrid, value));
        }
        public int LargeGridMissileMinBlocks
        {
            get => _pmwMinBlocksLargeGrid;
            set
            {
                SetValue(ref _pmwMinBlocksLargeGrid, Math.Max(1, value));
                if (_pmwMaxBlocksLargeGrid < _pmwMinBlocksLargeGrid)
                {
                    LargeGridMissileMaxBlocks = _pmwMinBlocksLargeGrid;
                }
            }
        }
        public int LargeGridMissileMaxBlocks
        {
            get => _pmwMaxBlocksLargeGrid;
            set => SetValue(ref _pmwMaxBlocksLargeGrid, Math.Max(_pmwMinBlocksLargeGrid, value));
        }
        public float MissileMinVelocity { get => _pmwMinVelocity; set => SetValue(ref _pmwMinVelocity, Math.Max(0.0f, value)); }

        public bool EnableLayeredArmorOcclusion { get => _enableLayeredArmorOcclusion; set => SetValue(ref _enableLayeredArmorOcclusion, value); }
        public bool ArmorOnlyOcclusion { get => _armorOnlyOcclusion; set => SetValue(ref _armorOnlyOcclusion, value); }
        public float DeformationMultiplier
        {
            get => _voxelDeformationScale;
            set => SetValue(ref _voxelDeformationScale, Math.Max(0.0f, Math.Min(1.0f, value)));
        }

        public bool EnableVoxelNormalArbitrator { get => _enableVoxelNormalArbitrator; set => SetValue(ref _enableVoxelNormalArbitrator, value); }
        public bool EnablePushApart { get => _enablePushApartSeparation; set => SetValue(ref _enablePushApartSeparation, value); }
        public int PushApartThreshold
        {
            get => _pushApartThreshold;
            set => SetValue(ref _pushApartThreshold, Math.Max(0, value));
        }
        public float PushApartDistance
        {
            get => _pushApartDistance;
            set => SetValue(ref _pushApartDistance, Math.Max(0.0f, Math.Min(5.0f, value)));
        }
        public int PushApartMaxAttempts
        {
            get => _pushApartMaxAttempts;
            set => SetValue(ref _pushApartMaxAttempts, Math.Max(0, Math.Min(1000, value)));
        }
        public bool ConvertToStaticOnPushApartGiveUp { get => _convertToStaticOnPushApartGiveUp; set => SetValue(ref _convertToStaticOnPushApartGiveUp, value); }
        public bool EnablePushApartDebugDraw { get => _enablePushApartDebugDraw; set => SetValue(ref _enablePushApartDebugDraw, value); }
        public int PushApartClangRateThreshold
        {
            get => _pushApartClangRateThreshold;
            set => SetValue(ref _pushApartClangRateThreshold, Math.Max(0, Math.Min(10000, value)));
        }
        public float PushApartEmbeddedDepth
        {
            get => _pushApartEmbeddedDepth;
            set => SetValue(ref _pushApartEmbeddedDepth, Math.Max(0.0f, Math.Min(5.0f, value)));
        }
        public float PushApartMaxDrift
        {
            get => _pushApartMaxDrift;
            set => SetValue(ref _pushApartMaxDrift, Math.Max(0.0f, Math.Min(20.0f, value)));
        }
        public float PushApartMaxNudgeDistance
        {
            get => _pushApartMaxNudgeDistance;
            set => SetValue(ref _pushApartMaxNudgeDistance, Math.Max(0.0f, Math.Min(10.0f, value)));
        }
        public float PushApartSizePercent
        {
            get => _pushApartSizePercent;
            set => SetValue(ref _pushApartSizePercent, Math.Max(0.0f, Math.Min(25.0f, value)));
        }
        public bool ExcludeWheelSubgridsFromPushApart { get => _excludeWheelSubgridsFromPushApart; set => SetValue(ref _excludeWheelSubgridsFromPushApart, value); }
        public bool ExcludeWheelSubgridsFromSubgridStabilizer { get => _excludeWheelSubgridsFromSubgridStabilizer; set => SetValue(ref _excludeWheelSubgridsFromSubgridStabilizer, value); }
        public bool EnableVoxelNormalArbitratorDebugDraw { get => _enableVoxelNormalArbitratorDebugDraw; set => SetValue(ref _enableVoxelNormalArbitratorDebugDraw, value); }
        public bool LogPushApartDiagnostics { get => _logPushApartDiagnostics; set => SetValue(ref _logPushApartDiagnostics, value); }
        public bool LogPushApartStationConversion { get => _logPushApartStationConversion; set => SetValue(ref _logPushApartStationConversion, value); }

        // --- Group 5: Player & Admin Vehicle Rescue ---
        public bool EnablePlayerRescue { get => _enablePlayerRescue; set => SetValue(ref _enablePlayerRescue, value); }
        public int PlayerRescueCooldownSeconds
        {
            get => _playerRescueCooldownSeconds;
            set => SetValue(ref _playerRescueCooldownSeconds, Math.Max(0, Math.Min(3600, value)));
        }
        public int PlayerRescueCombatCooldownSeconds
        {
            get => _playerRescueCombatCooldownSeconds;
            set => SetValue(ref _playerRescueCombatCooldownSeconds, Math.Max(0, Math.Min(600, value)));
        }
        public int PlayerRescueWarmupSeconds
        {
            get => _playerRescueWarmupSeconds;
            set => SetValue(ref _playerRescueWarmupSeconds, Math.Max(0, Math.Min(60, value)));
        }
        public float PlayerRescueMaxSpeed
        {
            get => _playerRescueMaxSpeed;
            set => SetValue(ref _playerRescueMaxSpeed, Math.Max(0.0f, Math.Min(50.0f, value)));
        }
        public float PlayerRescueEnemyProximityMeters
        {
            get => _playerRescueEnemyProximityMeters;
            set => SetValue(ref _playerRescueEnemyProximityMeters, Math.Max(0.0f, Math.Min(10000.0f, value)));
        }
        public float PlayerRescuePushDistance
        {
            get => _playerRescuePushDistance;
            set => SetValue(ref _playerRescuePushDistance, Math.Max(0.1f, Math.Min(20.0f, value)));
        }
        public bool PlayerRescueRequireNearTerrainOrContact { get => _playerRescueRequireNearTerrainOrContact; set => SetValue(ref _playerRescueRequireNearTerrainOrContact, value); }
        public bool PlayerRescueUprightFlipped { get => _playerRescueUprightFlipped; set => SetValue(ref _playerRescueUprightFlipped, value); }
        public float PlayerRescueOnFootMaxDistanceMeters
        {
            get => _playerRescueOnFootMaxDistanceMeters;
            set => SetValue(ref _playerRescueOnFootMaxDistanceMeters, Math.Max(1.0f, Math.Min(500.0f, value)));
        }
        public float PlayerRescueMaxStaticObbDepthMeters
        {
            get => _playerRescueMaxStaticObbDepthMeters;
            set => SetValue(ref _playerRescueMaxStaticObbDepthMeters, Math.Max(0.5f, Math.Min(20.0f, value)));
        }
        public bool EnableTerminalConvertToShipAutoRescue { get => _enableTerminalConvertToShipAutoRescue; set => SetValue(ref _enableTerminalConvertToShipAutoRescue, value); }

        // --- Server Grid Conversion ---
        public bool EnableServerConversionRights { get => _enableServerConversionRights; set => SetValue(ref _enableServerConversionRights, value); }

        // --- Keen Fixes & Timer Trigger Limit ---
        public bool EnableColorPaletteGuard { get => _enableColorPaletteGuard; set => SetValue(ref _enableColorPaletteGuard, value); }
        public bool EnableModUpdateCheckFix { get => _enableModUpdateCheckFix; set => SetValue(ref _enableModUpdateCheckFix, value); }
        public bool EnableRefineryQueueTrim { get => _enableRefineryQueueTrim; set => SetValue(ref _enableRefineryQueueTrim, value); }
        public bool EnableTimerTriggerLimit { get => _enableTimerTriggerLimit; set => SetValue(ref _enableTimerTriggerLimit, value); }
        public int TimerTriggerMinIntervalTicks
        {
            get => _timerTriggerMinIntervalTicks;
            set => SetValue(ref _timerTriggerMinIntervalTicks, Math.Max(1, Math.Min(600, value)));
        }

        // --- Water Mod ---
        public bool EnableWaterStationLimit { get => _enableWaterStationLimit; set => SetValue(ref _enableWaterStationLimit, value); }
        public int WaterStationCheckSeconds
        {
            get => _waterStationCheckSeconds;
            set => SetValue(ref _waterStationCheckSeconds, Math.Max(1, Math.Min(60, value)));
        }
        public bool EnableWaterDryLandSkip { get => _enableWaterDryLandSkip; set => SetValue(ref _enableWaterDryLandSkip, value); }
        public bool EnableWaterShipDamageLimit { get => _enableWaterShipDamageLimit; set => SetValue(ref _enableWaterShipDamageLimit, value); }
        public bool EnableWaterHalfRateShips { get => _enableWaterHalfRateShips; set => SetValue(ref _enableWaterHalfRateShips, value); }
        public bool EnableWaterFastCheck { get => _enableWaterFastCheck; set => SetValue(ref _enableWaterFastCheck, value); }

        // --- Vanilla Trim ---
        public bool EnableVanillaTrim { get => _enableVanillaTrim; set => SetValue(ref _enableVanillaTrim, value); }
        public bool TrimPlanetaryEncounters { get => _trimPlanetaryEncounters; set => SetValue(ref _trimPlanetaryEncounters, value); }
        public bool TrimItemTriggeredContracts { get => _trimItemTriggeredContracts; set => SetValue(ref _trimItemTriggeredContracts, value); }
        public bool TrimGridTriggeredContracts { get => _trimGridTriggeredContracts; set => SetValue(ref _trimGridTriggeredContracts, value); }
        public bool TrimContractRisk { get => _trimContractRisk; set => SetValue(ref _trimContractRisk, value); }
        public bool DisableProceduralEncounters { get => _disableProceduralEncounters; set => SetValue(ref _disableProceduralEncounters, value); }
        public bool TrimWcVanillaTurretLogic { get => _trimWcVanillaTurretLogic; set => SetValue(ref _trimWcVanillaTurretLogic, value); }

        public float MinDrivingVelocity
        {
            get => _minDrivingVelocity;
            set => SetValue(ref _minDrivingVelocity, Math.Max(0.0f, value));
        }
        public int DeformationCooldownFrames
        {
            get => _deformationCooldownFrames;
            set => SetValue(ref _deformationCooldownFrames, Math.Max(0, value));
        }

        [XmlIgnore]
        public bool IsSpeedGatesApplicable => !ProtectShipsAgainstRamming || !ProtectShipsAgainstVoxels || !ProtectStaticGrids;
    }
}
