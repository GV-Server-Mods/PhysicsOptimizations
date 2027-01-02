using System;
using System.Collections.Generic;
using System.Linq;

namespace PhysicsOptimizer.Modules
{
    /// <summary>What a ship makes Havok do, as counted in a physics cluster's step. Indexes into the work arrays.</summary>
    public static class PhysicsWork
    {
        public const int Bodies = 0, Shapes = 1, WheelTerrain = 2, HullTerrain = 3, GridContacts = 4, OtherContacts = 5, Toi = 6, Joints = 7, ContactCode = 8;
        public const int Count = 9;

        /// <summary>Plain words for the report's "drives the cost".</summary>
        public static readonly string[] Drives =
        {
            "awake bodies", "big hull (collision shapes)", "wheels on terrain", "hull on terrain", "touching other grids",
            "characters or items on it", "continuous collision (fast)", "rotors, pistons, hinges", "contact handling code"
        };

        public static readonly string[] CsvNames =
        {
            "bodies", "shapes", "wheel_terrain", "hull_terrain", "grid_contacts", "other_contacts", "toi_contacts", "joints", "contact_code_ms"
        };
    }

    /// <summary>
    /// Milliseconds of a cluster's step for each unit of work: a stepped cluster's own time, which is nobody's, and each
    /// kind of work. The cluster time is measured; these only share it out between the ships in the cluster.
    /// </summary>
    public sealed class PhysicsWeights
    {
        public double Cluster;
        public double[] Work = new double[PhysicsWork.Count];
        public string Source = "";
        /// <summary>How far the weights miss the measured cluster times, as a share of them: summed misses over summed times.</summary>
        public double Error = -1;

        public double Predict(double[] work)
        {
            double sum = 0;
            for (int i = 0; i < PhysicsWork.Count; i++) sum += Work[i] * work[i];
            return sum;
        }

        public PhysicsWeights Scaled(double factor, string source)
        {
            var scaled = new PhysicsWeights { Cluster = Cluster * factor, Source = source };
            for (int i = 0; i < PhysicsWork.Count; i++) scaled.Work[i] = Work[i] * factor;
            return scaled;
        }
    }

    public sealed class ShipSample
    {
        public long Ship;
        public double[] Work = new double[PhysicsWork.Count];
    }

    /// <summary>One cluster stepped on its own and timed, with what each ship in it made Havok do in that step.</summary>
    public sealed class ClusterSample
    {
        public int Cluster;
        public double Ms;
        /// <summary>Bodies that are no ship's: characters, loose items, debris.</summary>
        public double[] Other = new double[PhysicsWork.Count];
        public List<ShipSample> Ships = new();

        public double[] Total()
        {
            double[] sum = (double[])Other.Clone();
            foreach (ShipSample ship in Ships)
                for (int i = 0; i < PhysicsWork.Count; i++) sum[i] += ship.Work[i];
            return sum;
        }
    }

    /// <summary>
    /// Non-negative least squares (Lawson and Hanson) on the normal equations: no weight may go below zero, as no work
    /// saves time. Works on A'A and A'b, so the rows are read once however many rounds it takes.
    /// </summary>
    public static class Nnls
    {
        public static double[] Solve(double[][] a, double[] b)
        {
            int n = a.Length == 0 ? 0 : a[0].Length;
            var ata = new double[n, n];
            var atb = new double[n];
            for (int i = 0; i < a.Length; i++)
            {
                for (int p = 0; p < n; p++)
                {
                    double ap = a[i][p];
                    if (ap == 0) continue;
                    atb[p] += ap * b[i];
                    for (int q = 0; q < n; q++) ata[p, q] += ap * a[i][q];
                }
            }
            return Solve(ata, atb);
        }

