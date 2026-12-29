#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Keep the eye behind its own bank and away from the bridge.
        // Surveyed timber or a river bend can cover either shoulder.
        internal void StageBeyondBridge(int id,int sign)
        {
            var eye=Find(id)!;
            var map=CurrentPassages;
            // Even a view of the nearer lip identifies the crossing.
            // The gun can still take its first step before it discovers
            // the loss of its eye. Keep that swept distance out of sight.
            int step=(eye.Speed+Duel.Rate-1)/Duel.Rate;
            int lateral=RidgeMap.GapHalf(0)+RidgeTactics.MaximumSight(Config,Config.Sight(eye.Kind))+step+1;
            const int offset=3200;
            for(int n=0;n*RidgeMap.ReliefPitch<=lateral;n++)
            foreach(int dy in new[]{0,offset,-offset})
            {
                int x=OriginX+sign*(lateral+n*RidgeMap.ReliefPitch),y=map.MainY+dy;
                if(!RidgeOpen(eye,x,y))continue;
                StageReach(id,(x,y));
                return;
            }
            throw new InvalidOperationException($"No withdrawn bridge witness on {map.Code} bank {eye.Seat}.");
        }
    }

    public static partial class DuelChecks
    {
        // One private wire receiver per game and seat. The first survey
        // decodes cold. Later views send all map fields through the same
        // decoder and compare the complete snapshot, including old events.
        // A game leaving its fixture releases the receivers with it.
        private static readonly ConditionalWeakTable<Duel,Dictionary<int,SeatReceiver>> permitStreams=new();

        private static byte[] PermitPacket(Duel d,int seat,out DuelView decoded)
        {
            var seats=permitStreams.GetOrCreateValue(d);
            if(!seats.TryGetValue(seat,out var receiver)) seats[seat]=receiver=new SeatReceiver();
            return receiver.ReadSnapshot(d.View(seat),out decoded);
        }

        private static DuelView PermitView(Duel d,int seat)
        {
            PermitPacket(d,seat,out var report);
            return report;
        }

        // Exercise the panel's query on a decoded seat packet, then send the
        // original directive to the authority. The expected answer is independent.
        private static void CheckPermit(Duel d, int seat, Directive order, bool expected)
        {
            var report = PermitView(d, seat);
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
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,SingleLimit(),false,map, freePlacement:false);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"One outer commitment");
            return d;
        }

        // Every physical crossing has one deck. Both seats may reserve
        // privately, but only the first handoff can consume its materials.
        private static void FixedRepairRaces()
        {
            foreach(bool compact in new[]{false,true})
            {
                var survey=RidgeMap.Generate(compact ? 615 : 68231,compact);
                Require(RidgeMap.TryBlueprint(survey.Blueprint(),out var map) && map.SameSurvey(survey),
                    "Fixed deck survey changed on reload");
                int cases=0;
                for(int i=0;i<2;i++)
                foreach(int first in new[]{0,1})
                foreach(bool reverse in new[]{false,true})
                {
                    int second=1-first;
                    var d=FreeStart(map);
                    d.CutBoth();
                    int Add(int seat)=>StageBridgeWorker(d,seat,i);
                    int win=Add(first),lose=Add(second);
                    // A far bank need not see the missing centre. No repair
                    // can be ordered until a scout confirms the damage.
                    if(i==RidgeMap.Upstream)
                    foreach(int seat in new[]{first,second})
                    {
                        if(d.View(seat).Passages[i].LastSeen<0)
                            CheckPermit(d,seat,new Directive(Maneuver.Engineer,seat==first?win:lose,i),false);
                        int dx=(seat==0 ? -1 : 1)*(RidgeMap.GapHalf(i)+map.Scale.Service(Hull.Scout));
                        TerrainStand(d,map,seat,Hull.Scout,map.SpanX(i)+dx,map.SpanY(i));
                    }
                    int cost=first==0?60:80;
                    int other=first==0?80:60;
                    int ticks=first==0?60:30;
                    string label=$"{map.Code} span={i} first={first} reverse={reverse}";
                    void Send(int seat)=>CheckPermit(d,seat,new Directive(Maneuver.Engineer,seat==first?win:lose,i),true);
                    Send(reverse?second:first);
                    var hidden=PermitView(d,reverse?first:second);
                    Require(hidden.Passages[i].Builder==0 && hidden.Passages[i].Total==0 &&
                        hidden.Stock==1000,"Remote intent exposed "+label);
                    Send(reverse?first:second);
                    Require(Actor(d,first,win).PaidAlloy==cost && Actor(d,second,lose).PaidAlloy==other &&
                        d.View(first).Stock==1000-cost && d.View(second).Stock==1000-other,"Escrow "+label);
                    d.Step();
                    var lead=PermitView(d,first);
                    var lost=PermitView(d,second);
                    Require(lead.Passages[i].Builder==win && lead.Passages[i].Left==ticks-1 &&
                        lead.Stock==1000-cost && lost.Stock==1000 && !lost.Layout.Open(i) &&
                        Actor(d,second,lose).Standby==Standby.NoLane && Actor(d,second,lose).PaidAlloy==0,
                        $"Two crews paid on one crossing {label} stock={lead.Stock}/{lost.Stock} left={lead.Passages[i].Left}/{lost.Passages[i].Left}");
                    Require(lost.Passages[i].Builder==0 && lost.Passages[i].Total==0 &&
                        lost.Units.All(u=>u.Id!=win),"Fog exposed the winning engineer "+label);
                    // Stop on the bounced crew cannot refund twice.
                    Order(d,second,Maneuver.Stop,lose);
                    Advance(d,ticks-2);
                    Require(!d.View(first).Layout.Open(i) && d.View(first).Passages[i].Left==1 &&
                        d.View(second).Stock==1000,"Unexpected completion time or duplicate refund "+label);
                    d.Step();
                    var a=PermitView(d,first);
                    var b=PermitView(d,second);
                    Require(a.Layout.Open(i) && b.Layout.Open(i) && a.Stock==1000-cost && b.Stock==1000 &&
                        a.Passages[i].Builder==0 && b.Passages[i].Builder==0,"Final charge "+label);
                    cases++;
                }
                Console.WriteLine($"PASS {map.Code} {cases} opposing fixed deck handoffs, either worker and order sequence, one payment, one refund, fog");
            }
        }

        private static void ReducedLimitRaces()
        {
            var map=RidgeMap.Generate(68231,false);
            const int N=RidgeMap.NorthSite,S=RidgeMap.SouthSite;
            int step=RiverSettings().Speed(Hull.Worker,Side.Custodians)/Duel.Rate;
            int low=PermitLanding(map,1,S,step);
            var strip=map.BridgeBand(N);
            int stand=map.Approach(N,0).X;
            const int nearCrew=11600,farCrew=17000;
            // Both timings must approach the same valid footing through
            // clear terrain. A clear worker stand alone cannot prove this.
            int y=strip.Min;
            for(;y<=strip.Max;y+=step)
                if(y!=map.SpanY(N) && map.CanBridge(N,y) &&
                    map.TurnClear(Hull.Worker,OriginX-farCrew,y,stand,y)) break;
            Require(y<=strip.Max,"Need a clear northern approach for both arrival times");
            foreach(bool near in new[]{false,true})
            foreach(bool cancel in new[]{false,true})
            {
                int x=near?-nearCrew:-farCrew;
                // Vary which faction would otherwise finish first.
                var west=near?Side.Custodians:Side.FarShore;
                var east=near?Side.FarShore:Side.Custodians;
                int price=near?150:120,other=near?120:150;
                (Duel game,int high,int lower) Scene(bool pending)
                {
                    var game=Scenario.Open(Arena.Ridge,west,east,RiverSettings(),true,map, freePlacement:false);
                    Require(game.Apply(0,Ready) && game.Apply(1,Ready),"Limit race readiness");
                    int high=game.SpanFixture(0,Hull.Worker,N,x,y-map.SpanY(N));
                    int lower=game.SpanFixture(1,Hull.Worker,S,RidgeMap.ApproachOffset,low-map.SpanY(S));
                    game.Step();
                    if (pending) Order(game,0,Maneuver.SiteBridge,high,N,y);
                    Order(game,0,Maneuver.Tune,GridField("outerLimit"),1,0);
                    if (pending && cancel) Order(game,0,Maneuver.Stop,high);
                    Order(game,1,Maneuver.SiteBridge,lower,S,low);
                    return (game,high,lower);
                }
                var (d,upper,lower)=Scene(true);
                var control=Scene(false);
                // Seat 1 in solo has no network connection. Compare its
                // complete serialized views, then inspect its in-process view.
                byte[] BotOrders(Duel game)
                {
                    using var bytes=new System.IO.MemoryStream();
                    using var writer=new System.IO.BinaryWriter(bytes);
                    DuelWire.WriteView(writer,game.View(1));
                    return bytes.ToArray();
                }
                Require(BotOrders(d).SequenceEqual(BotOrders(control.game)) &&
                    d.View(1).Stock==1000-other && Actor(d,1,lower).PaidAlloy==other,
                    "A lower-limit order remotely probed a previous reservation");
                d.Step();
                var ack=d.View(1);
                Require(ack.Stock==(cancel?1000-other:1000) && !ack.Passages[N].Built &&
                    ack.Passages[N].Builder==0 && ack.Passages[N].Y==map.SpanY(N) &&
                    (cancel?ack.Passages[S].Builder==lower:
                        ack.Passages[S].Builder==0 && Actor(d,1,lower).Standby==Standby.NoLane),
                    $"Lower-limit handoff took old materials near={near} cancel={cancel} stock={ack.Stock}, left={ack.Passages[S].Left}");
                if (!cancel)
                    Require(Actor(d,0,upper).PaidAlloy==price && d.View(0).Stock==1000-price,
                        "Grandfathered reservation released during travel");
                Advance(d,260);
                var old=PermitView(d,0);
                var recent=d.View(1);
                Require(old.Layout.Open(N)==!cancel && recent.Layout.Open(S)==cancel &&
                    old.Stock==(cancel?1000:1000-price) && recent.Stock==(cancel?1000-other:1000) &&
                    old.Config.OuterLimit==1 && !recent.Passages[N].Built,
                    "Reduced limit did not leave one stable paid footing");
                Console.WriteLine($"PASS reduced limit first={west} near={near} cancelled={cancel} hidden until contact, stocks {old.Stock}/{recent.Stock}");
            }
        }

        private static void EmptyBreachSight()
        {
            var map=RidgeMap.Generate(68231,false);
            for(int seat=0;seat<2;seat++)
            {
                int sign=seat==0?-1:1;
                (Duel game,int gun) Stage(bool collapse)
                {
                    var d=FreeStart(map);
                    int gun=d.EmptyGun(seat);
                    d.StageBeyondBridge(gun,sign);
                    int eye=d.SpanFixture(seat,Hull.Worker,0,sign*6000);
                    int enemy=d.SpanFixture(1-seat,Hull.Heavy,0,-sign*RidgeMap.ApproachOffset);
                    CheckPermit(d,seat,new Directive(Maneuver.Breach,gun,0),true);
                    d.StageBeyondBridge(eye,sign);
                    var report=PermitView(d,seat);
                    Require(!RidgeVision.Current(report,OriginX,map.MainY) && !report.Passages[0].Seen &&
                        report.Units.Single(c=>c.Id==gun).Rounds==0 &&
                        report.Units.Single(c=>c.Id==gun).State==Work.Breach,"Expected empty gun outside all sight");
                    if(collapse) Order(d,1-seat,Maneuver.Breach,enemy,0);
                    return (d,gun);
                }
                var test=Stage(true);
                var quiet=Stage(false);
                var breachStream=new SeatReceiver();
                var controlStream=new SeatReceiver();
                int firstDifference=-1;
                Work afterOne=Work.Breach;
                for(int tick=1;tick<=56;tick++)
                {
                    test.game.Step();
                    quiet.game.Step();
                    var v=test.game.View(seat);
                    if(tick==1) afterOne=v.Units.Single(c=>c.Id==test.gun).State;
                    // Decode and compare every full private packet. The two
                    // independent receivers each start from a cold survey.
                    bool same=breachStream.Read(v).SequenceEqual(controlStream.Read(quiet.game.View(seat)));
                    if(!same && firstDifference==-1) firstDifference=tick;
                }
                Require(!test.game.View(1-seat).Layout.Open(0) && quiet.game.View(1-seat).Layout.Open(0) &&
                    !test.game.View(seat).Passages[0].Seen,
                    $"Need hidden collapse and intact control bank {seat}, open {test.game.View(1-seat).Layout.Open(0)}/"+
                    $"{quiet.game.View(1-seat).Layout.Open(0)}, seen {test.game.View(seat).Passages[0].Seen}, "+
                    $"health {test.game.View(1-seat).Passages[0].Health}, first difference {firstDifference}, first state {afterOne}");
                Require(firstDifference<0 && afterOne==Work.Idle &&
                    Actor(test.game,seat,test.gun).Rounds==0 && Actor(quiet.game,seat,quiet.gun).State==Work.Idle,
                    $"Empty breach leak bank {seat}, state at first sight loss {afterOne}, packet diverged at {firstDifference}");
                Console.WriteLine($"PASS empty Heavy bank {seat}, withdrew spotter, orders cleared before hidden warning, 56 ticks identical against intact control");
            }
        }

        public static void BridgePermits()
        {
            FixedRepairRaces();
            EmptyBreachSight();
            ReducedLimitRaces();
            FieldPermits();
        }

        // Millimetres in this staged public-strip scenario, shared by the
        // terrain checks and the corresponding arrivals.
        private const int ObserverRun = 4000, NorthCrew = 13000, SouthSpotter = 15500;
        private const int NorthEye = 14000, LoadedLane = 2300, WatchLane = 3000;
        private const int SecondOrder = 2000, LowerCrew = 12000;

        // Survey a supported pair, including the timed walk on the other bank.
        // CanBridge checks the footing. A thick stand of timber can still
        // block the worker, spare crew or observer on either side.
        private static int PermitLanding(RidgeMap map, int sign, int span, int step)
        {
            var band = map.BridgeBand(span);
            int home = sign * RidgeMap.ApproachOffset;
            for (int y = band.Min; y < band.Max; y += step)
            {
                bool Fits(int offset, int dy=0, Hull kind=Hull.Worker) =>
                    RidgeConvoy.Fits(map, kind, OriginX + offset, y + dy);
                if (y == map.SpanY(span) || !map.CanBridge(span,y) || !map.CanBridge(span,y+1) ||
                    !Fits(home) || !Fits(-home)) continue;
                if (span == RidgeMap.NorthSite)
                {
                    if (!map.CanBridge(span,y+SecondOrder) || !Fits(-home,LoadedLane) || !Fits(sign*NorthCrew) ||
                        !Fits(-sign*NorthCrew,WatchLane,Hull.Scout) ||
                        !map.TurnClear(Hull.Worker,OriginX-sign*NorthCrew,y,OriginX-home,y)) continue;
                }
                else if (!Fits(-LowerCrew) || !Fits(-sign*SouthSpotter,WatchLane,Hull.Scout) ||
                    !map.TurnClear(Hull.Worker,OriginX-home-sign*ObserverRun,y,OriginX-home,y)) continue;
                return y;
            }
            throw new InvalidOperationException($"No open permit staging on {map.Code}, span {span} direction {sign}.");
        }

        private static void FieldPermits()
        {
            foreach (int seat in new[] { 0, 1 })
            {
                var board = RidgeMap.Generate(seat==0 ? 68231 : 615, seat != 0);
                int sign = seat == 0 ? -1 : 1, rival = 1 - seat;
                int price = seat == 0 ? 120 : 150, ticks = seat == 0 ? 90 : 60;
                const int outer = RidgeMap.NorthSite, low = RidgeMap.SouthSite;
                var d = OnePermit(board);
                int speed = d.Config.Speed(Hull.Worker, d.View(rival).Own);
                int step = speed / Duel.Rate;
                Require(step > 0 && speed % Duel.Rate == 0 && ObserverRun % step == 0,
                    "Landing control needs a whole number of equal steps");
                int north = PermitLanding(board,sign,outer,step), south = PermitLanding(board,sign,low,step);
                int Place(int offset, int y, bool carrying = false) =>
                    d.SpanFixture(seat, Hull.Worker, outer, sign * offset, y - board.SpanY(outer), carrying);
                // The north worker is on the opposite shore from its home.
                int upper = Place(-NorthCrew, north), lower = Place(RidgeMap.ApproachOffset, south);
                int loaded = Place(-RidgeMap.ApproachOffset, north + LoadedLane, true);
                var ids = new HashSet<int> { lower, upper, loaded };
                var v = PermitView(d, seat);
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
                var mid=board.Approach(2,seat);
                int middle=TerrainStand(d,board,seat,Hull.Worker,mid.X,mid.Y);
                CheckPermit(d, seat, new Directive(Maneuver.SiteBridge, middle, 2, board.SpanY(2)), true);
                var both = PermitView(d, seat);
                Require(both.Passages[outer].Builder == upper && both.Passages[2].Builder == middle &&
                    both.Stock == 1000 - 2 * price, "The middle and outer jobs must remain independent");
                Order(d, seat, Maneuver.Stop, middle);
                var enRoute = Actor(d, seat, upper);
                int destination = board.Approach(outer,rival).X;
                Require(enRoute.TargetX == destination && enRoute.TargetY == north,
                    $"Opposite landing {enRoute.TargetX},{enRoute.TargetY}, expected {destination},{north} on {board.Code}");
                Require(enRoute.PaidAlloy == price && d.View(seat).Stock == 1000 - price &&
                    d.View(seat).Passages[outer].Total == ticks && Actor(d, seat, loaded).Cargo == 7,
                    "Payment, duplicate dispatch or load changed");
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

                // A rival commissions at the far end of the shared outer
                // permit. Before scouting, an unseen deck cannot reject or
                // discount our own distant dispatch, or become a breach target.
                var built = OnePermit(board);
                var empty = OnePermit(board);
                int travelTicks = ObserverRun / step;
                int approach = board.Approach(low,rival).X;
                (int Builder, int Observer) Stage(Duel game)
                {
                    int builder = game.SpanFixture(seat, Hull.Worker, outer, sign * RidgeMap.ApproachOffset, north - board.SpanY(outer));
                    int observer = game.SpanFixture(rival, Hull.Worker, outer, approach - OriginX - sign * ObserverRun, south - board.SpanY(outer));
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
                bool EqualReports() => PermitPacket(built,rival,out _).SequenceEqual(PermitPacket(empty,rival,out _));
                Require(EqualReports(),
                    "Hidden construction affected a distant order or receipt before contact");
                foreach (var game in new[] { built, empty })
                {
                    Order(game, rival, Maneuver.Stop, other);
                    Require(game.View(rival).Stock == 1000, "Distant cancellation lost reserved alloy");
                    CheckPermit(game, rival, distant, true);
                }
                // One tick already elapsed before the stop and redispatch.
                // The last step before contact must still reveal no difference.
                Advance(built, travelTicks - 2);
                Advance(empty, travelTicks - 2);
                Require(Actor(built, rival, other).X == approach - sign * step && EqualReports(),
                    "Competing permit disclosed before landing");
                built.Step();
                empty.Step();
                var arrived = PermitView(built, rival);
                var held = arrived.Units.Single(u => u.Id == other);
                Require(held.X == approach && held.Y == south && held.State == Work.Idle && held.PaidAlloy == 0 && arrived.Stock == 1000 &&
                    held.Standby == Standby.NoLane && RidgeBridgePermit.Preview(arrived, low).UnavailableAtBank(held) &&
                    !arrived.Passages[outer].Seen && !arrived.Passages[outer].Built &&
                    arrived.Passages[outer].Builder == 0 && arrived.Layout.SpanY(outer) == board.SpanY(outer) &&
                    empty.View(rival).Passages[low].Builder == other && empty.View(rival).Stock == 1000 - (rival == 0 ? 120 : 150),
                    "At contact only the unavailable job and its released reservation may differ");
                Advance(built, Duel.Rate + 1);
                var pending = PermitView(built, rival);
                Require(pending.Stock == 1000 && !pending.Passages[outer].Built &&
                    RidgeBridgePermit.Preview(pending, low).UnavailableAtBank(pending.Units.Single(u => u.Id == other)),
                    "Idle owner lost the shore warning or gained the hidden footing");
                // A spotter from the other seat can see this worker, never
                // its failure, its proposed destination or its reservation.
                built.SpanFixture(seat, Hull.Scout, outer, -sign * SouthSpotter, south - board.SpanY(outer) + WatchLane);
                void NoPrivateReceipt()
                {
                    var observer = PermitView(built, seat);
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
                built.SpanFixture(rival, Hull.Scout, outer, -sign * NorthCrew, north - board.SpanY(outer) + WatchLane);
                var found = PermitView(built, rival);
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
                OuterCommitments(seat,board,north,south);
                OuterEdits(seat==0 ? Side.FarShore : Side.Custodians,board,north,south);
                CompetingArrivals(seat,board,north);
                LocalEngineering(seat,board,north,south);
                Console.WriteLine($"PASS bridge permits bank {seat} both strips, independent middle, cancellation, hidden work and contested footing");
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
            int a = d.SpanFixture(rival, Hull.Worker, outer, -sign * RidgeMap.ApproachOffset, lower);
            int b = d.SpanFixture(seat, Hull.Worker, outer, sign * RidgeMap.ApproachOffset, upper);
            d.SpanFixture(seat, Hull.Scout, outer, -sign * SouthSpotter, lower + WatchLane);
            CheckPermit(d, seat, new Directive(Maneuver.SiteBridge, b, outer, north), true);
            Advance(d, ticks - 2);
            CheckPermit(d, rival, new Directive(Maneuver.SiteBridge, a, low, south), true);
            Advance(d, 2);
            // Both real decoders must accept this tick, including the seat
            // that sees the opposing worker and knows a different footing.
            var winner = PermitView(d, seat);
            var working = PermitView(d, rival);
            Require(winner.Units.Any(u => u.Id == a) && winner.Passages[outer].Open &&
                winner.Layout.SpanY(outer) == north && winner.Passages[outer].Builder == 0 &&
                !working.Passages[outer].Built && working.Passages[low].Builder == 0 &&
                working.Units.Single(u=>u.Id==a).Standby==Standby.NoLane && working.Stock == 1000,
                "Physical contention took a second payment or revealed the private proposal");
            d.Step();
            var lost = PermitView(d, rival);
            Require(lost.Stock == 1000 && !lost.Passages[outer].Built && lost.Passages[low].Builder == 0 &&
                lost.Units.Single(u => u.Id == a).Standby == Standby.NoLane,
                "Released handoff changed on the next tick or exposed the opposing alignment");

            // Discover a different locked alignment after that deck is
            // already down. Legal sight can update while the clock is frozen.
            var r = Scenario.Open(Arena.Ridge, Side.FarShore, Side.Custodians, SingleLimit(), rival == 0, board, freePlacement:false);
            Require(r.Apply(0, Ready) && r.Apply(1, Ready), "Replacement fixture readiness");
            int crew = r.SpanFixture(seat, Hull.Worker, outer, sign * RidgeMap.ApproachOffset, upper);
            // In the solo case the opposing bot never receives a wire view.
            Order(r, seat, Maneuver.SiteBridge, crew, outer, north);
            Advance(r, ticks);
            int gun = r.SpanFixture(seat, Hull.Heavy, outer, sign * 11000, upper - 2100);
            Order(r, seat, Maneuver.Breach, gun, outer);
            Advance(r, 55);
            int enRoute = r.SpanFixture(rival, Hull.Worker, outer, -sign * 15000, lower);
            CheckPermit(r, rival, new Directive(Maneuver.SiteBridge, enRoute, low, south), true);
            var held = PermitView(r, rival);
            Require(!held.Passages[outer].Built && held.Stock == 1000 - fee, "Hidden breach affected escrow");
            int now = r.Tick;
            if (rival == 0)
            {
                Order(r, rival, Maneuver.Pause, 1);
                Order(r, rival, Maneuver.Tune, GridField("fog"), 0, 0);
            }
            else r.SpanFixture(rival, Hull.Scout, outer, -sign * NorthCrew, upper + WatchLane);
            var revealed = PermitView(r, rival);
            Require(revealed.Tick == now && revealed.Stock == 1000 && revealed.Passages[outer].Built &&
                !revealed.Passages[outer].Open && revealed.Layout.SpanY(outer) == north &&
                revealed.Passages[low].Builder == 0 && revealed.Units.Single(u => u.Id == enRoute).PaidAlloy == 0,
                "New sight failed to retire a contradictory proposal and refund it on the same tick");
            CheckPermit(r, rival, new Directive(Maneuver.SiteBridge, enRoute, low, south), false);
        }

        private static void BridgeQuoteChange()
        {
            var board = RidgeMap.Generate(68231, false);
            var d = Scenario.Open(Arena.Ridge, Side.FarShore, Side.Custodians, RidgeConfig.Standard, true, board, freePlacement:false);
            Require(d.Apply(0, Ready) && d.Apply(1, Ready), "Quote fixture readiness");
            var stand=board.Approach(2,0);
            int id=TerrainStand(d,board,0,Hull.Worker,stand.X,stand.Y);
            var order = new Directive(Maneuver.SiteBridge, id, 2, board.SpanY(2));
            d.Step();
            CheckPermit(d, 0, order, true);
            Order(d, 0, Maneuver.Tune, GridField("fs.newBridge"), 500, 0);
            Order(d, 0, Maneuver.Tune, GridField("fs.newBridgeTicks"), 300, 1);
            CheckPermit(d, 0, order, true);
            var packet = PermitView(d, 0);
            Require(packet.Passages[2].Total == 720 && packet.Stock == 100,
                "A repeated order must not reprice the reservation after a live edit");
            Order(d, 0, Maneuver.Stop, id);
            var ready = PermitView(d, 0);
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
        private static void OuterCommitments(int seat, RidgeMap m, int n, int s)
        {
            const int N=RidgeMap.NorthSite, S=RidgeMap.SouthSite;
            int mid=m.SpanY(2), sign=seat==0?-1:1;
            int cost=seat==0?120:150, ticks=seat==0?90:60;
            var d=FreeStart(m);
            var quiet=FreeStart(m);
            (int North,int South,int Middle,int Spare) Stage(Duel game) =>
                (game.SpanFixture(seat,Hull.Worker,N,sign*RidgeMap.ApproachOffset,n-m.SpanY(N)),
                 game.SpanFixture(seat,Hull.Worker,S,sign*RidgeMap.ApproachOffset,s-m.SpanY(S)),
                 game.SpanFixture(seat,Hull.Worker,2,sign*RidgeMap.ApproachOffset,mid-m.SpanY(2)),
                 game.SpanFixture(seat,Hull.Worker,N,sign*NorthCrew,n-m.SpanY(N)));
            var crew=Stage(d);
            Require(crew==Stage(quiet) && d.Config.OuterLimit==2 && m.SpanCount==RidgeMap.MaxPassages,$"Default v{RidgeMap.Version} outer permits");
            CheckPermit(d,seat,new Directive(Maneuver.SiteBridge,crew.North,S,n),false);
            CheckPermit(d,seat,new Directive(Maneuver.SiteBridge,crew.South,N,s),false);
            CheckPermit(d,seat,new Directive(Maneuver.SiteBridge,crew.North,N,n),true);
            CheckPermit(d,seat,new Directive(Maneuver.SiteBridge,crew.Spare,N,n+SecondOrder),false);
            CheckPermit(d,seat,new Directive(Maneuver.SiteBridge,crew.South,S,s),true);
            CheckPermit(d,seat,new Directive(Maneuver.SiteBridge,crew.Middle,2,mid),true);
            var job=PermitView(d,seat);
            Require(job.Stock==1000-3*cost && job.Passages[2].Builder==crew.Middle &&
                job.Passages[N].Builder==crew.North && job.Passages[S].Builder==crew.South &&
                RidgeBridgePermit.Preview(job,N).OuterCount==2 && job.Layout.OpenMask==3,
                "Independent dispatch or simultaneous price changed");
            Advance(d,ticks-1); Advance(quiet,ticks-1);
            var last=PermitView(d,seat);
            Require(last.Layout.OpenMask==3 && last.Passages[N].Left==1 && last.Passages[S].Left==1 &&
                PermitPacket(quiet,1-seat,out _).SequenceEqual(PermitPacket(d,1-seat,out _)),
                "Early crossing or private plans exposed");
            d.Step();quiet.Step();
            var built=PermitView(d,seat);
            Require(built.Stock==1000-3*cost && built.Layout.OpenMask==31 && built.Layout.BuiltMask==31 &&
                built.Layout.SpanY(N)==n && built.Layout.SpanY(S)==s && built.Layout.SpanY(2)==mid &&
                built.Layout.Blueprint()==m.Blueprint() && built.Layout.Code==m.Code &&
                PermitPacket(quiet,1-seat,out _).SequenceEqual(PermitPacket(d,1-seat,out _)),
                "Sealing one deck shifted, exposed or overcharged another");
            foreach(var y in new[]{n,s,mid})
                Require(built.Layout.Clear(OriginX-11000,y,OriginX+11000,y),"Missing opening "+y);
            // These strips can now be closer than a scout's sight radius.
            // Approach the upper deck from upstream, outside even elevated
            // sight of the middle one, with a legal view of the nearer lip.
            int radius=d.Config.Sight(Hull.Scout);
            int limit=RidgeTactics.MaximumSight(d.Config,radius);
            int lip=OriginX-sign*RidgeMap.GapHalf(N);
            bool Placed()
            {
                for(int dy=Math.Max(0,limit-(mid-n)+1);dy<radius;dy+=RidgeMap.ReliefPitch)
                for(int dx=NorthEye;dx<NorthEye+radius;dx+=RidgeMap.ReliefPitch)
                {
                    int x=OriginX-sign*dx,y=n-dy;
                    if((long)(x-lip)*(x-lip)+(long)dy*dy>(long)radius*radius) break;
                    if(!d.OpenProjectStand(Hull.Scout,x,y) || !built.Layout.FireLine(x,y,lip,n)) continue;
                    d.SpanFixture(1-seat,Hull.Scout,N,x-OriginX,y-m.SpanY(N));
                    return true;
                }
                return false;
            }
            Require(Placed(),$"No isolated view of the upper deck on {m.Code}");
            var seen=PermitView(d,1-seat);
            Require(seen.Passages[N].Seen && seen.Layout.SpanY(N)==n &&
                !seen.Passages[S].Built && !seen.Passages[2].Built && seen.Layout.OpenMask==(3|(1<<N)),
                "Scouting the upper deck leaked other footings");
            // Storage includes every permit. This public survey still offers
            // only the middle and two outer sites. No dynamic footing survives.
            Require(RidgeMap.TryBlueprint(built.Layout.Blueprint(),out var reload) &&
                reload.OpenMask==3 && reload.BuiltMask==3 && reload.SpanCount==RidgeMap.MaxPassages &&
                reload.SameSurvey(m) && reload.Code==m.Code && reload.SpanY(N)!=n && reload.SpanY(S)!=s &&
                Enumerable.Range(0,reload.SpanCount).Where(reload.HasBridgeSite).SequenceEqual(new[]{2,S,N}) &&
                Enumerable.Range(0,reload.SpanCount).All(i=>reload.SpanY(i)==m.SpanY(i)),
                "Dynamic works escaped into saved geometry");
            Console.WriteLine($"PASS three new decks bank {seat}, quoted {3*cost}, same tick, five open lanes, one reported, reload {m.Code}");
        }

        private static void OuterEdits(Side side,RidgeMap m,int n,int s)
        {
            int limit=GridField("outerLimit");
            const int N=RidgeMap.NorthSite, S=RidgeMap.SouthSite;
            int price=side==Side.FarShore?120:150,ticks=side==Side.FarShore?90:60;
            var d=Scenario.Open(Arena.Ridge,side,side==Side.FarShore?Side.Custodians:Side.FarShore,SingleLimit(),true,m, freePlacement:false);
            Require(d.Apply(0,Ready)&&d.Apply(1,Ready),"Live permits readiness");
            int a=d.SpanFixture(0,Hull.Worker,N,-RidgeMap.ApproachOffset,n-m.SpanY(N));
            int b=d.SpanFixture(0,Hull.Worker,S,-LowerCrew,s-m.SpanY(S));
            var north=new Directive(Maneuver.SiteBridge,a,N,n);
            var south=new Directive(Maneuver.SiteBridge,b,S,s);
            d.Step();
            CheckPermit(d,0,north,true);CheckPermit(d,0,south,false);
            Require(RidgeBridgePermit.Preview(PermitView(d,0),S).LimitReached,"Missing live permit warning");
            Order(d,0,Maneuver.Stop,a);
            CheckPermit(d,0,south,true);
            CheckPermit(d,0,north,false);
            Order(d,0,Maneuver.Tune,limit,2,0);
            CheckPermit(d,0,north,true);
            d.Step();
            var pending=PermitView(d,0);
            Require(pending.Stock==1000-2*price && pending.Passages[N].Left==ticks-1 &&
                pending.Passages[S].Left==ticks && Actor(d,0,b).PaidAlloy==price,"Reservation and work were not distinct");
            Order(d,0,Maneuver.Pause,1);
            Order(d,0,Maneuver.Tune,limit,1,1);
            CheckPermit(d,0,south,true);
            var edited=PermitView(d,0);
            Require(edited.Tick==pending.Tick && edited.ConfigRevision==2 && edited.Config.OuterLimit==1 &&
                edited.Stock==pending.Stock && edited.Passages[N].Left==ticks-1 && edited.Passages[S].Left==ticks &&
                RidgeBridgePermit.Preview(edited,S).OuterCount==2,
                "Limit edit changed a contract or rejected an exact retry");
            Order(d,0,Maneuver.Pause,0);
            Advance(d,ticks+25);
            var both=PermitView(d,0);
            Require(both.Layout.Open(N) && both.Layout.Open(S) && both.Stock==1000-2*price,
                "A lowering dropped an accepted field project");
            int gun=d.SpanFixture(0,Hull.Heavy,N,-11000,n-m.SpanY(N)+2100);
            Order(d,0,Maneuver.Breach,gun,N);
            Advance(d,55);
            var cut=PermitView(d,0);
            Require(!cut.Layout.Open(N) && cut.Layout.Open(S) && cut.Passages[N].Built &&
                !cut.Layout.Clear(OriginX-11000,n,OriginX+11000,n) && cut.Layout.Clear(OriginX-11000,s,OriginX+11000,s) &&
                RidgeBridgePermit.Preview(cut,S).OuterCount==2 && !RidgeBridgePermit.Preview(cut,N).LimitReached,
                "A breach freed the footing, allowed movement through the gap or locked repairs");
            CheckPermit(d,0,new Directive(Maneuver.SiteBridge,a,N,n+1),false);
            CheckPermit(d,0,new Directive(Maneuver.Engineer,a,N),true);
            Advance(d,ticks);
            var restored=PermitView(d,0);
            Require(restored.Layout.Open(N) && restored.Layout.SpanY(N)==n && restored.Layout.SpanY(S)==s &&
                restored.Stock==1000-3*price && restored.Config.OuterLimit==1,"Repair after demotion failed");
            Console.WriteLine($"PASS {side} cap 1/2/1, released, active and in transit retained, northern gap blocked, repaired at {n}, southern live, stock {restored.Stock}");
        }

        private static void LocalEngineering(int seat, RidgeMap m, int north, int south)
        {
            int sign=seat==0?-1:1;
            foreach(int span in new[]{RidgeMap.NorthSite,RidgeMap.SouthSite})
            {
                var d=FreeStart(m);
                int y=span==RidgeMap.NorthSite ? north : south;
                // Survey the hidden loss before the local crew arrives. A
                // southern work face can have direct sight of the main span.
                d.CutBoth();
                d.Step();
                var unobserved=PermitView(d,seat);
                Require(unobserved.Passages[0].LastSeen<0 && unobserved.Layout.Open(0),
                    "The local break must be unknown before reconnaissance");
                var before=Duel.TrialOpponent();
                before(unobserved,(bank,order)=>
                {
                    Require(order.Action!=Maneuver.SiteBridge && order.Action!=Maneuver.Engineer,
                        "AI read an undiscovered closure");
                    return false;
                });
                int worker=TerrainStand(d,m,seat,Hull.Worker,m.Approach(span,seat).X,y);
                for(int i=0;i<2;i++) d.SpanFixture(seat,Hull.Scout,i,sign*9000);
                var packet=PermitView(d,seat);
                Require(packet.Layout.OpenMask==0,"Both the local and the upstream gap must be witnessed");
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
                var job=PermitView(d,seat).Passages[span];
                Require(sent==1 && job.Builder==worker && job.Left==job.Total && job.Total>0,
                    $"AI permit missing or immediately replaced on bank {seat}, span {span}");
                Advance(d,job.Total);
                Require(PermitView(d,seat).Layout.Open(span),"AI permit never opened");
            }
            Console.WriteLine($"PASS AI bank {seat}: unseen cuts ignored, both local alternatives quoted, dispatched and traversable after scouting");
        }

        private static void CompetingArrivals(int first, RidgeMap m, int y)
        {
            const int high=RidgeMap.NorthSite;
            int second=1-first;
            var d=FreeStart(m);
            int Worker(int seat)=>d.SpanFixture(seat,Hull.Worker,high,seat==0?-RidgeMap.ApproachOffset:RidgeMap.ApproachOffset,y-m.SpanY(high));
            int winner=Worker(first),other=Worker(second);
            CheckPermit(d,second,new Directive(Maneuver.SiteBridge,other,high,y),true);
            CheckPermit(d,first,new Directive(Maneuver.SiteBridge,winner,high,y),true);
            d.Step();
            var loser=PermitView(d,second);
            Require(loser.Stock==1000 && Actor(d,second,other).Standby==Standby.NoLane &&
                loser.Passages[high].Builder!=other && d.View(first).Stock==(first==0?880:850),
                "Same-tick handoff did not leave one charge and one rejected reservation");
            Advance(d,90);
            var owner=PermitView(d,first);
            Require(owner.Layout.Open(high) && owner.Layout.SpanY(high)==y && d.View(second).Stock==1000,
                "Cross-bank contention duplicate or lost deck");
            Console.WriteLine($"PASS simultaneous north handoff {first}, one completed, other refunded once");
        }
    }
}
