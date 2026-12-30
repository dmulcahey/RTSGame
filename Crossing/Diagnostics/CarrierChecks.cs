#nullable enable
using System.Linq;
using System.Text.Json;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // OBS1. A visible ally is not an enemy. Use the report from a real
        // no-fog opening and count the opposing team from the declarations.
        private static void DecisionAudience()
        {
            var roster=new RidgeRoster(MatchFixtures.People(4,teamSize:2,sight:true));
            Require(MatchFixtures.Rules(roster.Count).TrySet(RidgeConfig.FogIndex,0,out var rules),
                "Cannot configure a clear diagnostic opening");
            var game=new Duel(new RidgeDeployment(roster,RidgeMap.Reference,rules));
            var watch=new RidgeWatch(game);
            CommitRoster(game);
            var seat=watch.Observe(0);
            var full=watch.Observe(RidgeWatch.All);
            int expected=seat.Units.Count(c=>c.Seat==2 || c.Seat==3);
            Require(!seat.Config.Fog && seat.Units.Any(c=>c.Seat==1) && expected>0 &&
                full.IsAllSeatsObserver && full.Seat==seat.Seat,"Missing clear participant and Watch controls");
            var monitor=new MatchAudit();
            monitor.Decision(seat);
            DenyObservation(()=>monitor.Decision(full),"privileged controller diagnostic");
            var bank=JsonSerializer.SerializeToElement(monitor.Report(game.Tick)).GetProperty("banks")[0];
            Require(bank.GetProperty("decisions").GetInt32()==1 &&
                bank.GetProperty("lastVisibleEnemies").GetInt32()==expected,
                "Diagnostic counted allied contacts or a refused decision");
        }

        internal static void CarrierWindows()
        {
            DecisionAudience();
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

            // Private planning diagnostics must not compete with carrier
            // windows or mistake a different seat's equal actor ID for a turn.
            monitor.Assignment(1,0,7,-1,2,"open haul lane");
            monitor.Assignment(31,0,7,2,1,"restore alloy");
            monitor.Assignment(31,1,7,1,2,"open surveyed lane");
            monitor.Assignment(61,0,7,1,2,"open haul lane");
            monitor.Assignment(91,0,7,2,2,"open haul lane");
            monitor.Refusal(new Directive(Maneuver.Gather,7,2),new RidgeOrderResult(91,0,7,
                RidgeOrderStage.Refused,RidgeReason.Route));
            var report=JsonSerializer.SerializeToElement(monitor.Report(91));
            var banks=report.GetProperty("banks");
            var privateOrders=report.GetProperty("decisions");
            Require(banks[0].GetProperty("workerSwitches").GetInt32()==2 &&
                banks[0].GetProperty("workerReversals").GetInt32()==1 &&
                banks[1].GetProperty("workerReversals").GetInt32()==0 &&
                privateOrders.GetArrayLength()==4 &&
                privateOrders[2].GetProperty("kind").GetString()=="worker-reversal" &&
                privateOrders[3].GetProperty("reason").GetString()=="Route",
                "Worker reversal or refusal attribution");
            Expect(("stationary-return", 4, 8));
        }
    }
}