        public static double[] Solve(double[,] ata, double[] atb, int maxRounds = 100)
        {
            int n = atb.Length;
            var x = new double[n];
            var passive = new bool[n];
            for (int round = 0; round < maxRounds; round++)
            {
                int best = -1;
                double most = 1e-12;
                for (int j = 0; j < n; j++)
                {
                    if (passive[j]) continue;
                    double g = atb[j];
                    for (int k = 0; k < n; k++) g -= ata[j, k] * x[k];
                    if (g > most)
                    {
                        most = g;
                        best = j;
                    }
                }
                if (best < 0) break;
                passive[best] = true;

                for (int inner = 0; inner < 3 * n + 3; inner++)
                {
                    double[] z = OnPassive(ata, atb, passive);
                    bool allPositive = true;
                    for (int j = 0; j < n; j++) if (passive[j] && z[j] <= 0) allPositive = false;
                    if (allPositive)
                    {
                        x = z;
                        break;
                    }
                    double alpha = 1;
                    for (int j = 0; j < n; j++)
                    {
                        if (passive[j] && z[j] <= 0 && x[j] - z[j] > 0) alpha = Math.Min(alpha, x[j] / (x[j] - z[j]));
                    }
                    for (int j = 0; j < n; j++)
                    {
                        x[j] += alpha * (z[j] - x[j]);
                        if (passive[j] && x[j] <= 1e-12)
                        {
                            x[j] = 0;
                            passive[j] = false;
                        }
                    }
                }
            }
            return x;
        }

        /// <summary>Least squares on the passive columns only (a handful of them).</summary>
        private static double[] OnPassive(double[,] ata, double[] atb, bool[] passive)
        {
            int n = passive.Length;
            int[] cols = Enumerable.Range(0, n).Where(j => passive[j]).ToArray();
            int m = cols.Length;
            var sub = new double[m, m + 1];
            for (int p = 0; p < m; p++)
            {
                for (int q = 0; q < m; q++) sub[p, q] = ata[cols[p], cols[q]];
                sub[p, m] = atb[cols[p]];
                // A touch of ridge keeps columns that always move together solvable
                sub[p, p] += 1e-9 * (1 + sub[p, p]);
            }
            double[] solved = Gauss(sub, m);
            var z = new double[n];
            for (int p = 0; p < m; p++) z[cols[p]] = solved[p];
            return z;
        }

        private static double[] Gauss(double[,] m, int size)
        {
            for (int col = 0; col < size; col++)
            {
                int pivot = col;
                for (int row = col + 1; row < size; row++) if (Math.Abs(m[row, col]) > Math.Abs(m[pivot, col])) pivot = row;
                if (pivot != col)
                {
                    for (int k = 0; k <= size; k++) (m[col, k], m[pivot, k]) = (m[pivot, k], m[col, k]);
                }
                double diag = m[col, col];
                if (Math.Abs(diag) < 1e-15) continue;
                for (int row = 0; row < size; row++)
                {
                    if (row == col) continue;
                    double f = m[row, col] / diag;
                    if (f == 0) continue;
                    for (int k = col; k <= size; k++) m[row, k] -= f * m[col, k];
                }
            }
            var x = new double[size];
            for (int i = 0; i < size; i++) x[i] = Math.Abs(m[i, i]) < 1e-15 ? 0 : m[i, size] / m[i, i];
            return x;
        }
    }

    /// <summary>Fits the weights on timed clusters, and picks the calibrated or the fitted ones by which misses less.</summary>
    public static class PhysicsFit
    {
        public const int MinSamples = 40;
        public const int MinClusters = 4;
        /// <summary>Clusters are held out in this many groups at most, so a busy server does not mean one fit per cluster.</summary>
        private const int Folds = 10;

        public static PhysicsWeights Fit(IReadOnlyList<ClusterSample> samples)
        {
            int n = PhysicsWork.Count + 1;
            var rows = new double[samples.Count][];
            var y = new double[samples.Count];
            var scale = new double[n];
            for (int i = 0; i < samples.Count; i++)
            {
                double[] total = samples[i].Total();
                var row = new double[n];
                row[0] = 1;
                Array.Copy(total, 0, row, 1, PhysicsWork.Count);
                rows[i] = row;
                y[i] = samples[i].Ms;
                for (int j = 0; j < n; j++) scale[j] = Math.Max(scale[j], Math.Abs(row[j]));
            }
            // Columns of very different sizes (shapes in thousands, contacts in ones) would spoil the solver
            for (int i = 0; i < rows.Length; i++)
                for (int j = 0; j < n; j++) rows[i][j] = scale[j] > 0 ? rows[i][j] / scale[j] : 0;
            double[] x = Nnls.Solve(rows, y);
            var weights = new PhysicsWeights { Cluster = scale[0] > 0 ? x[0] / scale[0] : 0 };
            for (int j = 1; j < n; j++) weights.Work[j - 1] = scale[j] > 0 ? x[j] / scale[j] : 0;
            return weights;
        }

