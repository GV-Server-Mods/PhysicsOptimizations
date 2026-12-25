using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace PhysicsOptimizer.Tests
{
    /// <summary>
    /// While PhysicsOptimizer.cfg is broken nothing may write it (GVK-Settings#916, PR #5 review): every settings
    /// control is locked, and the old Torch wrapper is retired so a change cannot auto-save over the file.
    /// </summary>
    public class SettingsLockTests
    {
        private const string EditableGate = "{Binding ConfigEditable}";

        // Attributes that write a setting back when the admin edits the control
        private static readonly HashSet<string> InputAttributes = new HashSet<string>
        {
            "IsChecked", "Value", "SelectedItem", "SelectedValue", "SelectedIndex"
        };

        private static string PluginFolder()
        {
            var dir = new DirectoryInfo(System.AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "PhysicsOptimizations", "manifest.xml"))) dir = dir.Parent;
            Assert.NotNull(dir);
            return Path.Combine(dir.FullName, "PhysicsOptimizations");
        }

        private static string Read(string relative) => File.ReadAllText(Path.Combine(PluginFolder(), relative));

        private static bool WritesSetting(XAttribute attribute)
        {
            if (!attribute.Value.StartsWith("{Binding Config.")) return false;
            string name = attribute.Name.LocalName;
            if (InputAttributes.Contains(name)) return true;
            return name == "Text" && attribute.Parent.Name.LocalName == "TextBox";
        }

        [Fact]
        public void Every_settings_control_is_locked_while_the_file_is_broken()
        {
            XDocument xaml = XDocument.Parse(Read(Path.Combine("Views", "PhysicsOptimizerControl.xaml")));
            List<string> unlocked = xaml.Descendants()
                .SelectMany(e => e.Attributes())
                .Where(WritesSetting)
                .Where(a => !a.Parent.AncestorsAndSelf().Any(e => (string)e.Attribute("IsEnabled") == EditableGate))
                .Select(a => $"{a.Parent.Name.LocalName} {a.Name.LocalName}=\"{a.Value}\"")
                .ToList();

            Assert.True(unlocked.Count == 0, "Not gated on ConfigEditable: " + string.Join("; ", unlocked));
        }

        [Fact]
        public void A_kept_or_replaced_wrapper_is_retired_so_it_cannot_auto_save()
        {
            string plugin = Read("PhysicsOptimizerPlugin.cs");
            string keepCurrent = Regex.Match(plugin, @"case ConfigLoadOutcome\.KeepCurrent:(.*?)return false;", RegexOptions.Singleline).Groups[1].Value;
            string replace = Regex.Match(plugin, @"private void ReplaceConfig\((.*?)\n        }", RegexOptions.Singleline).Groups[1].Value;

            Assert.Contains("RetireConfigWrapper(previous)", keepCurrent);
            Assert.Contains("RetireConfigWrapper(previous)", replace);
        }
    }
}
