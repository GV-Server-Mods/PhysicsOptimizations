using System;
using System.Collections.Generic;
using System.Linq;
using PhysicsOptimizer.Modules;
using Xunit;

namespace PhysicsOptimizer.Tests
{
    /// <summary>Sharing a cluster's measured step out between ships, and the physics part of the report. One clock tick is one microsecond.</summary>
    public class PhysicsCostTests
    {
        private static PhysicsWeights Weights(double cluster, double bodies, double wheels = 0, double joints = 0)
        {
            var w = new PhysicsWeights { Cluster = cluster, Source = "test weights" };
            w.Work[PhysicsWork.Bodies] = bodies;
            w.Work[PhysicsWork.WheelTerrain] = wheels;
            w.Work[PhysicsWork.Joints] = joints;
            return w;
        }

        private static ShipSample Ship(long id, double bodies, double wheels = 0, double joints = 0)
        {
            var s = new ShipSample { Ship = id };
            s.Work[PhysicsWork.Bodies] = bodies;
            s.Work[PhysicsWork.WheelTerrain] = wheels;
            s.Work[PhysicsWork.Joints] = joints;
            return s;
        }

        private static ClusterSample Sample(int cluster, double ms, params ShipSample[] ships)
        {
            var s = new ClusterSample { Cluster = cluster, Ms = ms };
            s.Ships.AddRange(ships);
            return s;
        }

        [Fact]
        public void Nnls_finds_weights_and_never_goes_below_zero()
        {
            // y = 2 a + 0 b, with b pulling negative if allowed
            var a = new[] { new[] { 1.0, 1.0 }, new[] { 2.0, 0.5 }, new[] { 3.0, 2.0 }, new[] { 4.0, 0.0 } };
            double[] y = a.Select(r => 2 * r[0] - 0.3 * r[1]).ToArray();
            double[] x = Nnls.Solve(a, y);
            Assert.True(x[1] >= 0);
            Assert.InRange(x[0], 1.8, 2.0);
        }

        [Fact]
        public void A_fit_gets_back_the_weights_that_made_the_times()
        {
            PhysicsWeights truth = Weights(0.2, 0.01, 0.05, 0.02);
            var samples = new List<ClusterSample>();
            var rnd = new Random(3);
            for (int i = 0; i < 60; i++)
            {
                ShipSample ship = Ship(i, rnd.Next(1, 30), rnd.Next(0, 40), rnd.Next(0, 10));
                samples.Add(Sample(i % 8, truth.Cluster + truth.Predict(ship.Work), ship));
            }
            PhysicsWeights fit = PhysicsFit.Fit(samples);
            Assert.InRange(fit.Cluster, 0.19, 0.21);
            Assert.InRange(fit.Work[PhysicsWork.Bodies], 0.0095, 0.0105);
            Assert.InRange(fit.Work[PhysicsWork.WheelTerrain], 0.0495, 0.0505);
            Assert.InRange(fit.Work[PhysicsWork.Joints], 0.0195, 0.0205);
            Assert.True(PhysicsFit.Error(fit, samples) < 0.01);
        }

        [Fact]
        public void A_cluster_is_shared_by_work_and_its_parts_add_up_to_its_time()
        {
            var ships = new Dictionary<long, ShipShare>();
            var clusters = new Dictionary<int, ClusterShare>();
            // Predicted 0.2 + 1.0 + 3.0 = 4.2 ms, measured 8.4 ms: everything doubles
            PhysicsShare.Split(new[] { Sample(1, 8.4, Ship(10, 100), Ship(11, 300)) }, Weights(0.2, 0.01), ships, clusters);
            Assert.Equal(2.0, ships[10].AloneMs, 6);
            Assert.Equal(6.0, ships[11].AloneMs, 6);
            Assert.Equal(0.4, clusters[1].Unattributed, 6);
            Assert.Equal(8.4, ships.Values.Sum(s => s.AloneMs) + clusters[1].Unattributed, 6);
            Assert.True(ships[10].Shared);
        }

        [Fact]
        public void A_ship_alone_in_its_cluster_gets_all_but_the_clusters_own_time()
        {
            var ships = new Dictionary<long, ShipShare>();
            var clusters = new Dictionary<int, ClusterShare>();
            PhysicsShare.Split(new[] { Sample(1, 1.2, Ship(10, 100)) }, Weights(0.2, 0.01), ships, clusters);
            Assert.Equal(1.0, ships[10].AloneMs, 6);
            Assert.False(ships[10].Shared);
        }

        [Fact]
        public void Timings_average_over_the_times_a_cluster_was_timed()
        {
            var ships = new Dictionary<long, ShipShare>();
            var clusters = new Dictionary<int, ClusterShare>();
            // Awake in one timing of two: it costs half of that one on average
            PhysicsShare.Split(new[] { Sample(1, 2.2, Ship(10, 200)), Sample(1, 0.2) }, Weights(0.2, 0.01), ships, clusters);
            Assert.Equal(1.0, ships[10].AloneMs, 6);
            Assert.Equal(1.2, clusters[1].AloneMs, 6);
            Assert.Equal(2, clusters[1].Samples);
        }