        /// <summary>Summed misses over summed measured times.</summary>
        public static double Error(PhysicsWeights weights, IEnumerable<ClusterSample> samples)
        {
            double miss = 0, total = 0;
            foreach (ClusterSample s in samples)
            {
                miss += Math.Abs(weights.Cluster + weights.Predict(s.Total()) - s.Ms);
                total += s.Ms;
            }
            return total > 0 ? miss / total : 0;
        }

        /// <summary>Each cluster predicted by weights fitted on other clusters only, so a fit cannot pass by learning the answer.</summary>
        public static double HeldOutError(IReadOnlyList<ClusterSample> samples)
        {
            int[] clusters = samples.Select(s => s.Cluster).Distinct().OrderBy(c => c).ToArray();
            var fold = new Dictionary<int, int>();
            for (int i = 0; i < clusters.Length; i++) fold[clusters[i]] = i % Math.Min(Folds, clusters.Length);
            double miss = 0, total = 0;
            foreach (int f in fold.Values.Distinct())
            {
                ClusterSample[] train = samples.Where(s => fold[s.Cluster] != f).ToArray();
                if (train.Length == 0) continue;
                PhysicsWeights w = Fit(train);
                foreach (ClusterSample s in samples.Where(s => fold[s.Cluster] == f))
                {
                    miss += Math.Abs(w.Cluster + w.Predict(s.Total()) - s.Ms);
                    total += s.Ms;
                }
            }
            return total > 0 ? miss / total : 0;
        }

        /// <summary>The one number that best turns predictions into this server's milliseconds: its CPU is not the calibration PC's.</summary>
        public static double BestScale(PhysicsWeights weights, IEnumerable<ClusterSample> samples)
        {
            double pp = 0, py = 0;
            foreach (ClusterSample s in samples)
            {
                double p = weights.Cluster + weights.Predict(s.Total());
                pp += p * p;
                py += p * s.Ms;
            }
            return pp > 0 && py > 0 ? py / pp : 1;
        }

        /// <summary>The calibrated weights scaled to this server, or weights fitted on this run when they miss less on clusters they were not fitted on.</summary>
        public static PhysicsWeights Choose(IReadOnlyList<ClusterSample> samples, PhysicsWeights calibrated)
        {
            double scale = BestScale(calibrated, samples);
            PhysicsWeights chosen = calibrated.Scaled(scale, calibrated.Source + (Math.Abs(scale - 1) > 0.05 ? $", times {scale:F2} for this server's speed" : ""));
            chosen.Error = Error(chosen, samples);
            int clusters = samples.Select(s => s.Cluster).Distinct().Count();
            if (samples.Count < MinSamples || clusters < MinClusters) return chosen;

            double heldOut = HeldOutError(samples);
            if (heldOut >= chosen.Error) return chosen;
            PhysicsWeights fitted = Fit(samples);
            fitted.Source = $"fitted on this run: {samples.Count} timings of {clusters} clusters (the calibrated ones missed by {chosen.Error:P0})";
            fitted.Error = heldOut;
            return fitted;
        }
    }

    /// <summary>A ship's part of the cluster steps it was in, in milliseconds of a cluster stepped alone, per tick.</summary>
    public sealed class ShipShare
    {
        public double AloneMs;
        public double[] ByWork = new double[PhysicsWork.Count];
        public int Samples;
        /// <summary>It shared a cluster with another ship at least once, so its part is an estimate.</summary>
        public bool Shared;
    }

    public sealed class ClusterShare
    {
        public int Samples;
        public double AloneMs;
        /// <summary>The cluster's own time and its characters and loose items: no ship's.</summary>
        public double Unattributed;
        public double Bodies;
        public int Ships;
    }

