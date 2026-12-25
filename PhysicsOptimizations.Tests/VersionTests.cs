using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace PhysicsOptimizer.Tests
{
    /// <summary>The release version is written in several places; they must agree (2.1.0 review).</summary>
    public class VersionTests
    {
        private static string PluginFolder()
        {
            var dir = new DirectoryInfo(System.AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "PhysicsOptimizations", "manifest.xml"))) dir = dir.Parent;
            Assert.NotNull(dir);
            return Path.Combine(dir.FullName, "PhysicsOptimizations");
        }

        private static string Read(string relative) => File.ReadAllText(Path.Combine(PluginFolder(), relative));

        [Fact]
        public void Manifest_project_log_line_and_status_commands_carry_the_same_version()
        {
            string manifest = Regex.Match(Read("manifest.xml"), "<Version>([^<]+)</Version>").Groups[1].Value;
            string project = Regex.Match(Read("PhysicsOptimizer.csproj"), "<Version>([^<]+)</Version>").Groups[1].Value;
            Assert.False(string.IsNullOrEmpty(manifest));
            Assert.Equal(manifest, project);
            Assert.Contains("Plugin v" + manifest + " initialized", Read("PhysicsOptimizerPlugin.cs"));
            Assert.Contains("Status v" + manifest + "]", Read(Path.Combine("Commands", "PhysicsOptimizerCommands.cs")));
            Assert.Contains("Telemetry v" + manifest + "]", Read(Path.Combine("Commands", "PhysicsOptimizerCommands.cs")));
            Assert.Contains("Physics Optimizer v" + manifest, Read(Path.Combine("Views", "PhysicsOptimizerControl.xaml")));
        }
    }
}
