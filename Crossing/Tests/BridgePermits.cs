#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Exercise the panel's query on a decoded seat packet, then send the
        // original directive to the authority. The expected answer is independent.
        private static void CheckPermit(Duel d, int seat, Directive order, bool expected)
        {
            var report = ShelterPacket(d, seat);
            bool preview = RidgeBridgePermit.Allows(report, order);
            bool accepted = d.Apply(seat, order);
            Require(preview == expected && accepted == expected,
                $"Bridge {order.Action} actor {order.Unit} span {order.X} y {order.Y}, seat {seat}, " +
                $"tick {d.Tick}, preview {preview}, accepted {accepted}, expected {expected}");
        }

        private static RidgeConfig SingleLimit()
        {
            Require(RiverSettings().TrySet(GridField("outerLimit"),1,out var one),"Set one outer commitment");
            return one;
        }

        private static Duel OnePermit(RidgeMap map)
        {
            var d=new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,SingleLimit(),false,map);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"One outer commitment");
            return d;
        }

        public static void BridgePermits()
        {
            foreach (int seat in new[] { 0, 1 })
            {
                var legacy = RidgeMap.Generate(68231, seat != 0).WithFrontier(true, true);
                var board = legacy.WithWilds();
                int sign = seat == 0 ? -1 : 1, rival = 1 - seat;
                int price = seat == 0 ? 120 : 150, ticks = seat == 0 ? 90 : 60;
                int north = board.MainY - 213347, south = board.MainY + 13400;
                const int outer = RidgeMap.NorthSite, low = RidgeMap.SouthSite;
                var d = OnePermit(board);
                int Place(int offset, int y, bool carrying = false) =>
                    d.SpanFixture(seat, Hull.Worker, outer, sign * offset, y - board.SpanY(outer), carrying);
                // The north worker is on the opposite shore from its home.
                int upper = Place(-14000, north), lower = Place(11000, south);
                int loaded = Place(-11000, north + 2300, true);
                var ids = new HashSet<int> { lower, upper, loaded };
                var v = ShelterPacket(d, seat);
                var permit = RidgeBridgePermit.Preview(v, outer);
                Require(permit.ChooseSite && permit.Alloy == price && permit.Ticks == ticks &&
                    permit.Select(v.Units, ids, out _)?.Id == upper &&
                    RidgeBridgePermit.Preview(v,low).Select(v.Units, ids, out _)?.Id == lower,
                    "The two strip buttons did not quote and bind their nearby worker");
                var build = new Directive(Maneuver.SiteBridge, upper, outer, north);
                CheckPermit(d, rival, build, false);
                CheckPermit(d, seat, new Directive(Maneuver.SiteBridge, loaded, outer, north), false);
                CheckPermit(d, seat, new Directive(Maneuver.Engineer, upper, outer), false);
                CheckPermit(d, seat, new Directive(Maneuver.SiteBridge, upper, outer, board.MainY - 209999), false);
                CheckPermit(d, seat, build, true);
                CheckPermit(d, seat, build, true);
                CheckPermit(d, seat, new Directive(Maneuver.SiteBridge, lower, low, south), false);
                CheckPermit(d, seat, new Directive(Maneuver.SiteBridge, upper, outer, north + 1), false);
                // Either outer button occupies only that single permit.
                int middle = d.SpanFixture(seat, Hull.Worker, 2, sign * 14000);
                CheckPermit(d, seat, new Directive(Maneuver.SiteBridge, middle, 2, board.SpanY(2)), true);
                var both = ShelterPacket(d, seat);
                Require(both.Passages[outer].Builder == upper && both.Passages[2].Builder == middle &&
                    both.Stock == 1000 - 2 * price, "The middle and outer jobs must remain independent");
                Order(d, seat, Maneuver.Stop, middle);
                var enRoute = Actor(d, seat, upper);
                Require(enRoute.TargetX == OriginX - sign * 11000 && enRoute.TargetY == north &&
                    enRoute.PaidAlloy == price && d.View(seat).Stock == 1000 - price &&
                    d.View(seat).Passages[outer].Total == ticks && Actor(d, seat, loaded).Cargo == 7,
                    "Bank, payment, duplicate dispatch or load changed");
                Order(d, seat, Maneuver.Stop, upper);
                Require(d.View(seat).Stock == 1000 && d.View(seat).Passages[outer].Builder == 0,
                    "Cancelling in transit must release the sole reservation");
                var local = new Directive(Maneuver.SiteBridge, lower, low, south);
                CheckPermit(d, seat, local, true);
                d.Step();
                Require(d.View(seat).Passages[low].Left == ticks - 1, "Expected actual work at the bank");
                Order(d, seat, Maneuver.Stop, lower);
                Require(d.View(seat).Stock == 1000 - price && d.View(seat).Passages[low].Builder == 0 &&
                    !d.View(seat).Layout.Open(low), "Cancelling on site recovered spent alloy or opened a deck");

                // Legacy board 2 remains a fixed alignment with field rates.
                var fixedMap = FreeStart(legacy);
                int worker = fixedMap.SpanFixture(seat, Hull.Worker, 2, sign * 11000);
                CheckPermit(fixedMap, seat, new Directive(Maneuver.SiteBridge, worker, 2, legacy.SpanY(2)), false);
                CheckPermit(fixedMap, seat, new Directive(Maneuver.Engineer, worker, 2), true);
                Require(fixedMap.View(seat).Stock == 1000 - price, "Legacy field price changed");

                // A rival commissions at the far end of the shared outer
                // permit. Before scouting, an unseen deck cannot reject or
                // discount our own distant dispatch, or become a breach target.
                var built = OnePermit(board);
                var empty = OnePermit(board);
                (int Builder, int Observer) Stage(Duel game)
                {
                    int builder = game.SpanFixture(seat, Hull.Worker, outer, sign * 11000, north - board.SpanY(outer));
                    int observer = game.SpanFixture(rival, Hull.Worker, outer, -sign * 15000, south - board.SpanY(outer));
                    return (builder, observer);
                }
                var pair = Stage(built);
                int other = pair.Observer;
                Require(pair == Stage(empty), "Paired seats need equal opening identities");
                CheckPermit(built, seat, new Directive(Maneuver.SiteBridge, pair.Builder, outer, north), true);
                Advance(built, ticks);
                Advance(empty, ticks);
                Require(built.View(seat).Layout.Open(outer), "Unseen deck did not open");
                var distant = new Directive(Maneuver.SiteBridge, other, low, south);
                foreach (var game in new[] { built, empty })
                {
                    int guard = Own(game, rival, Hull.Patrol).Id;
                    CheckPermit(game, rival, new Directive(Maneuver.Breach, guard, outer), false);
                    CheckPermit(game, rival, distant, true);
                    game.Step();
                }
                bool EqualReports() => SeatPacket(built.View(rival)).SequenceEqual(SeatPacket(empty.View(rival)));
                Require(EqualReports(),
                    "Hidden construction affected a distant order or receipt before contact");
                foreach (var game in new[] { built, empty })
                {
                    Order(game, rival, Maneuver.Stop, other);
                    Require(game.View(rival).Stock == 1000, "Distant cancellation lost reserved alloy");
                    CheckPermit(game, rival, distant, true);
                }
                // Workers move 50 mm per tick under this preset. At 50 mm
                // from the physical shore, both packets must still be equal.
                Advance(built, 78);
                Advance(empty, 78);
                Require(Actor(built, rival, other).X == OriginX - sign * 11050 && EqualReports(),
                    "Competing permit disclosed before landing");
                built.Step();
                empty.Step();
                var arrived = ShelterPacket(built, rival);
                var held = arrived.Units.Single(u => u.Id == other);
                Require(held.State == Work.Idle && held.PaidAlloy == 0 && arrived.Stock == 1000 &&
                    held.Standby == Standby.NoLane && RidgeBridgePermit.Preview(arrived, low).UnavailableAtBank(held) &&
                    !arrived.Passages[outer].Seen && !arrived.Passages[outer].Built &&
                    arrived.Passages[outer].Builder == 0 && arrived.Layout.SpanY(outer) == board.SpanY(outer) &&
                    empty.View(rival).Passages[low].Builder == other && empty.View(rival).Stock == 1000 - (rival == 0 ? 120 : 150),
                    "At contact only the unavailable job and its released reservation may differ");
                Advance(built, Duel.Rate + 1);
                var pending = ShelterPacket(built, rival);
                Require(pending.Stock == 1000 && !pending.Passages[outer].Built &&
                    RidgeBridgePermit.Preview(pending, low).UnavailableAtBank(pending.Units.Single(u => u.Id == other)),
                    "Idle owner lost the shore warning or gained the hidden footing");
                // A spotter from the other seat can see this worker, never
                // its failure, its proposed destination or its reservation.
                built.SpanFixture(seat, Hull.Scout, outer, -sign * 15500, south - board.SpanY(outer) + 3000);
                void NoPrivateReceipt()
                {
                    var observer = ShelterPacket(built, seat);
                    var visible = observer.Units.Single(u => u.Id == other);
                    Require(visible.Standby == Standby.Ready && visible.State == Work.Idle &&
                        visible.PaidAlloy == 0 && visible.Span == -1 && observer.Passages[outer].Builder == 0 &&
                        observer.Layout.SpanY(outer) == north, "Shore denial leaked to a rival observer");
                }
                NoPrivateReceipt();
                CheckPermit(built, rival, distant, true);
                NoPrivateReceipt();
                built.Step();
                NoPrivateReceipt();
                Require(Actor(built, rival, other).Standby == Standby.NoLane &&
                    built.View(rival).Stock == 1000 && !built.View(rival).Passages[outer].Built,
                    "A repeat without new sight must reach the same physical check and refund");
                built.SpanFixture(rival, Hull.Scout, outer, -sign * 15500, north - board.SpanY(outer) + 3000);
                var found = ShelterPacket(built, rival);
                Require(found.Passages[outer].Seen && found.Layout.Open(outer) &&
                    found.Layout.SpanY(outer) == north && found.Passages[outer].Total == 0,
                    "Scouting should reveal only the finished obstruction to another build");
                CheckPermit(built, rival, new Directive(Maneuver.SiteBridge, other, low, south), false);
                CheckPermit(built, rival, new Directive(Maneuver.SiteBridge, other, outer, north), false);
                CheckPermit(built, rival, new Directive(Maneuver.Engineer, other, outer), false);
                int heavy = built.SpanFixture(rival, Hull.Heavy, outer, -sign * 11000, north - board.SpanY(outer) - 2100);
                CheckPermit(built, rival, new Directive(Maneuver.Breach, heavy, outer), true);
                Advance(built, 55);
                Require(!built.View(rival).Layout.Open(outer), "Breach did not clear the obstruction");
                CheckPermit(built, rival, distant, false);
                CheckPermit(built, rival, new Directive(Maneuver.Engineer, other, outer), true);
                var retry = Actor(built, rival, other);
                Require(retry.Standby == Standby.Ready && retry.TargetY == north && retry.State == Work.Engineer,
                    "Previous unavailability blocked a legitimate repair or changed the footing");
                CompetingFootings(board, seat, north, south, ticks);
                OuterCommitments(seat,board);
                OuterEdits(seat==0 ? Side.FarShore : Side.Custodians,board);
                CompetingArrivals(seat,board);
                LocalEngineering(seat,board);
                Console.WriteLine($"PASS bridge permits bank {seat} both strips, independent middle, cancellation, legacy, hidden work and contested footing");
            }
            BridgeQuoteChange();
        }

        private static void CompetingFootings(RidgeMap board, int seat, int north, int south, int ticks)
        {
            const int outer = RidgeMap.NorthSite, low = RidgeMap.SouthSite;
            int rival = 1 - seat, sign = seat == 0 ? -1 : 1, fee = rival == 0 ? 120 : 150;
            int upper = north - board.SpanY(outer), lower = south - board.SpanY(outer);
            var d = OnePermit(board);
            // The southern crew arrives just before the northern seal.
            // Its reservation may be accepted remotely. The handoff must
            // return it intact without disclosing the other paid job.
            int a = d.SpanFixture(rival, Hull.Worker, outer, -sign * 11000, lower);
            int b = d.SpanFixture(seat, Hull.Worker, outer, sign * 11000, upper);
            d.SpanFixture(seat, Hull.Scout, outer, -sign * 15500, lower + 3000);
            CheckPermit(d, seat, new Directive(Maneuver.SiteBridge, b, outer, north), true);
            Advance(d, ticks - 2);
            CheckPermit(d, rival, new Directive(Maneuver.SiteBridge, a, low, south), true);
            Advance(d, 2);
            // Both real decoders must accept this tick, including the seat
            // that sees the opposing worker and knows a different footing.
            var winner = ShelterPacket(d, seat);
            var working = ShelterPacket(d, rival);
            Require(winner.Units.Any(u => u.Id == a) && winner.Passages[outer].Open &&
                winner.Layout.SpanY(outer) == north && winner.Passages[outer].Builder == 0 &&
                !working.Passages[outer].Built && working.Passages[low].Builder == 0 &&
                working.Units.Single(u=>u.Id==a).Standby==Standby.NoLane && working.Stock == 1000,
                "Physical contention took a second payment or revealed the private proposal");
            d.Step();
            var lost = ShelterPacket(d, rival);
            Require(lost.Stock == 1000 && !lost.Passages[outer].Built && lost.Passages[low].Builder == 0 &&
                lost.Units.Single(u => u.Id == a).Standby == Standby.NoLane,
                "Released handoff changed on the next tick or exposed the opposing alignment");

            // Discover a different locked alignment after that deck is
            // already down. Legal sight can update while the clock is frozen.
            var r = new Duel(Arena.Ridge, Side.FarShore, Side.Custodians, SingleLimit(), rival == 0, board);
            Require(r.Apply(0, Ready) && r.Apply(1, Ready), "Replacement fixture readiness");
            int crew = r.SpanFixture(seat, Hull.Worker, outer, sign * 11000, upper);
            // In the solo case the opposing bot never receives a wire view.
            Order(r, seat, Maneuver.SiteBridge, crew, outer, north);
            Advance(r, ticks);
            int gun = r.SpanFixture(seat, Hull.Heavy, outer, sign * 11000, upper - 2100);
            Order(r, seat, Maneuver.Breach, gun, outer);
            Advance(r, 55);
            int enRoute = r.SpanFixture(rival, Hull.Worker, outer, -sign * 15000, lower);
            CheckPermit(r, rival, new Directive(Maneuver.SiteBridge, enRoute, low, south), true);
            var held = ShelterPacket(r, rival);
            Require(!held.Passages[outer].Built && held.Stock == 1000 - fee, "Hidden breach affected escrow");
            int now = r.Tick;
            if (rival == 0)
            {
                Order(r, rival, Maneuver.Pause, 1);
                Order(r, rival, Maneuver.Tune, GridField("fog"), 0, 0);
            }
            else r.SpanFixture(rival, Hull.Scout, outer, -sign * 15500, upper + 3000);
            var revealed = ShelterPacket(r, rival);
            Require(revealed.Tick == now && revealed.Stock == 1000 && revealed.Passages[outer].Built &&
                !revealed.Passages[outer].Open && revealed.Layout.SpanY(outer) == north &&
                revealed.Passages[low].Builder == 0 && revealed.Units.Single(u => u.Id == enRoute).PaidAlloy == 0,
                "New sight failed to retire a contradictory proposal and refund it on the same tick");
            CheckPermit(r, rival, new Directive(Maneuver.SiteBridge, enRoute, low, south), false);
        }

        private static void BridgeQuoteChange()
        {
            var board = RidgeMap.Generate(68231, false).WithFrontier(true, true).WithWilds();
            var d = new Duel(Arena.Ridge, Side.FarShore, Side.Custodians, RidgeConfig.Default, true, board);
            Require(d.Apply(0, Ready) && d.Apply(1, Ready), "Quote fixture readiness");
            int id = d.SpanFixture(0, Hull.Worker, 2, -14000);
            var order = new Directive(Maneuver.SiteBridge, id, 2, board.SpanY(2));
            d.Step();
            CheckPermit(d, 0, order, true);
            Order(d, 0, Maneuver.Tune, GridField("fs.newBridge"), 500, 0);
            Order(d, 0, Maneuver.Tune, GridField("fs.newBridgeTicks"), 300, 1);
            CheckPermit(d, 0, order, true);
            var packet = ShelterPacket(d, 0);
            Require(packet.Passages[2].Total == 720 && packet.Stock == 100,
                "A repeated order must not reprice the reservation after a live edit");
            Order(d, 0, Maneuver.Stop, id);
            var ready = ShelterPacket(d, 0);
            var offer = RidgeBridgePermit.Preview(ready, 2);
            Require(ready.Stock == 220 && offer.Alloy == 500 && offer.Ticks == 300 &&
                offer.Select(ready.Units, new HashSet<int> { id }, out bool unloaded) == null && unloaded,
                "Old fee refunded incorrectly or new offer ignored the revised budget");
            CheckPermit(d, 0, order, false);
            Console.WriteLine("PASS current bridge quote rechecked after tuning, accepted work retained its terms");
        }
    }
}