        [Fact]
        public void Nothing_predicted_leaves_the_whole_cluster_unattributed()
        {
            var ships = new Dictionary<long, ShipShare>();
            var clusters = new Dictionary<int, ClusterShare>();
            PhysicsShare.Split(new[] { Sample(1, 3, Ship(10, 0)) }, Weights(0, 0.01), ships, clusters);
            Assert.False(ships.ContainsKey(10));
            Assert.Equal(3, clusters[1].Unattributed, 6);
        }

        [Fact]
        public void Drivers_name_the_biggest_work_in_plain_words()
        {
            var share = new ShipShare { AloneMs = 1 };
            share.ByWork[PhysicsWork.WheelTerrain] = 0.7;
            share.ByWork[PhysicsWork.Bodies] = 0.2;
            share.ByWork[PhysicsWork.Joints] = 0.1;
            Assert.Equal("wheels on terrain 70%, awake bodies 20%", PhysicsShare.Drivers(share));
            Assert.Equal("asleep when its cluster was timed", PhysicsShare.Drivers(null));
        }

        [Fact]
        public void The_step_share_is_never_scaled_up()
        {
            Assert.Equal(0.5, PhysicsShare.StepScale(5, 10), 6);
            Assert.Equal(1, PhysicsShare.StepScale(12, 10), 6);
            Assert.Equal(0, PhysicsShare.StepScale(12, 0), 6);
        }

        [Fact]
        public void Calibrated_weights_are_scaled_to_a_slower_server()
        {
            PhysicsWeights calibrated = Weights(0.2, 0.01);
            var samples = Enumerable.Range(0, 10).Select(i => Sample(i, 2 * (0.2 + 0.01 * (10 + i)), Ship(i, 10 + i))).ToList();
            PhysicsWeights chosen = PhysicsFit.Choose(samples, calibrated);
            Assert.InRange(chosen.Work[PhysicsWork.Bodies], 0.0199, 0.0201);
            Assert.Contains("times 2.00", chosen.Source);
            Assert.True(chosen.Error < 0.01);
        }

        [Fact]
        public void A_run_with_enough_clusters_uses_its_own_fit_when_the_calibration_misses()
        {
            PhysicsWeights calibrated = Weights(0.2, 0.01);
            PhysicsWeights truth = Weights(0.1, 0.001, 0.05);
            var rnd = new Random(5);
            var samples = new List<ClusterSample>();
            for (int i = 0; i < 80; i++)
            {
                ShipSample ship = Ship(i, rnd.Next(1, 50), rnd.Next(0, 60));
                samples.Add(Sample(i % 10, truth.Cluster + truth.Predict(ship.Work), ship));
            }
            PhysicsWeights chosen = PhysicsFit.Choose(samples, calibrated);
            Assert.StartsWith("fitted on this run", chosen.Source);
            Assert.InRange(chosen.Work[PhysicsWork.WheelTerrain], 0.049, 0.051);
        }

        private static CostData Data()
        {
            var d = new CostData { Seconds = 10, Ticks = 100, ClockPerMs = 1000, WorldUpdate = 2_000_000 };
            var tally = new CostTally();
            CostRow physics = tally.AddRow("Space Engineers", PhysicsReport.PhysicsClass);
            physics.Total = physics.Own = 1_500_000;
            d.Session.Add(physics);

            var p = new PhysicsCosts { PlainTicks = 80, SampledTicks = 20, SampleEvery = 5, Parallel = true };
            // 12 ms of physics a normal tick, 10 of it the step
            p.Plain[(int)PhysicsPart.Whole] = 80 * 12_000;
            p.Plain[(int)PhysicsPart.Step] = 80 * 10_000;
            p.Plain[(int)PhysicsPart.Jobs] = 80 * 8_000;
            p.Plain[(int)PhysicsPart.FinishClusters] = 80 * 1_000;
            p.Plain[(int)PhysicsPart.Moving] = 80 * 1_000;
            p.Sampled[(int)PhysicsPart.Whole] = 20 * 14_000;
            p.Samples.Add(Sample(1, 10.2, Ship(10, 100, 700), Ship(11, 100)));
            p.Samples.Add(Sample(2, 5.2, Ship(12, 500)));
            p.Ships.Add(new PhysicsShip { Id = 10, Name = "Rover", Owner = "Alice", OwnerKind = PhysicsOwnerKind.Player, Faction = "[AAA] Alpha", Small = true, Grids = 7, Wheels = 6, Joints = 6, Cluster = 1, MoveTicks = 100 * 200, Gps = "GPS:Rover:1:2:3:" });
            p.Ships.Add(new PhysicsShip { Id = 11, Name = "Shuttle", Owner = "Alice", OwnerKind = PhysicsOwnerKind.Player, Faction = "[AAA] Alpha", DockedTo = "Carrier", Cluster = 1 });
            p.Ships.Add(new PhysicsShip { Id = 12, Name = "Pirate", Owner = "Space Pirates", OwnerKind = PhysicsOwnerKind.Npc, Faction = "[SPRT] Space Pirates", NpcFaction = true, Cluster = 2 });
            p.Ships.Add(new PhysicsShip { Id = 13, Name = "Wreck", Cluster = 2, MoveTicks = 100 * 50 });
            p.Share(Weights(0.2, 0.01, 0.01));
            d.Physics = p;
            return d;
        }