    public static class PhysicsShare
    {
        /// <summary>
        /// Shares each timed cluster step out by the weights, then averages over the times each cluster was timed. What the
        /// weights miss is spread in proportion, so a cluster's parts always add up to its measured time.
        /// </summary>
        public static void Split(IReadOnlyList<ClusterSample> samples, PhysicsWeights w, Dictionary<long, ShipShare> ships, Dictionary<int, ClusterShare> clusters)
        {
            var counts = new Dictionary<int, int>();
            foreach (ClusterSample s in samples) counts[s.Cluster] = counts.TryGetValue(s.Cluster, out int c) ? c + 1 : 1;

            foreach (ClusterSample s in samples)
            {
                double n = counts[s.Cluster];
                if (!clusters.TryGetValue(s.Cluster, out ClusterShare cluster)) clusters[s.Cluster] = cluster = new ClusterShare();
                cluster.Samples++;
                cluster.AloneMs += s.Ms / n;
                cluster.Bodies += (s.Other[PhysicsWork.Bodies] + s.Ships.Sum(x => x.Work[PhysicsWork.Bodies])) / n;
                cluster.Ships = Math.Max(cluster.Ships, s.Ships.Count);

                double nobody = w.Cluster + w.Predict(s.Other);
                double predicted = nobody + s.Ships.Sum(x => w.Predict(x.Work));
                if (predicted <= 0)
                {
                    cluster.Unattributed += s.Ms / n;
                    continue;
                }
                double r = s.Ms / predicted;
                cluster.Unattributed += r * nobody / n;
                foreach (ShipSample x in s.Ships)
                {
                    if (!ships.TryGetValue(x.Ship, out ShipShare ship)) ships[x.Ship] = ship = new ShipShare();
                    ship.Samples++;
                    if (s.Ships.Count > 1) ship.Shared = true;
                    for (int k = 0; k < PhysicsWork.Count; k++)
                    {
                        double part = r * w.Work[k] * x.Work[k] / n;
                        ship.ByWork[k] += part;
                        ship.AloneMs += part;
                    }
                }
            }
        }

        /// <summary>
        /// Clusters stepped together on Havok's threads take less than their times alone added up. A cluster's share of the
        /// normal step is its time alone scaled by that, never scaled up: a step longer than its clusters alone keeps the
        /// rest as no one's.
        /// </summary>
        public static double StepScale(double normalStepMs, double clustersAloneMs) =>
            clustersAloneMs <= 0 ? 0 : Math.Min(1, normalStepMs / clustersAloneMs);

        /// <summary>The two biggest drivers of a ship's part, in plain words with their shares.</summary>
        public static string Drivers(ShipShare share)
        {
            if (share == null || share.AloneMs <= 0) return "asleep when its cluster was timed";
            var top = Enumerable.Range(0, PhysicsWork.Count).Where(k => share.ByWork[k] > 0).OrderByDescending(k => share.ByWork[k]).Take(2)
                .Select(k => $"{PhysicsWork.Drives[k]} {100 * share.ByWork[k] / share.AloneMs:F0}%");
            string text = string.Join(", ", top);
            return text.Length == 0 ? "nothing the weights count" : text;
        }
    }

    /// <summary>The weights measured on test scenes with real Havok, used unless a run's own fit misses less.</summary>
    public static class PhysicsCalibration
    {
        public static PhysicsWeights Weights()
        {
            var w = new PhysicsWeights { Cluster = 0.2, Source = "provisional weights, not yet calibrated" };
            w.Work[PhysicsWork.Bodies] = 0.003;
            w.Work[PhysicsWork.Shapes] = 0.00015;
            w.Work[PhysicsWork.WheelTerrain] = 0.001;
            w.Work[PhysicsWork.HullTerrain] = 0.001;
            w.Work[PhysicsWork.GridContacts] = 0.001;
            w.Work[PhysicsWork.OtherContacts] = 0.001;
            w.Work[PhysicsWork.Toi] = 0.002;
            w.Work[PhysicsWork.Joints] = 0.004;
            w.Work[PhysicsWork.ContactCode] = 0.5;
            return w;
        }
    }

    public enum PhysicsOwnerKind
    {
        Player,
        Npc,
        Unowned
    }

    /// <summary>A ship: grids joined by rotors, pistons, hinges and wheels. Docked ships are ships of their own.</summary>
    public sealed class PhysicsShip
    {
        public long Id;
        public string Name = "";
        public string Owner = "";
        public string Faction = "";
        public bool NpcFaction;
        public PhysicsOwnerKind OwnerKind = PhysicsOwnerKind.Unowned;
        /// <summary>The ship it is docked to by connector or landing gear, or null.</summary>
        public string DockedTo;
        public bool Small;
        public bool Station;
        public int Grids = 1;
        public int Blocks;
        public int Wheels;
        public int Joints;
        public string Gps = "";
        public int Cluster = -1;

