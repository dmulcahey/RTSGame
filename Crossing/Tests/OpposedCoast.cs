#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        public static void OpposedCoast() => global::Checks.RunFamilies("OPPOSED_COAST");

        internal static (RidgeMap Map,RidgeConfig Config) OpposedCoastInputs(int seat) =>
            (RidgeMap.Generate(615,seat==1),Preset((GridField("startAlloy"),1200),(GridField("weatherTicks"),0)));

        // Both actors can bid for overlapping footprints. Losing the
        // public crossings cuts one approach, independently of section.
        internal static void SharedBerth(RidgeMap map)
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
            int denials=0,reopenings=0;
            for(int seat=0;seat<game.SeatCount;seat++)
            {
                var chart=game.View(seat).Layout;
                var original=chart.Structures.ToArray();
                var held=chart.WithSites(original.Append(works[1-seat]).ToArray(),chart.Supports);
                var open=held.WithSites(original,chart.Supports);
                var own=open.WithSites(original.Append(works[seat]).ToArray(),open.Supports);
                bool denied=!held.Fits(works[seat]) && !RidgeFleet.CanLaunch(held,piers[seat],seat);
                bool reopened=denied && open.Fits(works[seat]) && RidgeFleet.CanLaunch(own,piers[seat],seat);
                Require(denied && reopened,$"{map.Code} shared berth denial or reopening failed for seat {seat}");
                denials++;
                reopenings++;
            }
            int spacing=CrossingGap((works[0].X,works[0].Y),(works[1].X,works[1].Y));
            Scenario.ObserveOutcome("shared-berth",new { Board=map.Code, Region=piers[0].Region,
                Spacing=spacing, Denials=denials, Reopenings=reopenings });
            Console.WriteLine($"PASS {map.Code} shared shore={piers[0].Region} "+
                $"spacing={spacing} mm both denials and reopenings");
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
            return map.Coast.Beaches(origin.X,origin.Y,false)
                .Where(p=>RidgeFleet.TryLanding(map,p.X,p.Y,out var lip) && lip.Landing==p.Landing &&
                    RidgeFleet.TryRamp(map,p.LandingBerth.X,p.LandingBerth.Y,out var back) &&
                    back.Landing==p.Landing && back.Region==p.Region &&
                    RidgeConvoy.Fits(map,Hull.Patrol,p.Landing.X,p.Landing.Y))
                .ToArray();
        }

        private static (int X,int Y) ChannelMidpoint((int X,int Y) start,
            System.Collections.Generic.Stack<(int X,int Y)> route)
        {
            double left=RidgeStanding.RouteLength(start.X,start.Y,route)/2;
            foreach(var next in route)
            {
                double length=Battlefield.Length(next.X-start.X,next.Y-start.Y);
                if(length==0) continue;
                if(left<=length)
                    return (start.X+(int)Math.Round((next.X-start.X)*left/length),
                        start.Y+(int)Math.Round((next.Y-start.Y)*left/length));
                left-=length;
                start=next;
            }
            return start;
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
            int connected=0;
            // Fight midway along a navigable channel. A headland can sit
            // between the slips without separating the two fleets.
            foreach(var a in firstQuays)
            foreach(var b in secondQuays.OrderBy(q=>CrossingGap(q.Exit,a.Exit)))
            {
                if(CrossingGap(a.Berth,b.Berth)<=2*sight) continue;
                var first=RidgeSiting.Site(map,0,0,Hull.Dock,a.X,a.Y,a.Heading);
                var second=RidgeSiting.Site(map,0,1,Hull.Dock,b.X,b.Y,b.Heading);
                if(first.Overlaps(second)) continue;
                var occupied=map.WithSites(map.Structures.Append(first).Append(second).ToArray(),map.Supports);
                var channel=RidgeFleet.Route(occupied,a.Exit.X,a.Exit.Y,b.Exit.X,b.Exit.Y);
                if(channel==null) continue;
                var m=ChannelMidpoint(a.Exit,channel);
                if(RidgeFleet.InApproach(a,m.X,m.Y) || RidgeFleet.InApproach(b,m.X,m.Y) ||
                    !RidgeFleet.Clear(occupied,0,m.X,m.Y,m.X,m.Y) ||
                    RidgeFleet.Route(occupied,a.Berth.X,a.Berth.Y,m.X,m.Y,0)==null ||
                    RidgeFleet.Route(occupied,b.Berth.X,b.Berth.Y,m.X,m.Y,1)==null ||
                    RidgeFleet.Route(occupied,m.X,m.Y,a.Berth.X,a.Berth.Y,0)==null ||
                    RidgeFleet.Route(occupied,m.X,m.Y,b.Berth.X,b.Berth.Y,1)==null) continue;
                connected++;
                var ours=rival==1 ? a : b;
                foreach(var gun in guns.OrderBy(g=>CrossingGap(g.LandingBerth,m)))
                {
                    var p=gun.LandingBerth;
                    if(CrossingGap(gun.Landing,ours.Berth)<=2*sight ||
                        RidgeFleet.InApproach(a,p.X,p.Y) || RidgeFleet.InApproach(b,p.X,p.Y) ||
                        CrossingGap(a.Berth,p)<=sight || CrossingGap(b.Berth,p)<=sight ||
                        RidgeFleet.Route(occupied,ours.Berth.X,ours.Berth.Y,p.X,p.Y,1-rival)==null) continue;
                    return (new[]{a,b},m,gun);
                }
            }
            throw new InvalidOperationException($"{map.Code} missing contested channel piers={firstQuays.Length}/{secondQuays.Length} " +
                $"connected={connected} batteries={guns.Length}");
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
        internal static void Exchange(RidgeMap map,RidgeConfig cfg,int seat)
        {
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,map);
            // Commit the generated opening before staging an in-play engagement.
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady,"Cutter readiness");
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
            Scenario.ObserveOutcome("naval-exchange",new { Seat=seat, First=first, Second=second,
                Volley=volley, ShoreHit=d.Tick });
            Console.WriteLine($"PASS naval exchange seat={seat} paid cutters {first}/{second} volley={volley} " +
                $"fog, paid return service and shore hit at {d.Tick}");
        }

        internal static void ChannelChoice(RidgeMap map,RidgeConfig cfg,int seat)
        {
            // The same first dock and skimmer are visible to both planners.
            // Only the outbound spotter can see a vessel plugging the channel.
            foreach(bool sight in new[]{false,true})
            foreach(bool spare in new[]{false,true})
            {
                var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,map);
                Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady,"Channel choice readiness");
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
                d.StageReach(Own(d,seat,Hull.Worker).Id,backup.Service);
                d.Step();
                var v=d.View(seat);
                bool visible=v.Units.Any(c=>c.Id==rival);
                Require(visible==sight,"Wrong blockade knowledge");
                d.Think(seat);
                var ours=d.View(seat).Units.Where(c=>c.Seat==seat).ToArray();
                bool rebuilding=sight && !spare;
                int replacementPlans=ours.Count(c=>c.Placement && c.PlannedKind==Hull.Dock && c.PaidAlloy==cfg.Price(Hull.Dock));
                Require(replacementPlans==(rebuilding ? 1 : 0),$"Unexpected dock fallback seat={seat} sight={sight} spare={spare}");
                int trainingDock=0;
                if(rebuilding)
                {
                    Require(ours.All(c=>c.Kind!=Hull.Dock || c.Jobs.Length==0),"New order in denied channel");
                }
                else
                {
                    var job=ours.Single(c=>c.Kind==Hull.Dock && c.Jobs.Length>0);
                    Require(job.Jobs.Single().Kind==Hull.Cutter && job.Id==(sight ? second : first),
                        $"AI chose dock {job.Id} while opposing ferry visible={sight}");
                    trainingDock=job.Id;
                }
                Scenario.ObserveOutcome($"channel-choice-{(sight ? "visible" : "hidden")}-{(spare ? "spare" : "single")}",
                    new { Seat=seat, Sight=visible, Spare=second!=0, First=first, Second=second,
                        ReplacementPlans=replacementPlans, TrainingDock=trainingDock });
                Console.WriteLine($"CHANNEL_CHOICE seat={seat} sight={sight} spare={spare}");
            }
            Console.WriteLine($"PASS shipping seat={seat} choose free slip on sight, keep hidden control");
        }

        private const int InboundLaunchCutTick=722, InboundLaunchHeldTick=1680, InboundLaunchDeadline=9122;

        internal sealed record InboundLaunchInputs(int Applied,ulong Survey,int Seat,int Boat,int Lineage,
            int Dock,int Cargo,int BerthX,int BerthY,int Ticket,Hull Product,int Alloy,int Rare);

        internal static (Duel Game,InboundLaunchInputs Values) AuthorInboundLaunch(RecordedMatch history)
        {
            // The staged incident has already reached a paid replacement
            // dock. Restore its real loaded return and paid launch together.
            const int seat=1, boatId=24, dockId=28;
            Require(history.Staged && history.EndTick==InboundLaunchCutTick,"Wrong retained inbound launch history");
            var game=history.Fork(history.EndTick);
            var boat=Actor(game,seat,boatId);
            var dock=Actor(game,seat,dockId);
            var ticket=dock.Jobs.FirstOrDefault();
            var values=new InboundLaunchInputs(history.InputCount,game.CheckpointTerrain.SurveyStamp,seat,boatId,
                boat.Crew.Lineage,dockId,boat.Cargo,boat.TargetX,boat.TargetY,ticket.Id,ticket.Kind,ticket.Alloy,ticket.Rare);
            Require(AtInboundLaunchCut(game,values),"The saved cut lost the original cargo or paid launch");
            return (game,values);
        }

        internal static bool AtInboundLaunchCut(Duel game,InboundLaunchInputs inputs)
        {
            if(game.Tick!=InboundLaunchCutTick || game.CheckpointTerrain.SurveyStamp!=inputs.Survey ||
                inputs.Seat!=1 || inputs.Boat!=24 || inputs.Dock!=28 || inputs.Cargo!=40 ||
                inputs.Ticket!=7 || inputs.Product!=Hull.Cutter || inputs.Alloy!=130 || inputs.Rare!=0) return false;
            var view=game.View(inputs.Seat);
            var boat=view.ReportedContact(inputs.Boat);
            var dock=view.ReportedContact(inputs.Dock);
            if(boat is not { Kind: Hull.Skimmer, State: Work.Return, CargoKind: 0, RouteHeld: false } ||
                boat.Seat!=inputs.Seat || boat.Crew.Lineage!=inputs.Lineage || boat.Crew.Credits!=0 ||
                boat.Cargo!=inputs.Cargo || dock is not { Kind: Hull.Dock, Health: >0, BuildTicks: 0 } ||
                dock.Seat!=inputs.Seat || game.HarvestSample(inputs.Boat).Receiver!=inputs.Dock ||
                !RidgeFleet.TryBerth(view.Layout,inputs.BerthX,inputs.BerthY,out var berth) ||
                !At(dock,(berth.X,berth.Y)) || (boat.TargetX,boat.TargetY)!=berth.Berth ||
                game.OrderedNorth(inputs.Boat) is not { Length: >0 } path || path[^1]!=berth.Berth) return false;
            var ticket=dock.Jobs.FirstOrDefault();
            return ticket.Id==inputs.Ticket && ticket.Kind==inputs.Product &&
                ticket.Alloy==inputs.Alloy && ticket.Rare==inputs.Rare;
        }

        internal static void InboundLaunch()
        {
            var (game,inputs)=Scenario.Situation.Load<InboundLaunchInputs>("port-inbound-launch",startGameplay:false);
            Require(AtInboundLaunchCut(game,inputs),"Wrong occupied port recovery cut");
            var berth=(inputs.BerthX,inputs.BerthY);
            int seat=inputs.Seat, deliveredAt=-1, settlements=0;
            var report=game.View(seat);
            int priorDelivered=report.Delivered;
            long loadCredit=(long)inputs.Cargo*report.Config.RecoveryRate(false)/100;
            RidgeOrderResult settled=default;
            void Observe(RidgeOrderResult result)
            {
                if(result.Seat!=seat || result.Unit!=inputs.Dock || result.Ticket!=inputs.Ticket || !result.Settled) return;
                settled=result;
                settlements++;
            }
            game.OrderChanged+=Observe;
            try
            {
                while(game.Tick<InboundLaunchDeadline && game.Winner<0)
                {
                    game.Think(seat);
                    game.Step();
                    report=game.View(seat);
                    var boat=Actor(game,seat,inputs.Boat);
                    Require(boat.Crew.Lineage==inputs.Lineage,"The returning Skimmer was replaced");
                    if(boat.Crew.Credits==0)
                    {
                        Require(boat.Cargo==inputs.Cargo && settlements==0,
                            $"At {game.Tick}, the paid launch {inputs.Ticket} settled before its receiver cleared, or the cargo changed");
                        if(game.Tick==InboundLaunchHeldTick)
                        {
                            var dock=Actor(game,seat,inputs.Dock);
                            var queued=dock.Jobs.FirstOrDefault();
                            Require(dock.State==Work.Blocked && dock.QueueTicks==0 && dock.DeployTicks==0 &&
                                queued.Id==inputs.Ticket && queued.Kind==inputs.Product &&
                                queued.Alloy==inputs.Alloy && queued.Rare==inputs.Rare &&
                                game.HarvestSample(inputs.Boat).Receiver==inputs.Dock,
                                "The paid outbound ticket did not wait for the original inbound load");
                        }
                    }
                    else if(deliveredAt<0)
                    {
                        Require(game.Tick>InboundLaunchHeldTick && boat.Crew.Credits==1 && boat.Cargo==0 &&
                            At(boat,berth) && loadCredit>0 && report.Delivered-priorDelivered>=loadCredit,
                            "The retained load was not credited once at its original replacement berth");
                        deliveredAt=game.Tick;
                    }
                    priorDelivered=report.Delivered;
                    if(settlements==0) continue;
                    var hull=report.ReportedContact(settled.Actor);
                    Require(settlements==1 && deliveredAt>=0 && settled.Tick>deliveredAt &&
                        settled.Stage==RidgeOrderStage.Completed && settled.Alloy==inputs.Alloy && settled.Rare==inputs.Rare &&
                        hull!=null && hull.Seat==seat && hull.Kind==inputs.Product &&
                        Actor(game,seat,inputs.Dock).Jobs.All(j=>j.Id!=inputs.Ticket),
                        "The same paid ticket did not deploy once after the berth cleared");
                    game.Step();
                    Require(settlements==1 && Actor(game,seat,inputs.Boat).Crew.Credits==1,
                        "The recovered cargo or paid deployment settled twice");
                    return;
                }
                throw new InvalidOperationException($"Inbound launch unresolved at {game.Tick}/{InboundLaunchDeadline}, " +
                    $"delivery={deliveredAt}, ticket={inputs.Ticket}, settlements={settlements}");
            }
            finally { game.OrderChanged-=Observe; }
        }

        // Start with one damaged pier, a collector over real geology and
        // an enemy cutter broadside. The opponent owns all economic orders
        // for this player from the first tick until the same load is banked.
        internal static void PortRecovery(RidgeMap map,RidgeConfig cfg,int seat)
        {
            if(seat==1) InboundLaunch();
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,map);
            // Combatants already in weapon range are an in-play fixture.
            // Commit the unmodified opening first, then stage the incident.
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady,"Port recovery readiness");
            var view=d.View(seat);
            var field=view.Layout;
            // Only fixture placement uses the host's occupied deposits.
            // The controller receives its usual seat report.
            var deposits=d.CheckpointTerrain;
            // A bar can move around a headland. Check a real active bed
            // and a complete broadside, preserving a second undenied slip.
            var quays=Quays(d,seat).ToArray();
            var rival=d.View(1-seat).Own;
            int gunReach=cfg.Reach(Hull.Cutter);
            var pairs=from id in Enumerable.Range(field.DrySites,field.SiteTotal-field.DrySites)
                where field.WetNode(id) && field.Active(cfg,id)
                let bed=(deposits.Site(id).X,deposits.Site(id).Y)
                from port in quays
                let distance=CrossingGap(port.Exit,bed)
                where distance>cfg.Sight(Hull.Cutter) &&
                    RidgeFleet.Clear(field,seat,port.Exit.X,port.Exit.Y,bed.X,bed.Y)
                from sign in new[]{1,-1}
                let gun=port.At(port.Pier.BerthDistance,sign*(port.Pier.DockHalf+field.Marine.StandOff))
                let hull=RidgeBody.From(Hull.Cutter,gun.X,gun.Y,0,1,0,rival,field.Scale)
                let shot=hull.To(RidgeBody.From(Hull.Dock,port.X,port.Y,port.Heading,0,0,view.Own,field.Scale))
                let exposure=hull.To(RidgeBody.Point(bed.X,bed.Y))
                where RidgeFleet.Navigable(field,gun.X,gun.Y) &&
                    shot.Within(field,gunReach) && !exposure.Within(field,gunReach) &&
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
            var survey=d.View(seat);
            Require(survey.Observed(opening.id) && survey.Remaining[opening.id]>=cfg.SkimmerLoad,
                $"{map.Code} skimmer cannot survey a full load at shoal {opening.id} ({shoal})");
            d.Think(seat);
            var claim=Actor(d,seat,boat);
            Require(claim.State==Work.Gather && claim.NodeId==opening.id && map.WetNode(claim.NodeId),
                $"Skimmer {boat} did not claim surveyed shoal {opening.id} before dock loss: " +
                $"{claim.State}, source {claim.NodeId}, destination {claim.TargetX}/{claim.TargetY}");
            for(int i=0;i<=cfg.SkimmerTicks && Actor(d,seat,boat).Cargo==0;i++)
            {
                d.Step();
                if((d.Tick-1)%cfg.ThinkTicks==0) d.Think(seat);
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
            int stop=checked(loss+300*Duel.Rate);
            int sailTick=-1, moved=0, lastMotion=0, longestWait=0;
            double travelledMm=0;
            (int X,int Y) previous=default;
            ShoreSite slip=default;
            while(d.Winner<0 && d.Tick<stop)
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
                if(now.Cargo==cfg.SkimmerLoad && now.Crew.Credits==0)
                {
                    // Keep the commissioning watchdog. Once the loaded
                    // vessel takes the real replacement route, price that
                    // journey once. Retries cannot extend its deadline.
                    if(sailTick<0 && ready>0 && now.State==Work.Return && (now.TargetX,now.TargetY)==slip.Berth &&
                        d.OrderedNorth(boat) is { Length: > 0 } path && path[^1]==slip.Berth)
                    {
                        int travel=Voyage(d,seat,boat,slip.Berth);
                        stop=Math.Max(stop,checked(d.Tick+travel));
                        sailTick=lastMotion=d.Tick;
                        previous=(now.X,now.Y);
                        var course=new System.Collections.Generic.Stack<(int X,int Y)>(path.Reverse());
                        double plannedMm=RidgeStanding.RouteLength(now.X,now.Y,course);
                        Console.WriteLine($"PORT_RECOVERY_ROUTE seat={seat} tick={sailTick} receiver={d.HarvestSample(boat).Receiver} " +
                            $"start={previous} first={path[0]} berth={slip.Berth} turns={path.Length} speed={now.Speed} " +
                            $"plannedMm={plannedMm:F0} travel={travel} deadline={stop}");
                    }
                    if(sailTick>=0 && previous!=(now.X,now.Y))
                    {
                        moved++;
                        travelledMm+=Battlefield.Length(now.X-previous.X,now.Y-previous.Y);
                        longestWait=Math.Max(longestWait,d.Tick-lastMotion-1);
                        lastMotion=d.Tick;
                        previous=(now.X,now.Y);
                    }
                    continue;
                }
                Require(ready>paid && paid>loss && At(now,slip.Berth) && now.Cargo==0 && now.Crew.Credits==1,
                    "Missing or duplicate recovery receipt at the commissioned replacement");
                Scenario.ObserveOutcome("port-recovery",new { Seat=seat, Loss=loss, Paid=paid, Online=ready,
                    Boat=now.Id, Delivered=d.Tick });
                Console.WriteLine($"PASS port recovery seat={seat} lost={loss} paid={paid} online={ready} " +
                    $"boat={boat} delivered={d.Tick}");
                return;
            }
            var stalled=Actor(d,seat,boat);
            var remaining=d.OrderedNorth(boat);
            var next=remaining.Length>0 ? remaining[0] : (stalled.TargetX,stalled.TargetY);
            var report=d.View(seat);
            var pathLeft=new System.Collections.Generic.Stack<(int X,int Y)>(remaining.Reverse());
            double remainingMm=RidgeStanding.RouteLength(stalled.X,stalled.Y,pathLeft);
            bool knownLegClear=RidgeFleet.Clear(report.Layout,seat,stalled.X,stalled.Y,next.Item1,next.Item2);
            var blockers=report.Units.Where(u=>u.Id!=boat && RidgeStats.Marine(u.Kind) &&
                RidgeFleet.Obstructs(u.X,u.Y,stalled.X,stalled.Y,next.Item1,next.Item2,report.Layout.Marine.Separation))
                .Select(u=>$"{u.Kind}#{u.Id}/seat{u.Seat}");
            throw new InvalidOperationException($"Recovery stalled on seat {seat}, lost={loss}, paid={paid}, ready={ready}, " +
                $"sailTick={sailTick}, tick={d.Tick}, deadline={stop}, moved={moved}, travelledMm={travelledMm:F0}, lastMotion={lastMotion}, " +
                $"longestWait={(sailTick<0 ? 0 : Math.Max(longestWait,d.Tick-lastMotion))}, " +
                $"receiver={d.HarvestSample(boat).Receiver}, cargo={stalled.Cargo}, " +
                $"position={stalled.X}/{stalled.Y}, target={stalled.TargetX}/{stalled.TargetY}, next={next}, " +
                $"remainingTurns={remaining.Length}, remainingMm={remainingMm:F0}, status={stalled.State}/{stalled.Standby}, " +
                $"knownLegClear={knownLegClear}, speed={stalled.Speed}, " +
                $"routeHeld={stalled.RouteHeld}, visibleBlockers={string.Join(',',blockers)}");
        }

        internal static void CoverCargo(RidgeMap map,RidgeConfig cfg,int seat)
        {
            // A closer idle enemy should not distract the escort from an
            // actual shot on the full workboat. Stage only the opening hulls.
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,map);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady,"Convoy readiness");
            var field=d.View(seat).Layout;
            int rival=1-seat;
            var deposits=d.CheckpointTerrain;
            const int attackerDistance=22000,escortDistance=47000,decoyDistance=67000;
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
                        .OrderByDescending(n=>CrossingGap(Position(q.X,q.Y,n,decoyDistance),dock.Exit)))
                    {
                        var target=Position(q.X,q.Y,yaw,decoyDistance);
                        if(!RidgeFleet.Clear(built,rival,q.X,q.Y,target.X,target.Y)) continue;
                        // The halted attacker can still obstruct traffic.
                        // Keep all three hulls clear of the physical return
                        // route so this case isolates the escort decision.
                        bool Blocks(int distance)
                        {
                            var ship=Position(q.X,q.Y,yaw,distance);
                            return RidgeFleet.Obstructs(ship.X,ship.Y,q.X,q.Y,dock.Exit.X,dock.Exit.Y,
                                field.Marine.Separation) || RidgeFleet.InApproach(dock,ship.X,ship.Y);
                        }
                        if(Blocks(attackerDistance) || Blocks(escortDistance) || Blocks(decoyDistance)) continue;
                        return (i,dock,q,yaw);
                    }
                }
                throw new InvalidOperationException($"No clear broadside on {map.Code} seat {seat} beds={beds.Length} piers={quays.Length}");
            }
            var (node,p,shoal,heading)=Broadside();
            int pierId=TestPier(d,seat,p);
            int boat=d.StageEstuary(seat,Hull.Skimmer,shoal);
            int guard=d.StageEstuary(seat,Hull.Cutter,Position(shoal.X,shoal.Y,heading,escortDistance));
            int gun=d.StageEstuary(rival,Hull.Cutter,Position(shoal.X,shoal.Y,heading,attackerDistance));
            int decoy=d.StageEstuary(rival,Hull.Cutter,Position(shoal.X,shoal.Y,heading,decoyDistance));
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
            // The attacker stops firing. The original cargo must reach the
            // working dock without escort orders replacing the return trip.
            Order(d,rival,Maneuver.Stop,gun);
            Order(d,rival,Maneuver.Stance,gun,(int)FirePolicy.Hold);
            int arrivalBy=checked(d.Tick+Voyage(d,seat,boat,p.Berth));
            int heldAt=0,resumedAt=0,releaseBy=0,departing=0;
            Contact paid;
            while(true)
            {
                var report=d.View(seat);
                paid=report.Units.Single(c=>c.Seat==seat && c.Id==boat);
                if(At(paid,p.Berth)) break;
                var haul=d.HarvestSample(boat);
                if(heldAt==0 && paid.State==Work.Return && paid.Standby==Standby.Stalled &&
                    haul.Receiver<0 && d.OrderedNorth(boat).Length==0)
                {
                    // A paid launch can briefly own the same slip. Bound
                    // the wait by its actual departure, then charge only
                    // the time for which the loaded vessel lost its route.
                    var ferry=report.Units.SingleOrDefault(c=>c.Seat==seat && c.Kind==Hull.Ferry &&
                        c.State==Work.Move && RidgeFleet.InApproach(p,c.X,c.Y));
                    if(ferry!=null && !RidgeFleet.InApproach(p,ferry.TargetX,ferry.TargetY))
                    {
                        Require(haul.Cargo==inbound.Cargo && haul.Source==node && paid.Crew.Credits==0,
                            "Launch hold changed the pending load");
                        departing=ferry.Id;
                        heldAt=d.Tick;
                        releaseBy=checked(d.Tick+Voyage(d,seat,departing,(ferry.TargetX,ferry.TargetY))+Duel.Rate);
                    }
                }
                if(heldAt>0 && resumedAt==0 && haul.Receiver==pierId)
                {
                    var ferry=report.Units.Single(c=>c.Seat==seat && c.Id==departing);
                    Require(!RidgeFleet.InApproach(p,ferry.X,ferry.Y) && haul.Cargo==inbound.Cargo &&
                        haul.Source==node && d.OrderedNorth(boat).LastOrDefault()==p.Berth,
                        "Loaded skimmer resumed before its actual berth cleared");
                    resumedAt=d.Tick;
                    arrivalBy=checked(arrivalBy+resumedAt-heldAt);
                }
                int deadline=heldAt>0 && resumedAt==0 ? releaseBy : arrivalBy;
                if(d.Tick>=deadline || d.Winner>=0)
                    throw Scenario.Timeout(d,$"Escorted load never reached the pier (held={heldAt}, resumed={resumedAt})");
                int before=d.Tick;
                d.Step();
                if(d.Tick==before) throw Scenario.Timeout(d,"Escorted load return did not advance");
            }
            Require(paid.Crew.Lineage==inbound.Crew.Lineage && paid.Crew.Credits==1 && paid.Cargo==0,
                "Missing convoy receipt");
            Scenario.ObserveOutcome("cover-cargo",new { Seat=seat, Boat=paid.Id, Defended=shot, Delivered=d.Tick,
                Launch=departing, Held=heldAt, Resumed=resumedAt });
            Console.WriteLine($"PASS convoy seat={seat} loaded skimmer={boat} defended={shot} delivered={d.Tick}, " +
                $"launch={departing} held={heldAt} resumed={resumedAt}");
        }

        internal static void ContestedLanding(RidgeMap map,RidgeConfig cfg,int seat,Hull obstacle)
        {
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,map);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady,"Contested shore readiness");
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
            Scenario.ObserveOutcome("contested-landing",new { Seat=seat, Obstacle=obstacle.ToString(),
                Redirected=redirected, Crew=id, Tick=d.Tick });
            Console.WriteLine($"PASS denied berth seat={seat} obstacle={obstacle} redirected={redirected}, landed crew={id} at {d.Tick}");
        }
    }
}
