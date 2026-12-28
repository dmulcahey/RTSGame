#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        // The test rig supplies a few actors at bridge scale. The ordinary
        // order, visibility, travel and casualty paths run each simulation tick.
        internal int SpanFixture(int seat, Hull kind, int span, int offset, int dy = 0, bool ore = false)
        {
            using var edit = new Scenario.Edit(this);
            var u = RidgeAdd(seat, kind, (OriginX + offset, layout.SpanY(span) + dy));
            if (RidgeStanding.Armed(kind)) u.Fire = FirePolicy.Hold;
            if (ore)
            {
                u.Cargo = 7;
                u.LoadNode = HomeNode(homePads[seat]);
            }
            ObservePassages();
            return u.Id;
        }

        internal void CutBoth()
        {
            using var edit = new Scenario.Edit(this);
            ChangeSpan(0, false);
            ChangeSpan(1, false);
            ObservePassages();
        }
    }

    public static partial class DuelChecks
    {
        private static RidgeConfig RiverSettings(bool fog = true) =>
            Preset((GridField("fog"), fog ? 1 : 0), (GridField("startAlloy"), 1000),
                (GridField("outerLimit"), 2), (GridField("spanHP"), 100), (GridField("collapseTicks"), 30),
                (GridField("Heavy.damage"), 48), (GridField("Heavy.periodTicks"), 12),
                (GridField("siege"), 100),
                (GridField("fs.repairBridge"), 60), (GridField("cu.repairBridge"), 80),
                (GridField("fs.newBridge"), 120), (GridField("cu.newBridge"), 150),
                (GridField("fs.repairBridgeTicks"), 60), (GridField("cu.repairBridgeTicks"), 30),
                (GridField("fs.newBridgeTicks"), 90), (GridField("cu.newBridgeTicks"), 60));

        // Timing and handoff checks start at the actual stand. A Watch
        // crew services the end plate, a fixed-pad crew the surveyed approach.
        private static int StageBridgeWorker(Duel d,int seat,int span)
        {
            var view=d.View(seat);
            var map=view.Layout;
            int bank=view.BankOf(seat);
            int x=RidgeBridgePermit.StandX(map,span,bank,Hull.Worker);
            return TerrainStand(d,map,seat,Hull.Worker,x,map.BridgeAnchor(span,bank).Y);
        }

        private static void EngineeringChecks()
        {
            var cfg = RiverSettings();
            var d = Match(cfg, true);
            int gun = d.SpanFixture(0, Hull.Heavy, 0, -6000);
            int lost = d.SpanFixture(0, Hull.Worker, 0, 2000, -1800, true);
            int safe = d.SpanFixture(0, Hull.Worker, 0, 2001, 1800, true);
            Require(!d.Apply(1, new Directive(Maneuver.Breach, gun, 0)) &&
                !d.Apply(0, new Directive(Maneuver.Breach, gun, -1)) &&
                !d.Apply(0, new Directive(Maneuver.Breach, gun, 0, 1)) &&
                !d.Apply(0, new Directive(Maneuver.Breach, safe, 0)) &&
                !d.Apply(0, new Directive(Maneuver.Engineer, safe, 2)) &&
                !d.Apply(0, new Directive(Maneuver.Engineer, gun, 2)) &&
                !d.Apply(1, new Directive(Maneuver.Breach, Own(d, 1, Hull.Patrol).Id, 0)),
                "Accepted illicit, hidden, malformed or loaded engineering order");
            d.StartWatchActivity();
            Order(d, 0, Maneuver.Breach, gun, 0);
            d.Step();
            Require(d.View(0).Passages[0].Health == 52 && Actor(d, 0, gun).Span == 0,
                "Span did not take the first shot from the selected gun");
            Require(d.WatchActivity.Combat==1,"Bridge shooter missing from actor activity");
            d.StartWatchActivity();
            Advance(d, 11);
            Require(d.View(0).Passages[0].Health == 52, "Bridge ignored weapon cooldown");
            Require(d.WatchActivity.Combat==0,"Counted a breach on cooldown as firing");
            d.Step();
            Require(d.View(0).Passages[0].Health == 4 && d.WatchActivity.Combat==1, "Second bridge hit wrong");
            Advance(d, 12);
            var before = d.View(0);
            Require(before.Passages[0].Warning == 30 && before.Layout.Open(0) &&
                before.Passages[0].Open && before.Passages[0].Health == 0,
                "No last-chance warning before physical collapse");
            Order(d, 0, Maneuver.Pause, 1);
            d.Step();
            Require(d.Tick == before.Tick && d.View(0).Passages[0].Warning == 30,
                "Paused time consumed the deck evacuation window");
            Order(d, 0, Maneuver.Pause, 0);
            Advance(d, 29);
            Require(Actor(d, 0, lost).Cargo == 7 && d.View(0).Passages[0].Warning == 1,
                "Occupied span failed before warning elapsed");
            d.Step();
            var after = d.View(0);
            Require(!after.Layout.Open(0) && after.Layout.Open(1) && !after.Passages[0].Open &&
                after.Layout.Blocked(OriginX + 2000, after.Layout.MainY) &&
                !after.Layout.Blocked(OriginX + 2001, after.Layout.MainY) &&
                after.Units.All(a => a.Id != lost) && after.HonourRoll.Count(c => c.Lineage == lost) == 1 &&
                Actor(d, 0, safe).Cargo == 7 && after.Stock == 1000 && after.Delivered == 0,
                "Collapse casualty boundary, retirement, adjacent span or lost cargo mismatch");
            Require(before.Layout.Open(0) && before.Passages[0].Warning == 30, "Old survey mutated in place");

            // A hidden cut must be byte-identical to an intact world until
            // legitimate observation. A shot never discloses a hidden actor.
            d = Match(cfg);
            var intact = Match(cfg);
            int hidden = d.SpanFixture(0, Hull.Heavy, 1, -6000);
            intact.SpanFixture(0, Hull.Heavy, 1, -6000);
            Order(d, 0, Maneuver.Breach, hidden, 1);
            Advance(d, 55);
            Advance(intact, 55);
            Require(!d.View(0).Layout.Open(1) && d.View(1).Layout.Open(1) &&
                SeatPacket(d.View(1)).SequenceEqual(SeatPacket(intact.View(1))),
                "Unknown collapse or lane masks leaked through the server packet");
            d.SpanFixture(1, Hull.Scout, 1, 6500);
            var scouted = ShelterPacket(d, 1);
            Require(!scouted.Layout.Open(1) && scouted.Passages[1].Seen &&
                !scouted.Passages[1].Open && scouted.Passages[1].LastSeen == d.Tick,
                "Scout did not discover the actual loss of the bypass");

            d = Match(RiverSettings(false));
            d.CutBoth();
            int west = d.SpanFixture(0, Hull.Worker, 0, -13000);
            int east = StageBridgeWorker(d,1,1);
            Require(d.View(0).Layout.OpenMask == 0, "Fixture expected complete severance");
            Order(d, 0, Maneuver.Engineer, west, 0);
            Order(d, 0, Maneuver.Engineer, west, 0);
            Advance(d, 5);
            var enRoute = d.View(0);
            Require(enRoute.Stock == 940 && enRoute.Passages[0].Left == 60 &&
                Actor(d, 0, west).X < enRoute.Layout.Approach(0,0).X,
                "Repeated dispatch double charged or construction began off site");
            Order(d, 0, Maneuver.Stop, west);
            Require(d.View(0).Stock == 1000 && d.View(0).Passages[0].Builder == 0,
                "Uncommitted bridge materials did not return on Stop");
            Order(d, 0, Maneuver.Engineer, west, 0);
            Until(d, 90, () => d.View(0).Passages[0].Left == 59, "Worker never reached the landing");
            var rival = ShelterPacket(d, 1).Passages[0];
            Require(rival.Seen && rival.Side == 0 && rival.Builder == west && rival.Total == 0 &&
                rival.Left == 0 && Actor(d, 1, west).Span == -1, "Sighted work leaked private timing");
            Order(d, 1, Maneuver.Engineer, east, 1);
            var booked = d.View(1);
            Require(booked.Passages[1].Builder == east && booked.Passages[1].Total == 30 &&
                booked.Passages[1].Left == 30 && At(Actor(d,1,east),booked.Layout.Approach(1,1)),
                "East-bank repair did not start at its quoted landing");
            Advance(d, 29);
            Require(d.View(1).Stock == 920 && d.View(1).Passages[1].Left == 1 &&
                d.View(1).Layout.OpenMask == 0, "Wrong east-bank repair terms or premature route");
            d.Step();
            Require(d.View(1).Layout.OpenMask == 2 && d.View(0).Passages[0].Left == 29,
                "Independent bank repairs shared a timer");
            Advance(d, 29);
            Require(d.View(0).Layout.OpenMask == 3 && d.View(0).Passages[0].Health == 100 &&
                d.View(0).Stock == 940 && !d.Apply(0, new Directive(Maneuver.Engineer, west, 0)),
                "Original deck did not reopen cleanly after a paid repair");

            d = Match(RiverSettings(false));
            d.CutBoth();
            east = StageBridgeWorker(d,1,2);
            int middle = d.View(1).Layout.SpanY(2);
            // An unbuilt crossing needs a site. A broken one keeps its footings.
            CheckPermit(d,1,new Directive(Maneuver.Engineer,east,2),false);
            CheckPermit(d,1,new Directive(Maneuver.SiteBridge,east,2,middle),true);
            Advance(d, 59);
            Require(d.View(1).Passages[2].Left == 1 && d.View(1).Layout.OpenMask == 0,
                "New bridge was not one tick short of opening at interruption");
            d.StrikeSite(east);
            d.Step();
            Require(d.View(1).Stock == 850 && d.View(1).Passages[2].Builder == 0 &&
                d.View(1).Layout.OpenMask == 0, "Dead engineer opened the crossing or refunded spent materials");
            west = StageBridgeWorker(d,0,2);
            CheckPermit(d,0,new Directive(Maneuver.SiteBridge,west,2,middle),true);
            Advance(d, 89);
            Require(d.View(0).Stock == 880 && d.View(0).Passages[2].Left == 1 &&
                d.View(0).Layout.OpenMask == 0, "New bridge inherited old progress");
            d.Step();
            var link = ShelterPacket(d, 1).Layout;
            Require(link.OpenMask == 4 && link.SpanY(2) == middle &&
                link.Clear(link.Approach(2,0).X,middle,link.Approach(2,1).X,middle),
                "New paid bridge did not create a real route");
            gun = d.SpanFixture(0, Hull.Heavy, 2, -11000, 2300);
            int deck = d.SpanFixture(0, Hull.Scout, 2, 9900);
            Order(d, 0, Maneuver.Breach, gun, 2);
            Advance(d, 55);
            Require(d.View(0).Layout.OpenMask == 0 && d.View(0).Units.All(c => c.Id != deck) &&
                Actor(d, 0, west).Health > 0, "Fresh alignment used the original short gap");
            Order(d, 0, Maneuver.Engineer, west, 2);
            Advance(d, 90);
            Require(d.View(0).Layout.OpenMask == 4 && d.View(0).Stock == 760,
                "Rebuilding the new alignment skipped material cost or stayed sealed");
            Console.WriteLine("PASS engineering: firing, warning, cut boundary, fog, two repairs, paid third link, interruption and rebuild.");
        }
    }
}
