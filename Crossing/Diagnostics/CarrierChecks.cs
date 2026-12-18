#nullable enable
using System.Linq;
using System.Text.Json;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static void CarrierWindows()
        {
            var monitor = new MatchAudit();
            void Sample(int tick, bool held = false, int receiver = 3, int x = 10, int window = 3)
                => monitor.Carrier(tick, 7, 0, x, 20, 2, receiver, 5, held, held ? "route" : null, window);

            void Expect(params (string kind, int since, int tick)[] expected)
            {
                var actual = monitor.CarrierLeads.Select(item =>
                {
                    var row = JsonSerializer.SerializeToElement(item);
                    return (row.GetProperty("kind").GetString()!, row.GetProperty("since").GetInt32(),
                            row.GetProperty("tick").GetInt32());
                });
                Require(actual.SequenceEqual(expected), "Unexpected carrier alert or counted ineligible ticks");
            }

            // A short hold previously caused a premature alert. A long hold swallowed it.
            foreach (int duration in new[] { 2, 6 })
            {
                monitor = new MatchAudit();
                Sample(1);
                for (int i = 2; i < 2 + duration; i++) Sample(i, held: true);
                int released = 2 + duration;
                for (int i = released; i < released + 3; i++) Sample(i);
                Expect(("loaded-hold", 2, 2));
                for (int i = released + 3; i <= released + 9; i++) Sample(i);
                Expect(("loaded-hold", 2, 2), ("stationary-return", released, released + 3));
            }

            monitor = new MatchAudit();
            Sample(1);
            Sample(2);
            Sample(3);
            for (int i = 4; i <= 7; i++) Sample(i, receiver: 4);
            Expect(("stationary-return", 4, 7));
            for (int i = 8; i <= 12; i++) Sample(i, receiver: 4, x: 11);
            Expect(("stationary-return", 4, 7), ("stationary-return", 8, 11));

            // Missing observations break continuity. A shorter threshold can be crossed between checks.
            monitor = new MatchAudit();
            Sample(1);
            Sample(2);
            for (int i = 4; i <= 7; i++) Sample(i, window: 6);
            Sample(8);
            Sample(9);
            Expect(("stationary-return", 4, 8));
        }
    }
}
