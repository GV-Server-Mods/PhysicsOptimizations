using PhysicsOptimizer.Config;
using Xunit;

namespace PhysicsOptimizer.Tests
{
    /// <summary>A broken config file never falls back to the defaults (GVK-Settings#916).</summary>
    public class ConfigLoadRulesTests
    {
        [Fact]
        public void Broken_file_at_startup_runs_with_everything_off()
        {
            Assert.Equal(ConfigLoadOutcome.AllOff, ConfigLoadRules.Decide(fileExists: true, fileParsed: false, hasRunningConfig: false));
        }

        [Fact]
        public void Broken_file_on_reload_keeps_the_running_settings()
        {
            Assert.Equal(ConfigLoadOutcome.KeepCurrent, ConfigLoadRules.Decide(true, false, true));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Clean_file_is_used(bool hasRunningConfig)
        {
            Assert.Equal(ConfigLoadOutcome.UseFile, ConfigLoadRules.Decide(true, true, hasRunningConfig));
        }

        [Fact]
        public void Missing_file_writes_the_defaults()
        {
            Assert.Equal(ConfigLoadOutcome.CreateDefaults, ConfigLoadRules.Decide(false, false, false));
        }

        [Theory]
        [InlineData(ConfigLoadOutcome.KeepCurrent, true)]   // broke mid-session: running settings stay, file untouched
        [InlineData(ConfigLoadOutcome.AllOff, true)]        // broken at startup
        [InlineData(ConfigLoadOutcome.UseFile, false)]
        [InlineData(ConfigLoadOutcome.CreateDefaults, false)]
        public void A_broken_file_is_locked_until_a_reload_reads_it_cleanly(ConfigLoadOutcome outcome, bool locked)
        {
            Assert.Equal(locked, ConfigLoadRules.LocksFile(outcome));
        }

        [Fact]
        public void Fixing_the_file_after_a_broken_start_unlocks_it()
        {
            Assert.True(ConfigLoadRules.LocksFile(ConfigLoadRules.Decide(fileExists: true, fileParsed: false, hasRunningConfig: false)));
            Assert.False(ConfigLoadRules.LocksFile(ConfigLoadRules.Decide(fileExists: true, fileParsed: true, hasRunningConfig: false)));
        }
    }
}