namespace Crossing
{
    public static partial class DuelChecks
    {
        // After the staged arrival of the workers, pass every decision
        // through an actual seat report and the production command path.
        private static void OuterCommitments(int seat, RidgeMap m)
        {
            const int N=RidgeMap.NorthSite, S=RidgeMap.SouthSite;
            int n=m.MainY-213347, s=m.MainY+14821, mid=m.MainY-12453, sign=seat==0?-1:1;
            int cost=seat==0?120:150, ticks=seat==0?90:60;
            var d=FreeStart(m);
            var quiet=FreeStart(m);
            (int North,int South,int Middle,int Spare) Stage(Duel game) =>
                (game.SpanFixture(seat,Hull.Worker,N,sign*11000,n-m.SpanY(N)),
                 game.SpanFixture(seat,Hull.Worker,S,sign*11000,s-m.SpanY(S)),
                 game.SpanFixture(seat,Hull.Worker,2,sign*11000,mid-m.SpanY(2)),
                 game.SpanFixture(seat,Hull.Worker,N,sign*13000,n-m.SpanY(N)));
            var crew=Stage(d);
            Require(crew==Stage(quiet) && d.Config.OuterLimit==2 && m.SpanCount==5,"Default v9 outer permits");
            CheckPermit(d,seat,new Directive(Maneuver.SiteBridge,crew.North,S,n),false);
            CheckPermit(d,seat,new Directive(Maneuver.SiteBridge,crew.South,N,s),false);
            CheckPermit(d,seat,new Directive(Maneuver.SiteBridge,crew.North,N,n),true);
            CheckPermit(d,seat,new Directive(Maneuver.SiteBridge,crew.Spare,N,n+2000),false);
            CheckPermit(d,seat,new Directive(Maneuver.SiteBridge,crew.South,S,s),true);
            CheckPermit(d,seat,new Directive(Maneuver.SiteBridge,crew.Middle,2,mid),true);
            var job=ShelterPacket(d,seat);
            Require(job.Stock==1000-3*cost && job.Passages[2].Builder==crew.Middle &&
                job.Passages[N].Builder==crew.North && job.Passages[S].Builder==crew.South &&
                RidgeBridgePermit.Preview(job,N).OuterCount==2 && job.Layout.OpenMask==3,
                "Independent dispatch or simultaneous price changed");
            Advance(d,ticks-1); Advance(quiet,ticks-1);
            var last=ShelterPacket(d,seat);
            Require(last.Layout.OpenMask==3 && last.Passages[N].Left==1 && last.Passages[S].Left==1 &&
                SeatPacket(quiet.View(1-seat)).SequenceEqual(SeatPacket(d.View(1-seat))),
                "Early crossing or private plans exposed");
            d.Step();quiet.Step();
            var built=ShelterPacket(d,seat);
            Require(built.Stock==1000-3*cost && built.Layout.OpenMask==31 && built.Layout.BuiltMask==31 &&
                built.Layout.SpanY(N)==n && built.Layout.SpanY(S)==s && built.Layout.SpanY(2)==mid &&
                built.Layout.Blueprint()==m.Blueprint() && built.Layout.Code==m.Code &&
                SeatPacket(quiet.View(1-seat)).SequenceEqual(SeatPacket(d.View(1-seat))),
                "Sealing one deck shifted, exposed or overcharged another");
            foreach(var y in new[]{n,s,mid})
                Require(built.Layout.Clear(OriginX-11000,y,OriginX+11000,y),"Missing opening "+y);
            d.SpanFixture(1-seat,Hull.Scout,N,-sign*14000,n-m.SpanY(N));
            var seen=ShelterPacket(d,1-seat);
            Require(seen.Passages[N].Seen && seen.Layout.SpanY(N)==n &&
                !seen.Passages[S].Built && !seen.Passages[2].Built && seen.Layout.OpenMask==(3|(1<<N)),
                "Scouting the upper deck leaked other footings");
            // A fresh match with this saved survey cannot inherit player works.
            Require(RidgeMap.TryBlueprint(built.Layout.Blueprint(),out var reload) &&
                reload.OpenMask==3 && reload.BuiltMask==3 && reload.SpanCount==5 &&
                reload.Code==m.Code && reload.SpanY(N)!=n && reload.SpanY(S)!=s,
                "Dynamic works escaped into saved geometry");
            Console.WriteLine($"PASS three new decks bank {seat}, quoted {3*cost}, same tick, five open lanes, one reported, reload {m.Code}");
        }

