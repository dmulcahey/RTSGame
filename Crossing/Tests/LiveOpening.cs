#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Reopen an unsealed choice after the first decision. The worker
        // assignment, load, orders and purchases on tick one all remain real.
        internal static void LiveOpening()
        {
            const int interval = 15;
            foreach (int seat in new[] { 0, 1 })
            foreach (Side faction in new[] { Side.FarShore, Side.Custodians })
            {
                bool fs = faction == Side.FarShore;
                Side west = seat == 0 ? faction : fs ? Side.Custodians : Side.FarShore;
                int offer = GridField(fs ? "worksPrime" : "worksReserve");
                var setup = Preset((GridField("aiStyle"), 2), (GridField("startAlloy"), 1000),
                    (GridField("fog"), 1), (GridField("thinkTicks"), 60),
                    (offer, fs ? RidgeConfig.Standard.WorksStock : 0));
                var map = InvestmentGround(seat, faction).WithPrivateDeposits();
                foreach (string scenario in new[] { "unchanged", "hidden", "scouted", "fog off" })
                {
                    string label = $"Seat {seat} {faction} live investment {scenario}";
                    var d = Scenario.Open(Arena.Ridge, west, Side.FarShore, setup, true, map, 0);
                    Require(d.Apply(0, Ready) && d.Apply(1, Ready), label + " readiness");
                    if (fs) SurveyInvestment(d,seat);
                    if(d.Tick==0) d.Step();
                    Require(d.Tick==1 && setup.PlanDue(d.Tick),label + " missed the first scheduled choice");
                    d.Think(seat);
                    var first = d.View(seat).HomeWorks;
                    Require(first.Phase == SitePhase.Seating && first.Builder == 0 && !first.Independent,
                        label + " no baseline commitment");
                    d.Step();
                    Order(d, seat, Maneuver.Found, 0, 3);
                    int raider = Own(d, 1 - seat, Hull.Patrol).Id;
                    int scout = Own(d, seat, Hull.Patrol).Id;
                    // A held-out local intrusion must start unseen,
                    // yet admit a patrol with a clear view across the grade.
                    var observer = d.View(seat);
                    int gap = setup.Sight(Hull.Patrol)/2;
                    var terrain=observer.Layout;
                    var raid = OpenStrip(terrain,gap,terrain.Scale.Wall(Hull.Patrol),
                        anchor:terrain.Pad(observer.HomePad),
                        accept:(x,y) => terrain.InHomeland(observer.HomePad,x,y) &&
                            d.OpenForStage(raider,x,y) && !RidgeVision.Current(observer,x,y) &&
                            d.OpenForStage(scout,x,y+gap) && terrain.FireLine(x,y,x,y+gap));
                    d.StageReach(raider, raid);
                    bool Seen() => d.View(seat).Units.Any(c => c.Id == raider);
                    Require(!Seen(), label + " intruder must start outside sight");
                    Adjust(d, GridField("thinkTicks"), interval);
                    if (scenario != "unchanged") Adjust(d, offer, RidgeConfig.Standard[offer]);
                    if (scenario == "scouted")
                        d.StageReach(scout, (raid.X, raid.Y+gap));
                    if (scenario == "fog off") Adjust(d, GridField("fog"), 0);
                    Require(d.Tick == 2, label + " edits advanced time");
                    for (; d.Tick < 1 + interval; d.Step())
                    {
                        d.Think(seat);
                        Require(d.View(seat).HomeWorks.Phase == SitePhase.Cold, label + " premature decision");
                    }
                    Require(Seen() == (scenario == "scouted" || scenario == "fog off"), label + " wrong observation");
                    d.Think(seat);
                    var k = d.View(seat).HomeWorks;
                    if (scenario == "hidden" && fs)
                        Require(k.Phase == SitePhase.Moving && (k.TargetX, k.TargetY) != (k.X, k.Y) &&
                            CampusReport.PrimeAt(d.View(seat).Layout, k.TargetX, k.TargetY), label + " missed rich berth");
                    else if (scenario == "hidden")
                        // The paid plant becomes independent after construction.
                        Require(k.Phase == SitePhase.Seating && k.Pending && !k.Independent &&
                            k.Builder > 0 && k.Quote == d.Config.WorksBuildPrice &&
                            Actor(d, seat, k.Builder).State == Work.Commission, label + " lost paid builder");
                    else
                        Require(k.Phase == SitePhase.Seating && k.Builder == 0 && !k.Independent && k.Quote == 0,
                            label + " chose a risky commitment");
                }
                Console.WriteLine($"PASS seat {seat} {faction} live investment {interval} ticks after first choice, unchanged, hidden, local scout and fog off");
            }
        }
    }
}
