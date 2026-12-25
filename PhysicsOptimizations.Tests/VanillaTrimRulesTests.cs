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
}