        private static void OuterEdits(Side side,RidgeMap m)
        {
            int limit=GridField("outerLimit");
            const int N=RidgeMap.NorthSite, S=RidgeMap.SouthSite;
            int n=m.MainY-212753,s=m.MainY+15741;
            int price=side==Side.FarShore?120:150,ticks=side==Side.FarShore?90:60;
            var d=new Duel(Arena.Ridge,side,side==Side.FarShore?Side.Custodians:Side.FarShore,SingleLimit(),true,m);
            Require(d.Apply(0,Ready)&&d.Apply(1,Ready),"Live permits readiness");
            int a=d.SpanFixture(0,Hull.Worker,N,-11000,n-m.SpanY(N));
            int b=d.SpanFixture(0,Hull.Worker,S,-12000,s-m.SpanY(S));
            var north=new Directive(Maneuver.SiteBridge,a,N,n);
            var south=new Directive(Maneuver.SiteBridge,b,S,s);
            d.Step();
            CheckPermit(d,0,north,true);CheckPermit(d,0,south,false);
            Require(RidgeBridgePermit.Preview(ShelterPacket(d,0),S).LimitReached,"Missing live permit warning");
            Order(d,0,Maneuver.Stop,a);
            CheckPermit(d,0,south,true);
            CheckPermit(d,0,north,false);
            Order(d,0,Maneuver.Tune,limit,2,0);
            CheckPermit(d,0,north,true);
            d.Step();
            var pending=ShelterPacket(d,0);
            Require(pending.Stock==1000-2*price && pending.Passages[N].Left==ticks-1 &&
                pending.Passages[S].Left==ticks && Actor(d,0,b).PaidAlloy==price,"Reservation and work were not distinct");
            Order(d,0,Maneuver.Pause,1);
            Order(d,0,Maneuver.Tune,limit,1,1);
            CheckPermit(d,0,south,true);
            var edited=ShelterPacket(d,0);
            Require(edited.Tick==pending.Tick && edited.ConfigRevision==2 && edited.Config.OuterLimit==1 &&
                edited.Stock==pending.Stock && edited.Passages[N].Left==ticks-1 && edited.Passages[S].Left==ticks &&
                RidgeBridgePermit.Preview(edited,S).OuterCount==2,
                "Limit edit changed a contract or rejected an exact retry");
            Order(d,0,Maneuver.Pause,0);
            Advance(d,ticks+25);
            var both=ShelterPacket(d,0);
            Require(both.Layout.Open(N) && both.Layout.Open(S) && both.Stock==1000-2*price,
                "A lowering dropped an accepted field project");
            int gun=d.SpanFixture(0,Hull.Heavy,N,-11000,n-m.SpanY(N)+2100);
            Order(d,0,Maneuver.Breach,gun,N);
            Advance(d,55);
            var cut=ShelterPacket(d,0);
            Require(!cut.Layout.Open(N) && cut.Layout.Open(S) && cut.Passages[N].Built &&
                !cut.Layout.Clear(OriginX-11000,n,OriginX+11000,n) && cut.Layout.Clear(OriginX-11000,s,OriginX+11000,s) &&
                RidgeBridgePermit.Preview(cut,S).OuterCount==2 && !RidgeBridgePermit.Preview(cut,N).LimitReached,
                "A breach freed the footing, allowed movement through the gap or locked repairs");
            CheckPermit(d,0,new Directive(Maneuver.SiteBridge,a,N,n+1),false);
            CheckPermit(d,0,new Directive(Maneuver.Engineer,a,N),true);
            Advance(d,ticks);
            var restored=ShelterPacket(d,0);
            Require(restored.Layout.Open(N) && restored.Layout.SpanY(N)==n && restored.Layout.SpanY(S)==s &&
                restored.Stock==1000-3*price && restored.Config.OuterLimit==1,"Repair after demotion failed");
            Console.WriteLine($"PASS {side} cap 1/2/1, released, active and in transit retained, northern gap blocked, repaired at {n}, southern live, stock {restored.Stock}");
        }

