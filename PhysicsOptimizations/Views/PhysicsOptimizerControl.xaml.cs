using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PhysicsOptimizer.Utils;

namespace PhysicsOptimizer.Views
{
    public partial class PhysicsOptimizerControl : UserControl
    {
        private const string LogSource = "UI";
        private PhysicsOptimizerPlugin Plugin { get; }
        private readonly DispatcherTimer _telemetryTimer;

        // Rolling graph circular buffers: one reading per refresh
        private const int HistorySamples = 60;
        private readonly float[] _simSpeedHistory = new float[HistorySamples];
        private readonly double[] _contactRateHistory = new double[HistorySamples];
        private readonly int[] _clangRateHistory = new int[HistorySamples];
        private int _historyCount;
        private int _historyHead;

        private readonly Services.RecentLow _simSpeedLow = new();
        private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();

        public PhysicsOptimizerControl()
        {
            InitializeComponent();
            // Each visit starts at the top. IsTabStop in the XAML keeps WPF's focus move from scrolling further down.
            TelemetryScroll.IsVisibleChanged += (s, e) => { if ((bool)e.NewValue) TelemetryScroll.ScrollToTop(); };

            int intervalMs = Plugin?.Config?.UiRefreshIntervalMs ?? 500;
            _telemetryTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(intervalMs)
            };
            _telemetryTimer.Tick += (s, e) =>
            {
                if (Plugin?.Config != null)
                {
                    int targetMs = Plugin.Config.UiRefreshIntervalMs;
                    if (targetMs > 0 && Math.Abs(_telemetryTimer.Interval.TotalMilliseconds - targetMs) > 10)
                    {
                        _telemetryTimer.Interval = TimeSpan.FromMilliseconds(targetMs);
                        // Readings taken at the old rate would not match the span shown
                        ClearHistory();
                        ShowGraphSpan();
                    }
                }
                Plugin?.DefenseStats?.NotifyAll();
                Services.LiveStatsSnapshot stats = Services.LiveStatsReader.Read(Plugin);
                stats.SimSpeedLow = TrackSimSpeedLow();
                Plugin?.LiveStats.Apply(stats);
                Plugin?.CostMeter?.RefreshStatus();

                if (PhysicsOptimizerPlugin.IsServerOnline)
                {
                    // Paused or just unpaused: the sim speed is a leftover, so the graph holds instead of drawing lag
                    if (PhysicsOptimizerPlugin.GetSimRunState() != Services.SimRunState.Running) return;

                    float speed = Plugin?.Telemetry?.ServerSimulationSpeed ?? 1.0f;
                    double contactRate = Plugin?.DefenseStats?.ContactCallbacksPerSecond ?? 0.0;
                    int topRate = Plugin?.DefenseStats?.TopOffender?.CurrentRate ?? 0;
                    AddHistorySample(speed, contactRate, topRate);
                    RedrawGraph();
                }
                else if (_historyCount > 0)
                {
                    ClearHistory();
                }
            };

            Loaded += (s, e) => _telemetryTimer.Start();
            Unloaded += (s, e) => _telemetryTimer.Stop();
        }

        private float TrackSimSpeedLow()
        {
            double now = _clock.Elapsed.TotalSeconds;
            if (!PhysicsOptimizerPlugin.IsServerOnline) _simSpeedLow.Clear();
            else if (PhysicsOptimizerPlugin.GetSimRunState() == Services.SimRunState.Running)
                _simSpeedLow.Add(now, Plugin?.Telemetry?.ServerSimulationSpeed ?? 1.0f);
            return _simSpeedLow.Lowest(now);
        }

        public PhysicsOptimizerControl(PhysicsOptimizerPlugin plugin) : this()
        {
            Plugin = plugin;
            DataContext = plugin;
            int intervalMs = plugin.Config?.UiRefreshIntervalMs ?? 0;
            if (intervalMs > 0) _telemetryTimer.Interval = TimeSpan.FromMilliseconds(intervalMs);
            ShowGraphSpan();
            plugin.LiveStats.Apply(Services.LiveStatsReader.Read(plugin));
        }

