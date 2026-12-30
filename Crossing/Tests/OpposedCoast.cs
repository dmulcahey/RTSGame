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
                var map=RidgeMap.Generate(615,seat==1);
                var cfg=Preset((GridField("startAlloy"),1200),(GridField("weatherTicks"),0));
                if(seat==1) SharedBerth(map);
                Exchange(map,cfg,seat);
                ChannelChoice(map,cfg,seat);
                PortRecovery(map,cfg,seat);
                CoverCargo(map,cfg,seat);
                foreach(var obstacle in new[]{Hull.Ferry,Hull.Worker,Hull.Heavy})
                    ContestedLanding(map,cfg,seat,obstacle);
            }
        }

        // Both actors can bid for overlapping footprints. Losing the
        // public crossings cuts one approach, independently of section.
        private static void SharedBerth(RidgeMap map)
        {
            Require(!map.PublicMask.IsEmpty,map.Code+" missing public crossing control");
            for(int draw=0;draw<map.PairedDrawCount;draw++)
            {
                var game=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,survey:map,deployments:draw);
                Scenario.Order(game,0,Ready);
                Scenario.Order(game,1,Ready);
                var views=new[]{game.View(0),game.View(1)};
                var hands=new[]{Own(game,0,Hull.Worker),Own(game,1,Hull.Worker)};
                var closed=views.Select(v=>v.Layout.WithPassages(default)).ToArray();
                bool Reach(int seat,RidgeMap field,(int X,int Y) point)
                {
                    var hand=hands[seat];
                    return Duel.FieldRoute(hand.X,hand.Y,point.X,point.Y,field,hand.Kind)!=null;
                }
                // Survey with each occupied worker as the reference. Try
                // adjacent legal lips rather than relying on identical
                // autonomous bids or prescribing the settlement ordering.
                foreach(var p in views.SelectMany(v=>DockCandidates(v,hands[v.Seat])))
                {
                    if(!DockAvailable(views[0],hands[0].Id,p)) continue;
                    var left=RidgeSiting.Site(views[0].Layout,0,0,Hull.Dock,p.X,p.Y,p.Heading);
                    if(!DockStations(views[0].Layout,p,left).Contains(p.Service)) continue;
                    foreach(var (dx,dy) in new[]{(1,0),(0,1),(-1,0),(0,-1)})
                    {
                        if(!map.Coast.TryDock(p.X+dx,p.Y+dy,out var q,heading:p.Heading) ||
                            p.Region!=q.Region || !DockAvailable(views[1],hands[1].Id,q)) continue;
                        var right=RidgeSiting.Site(views[1].Layout,0,1,Hull.Dock,q.X,q.Y,q.Heading);
                        if(!right.Overlaps(left) || !DockStations(views[1].Layout,q,right).Contains(q.Service) ||
                            !Reach(0,views[0].Layout,p.Service) || !Reach(1,views[1].Layout,q.Service) ||
                            Reach(0,closed[0],p.Service)==Reach(1,closed[1],q.Service)) continue;
                        CheckBerth(game,new[]{p,q},new[]{left,right});
                        return;
                    }
                }
            }
            throw new InvalidOperationException(map.Code+" missing competing occupied approaches with single crossing denial");
        }

        private static void CheckBerth(Duel game,ShoreSite[] piers,RidgeSite[] works)
        {
            var map=game.View(0).Layout;
            Require(piers[0].Region==piers[1].Region && works[0].Overlaps(works[1]),
                map.Code+" missed competing coastal foundations");
            for(int seat=0;seat<game.SeatCount;seat++)
            {
                var chart=game.View(seat).Layout;
                var original=chart.Structures.ToArray();
                var held=chart.WithSites(original.Append(works[1-seat]).ToArray(),chart.Supports);
                var open=held.WithSites(original,chart.Supports);
                var own=open.WithSites(original.Append(works[seat]).ToArray(),open.Supports);
                Require(!held.Fits(works[seat]) && !RidgeFleet.CanLaunch(held,piers[seat],seat) &&
                    open.Fits(works[seat]) && RidgeFleet.CanLaunch(own,piers[seat],seat),
                    $"{map.Code} shared berth denial or reopening failed for seat {seat}");
            }
            Console.WriteLine($"PASS {map.Code} shared shore={piers[0].Region} "+
                $"spacing={CrossingGap((works[0].X,works[0].Y),(works[1].X,works[1].Y))} mm both denials and reopenings");
        }

        private static int CrossingGap((int X,int Y) a,(int X,int Y) b) =>
            (int)Math.Ceiling(Battlefield.Length(a.X-b.X,a.Y-b.Y));

        // Sample the current occupied chart. Keep its quantized pier bearing,
        // its actual service point and a lane wide enough to back out.
        private static System.Collections.Generic.IEnumerable<ShoreSite> Quays(Duel d,int seat)
        {
            var view=d.View(seat);
            var field=view.Layout;
            foreach(var p in DockCandidates(view,Own(d,seat,Hull.Worker)))
            {
                var box=RidgeSiting.Site(field,0,seat,Hull.Dock,p.X,p.Y,p.Heading);
                if(!field.Fits(box) || !DockStations(field,p,box).Contains(p.Service))continue;
                if(RidgeFleet.Clear(field,seat,p.Berth.X,p.Berth.Y,p.Exit.X,p.Exit.Y))yield return p;
            }
        }

        // Landing and shipyard normals differ. Resolve the exact ramp in
        // reverse from the proposed berth before committing a hull.
        private static ShoreSite[] WarRamps(RidgeMap map,int pad)
        {
            var origin=map.Pad(pad);
            return ChartBeaches(map.Coast,origin.X,origin.Y,false)
                .Where(p=>RidgeFleet.TryLanding(map,p.X,p.Y,out var lip) && lip.Landing==p.Landing &&
                    RidgeFleet.TryRamp(map,p.LandingBerth.X,p.LandingBerth.Y,out var back) &&
                    back.Landing==p.Landing && back.Region==p.Region &&
                    RidgeConvoy.Fits(map,Hull.Patrol,p.Landing.X,p.Landing.Y))
                .ToArray();
        }

        private static (ShoreSite[] Piers,(int X,int Y) Meeting,ShoreSite Battery)
            ExchangeSites(Duel d,int rival)
        {
            var map=d.View(rival).Layout;
            var cfg=d.View(rival).Config;
            var firstQuays=Quays(d,0).ToArray();
            var secondQuays=Quays(d,1).ToArray();
            var guns=WarRamps(map,d.View(rival).HomePad).Where(p=>
                RidgeConvoy.Fits(map,Hull.Heavy,p.Landing.X,p.Landing.Y) &&
                CrossingGap(p.Landing,p.LandingBerth)<=cfg.Reach(Hull.Heavy) &&
                map.FireLine(p.Landing.X,p.Landing.Y,p.LandingBerth.X,p.LandingBerth.Y)).ToArray();
            int sight=cfg.Sight(Hull.Cutter);
            // Fight in the same open reach. The two berths start out of
            // sight. No actor or waypoint is planted at a fixed map axis.
            foreach(var a in firstQuays)
            foreach(var b in secondQuays.OrderBy(q=>CrossingGap(q.Exit,a.Exit)))
            {
                var m=(X:(a.Exit.X+b.Exit.X)/2,Y:(a.Exit.Y+b.Exit.Y)/2);
                if(CrossingGap(a.Berth,b.Berth)<=2*sight ||
                    CrossingGap(a.Exit,m)<=map.Marine.Separation ||
                    !RidgeFleet.Clear(map,0,a.Exit.X,a.Exit.Y,m.X,m.Y) ||
                    !RidgeFleet.Clear(map,1,b.Exit.X,b.Exit.Y,m.X,m.Y))continue;
                var ours=rival==1 ? a : b;
                foreach(var gun in guns.OrderBy(g=>CrossingGap(g.LandingBerth,m)))
                {
                    var p=gun.LandingBerth;
                    if(CrossingGap(gun.Landing,ours.Berth)<=2*sight ||
                        RidgeFleet.InApproach(a,p.X,p.Y) || RidgeFleet.InApproach(b,p.X,p.Y) ||
                        CrossingGap(a.Berth,p)<=sight || CrossingGap(b.Berth,p)<=sight ||
                        !RidgeFleet.Clear(map,1-rival,m.X,m.Y,p.X,p.Y))continue;
                    return (new[]{a,b},m,gun);
                }
            }
            throw new InvalidOperationException($"{map.Code} missing contested channel piers={firstQuays.Length}/{secondQuays.Length} batteries={guns.Length}");
        }

        private static int Voyage(Duel game,int seat,int id,(int X,int Y) destination) =>
            checked(OrderedTravelTicks(game,seat,id,destination)+
                Duel.Rate*(1+game.OrderedNorth(id).Length)+game.View(seat).Config.ThinkTicks);

        private static int TestPier(Duel d,int seat,ShoreSite p,int hp=0)
        {
            var map=d.View(seat).Layout;
            Require(RidgeSiting.FitsDock(map,RidgeSiting.Site(map,0,seat,Hull.Dock,p.X,p.Y,p.Heading)),
                $"Illegal test dock at {p.X}/{p.Y}");
            return d.FleetActor(seat,Hull.Dock,(p.X,p.Y),hp);
        }

        // Stage only two builders and a shore battery. Both crews build a
        // dock and pay for a cutter. No hull is moved or damaged by a fixture.
        private static void Exchange(RidgeMap map,RidgeConfig cfg,int seat)
        {
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,map);
            int rival=1-seat;
            var (slip,meeting,shore)=ExchangeSites(d,rival);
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
                Scenario.Order(d,n,new Directive(Maneuver.PlaceDock,crew[n],slip[n].X,slip[n].Y,slip[n].Heading));
            Advance(d,cfg.Duration(Hull.Dock)+1);
            for(int n=0;n<2;n++)
            {
                var pier=Own(d,n,Hull.Dock);
                Require(pier.Heading==slip[n].Heading && pier.BuildTicks==0 && At(pier,(slip[n].X,slip[n].Y)),"Missing paid pier");
                Order(d,n,Maneuver.Train,pier.Id,(int)Hull.Cutter);
            }
            Advance(d,cfg.Duration(Hull.Cutter)+cfg.DeployTicks);
            int cash=cfg.StartAlloy-cfg.Price(Hull.Dock)-cfg.Price(Hull.Cutter);
            for(int n=0;n<2;n++)
            {
                var ship=Own(d,n,Hull.Cutter);
                Require(At(ship,slip[n].Berth) && d.View(n).Stock==cash,"Missing paid launch");
                cutters[n]=ship.Id;
                March(d,n,ship.Id,meeting);
            }
            int first=cutters[seat],second=cutters[rival];
            Require(!d.Apply(seat,new Directive(Maneuver.Attack,first,second)),"Hidden ship authorized");
            int sail=Math.Max(Voyage(d,seat,first,meeting),Voyage(d,rival,second,meeting));
            Until(d,sail+cfg.Period(Hull.Cutter),()=>
            {
                var s=d.CrewStepSample(first,second);
                long dx=s.X-s.GX,dy=s.Y-s.GY;
                Require(s.Free && Math.Sqrt(dx*dx+dy*dy)>=RidgeFleet.Separation-2,"Overlapping naval engagement");
                return d.View(seat).Events.Any(e=>e.Source==second && e.Target==first && e.Damage>0);
            },"Cutter return fire");
            var hit=Actor(d,seat,first);
            var enemy=Actor(d,rival,second);
            var shot=d.View(seat).Events.Single(e=>e.Tick==d.Tick && e.Source==second && e.Target==first);
            // A battle event publishes the shooter's centre and the
            // struck surface. Range and fire line are between hull faces.
            var ray=RidgeTargeting.Line(enemy,hit);
            Require(At(enemy,(shot.X,shot.Y)) && (shot.TX,shot.TY)==(ray.TX,ray.TY) &&
                ray.Square<=(long)enemy.Reach*enemy.Reach && map.FireLine(ray.X,ray.Y,ray.TX,ray.TY) &&
                hit.Maximum-hit.Health==shot.Damage && d.View(seat).Events.Any(e=>e.Source==first &&
                e.Target==second && e.Damage>0) && !d.Apply(seat,new Directive(Maneuver.Repair,crew[seat],first)),
                "Illegal cutter volley or offshore repair");
            int volley=d.Tick;
            for(int n=0;n<2;n++)
            {
                Order(d,n,Maneuver.Stance,cutters[n],(int)FirePolicy.Hold);
                March(d,n,cutters[n],slip[n].Berth);
            }
            Until(d,Voyage(d,seat,first,slip[seat].Berth),()=>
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
            Until(d,Voyage(d,seat,first,shore.LandingBerth),()=>At(Actor(d,seat,first),shore.LandingBerth),"Cutter off enemy coast");
            var defender=Actor(d,rival,gun);
            Order(d,rival,Maneuver.Attack,gun,first);
            d.Step();
            Require(d.View(rival).Events.Any(e=>e.Tick==d.Tick && e.Source==gun && e.Target==first && e.Damage>0) &&
                Actor(d,rival,gun).Rounds==defender.Rounds-1,"Shore gun did not answer");
            Console.WriteLine($"PASS naval exchange seat={seat} paid cutters {first}/{second} volley={volley} " +
                $"fog, paid return service and shore hit at {d.Tick}");
        }

        private static void ChannelChoice(RidgeMap map,RidgeConfig cfg,int seat)
        {
            // The same first dock and skimmer are visible to both planners.
            // Only the outbound spotter can see a vessel plugging the channel.
            foreach(bool sight in new[]{false,true})
            foreach(bool spare in new[]{false,true})
            {
                var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,map);
                var field=d.View(seat).Layout;
                int range=cfg.Sight(Hull.Skimmer);
                (int X,int Y) Station(ShoreSite p,bool close)=>p.At(p.Pier.ExitDistance+
                    (close ? (range+field.Marine.Separation)/2 : 2*range));
                var a=Quays(d,seat).First(p=>RidgeFleet.Clear(field,seat,p.Exit.X,p.Exit.Y,
                    Station(p,false).X,Station(p,false).Y));
                int first=TestPier(d,seat,a);
                // Hold the replacement opportunity and crew constant in all
                // four worlds. A channel test needs a usable alternative,
                // even when the builder would otherwise be across a ridge.
                var backup=Quays(d,seat).First(p=>CrossingGap(p.Exit,a.Exit)>2*range &&
                    CrossingGap(p.Service,a.Exit)>cfg.Sight(Hull.Worker));
                int second=spare ? TestPier(d,seat,backup) : 0;
                d.StageEstuary(seat,Hull.Skimmer,Station(a,sight));
                int rival=d.StageEstuary(1-seat,Hull.Ferry,a.Exit);
                Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Channel choice readiness");
                d.StageReach(Own(d,seat,Hull.Worker).Id,backup.Service);
                d.Step();
                var v=d.View(seat);
                Require(v.Units.Any(c=>c.Id==rival)==sight,"Wrong blockade knowledge");
                d.Think(seat);
                var ours=d.View(seat).Units.Where(c=>c.Seat==seat).ToArray();
                bool rebuilding=sight && !spare;
                Require(ours.Count(c=>c.Placement && c.PlannedKind==Hull.Dock && c.PaidAlloy==cfg.Price(Hull.Dock))
                    ==(rebuilding ? 1 : 0),$"Unexpected dock fallback seat={seat} sight={sight} spare={spare}");
                if(rebuilding)
                {
                    Require(ours.All(c=>c.Kind!=Hull.Dock || c.Jobs.Length==0),"New order in denied channel");
                    continue;
                }
                var job=ours.Single(c=>c.Kind==Hull.Dock && c.Jobs.Length>0);
                Require(job.Jobs.Single().Kind==Hull.Cutter && job.Id==(sight ? second : first),
                    $"AI chose dock {job.Id} while opposing ferry visible={sight}");
            }
            Console.WriteLine($"PASS shipping seat={seat} choose free slip on sight, keep hidden control");
        }

        // Start with one damaged pier, a collector over real geology and
        // an enemy cutter broadside. The opponent owns all economic orders
        // for this player from the first tick until the same load is banked.
        private static void PortRecovery(RidgeMap map,RidgeConfig cfg,int seat)
        {
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,map);
            // Combatants already in weapon range are an in-play fixture.
            // Commit the unmodified opening first, then stage the incident.
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady,"Port recovery readiness");
            var field=d.View(seat).Layout;
            // Only fixture placement uses the host's occupied deposits.
            // The controller receives its usual seat report.
            var deposits=d.CheckpointTerrain;
            // A bar can move around a headland. Check a real active bed
            // and a complete broadside, preserving a second undenied slip.
            var quays=Quays(d,seat).ToArray();
            var pairs=from id in Enumerable.Range(field.DrySites,field.SiteTotal-field.DrySites)
                where field.WetNode(id) && field.Active(cfg,id)
                let bed=(deposits.Site(id).X,deposits.Site(id).Y)
                from port in quays
                let distance=CrossingGap(port.Exit,bed)
                where distance>cfg.Sight(Hull.Cutter) &&
                    RidgeFleet.Clear(field,seat,port.Exit.X,port.Exit.Y,bed.X,bed.Y)
                from sign in new[]{1,-1}
                let gun=port.At(port.Pier.BerthDistance,sign*(port.Pier.DockHalf+field.Marine.StandOff))
                where RidgeFleet.Navigable(field,gun.X,gun.Y) &&
                    field.FireLine(gun.X,gun.Y,port.Berth.X,port.Berth.Y) &&
                    !RidgeFleet.InApproach(port,gun.X,gun.Y)
                orderby distance
                select (id,bed,port,gun);
            var opening=pairs.FirstOrDefault();
            Require(opening.id>=field.DrySites,$"{map.Code} no clear shoal and covered berth on seat {seat}");
            var a=opening.port;
            var shoal=opening.bed;
            int pier=TestPier(d,seat,a,1);
            var b=Quays(d,seat).Where(p=>CrossingGap(p.Exit,opening.gun)>2*cfg.Sight(Hull.Cutter))
                .OrderBy(p=>CrossingGap(p.Exit,shoal)).First();
            d.StageReach(Own(d,seat,Hull.Worker).Id,b.Service);
            int boat=d.StageEstuary(seat,Hull.Skimmer,shoal);
            int cutter=d.StageEstuary(1-seat,Hull.Cutter,opening.gun);
            Order(d,1-seat,Maneuver.Stance,cutter,(int)FirePolicy.Hold);
            d.Step();
            d.Think(seat);
            var claim=Actor(d,seat,boat);
            Require(claim.State==Work.Gather && claim.NodeId==opening.id && map.WetNode(claim.NodeId),"Skimmer idle before dock loss");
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
                                map.Coast.TryDock(plan.PlannedX,plan.PlannedY,out slip,heading:plan.PlannedHeading) &&
                                RidgeFleet.CanLaunch(v.Layout,slip,seat) &&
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
                Console.WriteLine($"PASS port recovery seat={seat} lost={loss} paid={paid} online={ready} " +
                    $"boat={boat} delivered={d.Tick}");
                return;
            }
            throw new InvalidOperationException($"Recovery stalled on seat {seat}, lost={loss}, paid={paid}, ready={ready}");
        }

        private static void CoverCargo(RidgeMap map,RidgeConfig cfg,int seat)
        {
            // A closer idle enemy should not distract the escort from an
            // actual shot on the full workboat. Stage only the opening hulls.
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,map);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady,"Convoy readiness");
            var field=d.View(seat).Layout;
            int rival=1-seat;
            var deposits=d.CheckpointTerrain;
            // Keep the measured spacings. Rotate the whole formation on a
            // real ore bed. The line must clear the installed pier and the
            // target must have a route back with cargo.
            var beds=Enumerable.Range(field.DrySites,field.SiteTotal-field.DrySites)
                .Where(i=>field.WetNode(i) && field.Active(cfg,i))
                .Select(i=>(i,ore:deposits.Site(i))).ToArray();
            (int X,int Y) Position(int x,int y,int heading,int distance)
            {
                ref readonly var v=ref RidgeHeading.At(heading);
                return (x+(int)Math.Round(distance*v.SiteSin),y-(int)Math.Round(distance*v.SiteCos));
            }
            var quays=Quays(d,seat).ToArray();
            var choice=(from deposit in beds
                let q=(deposit.ore.X,deposit.ore.Y)
                from dock in quays
                let distance=CrossingGap(q,dock.Exit)
                where distance>cfg.Sight(Hull.Cutter) &&
                    RidgeFleet.Clear(field,seat,dock.Exit.X,dock.Exit.Y,q.X,q.Y)
                orderby distance
                select (deposit.i,q,dock));
            (int Node,ShoreSite Pier,(int X,int Y) Bed,int Heading) Broadside()
            {
                foreach(var (i,q,dock) in choice)
                {
                    var pier=RidgeSiting.Site(field,0,seat,Hull.Dock,dock.X,dock.Y,dock.Heading);
                    var built=field.WithSites(field.Structures.Append(pier).ToArray(),field.Supports);
                    foreach(var yaw in Enumerable.Range(0,16).Select(n=>n*RidgeHeading.Turn/16)
                        .OrderByDescending(n=>CrossingGap(Position(q.X,q.Y,n,67000),dock.Exit)))
                    {
                        var target=Position(q.X,q.Y,yaw,67000);
                        if(RidgeFleet.Clear(built,rival,q.X,q.Y,target.X,target.Y))return (i,dock,q,yaw);
                    }
                }
                throw new InvalidOperationException($"No clear broadside on {map.Code} seat {seat} beds={beds.Length} piers={quays.Length}");
            }
            var (node,p,shoal,heading)=Broadside();
            TestPier(d,seat,p);
            int boat=d.StageEstuary(seat,Hull.Skimmer,shoal);
            int guard=d.StageEstuary(seat,Hull.Cutter,Position(shoal.X,shoal.Y,heading,47000));
            int gun=d.StageEstuary(rival,Hull.Cutter,Position(shoal.X,shoal.Y,heading,22000));
            int decoy=d.StageEstuary(rival,Hull.Cutter,Position(shoal.X,shoal.Y,heading,67000));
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
            Until(d,Voyage(d,seat,boat,p.Berth),()=>At(Actor(d,seat,boat),p.Berth),"Escorted load never reached the pier");
            var paid=Actor(d,seat,boat);
            Require(paid.Crew.Lineage==inbound.Crew.Lineage && paid.Crew.Credits==1 && paid.Cargo==0,
                "Missing convoy receipt");
            Console.WriteLine($"PASS convoy seat={seat} loaded skimmer={boat} defended={shot} delivered={d.Tick}");
        }

        private static void ContestedLanding(RidgeMap map,RidgeConfig cfg,int seat,Hull obstacle)
        {
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,map);
            // A commissioned ferry has a home port. Give this control a
            // working slip so it isolates landing orders. ChannelChoice
            // and PortRecovery exercise the missing-port policy separately.
            TestPier(d,seat,Quays(d,seat).First());
            var field=d.View(seat).Layout;
            int pad=d.View(seat).HomePad;
            bool BeyondHome(ShoreSite p)=>!field.InHomeland(pad,p.Landing.X,p.Landing.Y);
            var ramps=WarRamps(field,pad);
            var ours=ramps.OrderBy(BeyondHome).ThenBy(t=>CrossingGap(t.Landing,field.Pad(pad)))
                .Where(t=>RidgeFleet.Clear(field,seat,t.LandingBerth.X,t.LandingBerth.Y,
                    t.At(t.Marine.FerryDistance+t.Marine.HalfLength).X,
                    t.At(t.Marine.FerryDistance+t.Marine.HalfLength).Y)).ToArray();
            int span=100*cfg.Speed(Hull.Ferry,d.View(seat).Own);
            var theirs=ramps.Where(BeyondHome);
            int sight=cfg.Sight(Hull.Ferry);
            // The heavy must command the ramp and be observable from the
            // water. A reverse slope can hide an otherwise fitting gun.
            int clear=field.Scale.Gap(Hull.Patrol,Hull.Heavy);
            (int X,int Y) Gun(ShoreSite p)=>p.At(-p.Step-clear-field.Scale.Wall(Hull.Heavy));
            var pair=(from target in theirs
                let gun=Gun(target)
                let ramp=target.LandingBerth
                where RidgeConvoy.Fits(field,Hull.Worker,target.Landing.X,target.Landing.Y) &&
                    RidgeConvoy.Fits(field,Hull.Heavy,gun.X,gun.Y) &&
                    CrossingGap(ramp,gun)<=sight && field.FireLine(ramp.X,ramp.Y,gun.X,gun.Y) &&
                    field.FireLine(gun.X,gun.Y,target.Landing.X,target.Landing.Y)
                from start in ours
                let a=start.LandingBerth
                let b=target.LandingBerth
                let gap=CrossingGap(a,b)
                where gap>2*sight && gap<span &&
                    RidgeFleet.Clear(field,seat,a.X,a.Y,b.X,b.Y)
                select (start,target)).First();
            var home=pair.start;
            var denied=pair.target;
            var water=home.At(home.Marine.FerryDistance+home.Marine.HalfLength);
            Require(RidgeFleet.Clear(field,seat,water.X,water.Y,home.LandingBerth.X,home.LandingBerth.Y),
                "No clear approach for the test ferry");
            int ship=d.StageEstuary(seat,Hull.Ferry,water);
            int patrol=Own(d,seat,Hull.Patrol).Id;
            d.StageReach(patrol,home.Landing);
            int rival=obstacle==Hull.Ferry ? d.StageEstuary(1-seat,obstacle,denied.LandingBerth) :
                d.FleetActor(1-seat,obstacle,obstacle==Hull.Worker ? denied.Landing : Gun(denied));
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Contested shore readiness");
            Require(d.View(seat).Units.All(c=>c.Id!=rival),"Premature intelligence");
            if(obstacle==Hull.Heavy)
            {
                var gunner=Actor(d,1-seat,rival);
                var foot=denied.Landing;
                Require(CrossingGap((gunner.X,gunner.Y),foot)>clear &&
                    RidgeTargeting.Within(d.View(1-seat),gunner,foot.X,foot.Y),
                    "Battery must deny by fire, without physically blocking the ramp");
            }
            var id=Actor(d,seat,patrol).Crew.Lineage;
            Order(d,seat,Maneuver.Land,ship,home.X,home.Y);
            Until(d,Voyage(d,seat,ship,home.LandingBerth),
                ()=>At(Actor(d,seat,ship),home.LandingBerth),"Empty ferry missed pickup");
            int walk=RidgeGangway.Length(d.View(seat).Own,0,d.Scale)*Duel.Rate/Actor(d,seat,patrol).Speed;
            Order(d,seat,Maneuver.Shelter,patrol,ship);
            Until(d,RidgeGangway.OpenTicks+walk+5,
                ()=>d.View(seat).Residents.Any(r=>r.Id==patrol && r.Host==ship && r.Ramp==0),
                "The actual rider did not board");
            Order(d,seat,Maneuver.Land,ship,denied.X,denied.Y);
            int redirected=0;
            // Hand the journey to the ordinary opponent before sight. The
            // enemy stays in place. A new shore must be chosen on discovery.
            int stop=checked(d.Tick+Voyage(d,seat,ship,denied.LandingBerth)+cfg.ThinkTicks);
            while(d.Tick<stop && d.View(seat).Residents.Any(r=>r.Id==patrol))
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
                            BeyondHome(other) && other.Landing!=home.Landing,"Blind diversion or invalid alternate shore");
                        redirected=d.Tick;
                        // The issued route prices land and fixed works. A
                        // visible blocking hull can also force a turn at sea.
                        // Budget one semicircle around its swept clearance,
                        // once on discovery. Replans cannot renew the limit.
                        int turn=0;
                        if(obstacle==Hull.Ferry)
                        {
                            var block=before.Units.Single(c=>c.Id==rival);
                            int gap=field.Marine.Separation;
                            if(RidgeFleet.Obstructs(block.X,block.Y,boat.X,boat.Y,boat.TargetX,boat.TargetY,gap))
                                turn=checked((int)Math.Ceiling(Math.PI*gap*Duel.Rate/boat.Speed));
                        }
                        stop=checked(redirected+Voyage(d,seat,ship,(boat.TargetX,boat.TargetY))+
                            turn+RidgeGangway.OpenTicks+walk+cfg.ThinkTicks);
                    }
                }
                d.Step();
            }
            var end=d.View(seat);
            var landed=end.Units.SingleOrDefault(c=>c.Id==patrol);
            var ferry=Actor(d,seat,ship);
            Require(RidgeFleet.TryRamp(end.Layout,ferry.X,ferry.Y,out var arrival) &&
                BeyondHome(arrival) && arrival.Landing!=home.Landing && redirected>0 && end.Evacuated==1 && landed!=null && landed.Crew.Lineage==id &&
                !At(landed,denied.Landing) && At(landed,arrival.Landing) && end.LostCrew==0,
                $"Occupied sea approach {obstacle} stranded crew {patrol} on seat {seat} at {d.Tick} " +
                $"diversion {redirected}, ferry {ferry.X}/{ferry.Y} to {ferry.TargetX}/{ferry.TargetY}, " +
                $"ramp {end.Residents.FirstOrDefault(r=>r.Id==patrol).Ramp}, " +
                $"blocked {ferry.BlockedExit}, lost {end.LostCrew}, landed {end.Evacuated}");
            Console.WriteLine($"PASS denied berth seat={seat} obstacle={obstacle} redirected={redirected}, landed crew={id} at {d.Tick}");
        }
    }
}