        private static string[] Lines(string report) => report.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();

        private static string[] Section(string[] lines, string title)
        {
            int at = Array.FindIndex(lines, l => l.StartsWith(title, StringComparison.Ordinal));
            Assert.True(at >= 0, title + " is missing");
            return lines.Skip(at + 1).TakeWhile(l => l.Length > 0).ToArray();
        }

        [Fact]
        public void The_report_splits_physics_by_kind_of_work()
        {
            string[] kinds = Section(Lines(CostReport.Build(Data())), "PHYSICS (MyPhysics)");
            Assert.Contains(kinds, l => l.StartsWith("   12.000  all of MyPhysics"));
            Assert.Contains(kinds, l => l.StartsWith("    8.000      all clusters together"));
            Assert.Contains(kinds, l => l.StartsWith("    1.000      finishing each cluster"));
            Assert.Contains(kinds, l => l.StartsWith("    1.000    the rest", StringComparison.Ordinal));
        }

        [Fact]
        public void Ships_are_ranked_with_wheels_folded_in_and_docked_ships_marked()
        {
            string[] ships = Section(Lines(CostReport.Build(Data())), "PHYSICS BY SHIP");
            string[] rows = ships.Where(l => l.Contains(" | ")).ToArray();
            Assert.Contains("Rover (small, 7 grids, 6 wheels)", rows[1]);
            Assert.Contains("wheels on terrain", rows[1]);
            Assert.Contains("shared", rows[1]);
            Assert.Contains("Pirate", rows[2]);
            Assert.Contains("alone", rows[2]);
            Assert.Contains(rows, l => l.Contains("docked to Carrier"));
            Assert.Contains(ships, l => l.Contains("not put on any ship"));
        }

        [Fact]
        public void Ship_costs_add_up_to_the_step_share_plus_moving()
        {
            CostData d = Data();
            PhysicsCosts p = d.Physics;
            // The two clusters take 15.4 ms alone, the normal step 10 ms
            Assert.Equal(10 / 15.4, p.StepScale(d.ClockPerMs), 6);
            PhysicsShip rover = p.Ships[0];
            Assert.Equal(p.StepMs(rover, d.ClockPerMs) + 0.2, p.TotalMs(rover, d.ClockPerMs), 6);
        }

        [Fact]
        public void Players_and_factions_have_npc_and_unowned_rows()
        {
            string[] lines = Lines(CostReport.Build(Data()));
            string[] players = Section(lines, "PHYSICS BY PLAYER");
            Assert.Contains(players, l => l.EndsWith("  Alice") && l.Contains("     2  "));
            Assert.Contains(players, l => l.EndsWith("NPC Space Pirates"));
            Assert.Contains(players, l => l.EndsWith("unowned"));
            string[] factions = Section(lines, "PHYSICS BY FACTION");
            Assert.Contains(factions, l => l.EndsWith("[AAA] Alpha"));
            Assert.Contains(factions, l => l.EndsWith("NPC [SPRT] Space Pirates"));
            Assert.Contains(factions, l => l.EndsWith("unowned"));
        }

        [Fact]
        public void The_report_says_what_measuring_cost()
        {
            string report = CostReport.Build(Data());
            Assert.Contains("a tick with a cluster stepped on its own took 2.000 ms more physics; at one in 5 that is 0.400 ms a tick on average", report);
        }

        [Fact]
        public void Chat_gets_the_top_ships_only_when_physics_is_the_biggest_cost()
        {
            CostData d = Data();
            string summary = CostReport.Summary(d);
            Assert.Contains("Costliest ships in physics", summary);
            Assert.Contains("Rover (Alice): wheels on terrain", summary);

            var tally = new CostTally();
            CostRow sector = tally.AddRow("Space Engineers", "Sandbox.Game.World.MySector");
            sector.Total = sector.Own = 1_600_000;
            d.Session.Add(sector);
            Assert.DoesNotContain("Costliest ships in physics", CostReport.Summary(d));
        }

        [Fact]
        public void Without_physics_hooks_the_report_says_why()
        {
            CostData d = Data();
            d.Physics = null;
            d.PhysicsStatus = "The physics could not be split, see NOTES.";
            Assert.Contains("  The physics could not be split, see NOTES.", CostReport.Build(d));
        }

        [Fact]
        public void The_csv_has_a_row_per_ship_and_one_for_the_rest()
        {
            PhysicsCosts p = Data().Physics;
            string[] rows = Lines(PhysicsReport.Csv(p, new Dictionary<long, string> { [10] = "Rover, the 2nd" })).Where(l => l.Length > 0).ToArray();
            Assert.StartsWith("sample,cluster,ms,ship,name,bodies,shapes,wheel_terrain", rows[0]);
            Assert.Equal(1 + 3 + 2, rows.Length);
            Assert.Contains(rows, r => r.StartsWith("0,1,10.2,10,Rover  the 2nd,100,0,700,"));
        }
    }
}
