using System;
using System.Collections.Generic;
using System.Linq;
using PhysicsOptimizer.Modules;
using Xunit;

namespace PhysicsOptimizer.Tests
{
    /// <summary>A ship stuck in a station is pushed out or anchored; the station never moves (GVK-Settings#964).</summary>
    public partial class PairPushTests
    {
        private const long Station = 5;

        private static Sim ShipInStation(bool damage)
        {
            var sim = new Sim();
            sim.World.Stations.Add(Station);
            sim.World.Damage = damage;
            sim.Tick();
            return sim;
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void A_ship_stuck_in_a_station_is_pushed_then_anchored_and_the_station_is_named(bool damage)
        {
            Sim sim = ShipInStation(damage);
            sim.Touch(600, depth: 0.6f, speed: 0.8f, b: Station);
            Assert.Equal(new[] { PairAction.Push, PairAction.Push, PairAction.Push, PairAction.Anchor }, sim.All.Take(4).Select(d => d.Action));
            Assert.All(sim.All, d => Assert.Equal((Station, ShipA), (d.Station, d.Ship)));
            Assert.True(sim.Tracker.IsStuckInShip(ShipA, sim.Now)); // the terrain rule stays out of it
        }

        [Fact]
        public void With_anchoring_off_the_ship_is_not_anchored()
        {
            Sim sim = ShipInStation(true);
            sim.Settings.AnchorOnGiveUp = false;
            sim.Touch(3600, depth: 0.6f, speed: 0.8f, b: Station);
            Assert.Equal(3, sim.Count(PairAction.Push));
            Assert.Equal(0, sim.Count(PairAction.Anchor));
        }

        [Theory]
        [InlineData(0.00f, 0.0f)]  // parked on the station
        [InlineData(0.05f, 0.5f)]  // a heavy ship rocking on its pad, a rover driving over the floor
        [InlineData(0.09f, 10f)]   // sliding along a wall
        [InlineData(0.50f, 0.0f)]  // in a wall, at rest
        public void Parked_landing_and_sliding_ships_are_never_acted_on(float depth, float speed)
        {
            foreach (bool damage in new[] { true, false })
            {
                Sim sim = ShipInStation(damage);
                sim.Touch(36000, depth, speed, b: Station);
                Assert.Empty(sim.All);
            }
        }

        [Fact]
        public void Hard_landings_and_bumps_into_a_station_are_too_short()
        {
            Sim sim = ShipInStation(true);
            for (int i = 0; i < 200; i++)
            {
                sim.Touch(10, depth: 0.5f, speed: 15f, b: Station);
                sim.Touch(60, depth: 0.03f, speed: 0.3f, b: Station);
            }
            Assert.Empty(sim.All);
        }

        /// <summary>The clang count alone never acts on a ship at a station: a rough landing pad clangs too.</summary>
        [Fact]
        public void Clangs_without_depth_do_not_push_a_ship_off_a_station()
        {
            Sim sim = ShipInStation(true);
            sim.Run(3600, 200, ShipA, Station);
            Assert.Empty(sim.All);
        }

        [Theory]
        [InlineData(PairHold.Joined)]
        [InlineData(PairHold.Station)]
        [InlineData(PairHold.Docked)]
        [InlineData(PairHold.GearLocked)]
        public void Docked_and_gear_locked_ships_at_a_station_are_left_alone(PairHold hold)
        {
            Sim sim = ShipInStation(true);
            sim.World.Hold = hold;
            sim.Touch(36000, depth: 0.6f, speed: 0.8f, b: Station);
            Assert.NotEmpty(sim.All);
            Assert.All(sim.All, d => Assert.Equal(PairAction.Hold, d.Action));
            Assert.NotEqual("", PushApartRules.DescribeHold(hold));
        }

        /// <summary>GVK-Settings#916: a rig on a station is the station, so it is never the ship that gets pushed.</summary>
        [Fact]
        public void A_rig_on_a_station_belongs_to_it_and_two_stations_are_left_alone()
        {
            Sim sim = ShipInStation(true);
            sim.World.Builds[51] = Station; // the station's own arm
            sim.World.Stations.Add(6);
            sim.Touch(600, depth: 0.6f, speed: 0.8f, a: 51, b: Station);
            sim.Touch(600, depth: 0.6f, speed: 0.8f, a: 51, b: 6);
            Assert.Empty(sim.All);

            sim.Touch(200, depth: 0.6f, speed: 0.8f, a: ShipA, b: 51);
            Assert.NotEmpty(sim.All);
            Assert.All(sim.All, d => Assert.Equal((Station, ShipA), (d.Station, d.Ship)));
        }

        [Fact]
        public void A_drill_arm_working_on_a_station_is_left_alone()
        {
            Sim sim = ShipInStation(true);
            sim.World.Builds[11] = ShipA;
            sim.World.ToolArms.Add(11);
            sim.Touch(3600, depth: 0.5f, speed: 1f, a: 11, b: Station);
            Assert.Empty(sim.All);
        }

        // --- The way out. A side view: the ship is a box of points, the station a set of solid boxes.

        private struct Box
        {
            public double X0, X1, Y0, Y1;
            public bool Holds(double x, double y, double grow) => x > X0 - grow && x < X1 + grow && y > Y0 - grow && y < Y1 + grow;
        }

        private static List<PairExit> Out(Box ship, double push, double reach, bool gravity, params Box[] station)
        {
            var exits = new List<PairExit>();
            StationExitRules.Find(Upright, gravity ? (0.0, 1.0, 0.0) : (0.0, 0.0, 0.0), (way, meters, touching, limit) =>
            {
                int hits = 0;
                double grow = touching ? 0.1 : -0.1;
                for (double x = ship.X0; x <= ship.X1 + 1e-9; x += 0.5)
                for (double y = ship.Y0; y <= ship.Y1 + 1e-9; y += 0.5)
                {
                    if (station.Any(b => b.Holds(x + way.X * meters, y + way.Y * meters, grow)) && ++hits >= limit) return hits;
                }
                return hits;
            }, push, reach, exits);
            return exits;
        }

        private static readonly Box Floor = new Box { X0 = -100, X1 = 100, Y0 = -2.5, Y1 = 0 };

        private static Box At(double x0, double y0, double width, double height) => new Box { X0 = x0, X1 = x0 + width, Y0 = y0, Y1 = y0 + height };

        [Fact]
        public void A_ship_with_its_nose_in_a_wall_backs_out_of_it()
        {
            // 2 m into the wall of a hangar 200 m long: the box around the station would send it 100 m the other way
            Box wall = At(10, 0, 2.5, 30);
            List<PairExit> exits = Out(At(-8, 0, 20, 5), push: 0.5, reach: 6, gravity: true, Floor, wall);
            Assert.Equal((-1.0, 0.0), (exits[0].X, exits[0].Y));
            Assert.InRange(exits[0].Clearance, 1.5, 2.25);
            Assert.False(exits[0].MovesSecond);
            Assert.Equal(0.5, StationExitRules.StepMeters(exits[0], 0.5));
        }

        [Fact]
        public void A_push_never_goes_past_just_clear()
        {
            Box wall = At(10, 0, 2.5, 30);
            PairExit exit = Out(At(-9.5, 0, 20, 5), push: 4, reach: 32, gravity: true, Floor, wall)[0];
            Assert.InRange(StationExitRules.StepMeters(exit, 4), 0.25, 0.85);
        }

        [Fact]
        public void A_ship_sunk_into_a_floor_goes_up_once_one_push_clears_it()
        {
            Box ship = At(0, -1.2, 10, 5);
            Assert.DoesNotContain(Out(ship, push: 1.0, reach: 3, gravity: true, Floor), e => e.Y > 0);
            PairExit up = Out(ship, push: 1.5, reach: 1.5, gravity: true, Floor)[0];
            Assert.Equal(1.0, up.Y);
            Assert.InRange(StationExitRules.StepMeters(up, 1.5), 1.1, 1.4);
        }

        [Fact]
        public void With_gravity_it_is_never_pushed_down()
        {
            Box ceiling = At(-100, 4, 200, 2.5);
            Assert.DoesNotContain(Out(At(0, 0.5, 10, 4), push: 4, reach: 32, gravity: true, ceiling), e => e.Y < 0);
            Assert.Contains(Out(At(0, 0.5, 10, 4), push: 4, reach: 32, gravity: false, ceiling), e => e.Y < 0);
        }

        [Fact]
        public void Deep_inside_a_station_there_is_no_way_out_and_no_push()
        {
            Assert.Empty(Out(At(0, 0, 10, 5), push: 0.5, reach: 3, gravity: true, At(-100, -100, 200, 200)));
        }

        [Fact]
        public void A_ship_that_only_leans_into_a_wall_is_moved_off_it_not_along_it()
        {
            // 5 cm in: less than the sample points see, though the contacts said deeper at some edge
            Box wall = At(10, 0, 2.5, 30);
            List<PairExit> exits = Out(At(-9.95, 0.2, 20, 5), push: 0.5, reach: 3, gravity: true, wall);
            Assert.Equal((-1.0, 0.0), (exits[0].X, exits[0].Y));
            Assert.InRange(StationExitRules.StepMeters(exits[0], 0.5), 0.1, 0.4); // just clear
        }

        private static bool EndsIn(Box ship, PairExit exit, double push, Box block)
        {
            double step = StationExitRules.StepMeters(exit, push);
            double x = ship.X0 + exit.X * step, y = ship.Y0 + exit.Y * step;
            return x < block.X1 - 0.1 && x + ship.X1 - ship.X0 > block.X0 + 0.1 && y < block.Y1 - 0.1 && y + ship.Y1 - ship.Y0 > block.Y0 + 0.1;
        }

        [Fact]
        public void A_ship_pressed_into_the_floor_is_lifted_and_not_pushed_into_a_pillar()
        {
            // Off the edge of the floor it touches less, but there it would stand in the pillar
            Box floor = At(-100, -2.5, 103, 2.5), pillar = At(12, 0, 2.5, 30), ship = At(0, -0.05, 10, 5);
            List<PairExit> exits = Out(ship, push: 4, reach: 26, gravity: true, floor, pillar);
            Assert.Equal(1.0, exits[0].Y);
            Assert.InRange(StationExitRules.StepMeters(exits[0], 4), 0.1, 0.4);
            Assert.All(exits, e => Assert.False(EndsIn(ship, e, 4, pillar)));
        }

        [Fact]
        public void A_ship_on_a_floor_that_leans_into_a_wall_goes_level_off_the_wall()
        {
            Box wall = At(10, 0, 2.5, 30);
            PairExit exit = Out(At(-9.95, -0.05, 20, 5), push: 0.5, reach: 3, gravity: true, Floor, wall)[0];
            Assert.Equal((-1.0, 0.0), (exit.X, exit.Y));
            Assert.True(double.IsInfinity(exit.Clearance)); // it still stands on the floor: the log must not call it clear
        }

        [Fact]
        public void A_ship_is_never_pushed_through_a_wall()
        {
            // 0.4 m into the wall and no room to back out: only the far side of the wall is free
            Box wall = At(10, -50, 2.5, 100), behind = At(-100, -50, 106.3, 100);
            Assert.Empty(Out(At(6.4, 0, 4, 4), push: 0.5, reach: 26, gravity: true, wall, behind));
            Assert.Empty(Out(At(6.4, 0, 4, 4), push: 4, reach: 26, gravity: true, wall, behind));
        }

        [Fact]
        public void A_ship_halfway_through_a_wall_still_goes_out_the_shorter_side()
        {
            PairExit exit = Out(At(-6, 0, 20, 5), push: 0.5, reach: 26, gravity: true, At(0, -50, 2.5, 100))[0];
            Assert.Equal((1.0, 0.0), (exit.X, exit.Y));
            Assert.InRange(exit.Clearance, 8, 9.5);
        }

        /// <summary>One-metre cells: a hull sunk into a station floor, and any number of other parts that touch nothing.</summary>
        private static StationSamples Hull(int partsInFront, double sunk)
        {
            var points = new List<(double X, double Y, double Z)> { (0, 0, 0) };
            for (int i = 0; i < 8; i++) points.Add(((i & 1) == 0 ? 0.4 : -0.4, (i & 2) == 0 ? 0.4 : -0.4, (i & 4) == 0 ? 0.4 : -0.4));
            var samples = new StationSamples();
            for (int part = 0; part <= partsInFront; part++)
            {
                bool hull = part == partsInFront;
                var group = new StationSamples.Group
                {
                    Has = (x, y, z) => hull && y <= 0,
                    Colliding = hull,
                    PerMeter = way => way,
                    Inside = points.ToArray(),
                    Touching = points.Select(p => (p.X * 1.5, p.Y * 1.5, p.Z * 1.5)).ToArray(),
                    Min = (-1000, -1000, -1000),
                    Max = (1000, 1000, 1000)
                };
                for (int i = 0; i < 500; i++) group.Cells.Add((i % 25, 1.0 + i / 100 - sunk, i / 25 % 4));
                samples.Add(group);
            }
            samples.ShareCells();
            return samples;
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(5)]
        [InlineData(40)]
        public void Parts_that_touch_nothing_do_not_use_up_the_search(int parts)
        {
            StationSamples samples = Hull(parts, sunk: 0.3);
            var exits = new List<PairExit>();
            StationExitRules.Find(Upright, (0.0, 1.0, 0.0), samples.Hits, 2, 26, exits, samples.NextWay);
            Assert.Equal(1.0, exits[0].Y);
            Assert.InRange(exits[0].Clearance, 0.1, 0.4);
        }

        [Theory]
        [InlineData(1, 3, 3.0)]   // 0.5 + 1 + 1.5
        [InlineData(3, 3, 1.5)]   // the last push only
        [InlineData(1, 0, 32.0)]  // no limit
        [InlineData(1, 1000, 32.0)]
        public void It_looks_no_further_than_the_pushes_left_can_move_it(int attempt, int maxAttempts, double reach)
        {
            Assert.Equal(reach, StationExitRules.ReachMeters(i => PushApartRules.PairPushMeters(0.5, 2.0, i), attempt, maxAttempts), 6);
        }

        [Fact]
        public void Only_the_ship_is_queued_and_the_station_never()
        {
            string source = Source("Modules", "GridDefender.cs");
            string decide = Method(source, "private void ApplyStationDecision(");
            Assert.Contains("GridId = ship.EntityId, ConvertToStatic = true", decide);
            Assert.DoesNotContain("GridId = station", decide);
            string push = Method(source, "private string PushOutOfStation(");
            Assert.Contains("EnqueuePush(ship, ", push);
            Assert.DoesNotContain("EnqueuePush(station", push);
            Assert.Contains("inside || Vector3D.Dot(direction, up) > 0.9 ? station : null", push); // a ship that only leans in may not enter it
            Assert.Contains("FreeMeters(ship, stuckIn, direction, step, shortMeters) < step) continue;", push);

            // One search a tick, however many ships are stuck in stations
            Assert.Contains("while (_dueDecisions.Count > 0 && !searched)", Method(source, "private void UpdateStuckShips("));

            string holds = Method(Source("Modules", "StuckShipWorld.cs"), "private static PairHold HoldForShipInStation(");
            foreach (string check in new[] { "HasStaticMember(ship)", "IsHeldByAnotherShip(ship)", "HasLockedLandingGear(ship)" }) Assert.Contains(check, holds);
            // The last word at execution: nothing joined to a station is moved or converted
            Assert.Contains("MayPushConstruct(GridUtils.HasStaticMember(grid)", Method(source, "private void ProcessPushQueue("));
        }
    }
}
