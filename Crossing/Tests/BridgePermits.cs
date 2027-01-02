#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Withdraw from sight of the exposed lip and clear the full work deck.
        internal void StageBeyondBridge(int id,int span,int end)
        {
            var __semanticPoint = Scenario.SemanticSetup.Before(this);
            StageBeyondBridgeSemanticCore(id, span, end);
            if (__semanticPoint != null)
                Scenario.SemanticSetup.RecordGenerated(__semanticPoint, this, (tick, cursor, sha) =>
                    new Scenario.StageBeyondBridgePreparation(tick, cursor, sha, id, span, end));
        }

        private void StageBeyondBridgeSemanticCore(int id,int span,int end)
        {
            var eye=Find(id)!;
            var map=CurrentPassages;
            int step=(eye.Speed+Duel.Rate-1)/Duel.Rate;
            int sign=end==0 ? -1 : 1;
            int radius=RidgeTactics.MaximumSight(Config,Config.Sight(eye.Kind))+step+1;
            var anchor=map.BridgeAnchor(span,end);
            var size=Scale.For(sides[eye.Seat],eye.Kind);
            int heading=RidgeConvoy.Bearing(eye.FaceX,eye.FaceY);
            int x0=map.SpanX(span)+sign*(map.GapHalf(span)+1+radius);
            for(int run=0;run<=radius;run+=RidgeMap.ReliefPitch)
            foreach(int dy in new[]{0,run,-run})
            {
                int x=x0+sign*run,y=anchor.Y+dy;
                // On a skew deck the lip's X distance alone can leave the
                // withdrawn observer standing on a surviving approach plate.
                var body=new RidgeSite(id,eye.Seat,eye.Kind,x,y,size.HalfX,size.HalfY,heading,Scale);
                if(map.MeetsLanding(span,map.SpanNearY(span),map.SpanFarY(span),body) ||
                    !RidgeOpen(eye,x,y))continue;
                using var edit = new Scenario.Edit(this);
                StageReach(id,(x,y));
                ObservePassages();
                return;
            }
            throw new InvalidOperationException($"No withdrawn observer on {map.Code} crossing {span} end {end}.");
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

        // Choose controls by the conditions they exercise. In particular a
        // long public deck can hide the opponent standing at its other end.
        private static bool RepairRaceSite(RidgeMap m,int i,RidgeConfig cfg)
        {
            var a=CrewStand(m,i,0);var b=CrewStand(m,i,1);
            int sight=RidgeTactics.MaximumSight(cfg,cfg.Sight(Hull.Worker));
            return m.Open(i) && (long)(b.X-a.X)*(b.X-a.X)+(long)(b.Y-a.Y)*(b.Y-a.Y)>(long)sight*sight &&
                RidgeConvoy.Fits(m,Hull.Worker,a.X,a.Y) && RidgeConvoy.Fits(m,Hull.Worker,b.X,b.Y);
        }

        // Stage a witness on a surviving ramp, outside the missing interval.
        // Move it clear again when the crew must own the entire worksite.
        private static int ReportLoss(Duel d,RidgeMap m,int seat,int slot,int end)
        {
            int sign=end==0 ? -1 : 1;
            var cut=m.WithPassages(m.OpenMask.Without(slot));
            int lip=m.SpanX(slot)+sign*(m.GapHalf(slot)+1);
            int edge=(int)Math.Round(m.SpanYAt(slot,lip));
            for(int run=m.Scale.Sweep(Hull.Scout)+1;run<d.Config.Sight(Hull.Scout);run+=RidgeMap.ReliefPitch)
            {
                int x=lip+sign*run,y=(int)Math.Round(m.SpanYAt(slot,x));
                if(!d.OpenProjectStand(Hull.Scout,x,y) || !cut.FireLine(x,y,lip,edge))continue;
                int id=TerrainStand(d,m,seat,Hull.Scout,x,y);
                Require(d.View(seat).Passages[slot].Seen && !d.View(seat).Layout.Open(slot),
                    $"Landed scout did not observe break {slot} on {m.Code}");
                return id;
            }
            throw new InvalidOperationException($"No exposed lip for {m.Code} crossing {slot} end {end}");
        }

        private static void FixedRepairRaces()
        {
            var cfg=RiverSettings();
            foreach(bool compact in new[]{false,true})
            {
                var survey=PassageBoard(m=>Enumerable.Range(0,m.PublicCount).Any(i=>RepairRaceSite(m,i,cfg)),
                    "opposing public repair",compact,compact ? 615 : 68231);
                Require(RidgeMap.TryBlueprint(survey.Blueprint(),out var map) && map.SameSurvey(survey),
                    "Fixed deck survey changed on reload");
                map=map.WithPrivateDeposits();
                int cases=0;
                foreach(int i in Enumerable.Range(0,map.PublicCount).Where(k=>RepairRaceSite(map,k,cfg)))
                foreach(int first in new[]{0,1})
                foreach(bool reverse in new[]{false,true})
                {
                    Scenario.Probe(()=>FixedRepairRace(map,i,first,reverse),
                        $"fixed repair {map.Code} span {i} seat {first} reverse {reverse}");
                    cases++;
                }
                Require(cases>0,"Missing opposing repair races");
                Console.WriteLine($"PASS {map.Code} {cases} opposing fixed deck handoffs, either worker and order sequence, one payment, one refund, fog");
            }
        }

        private static void FixedRepairRace(RidgeMap map,int i,int first,bool reverse)
        {
            int second=1-first;
            var d=CrossingMatch(map,RiverSettings());
            d.CutPublicSpans();
            int Add(int seat,int end)
            {
                var face=CrewStand(map,i,end);
                int id=TerrainStand(d,map,seat,Hull.Worker,face.X,face.Y);
                if(d.View(seat).Passages[i].LastSeen<0)
                    CheckPermit(d,seat,new Directive(Maneuver.Engineer,id,i),false);
                if(d.View(seat).Layout.Open(i))
                {
                    int eye=ReportLoss(d,map,seat,i,end);
                    d.StageBeyondBridge(eye,i,end);
                }
                return id;
            }
            int win=Add(first,reverse ? 1 : 0),lose=Add(second,reverse ? 0 : 1);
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
            // A long span can open outside the losing crew's sight.
            if(!d.View(second).Layout.Open(i))
            {
                TerrainStand(d,map,second,Hull.Scout,map.SpanX(i),map.SpanY(i));
            }
            var b=PermitView(d,second);
            Require(a.Layout.Open(i) && b.Layout.Open(i) && a.Stock==1000-cost && b.Stock==1000 &&
                a.Passages[i].Builder==0 && b.Passages[i].Builder==0,"Final charge "+label);
        }

        private static void ReducedLimitRaces()
        {
            var pair=PermitSurvey(false);
            var map=pair.Map;
            var highSite=pair.First;var lowSite=pair.Second;
            int N=highSite.Slot,S=lowSite.Slot;
            foreach(bool near in new[]{false,true})
            foreach(bool cancel in new[]{false,true})
            {
                string predicate=$"BridgePermits/ReducedLimitRaces/{(near ? "near" : "far")}/{(cancel ? "cancel" : "retain")}";
                int run=near ? ShortRun : ObserverRun;
                // Vary which faction would otherwise finish first.
                var west=near?Side.Custodians:Side.FarShore;
                var east=near?Side.FarShore:Side.Custodians;
                int price=near?150:120,other=near?120:150;
                (Duel game,int high,int lower) Scene(bool pending)
                {
                    var game=Scenario.Open(Arena.Ridge,west,east,RiverSettings(),true,map);
                    Require(game.Apply(0,Ready) && game.Apply(1,Ready),"Limit race readiness");
                    int high=highSite.Stage(game,0,0,run);
                    int lower=lowSite.Stage(game,1,1);
                    // Both worlds reach the first legal tuning tick before any test order.
                    game.Step();
                    using (Scenario.TimedGameplay(game,predicate+(pending ? "/dispatch" : "/control"),"TRAIL.DuelChecks.TrailChecks.BridgePermits"))
                    {
                        if(pending)Require(game.Apply(0,highSite.OrderAt(high)),"Initial field dispatch rejected");
                        Order(game,0,Maneuver.Tune,GridField("outerLimit"),1,0);
                        if (pending && cancel) Order(game,0,Maneuver.Stop,high);
                        Require(game.Apply(1,lowSite.OrderAt(lower)),"Second field dispatch rejected");
                    }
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
                using var gameplay=Scenario.TimedGameplay(d,predicate+"/settlement","TRAIL.DuelChecks.TrailChecks.BridgePermits");
                Require(BotOrders(d).SequenceEqual(BotOrders(control.game)) &&
                    d.View(1).Stock==1000-other && Actor(d,1,lower).PaidAlloy==other,
                    "A lower-limit order remotely probed a previous reservation");
                d.Step();
                var ack=d.View(1);
                Require(ack.Stock==(cancel?1000-other:1000) && !ack.Passages[N].Built &&
                    ack.Passages[N].Builder==0 && ack.Passages[N].Y==map.SpanNearY(N) &&
                    (cancel?ack.Passages[S].Builder==lower:
                        ack.Passages[S].Builder==0 && Actor(d,1,lower).Standby==Standby.NoLane),
                    $"Lower-limit handoff took old materials near={near} cancel={cancel} stock={ack.Stock}, left={ack.Passages[S].Left}");
                if (!cancel)
                    Require(Actor(d,0,upper).PaidAlloy==price && d.View(0).Stock==1000-price,
                        "Grandfathered reservation released during travel");
                Advance(d,260+Duel.Rate*run/Actor(d,0,upper).Speed);
                var old=PermitView(d,0);
                var recent=d.View(1);
                Require(old.Layout.Open(N)==!cancel && recent.Layout.Open(S)==cancel &&
                    old.Stock==(cancel?1000:1000-price) && recent.Stock==(cancel?1000-other:1000) &&
                    old.Config.OuterLimit==1 && !recent.Passages[N].Built,
                    "Reduced limit did not leave one stable paid footing");
                ObserveTrail(predicate,
                    new { Near=near, Cancel=cancel, Limit=old.Config.OuterLimit, OldOpen=old.Layout.Open(N),
                        NewOpen=recent.Layout.Open(S), OldStock=old.Stock, NewStock=recent.Stock,
                        PrimaryTick=d.Tick, ControlTick=control.game.Tick });
                Console.WriteLine($"PASS reduced limit first={west} near={near} cancelled={cancel} hidden until contact, stocks {old.Stock}/{recent.Stock}");
            }
        }

        private static void EmptyBreachSight()
        {
            var map=PassageBoard(m=>m.PublicCount>0,"hidden public breach").WithPrivateDeposits();
            foreach(int seat in new[]{0,1})
            {
                int slot=Enumerable.Range(0,map.PublicCount).OrderByDescending(i=>map.SpanHalfLength(i)).First();
                int cx=map.SpanX(slot),cy=map.SpanY(slot);
                (Duel game,int gun) Stage(bool collapse)
                {
                    var d=CrossingMatch(map,RiverSettings());
                    int gun=d.EmptyGun(seat);
                    d.StageBeyondBridge(gun,slot,seat);
                    int eye=TerrainStand(d,map,seat,Hull.Worker,cx,cy);
                    CheckPermit(d,seat,new Directive(Maneuver.Breach,gun,slot),true);
                    d.StageBeyondBridge(eye,slot,seat);
                    int enemy=PermitGun(d,map,1-seat,slot,1-seat);
                    var report=PermitView(d,seat);
                    Require(!RidgeVision.Current(report,cx,cy) && !report.Passages[slot].Seen &&
                        report.Units.Single(c=>c.Id==gun).Rounds==0 &&
                        report.Units.Single(c=>c.Id==gun).State==Work.Breach,"Expected empty gun outside all sight");
                    if(collapse) Order(d,1-seat,Maneuver.Breach,enemy,slot);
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
                Require(!test.game.View(1-seat).Layout.Open(slot) && quiet.game.View(1-seat).Layout.Open(slot) &&
                    !test.game.View(seat).Passages[slot].Seen,
                    $"Need hidden collapse and intact control bank {seat}, open {test.game.View(1-seat).Layout.Open(slot)}/"+
                    $"{quiet.game.View(1-seat).Layout.Open(slot)}, seen {test.game.View(seat).Passages[slot].Seen}, "+
                    $"health {test.game.View(1-seat).Passages[slot].Health}, first difference {firstDifference}, first state {afterOne}");
                Require(firstDifference<0 && afterOne==Work.Idle &&
                    Actor(test.game,seat,test.gun).Rounds==0 && Actor(quiet.game,seat,quiet.gun).State==Work.Idle,
                    $"Empty breach leak bank {seat}, state at first sight loss {afterOne}, packet diverged at {firstDifference}");
                ObserveTrail($"BridgePermits/EmptyBreachSight/{seat}",
                    new { Seat=seat, PrimaryTick=test.game.Tick, ControlTick=quiet.game.Tick,
                        FirstDifference=firstDifference, Breached=!test.game.View(1-seat).Layout.Open(slot),
                        Intact=quiet.game.View(1-seat).Layout.Open(slot), Rounds=Actor(test.game,seat,test.gun).Rounds });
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

        // Horizontal approach distances in mm, measured from the real
        // worker service face. The deck itself may be on either diagonal.
        private const int ObserverRun=4000,ShortRun=2000,WatchLane=3000;
        private readonly struct PermitSite
        {
            internal readonly RidgeMap Map;
            internal readonly int Slot,Y,Far;
            internal PermitSite(RidgeMap map,int slot,int shift)
            {
                Map=map;Slot=slot;
                Y=map.SpanNearY(slot)+shift;
                Far=map.SpanFarY(slot)+shift;
            }
            internal (int X,int Y) Face(int end,int run=0)
            {
                var p=RidgeBridgePermit.BridgeFace(Map,Slot,end,Y,Far,Hull.Worker,0);
                return (p.X+(end==0 ? -run : run),p.Y);
            }
            internal Directive OrderAt(int worker,int shift=0)=>
                RidgeBridgePermit.Place(Map,worker,Slot,Y+shift,Far+shift);
            internal int Stage(Duel d,int seat,int end,int run=0)
            {
                var p=Face(end,run);
                return TerrainStand(d,Map,seat,Hull.Worker,p.X,p.Y);
            }
            internal int Nearby(Duel d,int seat,int end,bool loaded=false)
            {
                var p=Face(end);
                var kind=loaded ? Hull.Worker : Hull.Scout;
                for(int run=0;run<=ObserverRun;run+=RidgeMap.ReliefPitch)
                foreach(int sign in new[]{-1,1})
                {
                    int x=p.X+(end==0 ? -run : run),y=p.Y+sign*WatchLane;
                    if(!d.OpenProjectStand(kind,x,y) || !Map.FireLine(x,y,p.X,p.Y))continue;
                    return d.StageCrossingActor(seat,kind,x,y,loaded);
                }
                throw new InvalidOperationException($"No nearby {kind} on {Map.Code} crossing {Slot} end {end}");
            }
            internal bool TimedWalk(int end)
            {
                var p=Face(end);var q=Face(end,ObserverRun);
                return RidgeConvoy.Clear(Map,Hull.Worker,q.X,q.Y,p.X,p.Y) &&
                    Map.TurnClear(Hull.Worker,q.X,q.Y,p.X,p.Y);
            }
            internal bool Matches(RidgeMap actual)=>actual.SpanNearY(Slot)==Y && actual.SpanFarY(Slot)==Far;
            internal bool Across(RidgeMap actual)
            {
                var a=Face(0);var b=Face(1);
                return RidgeConvoy.Clear(actual,Hull.Worker,a.X,a.Y,b.X,b.Y);
            }
        }

        // This test specifically needs remote rivals. Find independent
        // surveyed works, with a legal alternate at the first, and prove
        // the two timed approach lanes before starting either control.
        private static (RidgeMap Map,PermitSite First,PermitSite Second) PermitSurvey(bool compact)
        {
            PermitSite first=default,second=default;
            bool Suitable(RidgeMap m)
            {
                if(m.PublicCount==0 || m.FieldCount<3)return false;
                var sites=new List<PermitSite>();
                for(int i=m.PublicCount;i<m.SpanCount;i++)
                foreach(int shift in new[]{137,-113,1,-1})
                {
                    var site=new PermitSite(m,i,shift);
                    if(!m.CanBridge(i,site.Y,site.Far) || !m.CanBridge(i,site.Y+1,site.Far+1) ||
                        !site.TimedWalk(0) || !site.TimedWalk(1))continue;
                    var deck=m.WithGround(m.OpenMask.With(i),i,site.Y,m.ClearedMask,farY:site.Far);
                    if(site.Across(m) || !site.Across(deck))continue;
                    sites.Add(site);
                    break;
                }
                int gap=RidgeTactics.MaximumSight(RiverSettings(),RidgeStats.Sight(Hull.Scout))*2;
                foreach(var a in sites)
                foreach(var b in sites)
                {
                    if(a.Slot==b.Slot || m.DecksOverlap(a.Slot,a.Y,a.Far,b.Slot,b.Y,b.Far))continue;
                    if(Math.Max(a.Y,a.Far)+gap>=Math.Min(b.Y,b.Far) ||
                        m.CanBridge(a.Slot,b.Y,b.Far) || m.CanBridge(b.Slot,a.Y,a.Far))continue;
                    first=a;second=b;return true;
                }
                return false;
            }
            var map=PassageBoard(Suitable,"separate timed field permits",compact,compact ? 119 : 68231);
            return (map.WithPrivateDeposits(),first,second);
        }

        // Stage the gun on the real running surface rather than an imaginary
        // fixed point on a shore. The gun need not survive a wide collapse.
        private static int PermitGun(Duel d,RidgeMap m,int seat,int slot,int end)
        {
            int radius=Math.Min(d.Config.Sight(Hull.Heavy),d.Config.Range(Hull.Heavy));
            int cx=m.SpanX(slot),cy=m.SpanY(slot);
            var deck=m.Deck(slot);
            for(int run=radius-RidgeMap.ReliefPitch;run>0;run-=RidgeMap.ReliefPitch)
            {
                int x=cx+(end==0 ? -1 : 1)*(int)(run*deck.Cos);
                int y=(int)Math.Round(m.SpanYAt(slot,x));
                if(!d.OpenProjectStand(Hull.Heavy,x,y) || !m.FireLine(x,y,cx,cy))continue;
                return TerrainStand(d,m,seat,Hull.Heavy,x,y);
            }
            throw new InvalidOperationException($"Missing live breach gun on {m.Code} crossing {slot}");
        }

        private static void FieldPermits()
        {
            foreach (int seat in new[] { 0, 1 })
            {
                var (board,first,second)=PermitSurvey(seat!=0);
                int sign = seat == 0 ? -1 : 1, rival = 1 - seat;
                int price = seat == 0 ? 120 : 150, ticks = seat == 0 ? 90 : 60;
                int outer=first.Slot,low=second.Slot;
                var d = CrossingMatch(board,SingleLimit());
                int speed = d.Config.Speed(Hull.Worker, d.View(rival).Own);
                int step = speed / Duel.Rate;
                Require(step > 0 && speed % Duel.Rate == 0 && ObserverRun % step == 0,
                    "Landing control needs a whole number of equal steps");
                // The dispatch begins at the end opposite the local crew.
                int upper=first.Stage(d,seat,rival,ObserverRun),lower=second.Stage(d,seat,seat);
                int loaded=first.Nearby(d,seat,rival,true);
                var ids = new HashSet<int> { lower, upper, loaded };
                var v = PermitView(d, seat);
                var permit = RidgeBridgePermit.Preview(v, outer);
                Require(permit.ChooseSite && permit.Alloy == price && permit.Ticks == ticks &&
                    permit.Select(v.Units, ids, out _)?.Id == upper &&
                    RidgeBridgePermit.Preview(v,low).Select(v.Units, ids, out _)?.Id == lower,
                    "The two strip buttons did not quote and bind their nearby worker");
                var build = first.OrderAt(upper);
                CheckPermit(d, rival, build, false);
                CheckPermit(d, seat, first.OrderAt(loaded), false);
                CheckPermit(d, seat, new Directive(Maneuver.Engineer, upper, outer), false);
                CheckPermit(d, seat, RidgeBridgePermit.Place(board,upper,outer,board.BridgeBand(outer).Min-1,first.Far), false);
                CheckPermit(d, seat, build, true);
                CheckPermit(d, seat, build, true);
                CheckPermit(d, seat, second.OrderAt(lower), false);
                CheckPermit(d, seat, first.OrderAt(upper,1), false);
                // All field sites count. A former nominal middle position
                // can no longer evade a one-site limit.
                int another=FieldSlot(board,i=>i!=outer && i!=low);
                Require(another>=0,"Missing independent third field offer");
                var third=new PermitSite(board,another,0);
                int middle=third.Stage(d,seat,seat);
                CheckPermit(d,seat,third.OrderAt(middle),false);
                var both=PermitView(d,seat);
                Require(both.Passages[outer].Builder==upper && both.Passages[another].Builder==0 &&
                    both.Stock==1000-price,"Every field work must occupy the shared permit");
                var enRoute = Actor(d, seat, upper);
                var destination=first.Face(rival);
                Require((enRoute.TargetX,enRoute.TargetY)==destination,
                    $"Opposite landing {enRoute.TargetX},{enRoute.TargetY}, expected {destination} on {board.Code}");
                Require(enRoute.PaidAlloy == price && d.View(seat).Stock == 1000 - price &&
                    d.View(seat).Passages[outer].Total == ticks && Actor(d, seat, loaded).Cargo == 7,
                    "Payment, duplicate dispatch or load changed");
                Order(d, seat, Maneuver.Stop, upper);
                Require(d.View(seat).Stock == 1000 && d.View(seat).Passages[outer].Builder == 0,
                    "Cancelling in transit must release the sole reservation");
                var local = second.OrderAt(lower);
                CheckPermit(d, seat, local, true);
                d.Step();
                Require(d.View(seat).Passages[low].Left == ticks - 1, "Expected actual work at the bank");
                Order(d, seat, Maneuver.Stop, lower);
                Require(d.View(seat).Stock == 1000 - price && d.View(seat).Passages[low].Builder == 0 &&
                    !d.View(seat).Layout.Open(low), "Cancelling on site recovered spent alloy or opened a deck");

                // A rival commissions at the far end of the shared outer
                // permit. Before scouting, an unseen deck cannot reject or
                // discount our own distant dispatch, or become a breach target.
                var built = CrossingMatch(board,SingleLimit());
                var empty = CrossingMatch(board,SingleLimit());
                int travelTicks = ObserverRun / step;
                var arrival=second.Face(rival);int approach=arrival.X;
                (int Builder, int Observer) Stage(Duel game)
                {
                    int builder=first.Stage(game,seat,seat);
                    int observer=second.Stage(game,rival,rival,ObserverRun);
                    return (builder, observer);
                }
                var pair = Stage(built);
                int other = pair.Observer;
                Require(pair == Stage(empty), "Paired seats need equal opening identities");
                CheckPermit(built, seat, first.OrderAt(pair.Builder), true);
                Advance(built, ticks);
                Advance(empty, ticks);
                Require(built.View(seat).Layout.Open(outer), "Unseen deck did not open");
                var distant = second.OrderAt(other);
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
                Require(held.X == approach && held.Y == arrival.Y && held.State == Work.Idle && held.PaidAlloy == 0 && arrived.Stock == 1000 &&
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
                second.Nearby(built,seat,rival);
                void NoPrivateReceipt()
                {
                    var observer = PermitView(built, seat);
                    var visible = observer.Units.Single(u => u.Id == other);
                    Require(visible.Standby == Standby.Ready && visible.State == Work.Idle &&
                        visible.PaidAlloy == 0 && visible.Span == -1 && observer.Passages[outer].Builder == 0 &&
                        first.Matches(observer.Layout), "Shore denial leaked to a rival observer");
                }
                NoPrivateReceipt();
                CheckPermit(built, rival, distant, true);
                NoPrivateReceipt();
                built.Step();
                NoPrivateReceipt();
                Require(Actor(built, rival, other).Standby == Standby.NoLane &&
                    built.View(rival).Stock == 1000 && !built.View(rival).Passages[outer].Built,
                    "A repeat without new sight must reach the same physical check and refund");
                first.Nearby(built,rival,rival);
                var found = PermitView(built, rival);
                Require(found.Passages[outer].Seen && found.Layout.Open(outer) &&
                    first.Matches(found.Layout) && found.Passages[outer].Total == 0,
                    "Scouting should reveal only the finished obstruction to another build");
                CheckPermit(built, rival, second.OrderAt(other), false);
                CheckPermit(built, rival, first.OrderAt(other), false);
                CheckPermit(built, rival, new Directive(Maneuver.Engineer, other, outer), false);
                int heavy=PermitGun(built,found.Layout,rival,outer,rival);
                CheckPermit(built, rival, new Directive(Maneuver.Breach, heavy, outer), true);
                Advance(built, 55);
                Require(!built.View(rival).Layout.Open(outer), "Breach did not clear the obstruction");
                CheckPermit(built, rival, distant, false);
                // Regroup this worker at the newly discovered end. A remote
                // reach may lie in a separate dry component on this survey.
                var returnTo=first.Face(rival);
                built.StageReach(other,returnTo);
                CheckPermit(built, rival, new Directive(Maneuver.Engineer, other, outer), true);
                var retry = Actor(built, rival, other);
                Require(retry.Standby == Standby.Ready && retry.State == Work.Engineer &&
                    Enumerable.Range(0,RidgeBridgePermit.BridgeFaces).Any(face=>
                        RidgeBridgePermit.BridgeFace(board,outer,RidgeBridgePermit.EndOf(board,outer,retry.X,retry.Y,first.Y,first.Far),
                            first.Y,first.Far,Hull.Worker,face)==(retry.TargetX,retry.TargetY)),
                    "Previous unavailability blocked a legitimate repair or changed the footing");
                CompetingFootings(board,seat,first,second,ticks);
                OuterCommitments(seat,board,first,second);
                OuterEdits(seat==0 ? Side.FarShore : Side.Custodians,board,first,second);
                CompetingArrivals(seat,board,first);
                LocalEngineering(seat,board,first,second);
                ObserveTrail($"BridgePermits/FieldPermits/{seat}",
                    new { Seat=seat, Outer=outer, Lower=low, Price=price, BuildTicks=ticks,
                        OccupiedBankStock=arrived.Stock, AvailableBankStock=empty.View(rival).Stock,
                        Restarted=retry.State==Work.Engineer, Hidden=!arrived.Passages[outer].Seen });
                Console.WriteLine($"PASS bridge permits bank {seat} separate field reaches, shared permit, cancellation, hidden work and contested footing");
            }
            BridgeQuoteChange();
        }

        private static void CompetingFootings(RidgeMap board, int seat, PermitSite first, PermitSite second, int ticks)
        {
            int outer=first.Slot,low=second.Slot;
            int rival = 1 - seat, fee = rival == 0 ? 120 : 150;
            var d = CrossingMatch(board,SingleLimit());
            // The southern crew arrives just before the northern seal.
            // Its reservation may be accepted remotely. The handoff must
            // return it intact without disclosing the other paid job.
            int a = second.Stage(d,rival,rival);
            int b = first.Stage(d,seat,seat);
            second.Nearby(d,seat,rival);
            CheckPermit(d, seat, first.OrderAt(b), true);
            Advance(d, ticks - 2);
            CheckPermit(d, rival, second.OrderAt(a), true);
            Advance(d, 2);
            // Both real decoders must accept this tick, including the seat
            // that sees the opposing worker and knows a different footing.
            var winner = PermitView(d, seat);
            var working = PermitView(d, rival);
            Require(winner.Units.Any(u => u.Id == a) && winner.Passages[outer].Open &&
                first.Matches(winner.Layout) && winner.Passages[outer].Builder == 0 &&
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
            var r = CrossingMatch(board,SingleLimit(),solo:rival==0);
            int crew = first.Stage(r,seat,seat);
            // In the solo case the opposing bot never receives a wire view.
            Require(r.Apply(seat,first.OrderAt(crew)),"Crew failed to place the disputed deck");
            Advance(r, ticks);
            int gun = PermitGun(r,r.View(seat).Layout,seat,outer,seat);
            Order(r, seat, Maneuver.Breach, gun, outer);
            Advance(r, 55);
            int enRoute = second.Stage(r,rival,rival,ObserverRun);
            CheckPermit(r, rival, second.OrderAt(enRoute), true);
            var held = PermitView(r, rival);
            Require(!held.Passages[outer].Built && held.Stock == 1000 - fee, "Hidden breach affected escrow");
            int now = r.Tick;
            if (rival == 0)
            {
                Order(r, rival, Maneuver.Pause, 1);
                Order(r, rival, Maneuver.Tune, GridField("fog"), 0, 0);
            }
            else first.Nearby(r,rival,rival);
            var revealed = PermitView(r, rival);
            Require(revealed.Tick == now && revealed.Stock == 1000 && revealed.Passages[outer].Built &&
                !revealed.Passages[outer].Open && first.Matches(revealed.Layout) &&
                revealed.Passages[low].Builder == 0 && revealed.Units.Single(u => u.Id == enRoute).PaidAlloy == 0,
                "New sight failed to retire a contradictory proposal and refund it on the same tick");
            CheckPermit(r, rival, second.OrderAt(enRoute), false);
        }

        private static void BridgeQuoteChange()
        {
            var (board,site,_)=PermitSurvey(false);
            var d = CrossingMatch(board,RidgeConfig.Standard,solo:true);
            int id=site.Stage(d,0,0);
            var order=site.OrderAt(id);
            d.Step();
            CheckPermit(d, 0, order, true);
            Order(d, 0, Maneuver.Tune, GridField("fs.newBridge"), 500, 0);
            Order(d, 0, Maneuver.Tune, GridField("fs.newBridgeTicks"), 300, 1);
            CheckPermit(d, 0, order, true);
            var packet = PermitView(d, 0);
            Require(packet.Passages[site.Slot].Total == 720 && packet.Stock == 100,
                "A repeated order must not reprice the reservation after a live edit");
            Order(d, 0, Maneuver.Stop, id);
            var ready = PermitView(d, 0);
            var offer = RidgeBridgePermit.Preview(ready,site.Slot);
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
        private static void OuterCommitments(int seat,RidgeMap m,PermitSite first,PermitSite second)
        {
            int a=first.Slot,b=second.Slot;
            int limit=3;
            Require(RiverSettings().TrySet(GridField("outerLimit"),limit,out var config),"Set three simultaneous field works");
            int third=FieldSlot(m,i=>i!=a && i!=b &&
                Math.Abs((long)m.SpanY(i)-m.SpanY(a))>2L*config.Sight(Hull.Scout) &&
                !m.DecksOverlap(i,m.SpanNearY(i),m.SpanFarY(i),a,first.Y,first.Far) &&
                !m.DecksOverlap(i,m.SpanNearY(i),m.SpanFarY(i),b,second.Y,second.Far) &&
                RidgeConvoy.Fits(m,Hull.Worker,CrewStand(m,i,seat).X,CrewStand(m,i,seat).Y));
            Require(third>=0,"No independent third worksite");
            var extra=new PermitSite(m,third,0);
            int cost=seat==0 ? 120 : 150,ticks=seat==0 ? 90 : 60;
            var d=CrossingMatch(m,config);
            var quiet=CrossingMatch(m,config);
            (int First,int Second,int Third,int Spare) Stage(Duel game)=>
                (first.Stage(game,seat,seat),second.Stage(game,seat,seat),extra.Stage(game,seat,seat),
                    first.Stage(game,seat,seat,ObserverRun));
            var crew=Stage(d);
            Require(crew==Stage(quiet) && d.Config.OuterLimit==limit,"Mismatched field permits");
            CheckPermit(d,seat,RidgeBridgePermit.Place(m,crew.First,b,first.Y,first.Far),false);
            CheckPermit(d,seat,RidgeBridgePermit.Place(m,crew.Second,a,second.Y,second.Far),false);
            CheckPermit(d,seat,first.OrderAt(crew.First),true);
            CheckPermit(d,seat,first.OrderAt(crew.Spare,1),false);
            CheckPermit(d,seat,second.OrderAt(crew.Second),true);
            CheckPermit(d,seat,extra.OrderAt(crew.Third),true);
            var job=PermitView(d,seat);
            Require(job.Stock==1000-limit*cost && job.Passages[third].Builder==crew.Third &&
                job.Passages[a].Builder==crew.First && job.Passages[b].Builder==crew.Second &&
                RidgeBridgePermit.Preview(job,a).OuterCount==limit && job.Layout.OpenMask==m.PublicMask,
                "Independent dispatch or simultaneous price changed");
            Advance(d,ticks-1); Advance(quiet,ticks-1);
            var last=PermitView(d,seat);
            Require(last.Layout.OpenMask==m.PublicMask && last.Passages[a].Left==1 && last.Passages[b].Left==1 &&
                last.Passages[third].Left==1 && PermitPacket(quiet,1-seat,out _).SequenceEqual(PermitPacket(d,1-seat,out _)),
                "Early crossing or private plans exposed");
            d.Step();quiet.Step();
            var built=PermitView(d,seat);
            var expected=m.PublicMask.With(a).With(b).With(third);
            Require(built.Stock==1000-limit*cost && built.Layout.OpenMask==expected && built.Layout.BuiltMask==expected &&
                first.Matches(built.Layout) && second.Matches(built.Layout) && extra.Matches(built.Layout) &&
                built.Layout.Blueprint()==m.Blueprint() && built.Layout.Code==m.Code &&
                PermitPacket(quiet,1-seat,out _).SequenceEqual(PermitPacket(d,1-seat,out _)),
                "Sealing one deck shifted, exposed or overcharged another");
            foreach(var site in new[]{first,second,extra})
                Require(site.Across(built.Layout),"Missing worker passage "+site.Slot);

            // Inspect only the first opening. Visibility is confirmed by
            // the other seat's actual report, never by the physical map.
            first.Nearby(d,1-seat,1-seat);
            var seen=PermitView(d,1-seat);
            Require(seen.Passages[a].Seen && first.Matches(seen.Layout) &&
                !seen.Passages[b].Built && !seen.Passages[third].Built && seen.Layout.OpenMask==m.PublicMask.With(a),
                "Scouting one deck leaked other footings");
            Require(RidgeMap.TryBlueprint(built.Layout.Blueprint(),out var reload) &&
                reload.OpenMask==m.PublicMask && reload.BuiltMask==m.PublicMask && reload.SpanCount==m.SpanCount &&
                reload.SameSurvey(m) && reload.Code==m.Code && !first.Matches(reload) && !second.Matches(reload) &&
                Enumerable.Range(0,m.SpanCount).All(i=>reload.IsField(i)==m.IsField(i) &&
                    reload.BridgeAnchor(i,0)==m.BridgeAnchor(i,0) && reload.BridgeAnchor(i,1)==m.BridgeAnchor(i,1)),
                "Dynamic works escaped into saved geometry");
            Console.WriteLine($"PASS three simultaneous field projects seat {seat}, quoted {limit*cost}, one reported, reload {m.Code}");
        }

        private static void OuterEdits(Side side,RidgeMap m,PermitSite first,PermitSite second)
        {
            int limit=GridField("outerLimit");
            int N=first.Slot,S=second.Slot;
            int price=side==Side.FarShore?120:150,ticks=side==Side.FarShore?90:60;
            var d=Scenario.Open(Arena.Ridge,side,side==Side.FarShore?Side.Custodians:Side.FarShore,SingleLimit(),true,m);
            Require(d.Apply(0,Ready)&&d.Apply(1,Ready),"Live permits readiness");
            int a=first.Stage(d,0,0);
            int b=second.Stage(d,0,0,ShortRun);
            var north=first.OrderAt(a);
            var south=second.OrderAt(b);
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
            Advance(d,ticks+ShortRun*Duel.Rate/Actor(d,0,b).Speed+Duel.Rate);
            var both=PermitView(d,0);
            Require(both.Layout.Open(N) && both.Layout.Open(S) && both.Stock==1000-2*price,
                "A lowering dropped an accepted field project");
            int gun=PermitGun(d,both.Layout,0,N,0);
            Order(d,0,Maneuver.Breach,gun,N);
            Advance(d,55);
            var cut=PermitView(d,0);
            Require(!cut.Layout.Open(N) && cut.Layout.Open(S) && cut.Passages[N].Built &&
                !first.Across(cut.Layout) && second.Across(cut.Layout) &&
                RidgeBridgePermit.Preview(cut,S).OuterCount==2 && !RidgeBridgePermit.Preview(cut,N).LimitReached,
                "A breach freed the footing, allowed movement through the gap or locked repairs");
            if(cut.ReportedContact(gun)?.Health>0)d.StageBeyondBridge(gun,N,0);
            CheckPermit(d,0,first.OrderAt(a,1),false);
            CheckPermit(d,0,new Directive(Maneuver.Engineer,a,N),true);
            Advance(d,ticks);
            var restored=PermitView(d,0);
            Require(restored.Layout.Open(N) && first.Matches(restored.Layout) && second.Matches(restored.Layout) &&
                restored.Stock==1000-3*price && restored.Config.OuterLimit==1,"Repair after demotion failed");
            Console.WriteLine($"PASS {side} cap 1/2/1, released, active and in transit retained, gap blocked, repaired {N}, crossing {S} live, stock {restored.Stock}");
        }

        private static void LocalEngineering(int seat,RidgeMap m,PermitSite first,PermitSite second)
        {
            foreach(var site in new[]{first,second})
            {
                int span=site.Slot;
                var d=CrossingMatch(m,RiverSettings());
                d.CutPublicSpans();
                d.Step();
                var unobserved=PermitView(d,seat);
                Require(unobserved.Layout.OpenMask==m.PublicMask &&
                    Enumerable.Range(0,m.PublicCount).All(i=>unobserved.Passages[i].LastSeen<0),
                    "Public breaks must be unknown before reconnaissance");
                Duel.TrialOpponent()(unobserved,(owner,order)=>
                {
                    Require(order.Action!=Maneuver.SiteBridge && order.Action!=Maneuver.Engineer,
                        "AI read an undiscovered closure");
                    return false;
                });
                int worker=site.Stage(d,seat,seat);
                foreach(int i in Enumerable.Range(0,m.PublicCount))
                {
                    if(!d.View(seat).Layout.Open(i))continue;
                    int observer=ReportLoss(d,m,seat,i,seat);
                    d.StageBeyondBridge(observer,i,seat);
                }
                var packet=PermitView(d,seat);
                Require(packet.Layout.OpenMask.IsEmpty,"Public losses were not all discovered");
                var hand=packet.Units.Single(c=>c.Id==worker);
                var proposal=RidgeBridgePermit.Preview(packet,span);
                Require(proposal.SuggestedLanding(hand,out int y,out int far),"No accessible local field option");
                int x=m.SpanX(span),centre=y+(far-y)/2;
                // A proposal is not a source of sight. Stage legal ground
                // observation separately if the crew cannot see the reach.
                if(!RidgeVision.Current(packet,x,centre))
                {
                    bool Found()
                    {
                        int cap=packet.Config.Sight(Hull.Scout);
                        for(int radius=RidgeMap.ReliefPitch;radius<cap;radius+=RidgeMap.ReliefPitch)
                        for(int side=0;side<16;side++)
                        {
                            double angle=side*Math.PI/8;
                            int sx=x+(int)Math.Round(Math.Cos(angle)*radius);
                            int sy=centre+(int)Math.Round(Math.Sin(angle)*radius);
                            if(!d.OpenProjectStand(Hull.Scout,sx,sy) || !m.FireLine(sx,sy,x,centre) ||
                                m.MeetsLanding(span,y,far,new RidgeSite(-1,seat,Hull.Scout,sx,sy,
                                    m.Scale.Sweep(Hull.Scout),m.Scale.Sweep(Hull.Scout))))continue;
                            TerrainStand(d,m,seat,Hull.Scout,sx,sy);
                            return RidgeVision.Current(d.View(seat),x,centre);
                        }
                        return false;
                    }
                    Require(Found(),$"No ground observation of field option {span} on {m.Code}");
                    packet=PermitView(d,seat);
                }
                int sent=0;
                Duel.TrialOpponent()(packet,(owner,order)=>
                {
                    bool accepted=d.Apply(owner,order);
                    if(!accepted || (order.Action!=Maneuver.SiteBridge && order.Action!=Maneuver.Engineer))return accepted;
                    Require(order.Unit==worker && order.X==span && order.Y==y && order.Y2==far &&
                        order.Action==Maneuver.SiteBridge && RidgeBridgePermit.Allows(packet,order),
                        $"AI ignored its observed work face seat {seat} span {span} for {order.Unit} at {order.X} {order.Y}");
                    sent++;
                    return true;
                });
                var job=PermitView(d,seat).Passages[span];
                Require(sent==1 && job.Builder==worker && job.Left==job.Total && job.Total>0,
                    $"AI permit missing or replaced seat {seat}, span {span}");
                Until(d,job.Total+2*Duel.Rate,()=>d.View(seat).Layout.Open(span),"AI permit never opened");
                var opened=PermitView(d,seat).Layout;
                var a=CrewStand(opened,span,0);var b=CrewStand(opened,span,1);
                Require(opened.SpanNearY(span)==y && opened.SpanFarY(span)==far &&
                    RidgeConvoy.Clear(opened,Hull.Worker,a.X,a.Y,b.X,b.Y),"AI built a different or unusable crossing");
            }
            Console.WriteLine($"PASS AI seat {seat}: unseen cuts ignored, two observed options quoted, dispatched and traversable");
        }

        private static void CompetingArrivals(int first,RidgeMap m,PermitSite site)
        {
            int high=site.Slot;
            int second=1-first;
            var d=CrossingMatch(m,RiverSettings());
            int Worker(int seat)=>site.Stage(d,seat,seat);
            int winner=Worker(first),other=Worker(second);
            CheckPermit(d,second,site.OrderAt(other),true);
            CheckPermit(d,first,site.OrderAt(winner),true);
            d.Step();
            var loser=PermitView(d,second);
            Require(loser.Stock==1000 && Actor(d,second,other).Standby==Standby.NoLane &&
                loser.Passages[high].Builder!=other && d.View(first).Stock==(first==0?880:850),
                "Same-tick handoff did not leave one charge and one rejected reservation");
            Advance(d,90);
            var owner=PermitView(d,first);
            Require(owner.Layout.Open(high) && site.Matches(owner.Layout) && d.View(second).Stock==1000,
                "Cross-bank contention duplicate or lost deck");
            Console.WriteLine($"PASS simultaneous surveyed handoff {first}, one completed, other refunded once");
        }
    }
}
