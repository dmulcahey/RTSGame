#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static bool DockAvailable(DuelView v,int worker,ShoreSite p)
        {
            var sea=p.At(1);
            return !v.Layout.Coast.TryDock(sea.X,sea.Y,out _) &&
                !v.Layout.Coast.TryDock(sea.X,sea.Y,out _,heading:p.Heading) &&
                RidgeFleet.CanLaunch(v.Layout,p,v.Seat) &&
                RidgeSiting.Probe(v,worker,Hull.Dock,p.X,p.Y,p.Heading).Length==0;
        }

        internal static System.Collections.Generic.IEnumerable<ShoreSite> DockCandidates(DuelView v,Contact hand)
        {
            var map=v.Layout;
            int bank=v.BankOf(v.Seat);
            return map.Coast.Beaches(bank,hand.X,hand.Y,dock:true)
                .OrderByDescending(p=>map.MainlandAccess(bank,p.Service.X,p.Service.Y))
                .ThenBy(p=>(long)(p.X-hand.X)*(p.X-hand.X)+(long)(p.Y-hand.Y)*(p.Y-hand.Y))
                .Where(p=>DockAvailable(v,hand.Id,p));
        }

        internal static bool DockFootprint(RidgeMap map,RidgeSite box,ShoreSite p)
        {
            // An oblique berth rounds the centre once, then encloses each
            // projected half-axis outward. Lip corners round independently.
            ref readonly var basis=ref RidgeHeading.At(p.Heading);
            int arm=p.Pier.DockHalf, depth=(p.Pier.WetLength+p.Pier.DryLength)/2;
            double c=Math.Abs(basis.SiteCos),s=Math.Abs(basis.SiteSin);
            int Bound(int a,int b)=>(int)Math.Ceiling(a*c+b*s);
            return box.Heading==p.Heading && (box.X,box.Y)==p.At(p.Pier.Offset) &&
                (box.LocalHalfX,box.LocalHalfY)==(arm,depth) &&
                (box.HalfX,box.HalfY)==(Bound(arm,depth),Bound(depth,arm)) &&
                RidgeSiting.TryShore(map,box,out var lip) && (lip.X,lip.Y,lip.Heading)==(p.X,p.Y,p.Heading);
        }

        // A body must be able to occupy the real dry apron before it
        // can hold construction or trigger a visible placement warning.
        private static System.Collections.Generic.IEnumerable<(int X,int Y)> ApronStands(
            DuelView v,ShoreSite p,RidgeSite site)
        {
            foreach(int depth in new[]{2,3,1,4})
            foreach(int side in new[]{0,-1,1,-2,2,-3,3})
            {
                var q=p.At(-p.Pier.DryLength*depth/4,p.Pier.DockHalf*side/4);
                if(RidgeConvoy.Fits(v.Layout,Hull.Worker,q.X,q.Y) &&
                    Duel.BlocksFoundation(site,v.Own,Hull.Worker,q.X,q.Y,0)) yield return q;
            }
        }

        private const int WorkRun=6000, RallyDistance=54000;
        // The apron can face along the slope. A valid door can be beside
        // the central service socket and its approach need not be axial.
        private static bool DockCrew(DuelView v,ShoreSite p,out (int X,int Y) walk,out (int X,int Y) plug)
        {
            var map=v.Layout;
            var site=RidgeSiting.Site(map,0,v.Seat,Hull.Dock,p.X,p.Y,p.Heading,v.BankOf(v.Seat));
            var faces=RidgeSiting.WorkFaces(map,site).Where(q=>
                RidgeConvoy.Fits(map,Hull.Worker,q.X,q.Y)).ToArray();
            foreach(var face in faces)
            for(int i=0;i<8;i++)
            {
                ref readonly var axis=ref RidgeHeading.At((p.Heading+i*RidgeHeading.Turn/8)%RidgeHeading.Turn);
                int x=face.X-(int)Math.Round(WorkRun*axis.Sin),y=face.Y+(int)Math.Round(WorkRun*axis.Cos);
                // Reject starts closer to another face. Allow one mm only
                // for rounding an oblique six-metre displacement.
                if(faces.Any(q=>(long)(x-q.X)*(x-q.X)+(long)(y-q.Y)*(y-q.Y)<(WorkRun-1)*(WorkRun-1)) ||
                    Duel.BlocksFoundation(site,v.Own,Hull.Worker,x,y,0) ||
                    !RidgeConvoy.Fits(map,Hull.Worker,x,y) ||
                    !RidgeConvoy.Clear(map,Hull.Worker,x,y,face.X,face.Y)) continue;
                foreach(var q in ApronStands(v,p,site))
                {
                    if(!map.Visible(x,y,q.X,q.Y)) continue;
                    walk=(x,y); plug=q;
                    return true;
                }
            }
            walk=plug=default;
            return false;
        }

        private static ShoreSite DockTrialShore(DuelView v,Contact worker,
            out (int X,int Y) walk,out (int X,int Y) plug)
        {
            foreach(var s in DockCandidates(v,worker))
            {
                var rally=s.At(RallyDistance);
                if(RidgeFleet.Clear(v.Layout,v.Seat,s.Berth.X,s.Berth.Y,rally.X,rally.Y) &&
                    DockCrew(v,s,out walk,out plug)) return s;
            }
            throw new InvalidOperationException($"No dry approach and clear slip for seat {v.Seat} on {v.Layout.Code}");
        }

        // Only the two completed shipyards are staged. Keep a single
        // authoritative purse and count queued hulls on the next report.
        private static void FleetProduction(int seat,RidgeMap map)
        {
            var cfg=Preset((GridField("startAlloy"),1500),(GridField("weatherTicks"),0),(GridField("fog"),0),
                (GridField("basePower"),8),(GridField("baseCompute"),4));
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,map);
            Order(d,0,Maneuver.Commit,1);
            Order(d,1,Maneuver.Commit,1);
            d.Step();
            int Open()
            {
                var shore=DockCandidates(d.View(seat),Own(d,seat,Hull.Worker)).First();
                return d.StageEstuaryDock(seat,shore);
            }
            int first=Open(),second=Open();
            var brain=Duel.TrialOpponent();
            int sent=0;
            void Decide()=>brain(d.View(seat),(owner,order)=>
            {
                if(order.Action!=Maneuver.Train || order.Unit!=first && order.Unit!=second) return false;
                if(!d.Apply(owner,order)) return false;
                sent++;
                return true;
            });
            Decide();
            var paid=new[]{Actor(d,seat,first),Actor(d,seat,second)}.SelectMany(c=>c.Jobs).ToArray();
            Require(sent==2 && paid.Length==2 && paid.Count(j=>j.Kind==Hull.Skimmer)==1 &&
                paid.Count(j=>j.Kind==Hull.Cutter)==1 && d.View(seat).Stock==cfg.StartAlloy-paid.Sum(j=>j.Alloy),
                $"seat {seat} paid {sent} hulls across two open yards");
            Decide();
            Require(sent==2,"Duplicate order on a paid slip");
            Console.WriteLine($"PASS seat={seat} parallel shipyards={sent} paid={paid.Sum(j=>j.Alloy)}");
        }

        internal static void DockOrders()
        {
            var cfg=Preset((GridField("startAlloy"),1200),(GridField("startingWorkers"),2),
                (GridField("startingGuards"),0),(GridField("weatherTicks"),0));
            foreach(bool compact in new[]{false,true})
            foreach(int seat in new[]{0,1})
            {
                var land=RidgeMap.Generate(68231,compact);
                if(compact==(seat==1)) FleetProduction(seat,land);
                var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,land);
                Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Coastal readiness");
                d.Step();
                var opening=d.View(seat);
                int hq=Own(d,seat,Hull.Base).Id;
                var crew=opening.Units.Where(c=>c.Seat==seat && c.Kind==Hull.Worker).ToArray();
                int worker=crew[0].Id, obstruction=crew[1].Id;
                var s=DockTrialShore(opening,crew[0],out var walk,out var plug);
                var choice=new Directive(Maneuver.PlaceDock,worker,s.X,s.Y,s.Heading);
                var other=new Directive(Maneuver.PlaceDock,obstruction,s.X,s.Y,s.Heading);
                // Limit the timed walk to its final six metres. All work,
                // reservations, payments and deployment use normal orders.
                d.StageReach(worker,walk);
                d.StageReach(obstruction,plug);
                var hidden=SeatPacket(d.View(1-seat));
                var bad=s.At(1);
                Require(!d.Apply(seat,new Directive(Maneuver.PlaceDock,worker,bad.X,bad.Y,s.Heading)) &&
                    !d.Apply(1-seat,choice) && d.Apply(seat,choice) && d.Apply(seat,choice) &&
                    !d.Apply(seat,other) && hidden.SequenceEqual(SeatPacket(d.View(1-seat))),
                    "Unauthorized, overlapping or revealed dock reservation");
                var paid=ShelterPacket(d,seat);
                var builder=paid.Units.Single(u=>u.Id==worker);
                Require(builder.Placement && builder.PlannedKind==Hull.Dock &&
                    (builder.PlannedX,builder.PlannedY,builder.PlannedHeading)==(s.X,s.Y,s.Heading) &&
                    !builder.RouteHeld && builder.PaidAlloy==180 &&
                    paid.Stock==1020 && paid.Layout.Structures.All(b=>b.Kind!=Hull.Dock),
                    "The dock was free, moved, double charged or committed before arrival");
                Order(d,seat,Maneuver.Stop,worker);
                Require(d.View(seat).Stock==1200 && d.Apply(seat,choice),"Lost dock dispatch refund");
                Advance(d,130);
                var held=d.View(seat);
                var h=Actor(d,seat,worker);
                Require(held.Stock==1020 && held.Units.All(u=>u.Kind!=Hull.Dock) &&
                    h.State==Work.Build && h.PaidAlloy==180 && h.Placement && h.FoundationId==0 &&
                    h.RouteHeld && h.Standby==Standby.NoLane &&
                    (h.PlannedX,h.PlannedY,h.PlannedHeading)==(s.X,s.Y,s.Heading),
                    "An occupied apron advanced construction or released its paid reservation");
                Order(d,seat,Maneuver.Stop,worker);
                Require(d.View(seat).Stock==1200 && !Actor(d,seat,worker).Placement &&
                    d.Apply(seat,choice),"The blocked crew could not refund and reserve again");
                d.Step();
                Require(Actor(d,seat,worker).RouteHeld && d.View(seat).Stock==1020,
                    "The occupied apron did not hold the new reservation");
                d.StrikeSite(obstruction);
                Until(d,Duel.Rate+1,()=>d.View(seat).Units.Any(c=>c.Kind==Hull.Dock),
                    "A paid reservation did not resume when the apron cleared");
                var started=ShelterPacket(d,seat);
                var pier=started.Units.Single(u=>u.Kind==Hull.Dock);
                var box=started.Layout.Structures.Single(b=>b.Id==pier.Id);
                int id=pier.Id;
                Require((pier.X,pier.Y,pier.Heading)==(s.X,s.Y,s.Heading) &&
                    (pier.FaceX!=0 || pier.FaceY!=0) && RidgeConvoy.Bearing(pier.FaceX,pier.FaceY)==s.Heading &&
                    DockFootprint(started.Layout,box,s) &&
                    pier.BuildTotal==450 && pier.BuildTicks==449 && started.Stock==1020 &&
                    !d.Apply(seat,new Directive(Maneuver.Train,id,(int)Hull.Ferry)),
                    "Wrong dock footprint, construction quote or premature shipbuilding");
                Order(d,seat,Maneuver.Stop,worker);
                Advance(d,5);
                Require(Actor(d,seat,id).BuildTicks==449 && d.View(seat).Stock==1020,
                    "An abandoned committed dock progressed or yielded a refund");
                Order(d,seat,Maneuver.ResumeSite,worker,id);
                Advance(d,449);
                var built=Actor(d,seat,id);
                Require(built.BuildTicks==0 && built.Health==600 && d.View(seat).Stock==1020,
                    "Dock failed to resume or charged a second fee");

                Require(!d.Apply(seat,new Directive(Maneuver.Train,hq,(int)Hull.Cutter)) &&
                    !d.Apply(seat,new Directive(Maneuver.Train,id,(int)Hull.Patrol)) &&
                    !d.Apply(seat,new Directive(Maneuver.Rally,id,s.Service.X,s.Service.Y)),
                    "Training or rally crossed the shoreline");
                var rally=s.At(RallyDistance);
                Order(d,seat,Maneuver.Rally,id,rally.X,rally.Y);
                Order(d,seat,Maneuver.Train,id,(int)Hull.Skimmer);
                Order(d,seat,Maneuver.Train,id,(int)Hull.Cutter);
                var offered=ShelterPacket(d,seat);
                var jobs=offered.Units.Single(u=>u.Id==id).Jobs;
                Require(jobs.Length==2 && jobs[0].Alloy==60 && jobs[1].Alloy==130 && offered.Stock==830 &&
                    RidgeRecruitment.From(offered).Occupied==4,"Naval jobs escaped payment or population");
                Order(d,seat,Maneuver.CancelJob,id,jobs[1].Id);
                Require(!d.Apply(seat,new Directive(Maneuver.CancelJob,id,jobs[1].Id)) &&
                    d.View(seat).Stock==960 && Actor(d,seat,id).QueueTicks==240,"Tail cancellation rewrote launch");
                Advance(d,240);
                var launched=ShelterPacket(d,seat).Units.Single(c=>c.Kind==Hull.Skimmer);
                Require(At(launched,s.Berth) && (launched.TargetX,launched.TargetY)==rally &&
                    launched.Crew.Lineage==launched.Id && launched.Crew.Members==5,
                    "Ship spawned away from its dock or lost its crew or water rally");
                Order(d,seat,Maneuver.Stop,launched.Id);
                Order(d,seat,Maneuver.Train,id,(int)Hull.Ferry);
                Advance(d,334);
                var stuck=ShelterPacket(d,seat);
                var line=stuck.Units.Single(c=>c.Id==id);
                Require(line.State==Work.Blocked && line.QueueTicks==0 && line.Jobs.Single().Kind==Hull.Ferry &&
                    stuck.Stock==870 && stuck.Units.All(c=>c.Kind!=Hull.Ferry) &&
                    RidgeRecruitment.From(stuck).Occupied==4,"Blocked berth lost its ticket or launched on top of a ship");
                March(d,seat,launched.Id,rally);
                Advance(d,560);
                var clear=ShelterPacket(d,seat);
                Require(At(clear.Units.Single(u=>u.Id==launched.Id),rally) &&
                    clear.Units.Count(c=>c.Kind==Hull.Ferry)==1 &&
                    clear.Units.Single(c=>c.Id==id).Queued==0 && clear.Stock==870 &&
                    RidgeRecruitment.From(clear).Occupied==4,"Reopened slip failed to launch exactly one paid crew");
                d.StrikeSite(hq);
                d.Step();
                Require(d.Winner==1-seat && Actor(d,seat,id).Health>0,"A dock alone prevented defeat");
                Console.WriteLine($"PASS {opening.Layout.Code} bank {seat} dock {s.X}/{s.Y} escrow, blocked dry face, resume, launch, paid blockage, exact rally and land loss");
            }
        }
    }
}
