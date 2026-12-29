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
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                SplitScoutOrders(seat);
                var empty=ScoutLanding(seat,0);
                var hidden=ScoutLanding(seat,-14000);
                Require(empty.SequenceEqual(hidden),$"Bank {seat} changed orders for an unseen patrol");
                ScoutLanding(seat,14000);
            }
            Console.WriteLine("PASS both banks: stale pads and remembered depots split, " +
                "AI bridge refit, opposed siting, crossing and spotter release under fog");
        }

        // Stage observers while the bot builds its own memory. Survey two
        // sites per planning interval. Both scouts end near the river
        // and prefer the same post unless they reserve different sites.
        private static void SplitScoutOrders(int seat)
        {
            int other=1-seat, sign=2*seat-1;
            var cfg=Preset((GridField("fog"),1),(GridField("thinkTicks"),15),(GridField("startAlloy"),0));
            var d=Match(cfg);
            var map=d.View(seat).Layout;
            int first=d.SpanFixture(seat,Hull.Scout,0,sign*14000);
            int second=d.SpanFixture(seat,Hull.Scout,0,sign*17000);
            d.Step();
            int oldest=Alternative(other), post=HomePost(oldest);
            int[] last=new int[map.ActivePads];
            void Survey(int a,int b,int offset=-9000)
            {
                var p=map.Pad(a);
                var q=map.Pad(b);
                d.StageReach(first,(p.X+sign*offset,p.Y));
                d.StageReach(second,(q.X+sign*9000,q.Y));
                var v=ShelterPacket(d,seat);
                for(int id=0;id<map.ActivePads;id++)
                {
                    var pad=map.Pad(id);
                    if(Owner(id)==other && RidgeVision.Current(v,pad.X,pad.Y)) last[id]=v.Tick;
                }
                d.Think(seat);
                Advance(d,cfg.ThinkTicks);
            }
            Survey(oldest,post);
            for(int slot=2;slot<map.SurveyBasins;slot++)
            {
                int home=Candidate(other,slot);
                Survey(home,HomePost(home));
            }
            int homePad=Candidate(other,0);
            Survey(homePad,HomePost(homePad));
            Survey(Yard(other),Yard(other)+1);
            Survey(homePad+1,homePad+2,9000);
            d.StageReach(first,(OriginX+sign*14000,map.MainY));
            d.StageReach(second,(OriginX+sign*17000,map.MainY));
            var current=ShelterPacket(d,seat);
            var target=map.Pad(oldest);
            var tower=map.Pad(post);
            Require(last[oldest]==1 && last[post]==1 && !RidgeVision.Current(current,tower.X,tower.Y) &&
                !RidgeVision.Current(current,target.X,target.Y) && Enumerable.Range(0,map.ActivePads).All(id=>
                    Owner(id)==seat || id==oldest || id==post || last[id]>1),
                $"Bank {seat} did not have two equally stale sites");
            d.Think(seat);
            var a=Actor(d,seat,first);
            var b=Actor(d,seat,second);
            bool Checks(Contact u,(int X,int Y) site)=>u.State==Work.Move && u.TargetY==site.Y &&
                Math.Abs(u.TargetX-site.X)<=cfg.Sight(Hull.Scout) &&
                map.FireLine(u.TargetX,u.TargetY,site.X,site.Y);
            Require(Checks(a,tower) && Checks(b,target),
                $"Bank {seat} tick {d.Tick} failed to split stale post and basin orders " +
                $"{a.State} {a.TargetX},{a.TargetY} and {b.State} {b.TargetX},{b.TargetY}");
        }

        // Same funded depot, Hall and unfitted Cradle. Both original crossings
        // are open. Only a reported enemy covering a landing should divert it.
        private static byte[] ScoutLanding(int seat,int patrolOffset)
        {
            const int span=2;
            int sign=2*seat-1, rival=1-seat;
            var map=RidgeMap.Generate(68231,false);
            var cfg=RiverSettings();
            var d=Scenario.Open(Arena.Ridge,seat==0 ? Side.Custodians : Side.FarShore,
                seat==0 ? Side.FarShore : Side.Custodians,cfg,false,map,freePlacement:true);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Scout crossing readiness");
            (int X,int Y) BankPoint(int x,int dy=0)=>(OriginX+sign*x,HighField+dy);
            int rig=d.FleetActor(seat,Hull.Cradle,BankPoint(25750));
            int hall=d.StageServiceSite(seat,Hull.Hall,BankPoint(46000));
            d.StageServiceSite(seat,Hull.Depot,BankPoint(65000));
            d.Step();
            d.Think(seat);
            var kit=Actor(d,seat,rig).Detail;
            Require(kit.Mode==FieldOp.BridgeKit && kit.Target==hall,$"Bank {seat} skipped the Hall refit");
            Advance(d,cfg.RepairTicks);
            Until(d,cfg.ThinkTicks,()=>cfg.PlanDue(d.Tick),"Next plan after the refit");

            var clear=SeatPacket(d.View(seat));
            bool defended=patrolOffset>0;
            int enemy=patrolOffset==0 ? -1 :
                d.SpanFixture(rival,Hull.Patrol,span,sign*patrolOffset,HighField-map.SpanY(span));
            var report=ShelterPacket(d,seat);
            Require(report.Layout.Open(0) && report.Layout.Open(1) && !report.Layout.Open(span) &&
                report.Units.Any(u=>u.Id==enemy)==defended && clear.SequenceEqual(SeatPacket(report))!=defended,
                $"Bank {seat} incorrect landing report, defended {defended}");
            d.Think(seat);
            var ordered=ShelterPacket(d,seat);
            var job=ordered.Passages[span];
            var rigOrder=Actor(d,seat,rig);
            int y=job.Y;
            Require(rigOrder.Detail.Fitted && rigOrder.State==Work.Engineer && job.Builder==rig &&
                rigOrder.PaidAlloy==cfg.BridgePrice(report.Own,true) && (y!=HighField)==defended &&
                (!defended || Math.Abs(y-HighField)>cfg.Reach(Hull.Patrol)) &&
                RidgeBridgePermit.Allows(report,new Directive(Maneuver.SiteBridge,rig,span,y)),
                $"Bank {seat} tick {d.Tick} landing {y}, defended {defended}, {rigOrder.State}, paid {rigOrder.PaidAlloy}");
            if(patrolOffset==0) return SeatPacket(ordered);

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
                Require(actor.State==Work.Engineer && v.Passages[span].Builder==rig && v.Passages[span].Y==y,
                    $"Bank {seat} tick {d.Tick} interrupted the accepted crossing at {y}");
                if(actor.Standby!=Standby.Unsafe || pausedAt>0) continue;
                Require(!defended && actor.PaidAlloy==rigOrder.PaidAlloy &&
                    v.Passages[span].Left==job.Total && v.Units.All(u=>u.Id!=enemy),
                    $"Bank {seat} tick {d.Tick} invalid disputed landing");
                pausedAt=d.Tick;
                d.StageReach(enemy,BankPoint(-75000));
            }
            var open=ShelterPacket(d,seat);
            Require((pausedAt==0)==defended && open.Layout.Open(span) && open.Layout.SpanY(span)==y,
                $"Bank {seat} tick {d.Tick} deck {y}, {open.Passages[span].Left} work left, rig {Actor(d,seat,rig).State}");
            Console.WriteLine($"Scout bank {seat}, defended {defended}, site {y}, order {report.Tick}, " +
                $"pause {pausedAt}, open {open.Tick}");
            if(!defended) UseScoutShortcut(d,seat,rig,enemy,span,y);
            return SeatPacket(ordered);
        }

        private static void UseScoutShortcut(Duel d,int seat,int rig,int enemy,int span,int y)
        {
            int sign=2*seat-1, rival=1-seat;
            var cfg=d.Config;
            (int X,int Y) BankPoint(int x,int dy=0)=>(OriginX+sign*x,y+dy);
            // Clear the rig and stage one survey between decisions. The second
            // scout was recruited by the AI. Both reports must survive the
            // withdrawal as remembered geometry without live enemy contacts.
            d.StageReach(rig,BankPoint(25750));
            int recruited=Own(d,seat,Hull.Scout).Id;
            int eye=d.FleetActor(seat,Hull.Scout,BankPoint(-18000));
            int near=d.StageServiceSite(rival,Hull.Depot,BankPoint(-34000,10000));
            int far=d.StageServiceSite(rival,Hull.Depot,BankPoint(-34000,-10000));
            bool Depot(int id)=>id==near || id==far;
            d.Step();
            Require(ShelterPacket(d,seat).Units.Count(u=>Depot(u.Id))==2,"Missing live depot reports");
            d.StageReach(eye,BankPoint(12000,2000));
            Until(d,cfg.ThinkTicks,()=>cfg.PlanDue(d.Tick),"Next plan after withdrawal");
            var stale=ShelterPacket(d,seat);
            Require(stale.Layout.Structures.Count(s=>Depot(s.Id))==2 && stale.Units.All(u=>!Depot(u.Id)),
                $"Bank {seat} missing or live stale reports");
            d.Think(seat);
            var a=Actor(d,seat,recruited);
            var b=Actor(d,seat,eye);
            Require(a.State==Work.Move && b.State==Work.Move && a.TargetY==y+10000 && b.TargetY==y-10000 &&
                sign*(a.TargetX-OriginX)<0 && sign*(b.TargetX-OriginX)<0,
                $"Bank {seat} tick {d.Tick} remembered depot orders {a.TargetX},{a.TargetY} and {b.TargetX},{b.TargetY}");
            int half=RidgeMap.GapHalf(span);
            bool crossed=false;
            int limit=d.Tick+15*Duel.Rate;
            while(sign*(b.X-OriginX)>-half && d.Tick<limit && d.Winner<0)
            {
                d.Step();
                d.Think(seat);
                b=Actor(d,seat,eye);
                if(Math.Abs(b.X-OriginX)<half)
                {
                    Require(Math.Abs(b.Y-y)<=stale.Layout.LaneClearance(span),"Scout used a different crossing");
                    crossed=true;
                }
            }
            Require(crossed && sign*(b.X-OriginX)<=-half,
                $"Scout {eye} tick {d.Tick} failed to cross at {y}, {b.State} at {b.X},{b.Y}");

            int arrived=d.Tick;
            // Keep the open deck visible while only its hostile traffic leaves
            // sight. An old sighting must not hold the spotter in service.
            Until(d,cfg.ThinkTicks,()=>cfg.PlanDue(d.Tick),"Next plan after crossing");
            d.StageReach(eye,BankPoint(11000,13500));
            d.StageReach(enemy,(OriginX,y));
            var live=ShelterPacket(d,seat);
            Require(live.Passages[span].Seen && live.Units.Any(u=>u.Id==enemy),"Missing deck traffic");
            d.Think(seat);
            Require(Actor(d,seat,eye).Detail.Deployed,"No spotter over the occupied crossing");
            d.StageReach(enemy,BankPoint(-75000));
            Advance(d,cfg.ThinkTicks);
            var lost=ShelterPacket(d,seat);
            Require(lost.Passages[span].Seen && lost.Layout.Open(span) && lost.Units.All(u=>u.Id!=enemy) &&
                Actor(d,seat,eye).Detail.Deployed,"Expected only the hostile traffic to leave sight");
            d.Think(seat);
            Require(!Actor(d,seat,eye).Detail.Deployed,$"Bank {seat} kept an obsolete spotter at tick {d.Tick}");
            Console.WriteLine($"Scout bank {seat}, stale depots split {stale.Tick}, crossed {arrived}, " +
                $"deployed {live.Tick}, released {lost.Tick}");
        }
    }
}
