#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static void ScoutOrders()
        {
            // Draw once for all three cuts. An unseen patrol is the
            // only difference between the unopposed and hidden cases.
            var map=PassageBoard(m=>FieldSlot(m)==m.PublicCount && m.FieldCount>1,
                "alternative field sites").WithPrivateDeposits();
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                SplitScoutOrders(seat);
                var empty=ScoutLanding(map,seat,0);
                var hidden=ScoutLanding(map,seat,-1);
                Require(empty.SequenceEqual(hidden),$"Seat {seat} changed orders for an unseen patrol");
                ScoutLanding(map,seat,1);
            }
            Console.WriteLine("PASS both seats, distinct scout assignments on stale sites and remembered depots, " +
                "AI bridge refit, opposed siting, traversal and spotter release under fog");
        }

        // Stage observers while the bot builds its own memory. Survey two
        // sites per planning interval. Both scouts end near the river
        // and prefer the same post unless they reserve different sites.
        private static void SplitScoutOrders(int seat)
        {
            var cfg=Preset((GridField("fog"),1),(GridField("thinkTicks"),15),(GridField("startAlloy"),0));
            // This control exercises the exact-pad ranking used by fixed starts.
            // A generated survey must support industrial service at both pads.
            int draw=-1;
            var survey=PassageBoard(map=>
            {
                for(int i=0;i<map.PairedDrawCount;i++)
                {
                    var (first,second)=map.PairedHomes(i);
                    if(!CampusReport.TryOpening(map,first,Side.FarShore,cfg,out _) ||
                        !CampusReport.TryOpening(map,second,Side.Custodians,cfg,out _)) continue;
                    var (west,east)=(map.Pad(first),map.Pad(second));
                    if(RidgeBridgePermit.EndOf(map,0,west.X,west.Y)==
                        RidgeBridgePermit.EndOf(map,0,east.X,east.Y)) continue;
                    draw=i;
                    return true;
                }
                return false;
            },"fixed scout starts with viable industrial approaches");
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,survey,
                deployments:draw,freePlacement:false);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady,"Scout ranking readiness");
            var opening=d.View(seat);
            var map=opening.Layout;
            var basePoint=map.Pad(opening.HomePad);
            int end=RidgeBridgePermit.EndOf(map,0,basePoint.X,basePoint.Y);
            var apron=map.Approach(0,end);
            int sign=end==0 ? -1 : 1;
            int step=map.Scale.Gap(Hull.Scout,Hull.Scout);
            var start=(X:apron.X+sign*step,Y:apron.Y);
            var next=(X:start.X+sign*step,Y:start.Y);
            int first=d.StageCrossingActor(seat,Hull.Scout,start.X,start.Y);
            int second=d.StageCrossingActor(seat,Hull.Scout,next.X,next.Y);
            d.Step();
            int oldest=map.Homelands.ToArray().First(pad=>pad!=opening.HomePad &&
                pad!=d.View(1-seat).HomePad && !RidgeVision.Current(opening,map.Pad(pad).X,map.Pad(pad).Y));
            int post=HomePost(oldest);
            bool Local(int id)=>opening.Units.Any(c=>c.Seat==seat && c.Pad==id && !RidgeStats.Mobile(c.Kind));
            int[] last=new int[map.ActivePads];
            void Show(int scout,int id)
            {
                var p=map.Pad(id);
                for(int r=cfg.Sight(Hull.Scout)*3/4;r>=step;r-=step)
                foreach(var q in new[]{(X:p.X+r,Y:p.Y),(X:p.X-r,Y:p.Y),(X:p.X,Y:p.Y+r),(X:p.X,Y:p.Y-r)})
                {
                    if(!d.OpenProjectStand(Hull.Scout,q.X,q.Y) || !map.FireLine(q.X,q.Y,p.X,p.Y)) continue;
                    d.StageReach(scout,q);
                    return;
                }
                throw new Exception($"Scout {scout} lacks a supported observation of lot {id}");
            }
            void Survey(int a,int b)
            {
                Show(first,a);
                if(a!=b) Show(second,b);
                var v=ShelterPacket(d,seat);
                for(int id=0;id<map.ActivePads;id++)
                {
                    var p=map.Pad(id);
                    if(RidgeVision.Current(v,p.X,p.Y)) last[id]=v.Tick;
                }
                d.Think(seat);
                Advance(d,cfg.ThinkTicks);
            }
            Survey(oldest,post);
            var newer=Enumerable.Range(0,map.ActivePads).Where(id=>id!=oldest && id!=post && !Local(id)).ToArray();
            for(int i=0;i<newer.Length;i+=2) Survey(newer[i],newer[Math.Min(i+1,newer.Length-1)]);
            d.StageReach(first,start);
            d.StageReach(second,next);
            var current=ShelterPacket(d,seat);
            var target=map.Pad(oldest);
            var tower=map.Pad(post);
            Require(last[oldest]==1 && last[post]==1 && !RidgeVision.Current(current,tower.X,tower.Y) &&
                !RidgeVision.Current(current,target.X,target.Y) && Enumerable.Range(0,map.ActivePads).All(id=>
                    Local(id) || id==oldest || id==post || last[id]>1),
                $"Seat {seat} did not have two equally stale sites");
            d.Think(seat);
            var a=Actor(d,seat,first);
            var b=Actor(d,seat,second);
            bool Checks(Contact u,(int X,int Y) site)=>u.State==Work.Move && u.TargetY==site.Y &&
                Math.Abs(u.TargetX-site.X)<=cfg.Sight(Hull.Scout) &&
                map.FireLine(u.TargetX,u.TargetY,site.X,site.Y);
            Require((a.TargetX,a.TargetY)!=(b.TargetX,b.TargetY) &&
                (Checks(a,tower) && Checks(b,target) || Checks(b,tower) && Checks(a,target)),
                $"Seat {seat} tick {d.Tick} failed to split distinct stale home and post orders " +
                $"{a.State} {a.TargetX},{a.TargetY} and {b.State} {b.TargetX},{b.TargetY}");
        }

        private static void SurveyPendingScoutDeposits(Duel game,int seat)
        {
            var worker=Own(game,seat,Hull.Worker);
            var home=(worker.X,worker.Y);
            var ground=game.OccupiedFixtureGround;
            var surveyed=new System.Collections.Generic.HashSet<int>();
            var report=ShelterPacket(game,seat);
            void Walk((int X,int Y) target)
            {
                if(At(Actor(game,seat,worker.Id),target)) return;
                March(game,seat,worker.Id,target);
                int travel=OrderedTravelTicks(game,seat,worker.Id,target);
                Until(game,checked(travel+game.OrderedNorth(worker.Id).Length+2*Duel.Rate),
                    ()=>At(Actor(game,seat,worker.Id),target),$"Scout survey worker did not reach {target}");
            }
            while(true)
            {
                int node=Enumerable.Range(0,ground.DrySites).FirstOrDefault(id=>
                    report.KnownSeam(id) && report.Remaining[id]<0,-1);
                if(node<0) break;
                Require(surveyed.Add(node) && report.Layout.TrySite(node,out _) && !report.Observed(node) &&
                    !game.Apply(seat,new Directive(Maneuver.Gather,worker.Id,node)),
                    $"Seat {seat} could extract from unsurveyed deposit {node}");
                var deposit=report.Layout.Site(node);
                var from=Actor(game,seat,worker.Id);
                int reach=report.SeamSurveyRange(node);
                var stand=Enumerable.Range(0,SlotCount).Select(i=>ground.PickupAt(node,i))
                    .Where(p=>game.OpenForStage(worker.Id,p.X,p.Y) &&
                        Battlefield.Length(p.X-deposit.X,p.Y-deposit.Y)<=reach &&
                        report.Layout.FireLine(p.X,p.Y,deposit.X,deposit.Y) &&
                        Duel.FieldRoute(from.X,from.Y,p.X,p.Y,report.Layout,Hull.Worker)!=null)
                    .OrderBy(p=>Battlefield.Length(p.X-from.X,p.Y-from.Y))
                    .Select(p=>((int X,int Y)?)p).FirstOrDefault() ??
                    throw new InvalidOperationException($"Seat {seat} has no reachable survey stand for deposit {node}");
                Walk(stand);
                game.Step();
                report=ShelterPacket(game,seat);
                Require(report.KnownSeam(node) && report.Observed(node) && report.SurveyTick(node)==report.Tick &&
                    report.Remaining[node]>0 && RidgeStanding.SupplyReason(report,node).Length==0,
                    $"Seat {seat} did not earn a stocked observation at deposit {node}");
            }
            if(surveyed.Count==0) return;
            Walk(home);
            report=ShelterPacket(game,seat);
            Require(surveyed.All(id=>report.KnownSeam(id) && report.Remaining[id]>0),
                $"Seat {seat} lost a lawful survey after returning to the opening");
        }

        // Use one surveyed reach, with the actual coordinates of both
        // shoes. A visible threat can change either landing or the reach.
        private static byte[] ScoutLanding(RidgeMap map,int seat,int opposition)
        {
            int chosen=FieldSlot(map),rival=1-seat;
            var cfg=RiverSettings();
            var d=Scenario.Open(Arena.Ridge,seat==0 ? Side.Custodians : Side.FarShore,
                seat==0 ? Side.FarShore : Side.Custodians,cfg,false,map,freePlacement:true);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Scout crossing readiness");
            SurveyPendingScoutDeposits(d,seat);
            var origin=Own(d,seat,Hull.Base);
            int end=RidgeBridgePermit.EndOf(map,chosen,origin.X,origin.Y);
            int sign=end==0 ? -1 : 1;
            var near=map.BridgeAnchor(chosen,end);
            var far=map.BridgeAnchor(chosen,1-end);
            (int X,int Y) Inland(int distance)=>(near.X+sign*distance,near.Y);
            int rig=d.FleetActor(seat,Hull.Cradle,Inland(13000));
            int hall=d.StageServiceSite(seat,Hull.Hall,Inland(33500));
            d.StageServiceSite(seat,Hull.Depot,Inland(52500));
            d.Step();
            Until(d,cfg.ThinkTicks,()=>cfg.PlanDue(d.Tick),"First plan after the opening survey");
            d.Think(seat);
            var kit=Actor(d,seat,rig).Detail;
            Require(kit.Mode==FieldOp.BridgeKit && kit.Target==hall,$"Seat {seat} skipped the Hall refit");
            Advance(d,cfg.RepairTicks);
            Until(d,cfg.ThinkTicks,()=>cfg.PlanDue(d.Tick),"Next plan after the refit");

            var clear=SeatPacket(d.View(seat));
            bool defended=opposition>0;
            var challenge=defended ? near : far;
            int enemy=opposition==0 ? -1 :
                d.StageCrossingActor(rival,Hull.Patrol,challenge.X,challenge.Y);
            var report=ShelterPacket(d,seat);
            Require(map.PublicMask.IsSubsetOf(report.Layout.OpenMask) && !report.Layout.Open(chosen) &&
                report.Units.Any(u=>u.Id==enemy)==defended && clear.SequenceEqual(SeatPacket(report))!=defended,
                $"Seat {seat} incorrect landing report, defended {defended}");
            d.Think(seat);
            var ordered=ShelterPacket(d,seat);
            int span=Enumerable.Range(map.PublicCount,map.FieldCount)
                .Single(i=>ordered.Passages[i].Builder==rig);
            var job=ordered.Passages[span];
            var rigOrder=Actor(d,seat,rig);
            int y=job.Y,farY=job.FarY;
            long Threat(int side,int at)
            {
                long dx=map.BridgeAnchor(span,side).X-challenge.X,dy=at-challenge.Y;
                return dx*dx+dy*dy;
            }
            long reach=cfg.Reach(Hull.Patrol);
            bool changed=span!=chosen || y!=map.SpanNearY(chosen) || farY!=map.SpanFarY(chosen);
            Require(rigOrder.Detail.Fitted && rigOrder.State==Work.Engineer &&
                rigOrder.PaidAlloy==cfg.BridgePrice(report.Own,true) && changed==defended &&
                (!defended || Math.Min(Threat(0,y),Threat(1,farY))>reach*reach) &&
                RidgeBridgePermit.Allows(report,RidgeBridgePermit.Place(map,rig,span,y,farY)),
                $"Seat {seat} tick {d.Tick} span {span} anchors {y}/{farY}, defended {defended}, {rigOrder.State}, paid {rigOrder.PaidAlloy}");
            if(opposition==0) return SeatPacket(ordered);

            // The far patrol is invisible at dispatch but physically contests
            // the handoff. Move it away only after observing the live pause.
            int limit=d.Tick+30*Duel.Rate;
            int pausedAt=0;
            while(d.Tick<limit && d.Winner<0)
            {
                d.Step();
                d.Think(seat);
                var v=d.View(seat);
                if(v.Layout.Open(span)) break;
                var actor=v.Units.Single(u=>u.Id==rig);
                Require(actor.State==Work.Engineer && v.Passages[span].Builder==rig && v.Passages[span].Y==y && v.Passages[span].FarY==farY,
                    $"Seat {seat} tick {d.Tick} interrupted the accepted crossing at {y}");
                if(actor.Standby!=Standby.Unsafe || pausedAt>0) continue;
                Require(!defended && actor.PaidAlloy==rigOrder.PaidAlloy &&
                    v.Passages[span].Left==job.Total && v.Units.All(u=>u.Id!=enemy),
                    $"Seat {seat} tick {d.Tick} invalid disputed landing");
                pausedAt=d.Tick;
                d.StageReach(enemy,RemoteStand(d,rival));
            }
            var open=ShelterPacket(d,seat);
            Require((pausedAt==0)==defended && open.Layout.Open(span) && open.Layout.SpanNearY(span)==y && open.Layout.SpanFarY(span)==farY,
                $"Seat {seat} tick {d.Tick} deck {y}, {open.Passages[span].Left} work left, rig {Actor(d,seat,rig).State}");
            Console.WriteLine($"Scout seat {seat}, defended {defended}, site {y}, order {report.Tick}, " +
                $"pause {pausedAt}, open {open.Tick}");
            if(!defended) UseScoutShortcut(d,seat,rig,enemy,span,end);
            return SeatPacket(ordered);
        }

        private static (int X,int Y) RemoteStand(Duel game,int seat)
        {
            var home=new RidgeSite(Own(game,seat,Hull.Base));
            return Enumerable.Range(0,BerthCount).Select(home.Muster)
                .First(p=>game.OpenProjectStand(Hull.Patrol,p.X,p.Y));
        }

        private static void UseScoutShortcut(Duel d,int seat,int rig,int enemy,int span,int end)
        {
            int sign=end==0 ? -1 : 1,rival=1-seat;
            var cfg=d.Config;
            var map=d.View(seat).Layout;
            var origin=map.BridgeAnchor(span,end);
            var exit=map.BridgeAnchor(span,1-end);
            (int X,int Y) Approach(int distance,int dy=0)=>(origin.X+sign*distance,origin.Y+dy);
            (int X,int Y) Beyond(int distance,int dy=0)=>(exit.X-sign*distance,exit.Y+dy);
            // Clear the rig and stage one survey between decisions. The second
            // scout was recruited by the AI. Both reports must survive the
            // withdrawal as remembered geometry without live enemy contacts.
            d.StageReach(rig,Approach(13000));
            int recruited=Own(d,seat,Hull.Scout).Id;
            int eye=d.FleetActor(seat,Hull.Scout,Beyond(5500));
            int near=d.StageServiceSite(rival,Hull.Depot,Beyond(21500,10000));
            int far=d.StageServiceSite(rival,Hull.Depot,Beyond(21500,-10000));
            bool Depot(int id)=>id==near || id==far;
            d.Step();
            Require(ShelterPacket(d,seat).Units.Count(u=>Depot(u.Id))==2,"Missing live depot reports");
            d.StageReach(eye,Approach(1500,2000));
            Until(d,cfg.ThinkTicks,()=>cfg.PlanDue(d.Tick),"Next plan after withdrawal");
            var stale=ShelterPacket(d,seat);
            Require(stale.Layout.Structures.Count(s=>Depot(s.Id))==2 && stale.Units.All(u=>!Depot(u.Id)),
                $"Seat {seat} missing or live stale reports");
            d.Think(seat);
            var a=Actor(d,seat,recruited);
            var b=Actor(d,seat,eye);
            bool AtReport(Contact scout,int id)
            {
                var lot=stale.Layout.Structures.Single(s=>s.Id==id);
                return scout.State==Work.Move && sign*(scout.TargetX-map.SpanX(span))<0 &&
                    Math.Abs(scout.TargetY-lot.Y)<=lot.HalfY &&
                    map.FireLine(scout.TargetX,scout.TargetY,lot.X,lot.Y);
            }
            Require((a.TargetX,a.TargetY)!=(b.TargetX,b.TargetY) &&
                (AtReport(a,near) && AtReport(b,far) || AtReport(a,far) && AtReport(b,near)),
                $"Seat {seat} tick {d.Tick} remembered depot orders {a.TargetX},{a.TargetY} and {b.TargetX},{b.TargetY}");
            int half=map.GapHalf(span),middle=map.SpanX(span);
            bool crossed=false;
            int limit=d.Tick+15*Duel.Rate;
            while(sign*(b.X-middle)>-half && d.Tick<limit && d.Winner<0)
            {
                d.Step();
                d.Think(seat);
                b=Actor(d,seat,eye);
                if(Math.Abs(b.X-middle)<half)
                {
                    Require(map.Deck(span).Contains(b.X,b.Y) && Math.Abs(b.Y-map.SpanYAt(span,b.X))<=map.LaneClearance(span),"Scout used a different crossing");
                    crossed=true;
                }
            }
            Require(crossed && sign*(b.X-middle)<=-half,
                $"Scout {eye} tick {d.Tick} failed to cross surveyed span {span}, {b.State} at {b.X},{b.Y}");

            int arrived=d.Tick;
            // Keep the open deck visible while only its hostile traffic leaves
            // sight. An old sighting must not hold the spotter in service.
            Until(d,cfg.ThinkTicks,()=>cfg.PlanDue(d.Tick),"Next plan after crossing");
            d.StageReach(eye,Approach(1200,13500));
            d.StageReach(enemy,(middle,map.SpanY(span)));
            var live=ShelterPacket(d,seat);
            Require(live.Passages[span].Seen && live.Units.Any(u=>u.Id==enemy),"Missing deck traffic");
            d.Think(seat);
            Require(Actor(d,seat,eye).Detail.Deployed,"No spotter over the occupied crossing");
            d.StageReach(enemy,RemoteStand(d,rival));
            Advance(d,cfg.ThinkTicks);
            var lost=ShelterPacket(d,seat);
            Require(lost.Passages[span].Seen && lost.Layout.Open(span) && lost.Units.All(u=>u.Id!=enemy) &&
                Actor(d,seat,eye).Detail.Deployed,"Expected only the hostile traffic to leave sight");
            d.Think(seat);
            Require(!Actor(d,seat,eye).Detail.Deployed,$"Seat {seat} kept an obsolete spotter at tick {d.Tick}");
            Console.WriteLine($"Scout seat {seat}, stale depots split {stale.Tick}, crossed {arrived}, " +
                $"deployed {live.Tick}, released {lost.Tick}");
        }
    }
}
