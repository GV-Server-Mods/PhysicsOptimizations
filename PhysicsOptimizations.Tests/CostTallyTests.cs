using PhysicsOptimizer.Modules;
using Xunit;

namespace PhysicsOptimizer.Tests
{
    /// <summary>The nested stopwatch behind the server cost report: time counts once, and a missing start or end never breaks it.</summary>
    public class CostTallyTests
    {
        private readonly CostTally _tally = new();
        private readonly object _outer = new();
        private readonly object _inner = new();

        [Fact]
        public void Own_time_leaves_out_what_ran_inside()
        {
            CostRow sector = _tally.AddRow("Space Engineers", "MySector");
            CostRow logic = _tally.AddRow("Mod", "BlockLogic");
            _tally.Open(sector, _outer, 0);
            _tally.Open(logic, _inner, 10);
            Assert.Equal(30, _tally.Close(_inner, 40));
            Assert.Equal(100, _tally.Close(_outer, 100));
            _tally.EndTick();

            Assert.Equal(100, sector.Total);
            Assert.Equal(70, sector.Own);
            Assert.Equal(30, logic.Total);
            Assert.Equal(1, logic.Calls);
        }

        [Fact]
        public void Worst_is_the_worst_tick_not_the_worst_call()
        {
            CostRow row = _tally.AddRow("Mod", "Session");
            foreach (int calls in new[] { 3, 1 })
            {
                for (int i = 0; i < calls; i++)
                {
                    _tally.Open(row, _outer, 0);
                    _tally.Close(_outer, 10);
                }
                _tally.EndTick();
            }

            Assert.Equal(30, row.Worst);
            Assert.Equal(40, row.Total);
        }

        [Fact]
        public void An_end_without_a_start_is_ignored()
        {
            Assert.Equal(-1, _tally.Close(_outer, 5));
        }

        [Fact]
        public void A_start_whose_end_was_skipped_does_not_block_its_caller()
        {
            CostRow session = _tally.AddRow("Mod", "Session");
            CostRow logic = _tally.AddRow("Mod", "BlockLogic");
            _tally.Open(session, _outer, 0);
            _tally.Open(logic, _inner, 10); // threw, and the mod caught it

            Assert.Equal(50, _tally.Close(_outer, 50));
            _tally.EndTick();
            Assert.Equal(0, logic.Calls);
            Assert.Equal(50, session.Own);
        }

        [Fact]
        public void Nesting_past_the_limit_is_dropped_without_an_error()
        {
            var tally = new CostTally(maxDepth: 1);
            CostRow row = tally.AddRow("Mod", "Session");
            tally.Open(row, _outer, 0);
            tally.Open(row, _inner, 1);
            Assert.Equal(-1, tally.Close(_inner, 2));
            Assert.Equal(3, tally.Close(_outer, 3));
        }

        [Fact]
        public void Clear_forgets_the_warm_up()
        {
            CostRow row = _tally.AddRow("Mod", "Session");
            _tally.Open(row, _outer, 0);
            _tally.Close(_outer, 10);
            _tally.EndTick();
            _tally.Clear();
            Assert.Equal(new long[] { 0, 0, 0, 0 }, new[] { row.Total, row.Own, row.Worst, row.Calls });
        }
    }
}
