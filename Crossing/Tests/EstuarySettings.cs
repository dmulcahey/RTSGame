#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static void EstuarySettings()
        {
            var stock = RidgeConfig.Standard;
            // The shared fields include ten setup locks. RoleBindings checks specialists.
            Require(Enumerable.Range(0, 218).Count(i => RidgeConfig.Setting(i).Live) == 208 &&
                stock.FerryCapacity == 4 && stock.FellTicks == 90 && stock.SkimmerTicks == 120 &&
                stock.SkimmerLoad == 40 && stock.CoastSeams == 2 && stock.ShoalPairs == 3 &&
                stock.CoastAlloy == 7400 && stock.CoastRare == 1200 && stock.ShoalAlloy == 8000,
                "Estuary setup or harvest defaults");
            foreach (var (role, hp, price, ticks, speed, sight) in new[]
            {
                (Hull.Dock, 600, 180, 450, 0, 19000),
                (Hull.Skimmer, 100, 60, 240, 2400, 24000),
                (Hull.Cutter, 175, 130, 420, 3000, 28000),
                (Hull.Ferry, 200, 90, 330, 2200, 24000)
            })
            {
                Require(stock.Hits(role) == hp && stock.Price(role) == price && stock.RareCost(role) == 0 &&
                    stock.Duration(role) == ticks && stock.Speed(role, Side.Custodians) == speed &&
                    stock.Speed(role, Side.FarShore) == speed && stock.Sight(role) == sight &&
                    stock.CanTrain(Hull.Dock, role) == (role != Hull.Dock) &&
                    !stock.CanTrain(Hull.Base, role) && !stock.CanTrain(Hull.Depot, role), $"Estuary {role} terms");
            }
            Require(!stock.CanTrain(Hull.Dock, Hull.Worker) && stock.Reach(Hull.Cutter) == 24000 &&
                stock.Damage(Hull.Cutter) == 10 && stock.Period(Hull.Cutter) == 30,
                "Cutter gun or dock eligibility");

            var extrema = Preset((GridField("skimmerTicks"), 15), (GridField("skimmerLoad"), 100),
                (GridField("yieldPercent"), 200), (GridField("gatherPercent"), 50),
                (GridField("buildPercent"), 50), (GridField("trainPercent"), 200),
                (GridField("ferryCapacity"), 8), (GridField("rangePercent"), 150));
            Require(extrema.SkimmerTicks == 8 && extrema.SkimmerLoad == 200 &&
                extrema.Duration(Hull.Dock) == 225 && extrema.Duration(Hull.Ferry) == 660 &&
                extrema.Range(Hull.Cutter) == 36000 && extrema.Reach(Hull.Cutter) == 28000,
                "Combined land multipliers, half-tick rounding or sight cap");

            // Freeze the actual shore and inspect both banks from the common
            // map, never by revealing private remaining ore in a seat packet.
            var coast = RidgeMap.Generate(68231);
            var sites = Enumerable.Range(0, coast.SiteTotal).Where(coast.CoastNode).ToArray();
            int Active(RidgeConfig settings, bool wet) => sites.Count(id =>
                coast.WetNode(id) == wet && coast.Active(settings, id));
            Require(sites.Length == RidgeMap.MaxShoreSeams + RidgeMap.MaxWaterShoals &&
                Active(stock, false) == RidgeMap.MaxShoreSeams && Active(stock, true) == RidgeMap.MaxWaterShoals &&
                coast.Agreement(extrema) != coast.Agreement(stock), "Coastal sites or lobby agreement");
            var solo = Scenario.Open(Arena.Ridge, Side.FarShore, Side.Custodians, extrema, true, coast);
            Require(solo.Apply(0, Ready) && solo.Apply(1, Ready), "Estuary setup");
            solo.Step();
            Require(!solo.Apply(0, new Directive(Maneuver.Tune, GridField("ferryCapacity"), 4, 0)) &&
                !solo.Apply(0, new Directive(Maneuver.Tune, GridField("fellTicks"), 4, 0)),
                "Changed booked passenger capacity or accepted off-step clearing");
            Adjust(solo, GridField("coastSeams"), 1);
            Adjust(solo, GridField("shoalPairs"), 1);
            Adjust(solo, GridField("shoalAlloy"), 500);
            Adjust(solo, GridField("coastAlloy"), 600);
            Adjust(solo, GridField("coastRare"), 50);
            var rules = solo.Config;
            Require(Active(rules, false) == RidgeMap.MaxShoreSeams / stock.CoastSeams &&
                Active(rules, true) == RidgeMap.MaxWaterShoals / stock.ShoalPairs &&
                rules.CoastAlloy == 600 && rules.CoastRare == 50 && rules.ShoalAlloy == 500 &&
                rules.FerryCapacity == 8 && solo.View(0).Layout.Survey.SameSurvey(coast), "Site switch moved the board or changed unrelated terms");

            // Establish real events before a same-tick sight reduction. Keep
            // the event records while withdrawing transient presentation.
            var first = Own(solo,0,Hull.Patrol);
            var second = Own(solo,1,Hull.Patrol);
            var field = solo.View(0).Layout;
            const int separation = 6000;
            var stand = OpenStrip(field,separation,field.Scale.Wall(Hull.Patrol),across:true,
                anchor:(first.X,first.Y),accept:(x,y)=>
                    solo.OpenForStage(first.Id,x,y) && solo.OpenForStage(second.Id,x+separation,y) &&
                    field.FireLine(x,y,x+separation,y) && field.FireLine(x+separation,y,x,y) &&
                    Math.Abs(field.SupportGrade(x,y)-field.SupportGrade(x+separation,y))<=RidgeLayout.FirstRise);
            var opposite=(X:stand.X+separation,Y:stand.Y);
            solo.StageReach(first.Id,stand);
            solo.StageReach(second.Id,opposite);
            Order(solo,1,Maneuver.Stance,second.Id,(int)FirePolicy.Hold);
            var ready=solo.View(0);
            Require(ready.ReportedContact(second.Id) is { } target &&
                RidgeTargeting.Shot(ready,Actor(solo,0,first.Id),target).InReach,
                $"No visible Guard firing solution on {coast.Code}, {first.Id} at {stand} to {second.Id} at {opposite}");
            long serial=ready.EventSerial;
            Order(solo,0,Maneuver.Attack,first.Id,second.Id);
            bool OrderedLaunch(BattleEvent e) =>
                e.Serial>serial && e.Source==first.Id && e.Phase==RidgeEventPhase.Launch;
            Until(solo,solo.Config.Period(Hull.Patrol),()=>solo.View(0).Events.Any(OrderedLaunch),
                $"No ordered Guard launch on {coast.Code}, {first.Id} at {stand} to {second.Id} at {opposite}");
            Order(solo, 0, Maneuver.Pause, 1);
            var fire = solo.View(0);
            var launch=fire.Events.Single(OrderedLaunch);
            Require(launch.ValidPayload() && launch.Target==-1 && launch.Serial>fire.EffectsThrough,
                $"Guard launch {launch.Serial} was invalid or already retired at tick {fire.Tick}");
            Adjust(solo, GridField("fellTicks"), 3);
            Adjust(solo, GridField("skimmerTicks"), 600);
            Adjust(solo, GridField("skimmerLoad"), 1);
            Require(solo.View(0).EffectsThrough == fire.EffectsThrough, "Work edit withdrew combat evidence");
            Adjust(solo, GridField("Cutter.sightMm"), 20000);
            var report = ShelterPacket(solo, 0);
            Require(report.Paused && report.Tick == fire.Tick && report.EventSerial == fire.EventSerial &&
                report.EffectsThrough == fire.EventSerial && report.Events.Any(e=>e.Equals(launch)) &&
                report.Config.Reach(Hull.Cutter) == 20000 &&
                report.Config.FellTicks == 3 && report.Config.SkimmerTicks == 300 && report.Config.SkimmerLoad == 2 &&
                report.Layout.Survey.SameSurvey(coast) && report.Config.Equals(solo.View(1).Config), "Paused coastal terms or sight cutoff");
            Scenario.ObserveOutcome(nameof(EstuarySettings),new {
                report.Tick, report.EventSerial, report.EffectsThrough, rules.CoastAlloy, rules.CoastRare,
                rules.ShoalAlloy, report.Config.FerryCapacity, CutterReach=report.Config.Reach(Hull.Cutter)
            },RidgeAdminTicket);
            Console.WriteLine("PASS Estuary setup, four hulls, coastal ore, scaled terms, locked ferry slots and paused marine sight cutoff");
        }
    }
}
