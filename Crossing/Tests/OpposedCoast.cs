#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        public static void OpposedCoast()
        {
            foreach(int seat in new[]{0,1})
            {
                var map=RidgeMap.Generate(615,seat==1).WithFrontier(true,true).WithCoast();
                var cfg=Preset((GridField("startAlloy"),1200),(GridField("weatherTicks"),0));
                Exchange(map,cfg,seat);
                ChannelChoice(map,cfg,seat);
                PortRecovery(map,cfg,seat);
                CoverCargo(map,cfg,seat);
                foreach(var obstacle in new[]{Hull.Ferry,Hull.Worker,Hull.Heavy})
                    ContestedLanding(map,cfg,seat,obstacle);
            }
        }

        private static ShoreSite CoastPoint(RidgeMap map,int seat,int radius)
        {
            int x=OriginX+(seat==0 ? -radius : radius);
            foreach(var edge in map.Coast!.Shores)
                if(edge.Region==seat && edge.DY==-1 && x>=edge.X && x<=edge.X+edge.Length)
                    return edge.At(x-edge.X);
            throw new InvalidOperationException($"No coast at {x} on {map.Code}");
        }

        private static int TestPier(Duel d,int seat,ShoreSite p,int hp=0)
        {
            var map=d.View(seat).Layout;
            Require(RidgeSiting.FitsDock(map,RidgeSiting.Site(map,0,seat,Hull.Dock,p.X,p.Y)),
                $"Illegal test dock at {p.X}/{p.Y}");
            return d.FleetActor(seat,Hull.Dock,(p.X,p.Y),hp);
        }

        // Stage only two builders and a shore battery. Both crews build a
        // dock and pay for a cutter. No hull is moved or damaged by a fixture.
        private static void Exchange(RidgeMap map,RidgeConfig cfg,int seat)
        {
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,map,worldScale:false);
            int rival=1-seat;
            var slip=new[]{CoastPoint(map,0,40123),CoastPoint(map,1,40123)};
            var shore=CoastPoint(map,rival,12200);
            var batteries=shore.Landing;
            int gun=d.FleetActor(rival,Hull.Heavy,batteries);
            int[] crew=new int[2],cutters=new int[2];
            for(int n=0;n<2;n++)
            {
                crew[n]=Own(d,n,Hull.Worker).Id;
                d.StageReach(crew[n],slip[n].Service);
            }
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Cutter readiness");
            Order(d,rival,Maneuver.Stance,gun,(int)FirePolicy.Hold);
            for(int n=0;n<2;n++)
                Order(d,n,Maneuver.PlaceDock,crew[n],slip[n].X,slip[n].Y);
            Advance(d,cfg.Duration(Hull.Dock)+1);
            for(int n=0;n<2;n++)
            {
                var pier=Own(d,n,Hull.Dock);
                Require(pier.BuildTicks==0 && At(pier,(slip[n].X,slip[n].Y)),"Missing paid pier");
                Order(d,n,Maneuver.Train,pier.Id,(int)Hull.Cutter);
            }
            Advance(d,cfg.Duration(Hull.Cutter)+cfg.DeployTicks);
            int cash=cfg.StartAlloy-cfg.Price(Hull.Dock)-cfg.Price(Hull.Cutter);
            for(int n=0;n<2;n++)
            {
                var ship=Own(d,n,Hull.Cutter);
                Require(At(ship,slip[n].Berth) && d.View(n).Stock==cash,"Missing paid launch");
                cutters[n]=ship.Id;
                March(d,n,ship.Id,(OriginX,map.Coast!.BaseY-50000));
            }
            int first=cutters[seat],second=cutters[rival];
            Require(!d.Apply(seat,new Directive(Maneuver.Attack,first,second)),"Hidden ship authorized");
            Until(d,45*Duel.Rate,()=>
            {
                var s=d.CrewStepSample(first,second);
                long dx=s.X-s.GX,dy=s.Y-s.GY;
                Require(s.Free && Math.Sqrt(dx*dx+dy*dy)>=RidgeFleet.Separation-2,"Overlapping naval engagement");
                return d.View(seat).Events.Any(e=>e.Source==second && e.Target==first && e.Damage>0);
            },"Cutter return fire");
            var hit=Actor(d,seat,first);
            var enemy=Actor(d,rival,second);
            var shot=d.View(seat).Events.Single(e=>e.Tick==d.Tick && e.Source==second && e.Target==first);
            long sx=shot.X-shot.TX,sy=shot.Y-shot.TY;
            Require(At(enemy,(shot.X,shot.Y)) && At(hit,(shot.TX,shot.TY)) &&
                sx*sx+sy*sy<=(long)enemy.Reach*enemy.Reach && map.FireLine(shot.X,shot.Y,shot.TX,shot.TY) &&
                hit.Maximum-hit.Health==shot.Damage && d.View(seat).Events.Any(e=>e.Source==first &&
                e.Target==second && e.Damage>0) && !d.Apply(seat,new Directive(Maneuver.Repair,crew[seat],first)),
                "Illegal cutter volley or offshore repair");
            int volley=d.Tick;
            for(int n=0;n<2;n++)
            {
                Order(d,n,Maneuver.Stance,cutters[n],(int)FirePolicy.Hold);
                March(d,n,cutters[n],slip[n].Berth);
            }
            Until(d,45*Duel.Rate,()=>
            {
                var docked=Actor(d,seat,first);
                return At(docked,slip[seat].Berth) && docked.State==Work.Idle;
            },"Cutter failed to return");
            Require(d.View(seat).Units.All(c=>c.Id!=second) && !d.Apply(seat,new Directive(Maneuver.Attack,first,second)),
                "Ship still targetable in fog");
            Order(d,seat,Maneuver.Repair,crew[seat],first);
            Until(d,cfg.RepairTicks+3,()=>Actor(d,seat,first).Health>hit.Health,"Paid ship repair");
            Order(d,seat,Maneuver.Stop,crew[seat]);
            Require(d.View(seat).Stock==cash-cfg.RepairCost,"Wrong dock service charge");
            March(d,seat,first,shore.LandingBerth);
            Until(d,60*Duel.Rate,()=>At(Actor(d,seat,first),shore.LandingBerth),"Cutter off enemy coast");
            var defender=Actor(d,rival,gun);
            Order(d,rival,Maneuver.Attack,gun,first);
            d.Step();
            Require(d.View(rival).Events.Any(e=>e.Tick==d.Tick && e.Source==gun && e.Target==first && e.Damage>0) &&
                Actor(d,rival,gun).Rounds==defender.Rounds-1,"Shore gun did not answer");
            Console.WriteLine($"PASS naval exchange bank={seat} paid cutters {first}/{second} volley={volley} " +
                $"fog, paid return service and shore hit at {d.Tick}");
        }

        private static void ChannelChoice(RidgeMap map,RidgeConfig cfg,int seat)
        {
            // The same first dock and skimmer are visible to both planners.
            // Only the outbound spotter can see a vessel plugging the channel.
            foreach(bool sight in new[]{false,true})
            foreach(bool spare in new[]{false,true})
            {
                var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,map,worldScale:false);
                var a=CoastPoint(map,seat,40123);
                var b=CoastPoint(map,seat,150000);
                int first=TestPier(d,seat,a);
                int second=spare ? TestPier(d,seat,b) : 0;
                d.StageEstuary(seat,Hull.Skimmer,a.At(sight ? 53000 : 78000));
                int rival=d.StageEstuary(1-seat,Hull.Ferry,a.Exit);
                Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Channel choice readiness");
                d.Step();
                var v=d.View(seat);
                Require(v.Units.Any(c=>c.Id==rival)==sight,"Wrong blockade knowledge");
                d.Think(seat);
                var ours=d.View(seat).Units.Where(c=>c.Seat==seat).ToArray();
                bool rebuilding=sight && !spare;
                Require(ours.Count(c=>c.Placement && c.PlannedKind==Hull.Dock && c.PaidAlloy==cfg.Price(Hull.Dock))
                    ==(rebuilding ? 1 : 0),"Unexpected dock fallback");
                if(rebuilding)
                {
                    Require(ours.All(c=>c.Kind!=Hull.Dock || c.Jobs.Length==0),"New order in denied channel");
                    continue;
                }
                var job=ours.Single(c=>c.Kind==Hull.Dock && c.Jobs.Length>0);
                Require(job.Jobs.Single().Kind==Hull.Cutter && job.Id==(sight ? second : first),
                    $"AI chose dock {job.Id} while opposing ferry visible={sight}");
            }
            Console.WriteLine($"PASS shipping bank={seat} choose free slip on sight, keep hidden control");
        }

        // Start with one damaged pier, a collector over real geology and
        // an enemy cutter broadside. The opponent owns all economic orders
        // on this bank from the first tick until the same load is banked.
        private static void PortRecovery(RidgeMap map,RidgeConfig cfg,int seat)
        {
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,map,worldScale:false);
            var a=CoastPoint(map,seat,40123);
            var b=CoastPoint(map,seat,150000);
            var shoal=map.Coast!.Shoals[2+seat];
            d.StageReach(Own(d,seat,Hull.Worker).Id,b.Service);
            int pier=TestPier(d,seat,a,1);
            int boat=d.StageEstuary(seat,Hull.Skimmer,shoal);
            int cutter=d.StageEstuary(1-seat,Hull.Cutter,a.At(RidgeCoast.BerthDistance,seat==0 ? 22000 : -22000));
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Port recovery readiness");
            Order(d,1-seat,Maneuver.Stance,cutter,(int)FirePolicy.Hold);
            d.Step();
            d.Think(seat);
            var claim=Actor(d,seat,boat);
            Require(claim.State==Work.Gather && map.WetNode(claim.NodeId),"Skimmer idle before dock loss");
            for(int i=0;i<=cfg.SkimmerTicks && Actor(d,seat,boat).Cargo==0;i++)
            {
                d.Step();
                d.Think(seat);
            }
            var inbound=Actor(d,seat,boat);
            Require(inbound.Cargo==cfg.SkimmerLoad && (inbound.TargetX,inbound.TargetY)==a.Berth && inbound.Crew.Credits==0,
                "Load did not set out for original dock");
            Order(d,1-seat,Maneuver.Attack,cutter,pier);
            d.Step();
            Require(d.View(1-seat).Events.Any(e=>e.Source==cutter && e.Target==pier && e.Lethal) &&
                d.View(seat).Units.All(c=>c.Id!=pier) && Actor(d,seat,boat).Standby==Standby.NoReceiver,
                "Did not lose the only working pier while loaded");
            int loss=d.Tick,paid=0,ready=0;
            ShoreSite slip=default;
            while(d.Winner<0 && d.Tick-loss<300*Duel.Rate)
            {
                if((d.Tick-1)%cfg.ThinkTicks==0)
                {
                    d.Think(seat);
                    var v=d.View(seat);
                    if(paid==0)
                    {
                        var plan=v.Units.SingleOrDefault(u=>u.Seat==seat && u.Placement && u.PlannedKind==Hull.Dock);
                        if(plan!=null)
                        {
                            Require(plan.PaidAlloy==cfg.Price(Hull.Dock) &&
                                map.Coast.TryDock(plan.PlannedX,plan.PlannedY,out slip) && slip.Region==seat &&
                                (slip.X,slip.Y)!=(a.X,a.Y),"Bad replacement quote");
                            paid=d.Tick;
                        }
                    }
                    if(ready==0 && v.Units.Any(c=>c.Seat==seat && c.Kind==Hull.Dock &&
                        c.BuildTicks==0 && At(c,(slip.X,slip.Y)))) ready=d.Tick;
                }
                d.Step();
                var now=Actor(d,seat,boat);
                Require(now.Crew.Lineage==claim.Crew.Lineage,"Replaced the original skimmer");
                if(now.Cargo==cfg.SkimmerLoad && now.Crew.Credits==0) continue;
                Require(ready>paid && paid>loss && At(now,slip.Berth) && now.Cargo==0 && now.Crew.Credits==1,
                    "Missing or duplicate recovery receipt at the commissioned replacement");
                Console.WriteLine($"PASS port recovery bank={seat} lost={loss} paid={paid} online={ready} " +
                    $"boat={boat} delivered={d.Tick}");
                return;
            }
            throw new InvalidOperationException($"Recovery stalled on bank {seat}, lost={loss}, paid={paid}, ready={ready}");
        }

        private static void CoverCargo(RidgeMap map,RidgeConfig cfg,int seat)
        {
            // A closer idle enemy should not distract the escort from an
            // actual shot on the full workboat. Stage only the opening hulls.
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,map,worldScale:false);
            var p=CoastPoint(map,seat,150000);
            var shoal=map.Coast!.Shoals[2+seat];
            int rival=1-seat,sign=seat==0 ? 1 : -1;
            int node=Enumerable.Range(map.DrySites,map.SiteTotal-map.DrySites)
                .Single(n=>(map.Site(n).X,map.Site(n).Y)==shoal);
            TestPier(d,seat,p);
            int boat=d.StageEstuary(seat,Hull.Skimmer,shoal);
            int guard=d.StageEstuary(seat,Hull.Cutter,(shoal.X+47000*sign,shoal.Y));
            int gun=d.StageEstuary(rival,Hull.Cutter,(shoal.X+22000*sign,shoal.Y));
            int decoy=d.StageEstuary(rival,Hull.Cutter,(shoal.X+67000*sign,shoal.Y));
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Convoy readiness");
            Order(d,rival,Maneuver.Stance,gun,(int)FirePolicy.Hold);
            Order(d,rival,Maneuver.Stance,decoy,(int)FirePolicy.Hold);
            Order(d,seat,Maneuver.Stance,guard,(int)FirePolicy.Hold);
            Order(d,seat,Maneuver.Gather,boat,node);
            Advance(d,cfg.SkimmerTicks);
            var inbound=Actor(d,seat,boat);
            Require(inbound.Cargo==cfg.SkimmerLoad && inbound.State==Work.Return,"Unloaded convoy");
            Order(d,rival,Maneuver.Attack,gun,boat);
            d.Step();
            var hit=d.View(seat);
            Require(hit.Events.Any(e=>e.Tick==hit.Tick && e.Source==gun && e.Target==boat && e.Damage>0) &&
                hit.Units.Any(c=>c.Id==decoy),"Missing attacker or decoy");
            d.Think(seat);
            Require(Actor(d,seat,guard).AttackId==gun,"Distracted from a loaded skimmer under fire");
            Until(d,4*Duel.Rate,()=>d.View(seat).Events.Any(e=>e.Source==guard && e.Target==gun && e.Damage>0),
                "Cutter failed to close and fire on the attacker");
            var shot=d.Tick;
            // The attacker disengages. The original cargo must reach the
            // working dock without escort orders replacing the return trip.
            Order(d,rival,Maneuver.Stop,gun);
            Order(d,rival,Maneuver.Stance,gun,(int)FirePolicy.Hold);
            Until(d,60*Duel.Rate,()=>At(Actor(d,seat,boat),p.Berth),"Escorted load never reached the pier");
            var paid=Actor(d,seat,boat);
            Require(paid.Crew.Lineage==inbound.Crew.Lineage && paid.Crew.Credits==1 && paid.Cargo==0,
                "Missing convoy receipt");
            Console.WriteLine($"PASS convoy bank={seat} loaded skimmer={boat} defended={shot} delivered={d.Tick}");
        }

        private static void ContestedLanding(RidgeMap map,RidgeConfig cfg,int seat,Hull obstacle)
        {
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,map,worldScale:false);
            var home=CoastPoint(map,seat,31500);
            var denied=CoastPoint(map,1-seat,31000);
            int ship=d.StageEstuary(seat,Hull.Ferry,home.LandingBerth);
            int patrol=Own(d,seat,Hull.Patrol).Id;
            d.StageReach(patrol,home.Landing);
            int rival=obstacle==Hull.Ferry ? d.StageEstuary(1-seat,obstacle,denied.LandingBerth) :
                d.FleetActor(1-seat,obstacle,obstacle==Hull.Worker ? denied.Landing : denied.At(-3500));
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Contested shore readiness");
            Require(d.View(seat).Units.All(c=>c.Id!=rival),"Premature intelligence");
            var id=Actor(d,seat,patrol).Crew.Lineage;
            Order(d,seat,Maneuver.Shelter,patrol,ship);
            Advance(d,2);
            Order(d,seat,Maneuver.Land,ship,denied.X,denied.Y);
            int redirected=0;
            // Hand the journey to the ordinary opponent before sight. The
            // enemy stays in place. A new shore must be chosen on discovery.
            while(d.Tick<100*Duel.Rate && d.View(seat).Residents.Any(r=>r.Id==patrol))
            {
                if((d.Tick-1)%cfg.ThinkTicks==0)
                {
                    var before=d.View(seat);
                    d.Think(seat);
                    var boat=Actor(d,seat,ship);
                    if((boat.TargetX,boat.TargetY)!=denied.LandingBerth && redirected==0)
                    {
                        Require(before.Units.Any(c=>c.Id==rival) && boat.State==Work.Land &&
                            RidgeFleet.TryRamp(before.Layout,boat.TargetX,boat.TargetY,out var other) &&
                            other.Region==1-seat,"Blind diversion or invalid alternate shore");
                        redirected=d.Tick;
                    }
                }
                d.Step();
            }
            var end=d.View(seat);
            var landed=end.Units.SingleOrDefault(c=>c.Id==patrol);
            Require(redirected>0 && end.Evacuated==1 && landed!=null && landed.Crew.Lineage==id &&
                !At(landed,denied.Landing) && (landed.X<OriginX)!=(seat==0) && end.LostCrew==0,
                $"Occupied sea approach stranded crew {patrol} on bank {seat}");
            Console.WriteLine($"PASS denied berth bank={seat} obstacle={obstacle} redirected={redirected}, landed crew={id} at {d.Tick}");
        }
    }
}