        /// <summary>Measured, Stopwatch ticks over the whole run: moving it after the step (game thread).</summary>
        public long MoveTicks;
        /// <summary>Measured: contact callbacks of its grids, CPU on Havok's threads, inside the step.</summary>
        public long ContactTicks;
        public long Contacts;

        public ShipShare Share;
    }

    public sealed class PhysicsCluster
    {
        public int Id;
        public string Gps = "";
        /// <summary>Measured on normal ticks: finishing its step on the game thread.</summary>
        public long FinishTicks;
    }

    public enum PhysicsPart
    {
        Whole,
        Forces,
        Filters,
        RayCasts,
        Step,
        Jobs,
        StartClusters,
        FinishClusters,
        Alone,
        Actions,
        Moving,
        Characters,
        Upkeep,
        Count
    }

    /// <summary>What the physics part of a server cost run measured, with no game types.</summary>
    public sealed class PhysicsCosts
    {
        /// <summary>Normal ticks, and the ticks one cluster was stepped alone first. Stopwatch ticks per part.</summary>
        public long[] Plain = new long[(int)PhysicsPart.Count];
        public long[] Sampled = new long[(int)PhysicsPart.Count];
        public int PlainTicks;
        public int SampledTicks;
        public int SampleEvery;
        /// <summary>The game stepped its clusters together (its default). Otherwise one by one, and every step is a timing.</summary>
        public bool Parallel;

        /// <summary>CPU on Havok's threads: the game's contact callbacks, Grid Defender's share of them, and the counting itself.</summary>
        public long ContactTicks;
        public long DefenderTicks;
        public long CountingTicks;
        public long Contacts;
        /// <summary>Moving bodies that are no ship's: characters, loose items.</summary>
        public long OtherMoveTicks;
        /// <summary>Clock reads on the game thread, for what the measuring cost.</summary>
        public long Timings;

        public List<ClusterSample> Samples = new();
        public Dictionary<int, PhysicsCluster> Clusters = new();
        public List<PhysicsShip> Ships = new();
        public Dictionary<int, ClusterShare> ClusterShares = new();
        public PhysicsWeights Weights;
        public List<string> Notes = new();

        public int Ticks => PlainTicks + SampledTicks;

        /// <summary>Shares the timed clusters out between the ships. Call once, when the ships are known.</summary>
        public void Share(PhysicsWeights calibrated)
        {
            if (Samples.Count == 0) return;
            Weights = PhysicsFit.Choose(Samples, calibrated);
            var shares = new Dictionary<long, ShipShare>();
            PhysicsShare.Split(Samples, Weights, shares, ClusterShares);
            foreach (PhysicsShip ship in Ships) ship.Share = shares.TryGetValue(ship.Id, out ShipShare share) ? share : null;
        }

        public double PlainMs(PhysicsPart part, double clockPerMs) => PlainTicks == 0 ? 0 : Plain[(int)part] / clockPerMs / PlainTicks;

        public double SampledMs(PhysicsPart part, double clockPerMs) => SampledTicks == 0 ? 0 : Sampled[(int)part] / clockPerMs / SampledTicks;

        /// <summary>The normal step against the sum of the clusters' times alone.</summary>
        public double StepScale(double clockPerMs) => PhysicsShare.StepScale(PlainMs(PhysicsPart.Step, clockPerMs), ClusterShares.Values.Sum(c => c.AloneMs));

        /// <summary>A ship's estimated share of the normal step, ms per tick.</summary>
        public double StepMs(PhysicsShip ship, double clockPerMs) => ship.Share == null ? 0 : ship.Share.AloneMs * StepScale(clockPerMs);

        public double MoveMs(PhysicsShip ship, double clockPerMs) => Ticks == 0 ? 0 : ship.MoveTicks / clockPerMs / Ticks;

        public double TotalMs(PhysicsShip ship, double clockPerMs) => StepMs(ship, clockPerMs) + MoveMs(ship, clockPerMs);
    }
}