        private void SaveButton_OnClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (Plugin != null && Plugin.SaveConfig())
                {
                    MessageBox.Show("Physics Optimizer configuration saved successfully!", "Physics Optimizer", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                else
                {
                    string reason = Plugin != null && Plugin.ConfigFileBroken
                        ? "The config file is broken, so settings are locked and nothing was saved. Fix the file, then run !phys reload."
                        : "The configuration was not saved; see the Torch log.";
                    MessageBox.Show(reason, "Physics Optimizer", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to save configuration: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ResetCountersButton_OnClick(object sender, RoutedEventArgs e)
        {
            Plugin?.Telemetry?.ResetLiveCounters();
            Plugin?.DefenseStats?.Reset();
        }

        /// <summary>
        /// Runs physics-touching work on the game thread and reports the result on the UI thread.
        /// MyEntities/Havok calls from the WPF thread race the simulation loop.
        /// </summary>
        private void RunOnGameThread(string title, Func<string> gameThreadWork)
        {
            if (PhysicsOptimizerPlugin.GameThreadRouteHere() == GameThreadRoute.Inline)
            {
                MessageBox.Show("No game session is loaded.", title, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var dispatcher = Dispatcher;
            Sandbox.MySandboxGame.Static.Invoke(() =>
            {
                string message;
                MessageBoxImage icon;
                try
                {
                    message = gameThreadWork();
                    icon = MessageBoxImage.Information;
                }
                catch (Exception ex)
                {
                    message = $"Error: {ex.Message}";
                    icon = MessageBoxImage.Error;
                }

                // Rebuild the UI's clanger copy here, so the banner shows the result, not the state before it
                Modules.GridDefender.RefreshUiSnapshot();

                var msg = message;
                var img = icon;
                dispatcher.BeginInvoke(new Action(() =>
                {
                    Plugin?.DefenseStats?.NotifyAll();
                    MessageBox.Show(msg, title, MessageBoxButton.OK, img);
                }));
            }, "PhysicsOptimizer." + title);
        }

        /// <summary>
        /// Executes triage actions silently on the game simulation thread without blocking modal message boxes,
        /// refreshing telemetry properties immediately upon completion.
        /// </summary>
        private void RunOnGameThreadSilent(string title, Action gameThreadWork)
        {
            if (PhysicsOptimizerPlugin.GameThreadRouteHere() == GameThreadRoute.Inline) return;

            var dispatcher = Dispatcher;
            Sandbox.MySandboxGame.Static.Invoke(() =>
            {
                try
                {
                    gameThreadWork();
                }
                catch (Exception ex)
                {
                    Log.Error(LogSource, $"Failed to execute '{title}': {ex.Message}");
                }
                finally
                {
                    // Rebuild the UI's clanger copy first, or the refresh below shows the state before the action
                    Modules.GridDefender.RefreshUiSnapshot();
                    dispatcher.BeginInvoke(new Action(() =>
                    {
                        Plugin?.DefenseStats?.NotifyAll();
                    }));
                }
            }, "PhysicsOptimizer." + title);
        }

        private void SleepAllButton_OnClick(object sender, RoutedEventArgs e)
        {
            if (Plugin?.RigidBodySleep == null)
            {
                MessageBox.Show("Rigid Body Sleep is not initialized.", "Sleep All Grids", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (!Plugin.RigidBodySleep.IsEnabled)
            {
                MessageBox.Show(
                    "Rigid Body Sleep is currently disabled.\n\nEnable it from the toggle panel (Enable Rigid Body Sleep) or console (!phys toggle sleep), then click Sleep All Grids again.",
                    "Sleep All Grids", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            RunOnGameThread("Sleep All Grids", () =>
            {
                int slept = Plugin.RigidBodySleep.ForceSleepAllIdleGrids();
                return $"Successfully forced {slept} idle dynamic grids into Havok SLEEP mode.";
            });
        }

        private void WakeAllButton_OnClick(object sender, RoutedEventArgs e)
        {
            RunOnGameThread("Wake All Grids", () =>
            {
                int count = 0;
                var entities = Sandbox.Game.Entities.MyEntities.GetEntities();
                foreach (var entity in entities)
                {
                    if (entity is Sandbox.Game.Entities.MyCubeGrid grid && !grid.IsStatic && !grid.MarkedForClose && grid.Physics?.RigidBody != null)
                    {
                        if (!grid.Physics.RigidBody.IsActive)
                        {
                            Plugin?.RigidBodySleep?.WakeGrid(grid, "UI Wake All button");
                            Plugin?.WheelOptimizer?.WakeRover(grid.EntityId, "UI Wake All button");
                            count++;
                        }
                    }
                }
                return $"Successfully woke {count} sleeping dynamic grids/rovers.";
            });
        }

        private void MergeOreButton_OnClick(object sender, RoutedEventArgs e)
        {
            RunOnGameThread("Ore Merge", () =>
            {
                int eliminated = Plugin?.OreMerge?.MergeProximityFloatingObjects() ?? 0;
                return $"Proximity merge completed. Eliminated {eliminated} redundant floating entities.";
            });
        }

        private void CopyDiagnosticsButton_OnClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (Plugin?.Telemetry != null)
                {
                    string summary = Plugin.Telemetry.GetDiagnosticSummary();
                    if (Plugin?.DefenseStats != null)
                    {
                        summary += "\n\n=== COLLISION DEFENSE TELEMETRY ===\n" + Plugin.DefenseStats.GetDiagnosticSummary();
                    }
                    Clipboard.SetText(summary);
                    MessageBox.Show("Diagnostic summary copied to clipboard.", "Diagnostics", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to copy diagnostics: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void MeasureStartButton_OnClick(object sender, RoutedEventArgs e)
        {
            if (Plugin?.CostMeter == null) return;
            if (!int.TryParse(MeasureSecondsBox.Text, out int seconds)) seconds = Modules.CostMeter.DefaultSeconds;
            bool wasRunning = Plugin.CostMeter.IsRunning;
            string answer = Plugin.CostMeter.RequestStart(seconds);
            if (wasRunning || !Plugin.CostMeter.IsRunning) MessageBox.Show(answer, "Server Costs", MessageBoxButton.OK, MessageBoxImage.Information);
            Plugin.CostMeter.RefreshStatus();
        }

        private void MeasureStopButton_OnClick(object sender, RoutedEventArgs e)
        {
            if (Plugin?.CostMeter == null) return;
            bool wasRunning = Plugin.CostMeter.IsRunning;
            string answer = Plugin.CostMeter.RequestStop();
            if (!wasRunning) MessageBox.Show(answer, "Server Costs", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void CopyCostReportButton_OnClick(object sender, RoutedEventArgs e)
        {
            string report = Plugin?.CostMeter?.Report;
            if (string.IsNullOrEmpty(report))
            {
                MessageBox.Show("No report yet. Press Start first.", "Server Costs", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            try
            {
                Clipboard.SetText(report);
                MessageBox.Show("Report copied to the clipboard.", "Server Costs", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not copy the report: {ex.Message}", "Server Costs", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void OpenCostFolderButton_OnClick(object sender, RoutedEventArgs e)
        {
            string folder = Plugin?.CostMeter?.Folder;
            if (folder == null) return;
            try
            {
                System.IO.Directory.CreateDirectory(folder);
                System.Diagnostics.Process.Start("explorer.exe", $"\"{folder}\"");
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not open {folder}: {ex.Message}", "Server Costs", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void DampenAllClangersButton_OnClick(object sender, RoutedEventArgs e)
        {
            RunOnGameThread("Dampen Clangers", () =>
            {
                int count = Modules.GridDefender.DampenAllClangers();
                return count > 0
                    ? $"Successfully dampened velocities and arrested physics on {count} active clanger constructs."
                    : "No active clangers detected above the threshold.";
            });
        }

        private void CopyClangersGpsButton_OnClick(object sender, RoutedEventArgs e)
        {
            // Positions come from the game thread's copy: the UI thread never reads live grids (audit C2)
            var sb = new System.Text.StringBuilder();
            int found = 0;
            foreach (var c in Modules.GridDefender.UiTopClangers)
            {
                if (c.CurrentRate < 1) continue;
                if (++found > 5) break;
                var pos = c.CurrentPosition;
                sb.AppendLine(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "GPS:CLANG_{0}_{1}s:{2:F2}:{3:F2}:{4:F2}:#FF5252:",
                    (c.DisplayName ?? "Clanger").Replace(":", "_"), c.CurrentRate, pos.X, pos.Y, pos.Z));
            }

            if (found == 0)
            {
                MessageBox.Show("No active clangers detected.", "Clangers GPS", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            Clipboard.SetText(sb.ToString());
            MessageBox.Show("Clanger GPS marker(s) copied to clipboard!\n\n" + sb.ToString(), "Clangers GPS", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        #region Real-Time Graph

        private void ShowGraphSpan() =>
            GraphSpanText.Text = Services.LiveStatsBoard.GraphSpan(HistorySamples, _telemetryTimer.Interval.TotalMilliseconds);

        private void ClearHistory()
        {
            _historyCount = 0;
            _historyHead = 0;
            if (SimSpeedPolyline != null) SimSpeedPolyline.Points = null;
            if (ContactLoadPolyline != null) ContactLoadPolyline.Points = null;
            if (ClangSpikesPolyline != null) ClangSpikesPolyline.Points = null;
            if (ContactLoadLegendText != null) ContactLoadLegendText.Text = "Contact Load";
            if (ClangSpikesLegendText != null) ClangSpikesLegendText.Text = "Clang Spikes";
        }

        // A list with nothing left to scroll that way passes the wheel on to the tab
        private void InnerList_OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            var list = (ScrollViewer)sender;
            bool canScroll = e.Delta > 0 ? list.VerticalOffset > 0.5 : list.VerticalOffset < list.ScrollableHeight - 0.5;
            if (canScroll || e.Handled || !(list.Parent is UIElement outside)) return;
            e.Handled = true;
            outside.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent, Source = list });
        }

        private void AddHistorySample(float simSpeed, double contactRate, int clangRate)
        {
            _simSpeedHistory[_historyHead] = simSpeed;
            _contactRateHistory[_historyHead] = contactRate;
            _clangRateHistory[_historyHead] = clangRate;
            _historyHead = (_historyHead + 1) % HistorySamples;
            if (_historyCount < HistorySamples) _historyCount++;
        }

        private void TelemetryGraphCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            RedrawGraph();
        }

        private void RedrawGraph()
        {
            if (TelemetryGraphCanvas == null || SimSpeedPolyline == null || ContactLoadPolyline == null || ClangSpikesPolyline == null)
                return;

            double width = TelemetryGraphCanvas.ActualWidth;
            double height = TelemetryGraphCanvas.ActualHeight;
            if (width <= 20 || height <= 20 || _historyCount < 2)
                return;

            var simPoints = new PointCollection(_historyCount);
            var contactPoints = new PointCollection(_historyCount);
            var clangPoints = new PointCollection(_historyCount);

            double stepX = width / (HistorySamples - 1);
            int startIndex = (_historyHead - _historyCount + HistorySamples) % HistorySamples;

            // Find peak contact rate for dynamic scaling
            // Find peak contact rate & peak clang rate for dynamic auto-scaling
            double maxContact = 100.0;
            double maxClang = 25.0; // Baseline floor so minor 1-2/s driving bumps stay close to bottom
            for (int i = 0; i < _historyCount; i++)
            {
                int idx = (startIndex + i) % HistorySamples;
                if (_contactRateHistory[idx] > maxContact) maxContact = _contactRateHistory[idx];
                if (_clangRateHistory[idx] > maxClang) maxClang = _clangRateHistory[idx];
            }

            if (ContactLoadLegendText != null)
            {
                ContactLoadLegendText.Text = maxContact > 100.0
                    ? $"Contact Load (peak {maxContact:N0}/s)"
                    : "Contact Load";
            }

            if (ClangSpikesLegendText != null)
            {
                ClangSpikesLegendText.Text = maxClang > 25.0
                    ? $"Clang Spikes (peak {maxClang:N0}/s)"
                    : "Clang Spikes";
            }

            for (int i = 0; i < _historyCount; i++)
            {
                int idx = (startIndex + i) % HistorySamples;
                double x = (HistorySamples - _historyCount + i) * stepX;

                // Sim Speed: 1.02 TPS at Y=10, 0.0 TPS at Y=height-10
                float speed = Math.Max(0f, Math.Min(1.02f, _simSpeedHistory[idx]));
                double simY = (height - 20) * (1.0 - (speed / 1.02)) + 10;
                simPoints.Add(new Point(x, simY));

                // Contact Load: scaled to maxContact (spans 0% to 75% height)
                double contactFrac = Math.Max(0.0, Math.Min(1.0, _contactRateHistory[idx] / maxContact));
                double contactY = (height - 10) - (contactFrac * (height - 25));
                contactPoints.Add(new Point(x, contactY));

                // Clang Spikes: dynamically auto-scaled to maxClang (min floor 25/s)
                double clangFrac = Math.Max(0.0, Math.Min(1.0, _clangRateHistory[idx] / maxClang));
                double clangY = (height - 10) - (clangFrac * (height - 20));
                clangPoints.Add(new Point(x, clangY));
            }

            SimSpeedPolyline.Points = simPoints;
            ContactLoadPolyline.Points = contactPoints;
            ClangSpikesPolyline.Points = clangPoints;
        }

        #endregion

        #region DEFCON Banner Actions

        private void BannerFreezeTopOffender_Click(object sender, RoutedEventArgs e)
        {
            var top = Plugin?.DefenseStats?.TopOffender;
            if (top == null) return;
            FreezeOffender(top);
        }

        private void BannerNudgeTopOffender_Click(object sender, RoutedEventArgs e)
        {
            var top = Plugin?.DefenseStats?.TopOffender;
            if (top == null) return;
            NudgeOffender(top);
        }

        private void BannerAnchorTopOffender_Click(object sender, RoutedEventArgs e)
        {
            var top = Plugin?.DefenseStats?.TopOffender;
            if (top == null) return;
            top.IsAnchored = true;
            AnchorOffender(top);
        }

        private void BannerDepowerTopOffender_Click(object sender, RoutedEventArgs e)
        {
            var top = Plugin?.DefenseStats?.TopOffender;
            if (top == null) return;
            top.IsDepowered = true;
            DepowerOffender(top);
        }

        private void BannerCopyGpsTopOffender_Click(object sender, RoutedEventArgs e)
        {
            var top = Plugin?.DefenseStats?.TopOffender;
            if (top == null) return;
            CopyOffenderGps(top);
        }

        #endregion

        #region Session Wall of Clang Actions

        private void OffenderGps_OnClick(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is Modules.GridDefender.ClangOffender offender)
            {
                CopyOffenderGps(offender);
            }
        }

        private void OffenderFreeze_OnClick(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is Modules.GridDefender.ClangOffender offender)
            {
                FreezeOffender(offender);
            }
        }

        private void OffenderNudge_OnClick(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is Modules.GridDefender.ClangOffender offender)
            {
                NudgeOffender(offender);
            }
        }

        private void OffenderAnchor_OnClick(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is Modules.GridDefender.ClangOffender offender)
            {
                offender.IsAnchored = true;
                AnchorOffender(offender);
            }
        }

        private void OffenderDepower_OnClick(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is Modules.GridDefender.ClangOffender offender)
            {
                offender.IsDepowered = true;
                DepowerOffender(offender);
            }
        }

        private void ClearWallOfClang_OnClick(object sender, RoutedEventArgs e)
        {
            // On the game thread, so a snapshot rebuild already under way can't put the cleared rows back. With the
            // server stopped no rebuild runs, and queued work would never run, so clear here.
            if (PhysicsOptimizerPlugin.GameThreadRouteHere() == GameThreadRoute.Inline)
            {
                Modules.GridDefender.ClearClangRecords();
                Plugin?.DefenseStats?.NotifyAll();
                return;
            }
            RunOnGameThreadSilent("Clear Wall of Clang", Modules.GridDefender.ClearClangRecords);
        }

        private void CopyDiscordReport_OnClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (Plugin?.DefenseStats != null)
                {
                    string report = Plugin.DefenseStats.GenerateDiscordIncidentReport();
                    Clipboard.SetText(report);
                    MessageBox.Show("Discord Incident Report copied to clipboard!", "Discord Report", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to copy Discord report: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        #endregion

        #region Offender Rescue Helpers

        private void FreezeOffender(Modules.GridDefender.ClangOffender offender)
        {
            RunOnGameThreadSilent("Freeze Construct", () =>
            {
                Modules.GridDefender.DampenConstruct(offender.ConstructId);
            });
        }

        private void NudgeOffender(Modules.GridDefender.ClangOffender offender)
        {
            RunOnGameThreadSilent("Nudge Construct", () =>
            {
                Modules.GridDefender.NudgeConstruct(offender.ConstructId, 0f);
            });
        }

        private void AnchorOffender(Modules.GridDefender.ClangOffender offender)
        {
            RunOnGameThreadSilent("Anchor Construct", () =>
            {
                Modules.GridDefender.AnchorConstruct(offender.ConstructId);
            });
        }

        private void DepowerOffender(Modules.GridDefender.ClangOffender offender)
        {
            RunOnGameThreadSilent("Depower Construct", () =>
            {
                Modules.GridDefender.DepowerConstruct(offender.ConstructId);
            });
        }

        private void CopyOffenderGps(Modules.GridDefender.ClangOffender offender)
        {
            try
            {
                var pos = offender.CurrentPosition;

                string safeName = (offender.DisplayName ?? "Clanger").Replace(":", "_");
                string gps = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "GPS:CLANG_{0}:{1:F2}:{2:F2}:{3:F2}:#FF5252:",
                    safeName, pos.X, pos.Y, pos.Z);

                Clipboard.SetText(gps);
                MessageBox.Show($"GPS copied to clipboard:\n\n{gps}", "Clanger GPS", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to copy GPS: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        #endregion
    }
}

