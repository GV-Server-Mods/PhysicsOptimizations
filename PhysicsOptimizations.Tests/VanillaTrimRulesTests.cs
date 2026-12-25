using PhysicsOptimizer.Modules;
using Xunit;

namespace PhysicsOptimizer.Tests
{
    public class VanillaTurretTrimTests
    {
        [Fact]
        public void Server_without_weaponcore_keeps_vanilla_turrets_working_by_default()
        {
            // Default switches all on; WeaponCore absent.
            Assert.False(VanillaTrimRules.WcTurretTrimActive(master: true, vanillaTrim: true, turretTrim: true, weaponCoreLoaded: false));
        }

        [Fact]
        public void Weaponcore_server_trims_with_default_switches()
        {
            Assert.True(VanillaTrimRules.WcTurretTrimActive(true, true, true, weaponCoreLoaded: true));
        }

        [Theory]
        [InlineData(false, true, true)]
        [InlineData(true, false, true)]
        [InlineData(true, true, false)]
        public void Any_switch_off_stops_the_turret_trim(bool master, bool vanillaTrim, bool turretTrim)
        {
            Assert.False(VanillaTrimRules.WcTurretTrimActive(master, vanillaTrim, turretTrim, weaponCoreLoaded: true));
        }
    }

    public class EncounterDensityTrimTests
    {
        [Fact]
        public void Save_keeps_the_world_value_but_joining_players_get_0()
        {
            Assert.Equal(0.1f, VanillaTrimRules.CheckpointEncounterDensity(isClientRequest: false, checkpointValue: 0f, forcedFrom: 0.1f));
            Assert.Equal(0f, VanillaTrimRules.CheckpointEncounterDensity(isClientRequest: true, checkpointValue: 0f, forcedFrom: 0.1f));
        }

        [Fact]
        public void Checkpoint_untouched_when_not_forced_this_session()
        {
            Assert.Equal(0f, VanillaTrimRules.CheckpointEncounterDensity(false, 0f, forcedFrom: 0f));
            Assert.Equal(0.5f, VanillaTrimRules.CheckpointEncounterDensity(false, 0.5f, forcedFrom: 0.1f));
        }

        [Fact]
        public void World_keeps_its_own_density_while_the_generator_runs_without_encounters()
        {
            // The world set 0.1; the trim zeroed it for the generator and put 0.1 back for the save.
            Assert.Equal(0f, VanillaTrimRules.EffectiveEncounterDensity(worldSetting: 0.1f, forcedOffThisSession: true));
            Assert.Equal(0.1f, VanillaTrimRules.EffectiveEncounterDensity(0.1f, forcedOffThisSession: false));
        }

        [Fact]
        public void Tracking_stops_only_when_no_generator_module_can_produce_anything()
        {
            float encounters = VanillaTrimRules.EffectiveEncounterDensity(0.35f, forcedOffThisSession: true);
            Assert.True(VanillaTrimRules.GeneratorHasNothingToDo(economy: false, asteroidDensity: 0f, effectiveEncounterDensity: encounters));
            Assert.False(VanillaTrimRules.GeneratorHasNothingToDo(economy: true, asteroidDensity: 0f, effectiveEncounterDensity: 0f));
            Assert.False(VanillaTrimRules.GeneratorHasNothingToDo(false, asteroidDensity: 0.1f, effectiveEncounterDensity: 0f));
            Assert.False(VanillaTrimRules.GeneratorHasNothingToDo(false, 0f, effectiveEncounterDensity: 0.35f));
        }
    }
}