        private static void LocalEngineering(int seat, RidgeMap m)
        {
            int sign=seat==0?-1:1;
            foreach(int span in new[]{RidgeMap.NorthSite,RidgeMap.SouthSite})
            {
                var d=FreeStart(m);
                int y=m.MainY+(span==RidgeMap.NorthSite?-213347:14821);
                int worker=d.SpanFixture(seat,Hull.Worker,span,sign*11000,y-m.SpanY(span));
                d.CutBoth();
                d.Step();
                var unobserved=ShelterPacket(d,seat);
                Require(unobserved.Layout.OpenMask!=0,"Both lower gaps already observed");
                var before=Duel.TrialOpponent();
                before(unobserved,(bank,order)=>
                {
                    Require(order.Action!=Maneuver.SiteBridge && order.Action!=Maneuver.Engineer,
                        "AI read an undiscovered closure");
                    return false;
                });
                for(int i=0;i<2;i++) d.SpanFixture(seat,Hull.Scout,i,sign*9000);
                var packet=ShelterPacket(d,seat);
                Require(packet.Layout.OpenMask==0,"Both lower gaps must be witnessed");
                int sent=0;
                Duel.TrialOpponent()(packet,(bank,order)=>
                {
                    bool accepted=d.Apply(bank,order);
                    if (!accepted || (order.Action!=Maneuver.SiteBridge && order.Action!=Maneuver.Engineer)) return accepted;
                    Require(order.Unit==worker && order.X==span && order.Y==y &&
                        order.Action==Maneuver.SiteBridge && RidgeBridgePermit.Allows(packet,order),
                        $"AI ignored its safe, visible bank {seat} span {span} for {order.Unit} at {order.X} {order.Y}");
                    sent++;
                    return true;
                });
                var job=ShelterPacket(d,seat).Passages[span];
                Require(sent==1 && job.Builder==worker && job.Left==job.Total && job.Total>0,
                    $"AI permit missing or immediately replaced on bank {seat}, span {span}");
                Advance(d,job.Total);
                Require(ShelterPacket(d,seat).Layout.Open(span),"AI permit never opened");
            }
            Console.WriteLine($"PASS AI bank {seat}: unseen cuts ignored, both local alternatives quoted, dispatched and traversable after scouting");
        }

        private static void CompetingArrivals(int first, RidgeMap m)
        {
            const int high=RidgeMap.NorthSite;
            int second=1-first, y=m.MainY-212575;
            var d=FreeStart(m);
            int Worker(int seat)=>d.SpanFixture(seat,Hull.Worker,high,seat==0?-11000:11000,y-m.SpanY(high));
            int winner=Worker(first),other=Worker(second);
            CheckPermit(d,second,new Directive(Maneuver.SiteBridge,other,high,y),true);
            CheckPermit(d,first,new Directive(Maneuver.SiteBridge,winner,high,y),true);
            d.Step();
            var loser=ShelterPacket(d,second);
            Require(loser.Stock==1000 && Actor(d,second,other).Standby==Standby.NoLane &&
                loser.Passages[high].Builder!=other && d.View(first).Stock==(first==0?880:850),
                "Same-tick handoff did not leave one charge and one rejected reservation");
            Advance(d,90);
            var owner=ShelterPacket(d,first);
            Require(owner.Layout.Open(high) && owner.Layout.SpanY(high)==y && d.View(second).Stock==1000,
                "Cross-bank contention duplicate or lost deck");
            Console.WriteLine($"PASS simultaneous north handoff {first}, one completed, other refunded once");
        }
    }
}
