using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using Torch.Managers.PatchManager;
using PhysicsOptimizer.Utils;

namespace PhysicsOptimizer.Modules
{
    /// <summary>
    /// The Server Costs tab and !phys measure: times where a server tick goes for a set number of seconds, then writes a
    /// text report. It changes nothing in the game. While off it costs one check per tick and no game method is patched.
    /// </summary>
    public sealed class CostMeter : INotifyPropertyChanged
    {
        private const string LogSource = "CostMeter";
        public const int DefaultSeconds = 60;
        public const int MinSeconds = 5;
        public const int MaxSeconds = 600;

        /// <summary>How long to wait for the world to run before giving up, for a paused empty server.</summary>
        private const double WaitForTicksSeconds = 30;

        private sealed class Request
        {
            public int Seconds;
            public Action<string> WhenDone;
        }

        private readonly object _lock = new();
        private readonly string _folder;
        private PatchManager _patches;
        private volatile Request _request;
        private volatile bool _stopRequested;
        private volatile bool _running;

        // Game thread only
        private CostRun _run;
        private Request _current;
        private long _startedAt;

        private volatile string _status = "Not measuring.";
        private volatile string _report = "";
        private volatile string _summary = "";
        private volatile string _file = "";
        private string _shownStatus;
        private string _shownReport;

        public CostMeter(string storagePath)
        {
            _folder = Path.Combine(storagePath, "PhysicsOptimizerCosts");
        }

        public event PropertyChangedEventHandler PropertyChanged;

        public bool IsRunning => _running;
        public string StatusText => _status;

        /// <summary>The last full report, or empty.</summary>
        public string Report => _report;

        /// <summary>The last report's few biggest costs, short enough for chat.</summary>
        public string Summary => _summary;

        /// <summary>Where the last report was saved, or empty.</summary>
        public string ReportFile => _file;

        public string Folder => _folder;

        public void Init(PatchManager patches) => _patches = patches;

        /// <summary>Asks for a run, from any thread. <paramref name="whenDone"/> gets the short report on the game thread. Returns what to tell the admin.</summary>
        public string RequestStart(int seconds, Action<string> whenDone = null)
        {
            if (_patches == null) return "Torch's patch manager was not found, so nothing can be measured.";
            if (!PhysicsOptimizerPlugin.IsServerOnline) return "No world is running.";
            seconds = Math.Max(MinSeconds, Math.Min(MaxSeconds, seconds));
            lock (_lock)
            {
                if (_running) return "Already measuring. " + _status;
                _stopRequested = false;
                _running = true;
                _status = "Starting...";
                _request = new Request { Seconds = seconds, WhenDone = whenDone };
            }
            return $"Measuring for {seconds} s. The report follows when it is done.";
        }

        /// <summary>Ends the run early, from any thread. What was measured so far is still reported.</summary>
        public string RequestStop()
        {
            if (!_running) return "Not measuring.";
            _stopRequested = true;
            return "Stopping. The report covers the time so far.";
        }

        /// <summary>Game thread, every tick, between world updates.</summary>
        public void Update()
        {
            if (_run == null)
            {
                if (_request != null) Start();
                return;
            }

            double sinceStart = Seconds(Stopwatch.GetTimestamp() - _startedAt);
            if (CostHooks.Failure != null) Finish("the measurement hit an error: " + CostHooks.Failure);
            else if (_stopRequested) Finish("stopped by an admin");
            else if (_run.MeasuringSince == 0)
            {
                if (sinceStart > WaitForTicksSeconds) Finish("the world barely ran");
            }
            else
            {
                double measured = Seconds(Stopwatch.GetTimestamp() - _run.MeasuringSince);
                if (measured >= _current.Seconds) Finish(null);
                else _status = string.Format(CultureInfo.InvariantCulture, "Measuring: {0:F0} of {1} s.", measured, _current.Seconds);
            }
        }

        /// <summary>Ends a run now because the world or the plugin is going away. Game thread.</summary>
        public void StopNow(string reason)
        {
            if (_run != null) Finish(reason);
            else if (_request != null)
            {
                _request = null;
                _status = "Not measuring.";
                _running = false;
            }
        }

        private static double Seconds(long clock) => clock / (double)Stopwatch.Frequency;

        private void Start()
        {
            _current = _request;
            _request = null;
            _startedAt = Stopwatch.GetTimestamp();
            try
            {
                var run = new CostRun();
                if (CostHooks.Apply(_patches, run))
                {
                    _run = run;
                    _status = "Warming up...";
                    Log.Info(LogSource, $"Measuring server costs for {_current.Seconds} s.");
                    return;
                }
                Abandon("Nothing could be measured: " + string.Join(" ", run.Data.Notes));
            }
            catch (Exception ex)
            {
                Log.Error(ex, LogSource, "Could not start measuring.");
                Abandon("Could not start measuring; see the Torch log.");
            }
        }

        private void Abandon(string message)
        {
            CostHooks.Remove(_patches);
            _status = message;
            Request request = _current;
            _current = null;
            _running = false;
            Tell(request, message);
        }

        private void Finish(string endedEarly)
        {
            CostRun run = _run;
            Request request = _current;
            _run = null;
            _current = null;
            // The hooks come off first, whatever happens to the report
            CostHooks.Remove(_patches);

            string answer;
            try
            {
                run.Data.EndedEarly = endedEarly;
                run.Finish(CostHooks.GameTimersRead);
                string report = CostReport.Build(run.Data);
                string file = Save(report, run.Data.Finished);
                if (file != null && run.Data.PhysicsCsv.Length > 0) SaveBeside(file, "-physics.csv", run.Data.PhysicsCsv);
                _summary = CostReport.Summary(run.Data);
                _file = file ?? "";
                _report = report;
                _status = file == null ? "Done. The report could not be saved to a file; copy it from here." : "Done. Saved as " + file;
                answer = _summary + Environment.NewLine + (file == null ? "Full report: Server Costs tab." : "Full report: " + file);
                Log.Info(LogSource, _status);
            }
            catch (Exception ex)
            {
                Log.Error(ex, LogSource, "Could not write the server cost report.");
                answer = _status = "The report failed; see the Torch log.";
            }
            _running = false;
            Tell(request, answer);
        }

        private string Save(string report, DateTime when)
        {
            try
            {
                Directory.CreateDirectory(_folder);
                string file = Path.Combine(_folder, "server-costs-" + when.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".txt");
                File.WriteAllText(file, report);
                return file;
            }
            catch (Exception ex)
            {
                Log.Warn(ex, LogSource, "Could not save the server cost report.");
                return null;
            }
        }

        private static void SaveBeside(string report, string suffix, string text)
        {
            try
            {
                File.WriteAllText(Path.ChangeExtension(report, null) + suffix, text);
            }
            catch (Exception ex)
            {
                Log.Warn(ex, LogSource, "Could not save the physics timings beside the report.");
            }
        }

        private static void Tell(Request request, string message)
        {
            try
            {
                request?.WhenDone?.Invoke(message);
            }
            catch (Exception ex)
            {
                Log.Warn(ex, LogSource, "Could not answer the admin who asked for the measurement.");
            }
        }

        /// <summary>Called by the settings screen's timer, so changes are raised on its own thread.</summary>
        public void RefreshStatus()
        {
            string status = _status;
            string report = _report;
            if (status == _shownStatus && ReferenceEquals(report, _shownReport)) return;
            _shownStatus = status;
            _shownReport = report;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        }
    }
}
