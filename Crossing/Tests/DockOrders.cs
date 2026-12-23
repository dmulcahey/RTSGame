#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Find shore by physical fit, including enough open water for a
        // second launch and a short dry approach to the first work face.
        private static ShoreSite DockTrialShore(DuelView v,int worker)
        {
            var sea=v.Layout.Coast ?? throw new InvalidOperationException("No coast");
            foreach(var edge in sea.Shores)
            {
                if(edge.Region!=v.Seat) continue;
                for(int d=12357;d<edge.Length-12000;d+=1811)
                {
                    var s=edge.At(d);
                    var walk=s.At(-17000);
                    var plug=s.At(-5000);
                    var rally=s.At(54000);
                    if(!sea.TryDock(s.X,s.Y,out _) ||
                        !v.Layout.Clear(walk.X,walk.Y,plug.X,plug.Y) ||
                        !sea.Clear(s.Berth.X,s.Berth.Y,rally.X,rally.Y)) continue;
                    if(RidgeSiting.Probe(v,worker,Hull.Dock,s.X,s.Y).Length==0) return s;
                }
            }
            throw new InvalidOperationException($"No dry approach and clear slip for seat {v.Seat} on {v.Layout.Code}");
        }

        internal static void DockOrders()
        {
            var cfg=Preset((GridField("startAlloy"),1200),(GridField("startingWorkers"),2),
                (GridField("startingGuards"),0),(GridField("weatherTicks"),0));
            foreach(bool compact in new[]{false,true})
            foreach(int seat in new[]{0,1})
            {
                var land=RidgeMap.Generate(68231,compact).WithFrontier(true,true).WithWilds();
                var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,land.WithCoast(),worldScale:false);
                Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Coastal readiness");
                d.Step();
                var opening=d.View(seat);
                int hq=Own(d,seat,Hull.Base).Id;
                var crew=opening.Units.Where(c=>c.Seat==seat && c.Kind==Hull.Worker).ToArray();
                int worker=crew[0].Id, obstruction=crew[1].Id;
                var s=DockTrialShore(opening,worker);
                var choice=new Directive(Maneuver.PlaceDock,worker,s.X,s.Y);
                var other=new Directive(Maneuver.PlaceDock,obstruction,s.X,s.Y);
                // Limit the timed walk to its final six metres. All work,
                // reservations, payments and deployment use normal orders.
                d.StageReach(worker,s.At(-17000));
                d.StageReach(obstruction,s.At(-5000));
                var hidden=SeatPacket(d.View(1-seat));
                var bad=s.At(1);
                Require(!d.Apply(seat,new Directive(Maneuver.PlaceDock,worker,bad.X,bad.Y)) &&
                    !d.Apply(1-seat,choice) && d.Apply(seat,choice) && d.Apply(seat,choice) &&
                    !d.Apply(seat,other) && hidden.SequenceEqual(SeatPacket(d.View(1-seat))),
                    "Unauthorized, overlapping or revealed dock reservation");
                var paid=ShelterPacket(d,seat);
                var builder=paid.Units.Single(u=>u.Id==worker);
                Require(builder.Placement && builder.PlannedKind==Hull.Dock &&
                    (builder.PlannedX,builder.PlannedY)==(s.X,s.Y) && builder.PaidAlloy==180 &&
                    paid.Stock==1020 && paid.Layout.Structures.All(b=>b.Kind!=Hull.Dock),
                    "The dock was free, moved, double charged or committed before arrival");
                Order(d,seat,Maneuver.Stop,worker);
                Require(d.View(seat).Stock==1200 && d.Apply(seat,choice),"Lost dock dispatch refund");
                Advance(d,130);
                var held=d.View(seat);
                Require(held.Stock==1200 && held.Units.All(u=>u.Kind!=Hull.Dock) &&
                    held.Units.Single(u=>u.Id==worker).Standby==Standby.NoLane,
                    "Occupied apron advanced or failed to release escrow");
                d.StrikeSite(obstruction);
                d.Step();
                Require(d.Apply(seat,choice),"Released work face refused");
                d.Step();
                var started=ShelterPacket(d,seat);
                var pier=started.Units.Single(u=>u.Kind==Hull.Dock);
                var box=started.Layout.Structures.Single(b=>b.Id==pier.Id);
                int id=pier.Id;
                Require((pier.X,pier.Y)==(s.X,s.Y) && (pier.FaceX,pier.FaceY)==(s.DX*1000,s.DY*1000) &&
                    (box.X,box.Y)==s.At(6000) && (box.HalfX,box.HalfY)==(s.DX==0 ? (12000,15000) : (15000,12000)) &&
                    RidgeSiting.TryShore(started.Layout,box,out var recovered) && (recovered.X,recovered.Y)==(s.X,s.Y) &&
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
                var rally=s.At(54000);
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
                Console.WriteLine($"PASS DL30 {opening.Layout.Code} bank {seat} dock {s.X}/{s.Y} escrow, blocked dry face, resume, launch, paid blockage, exact rally and land loss");
            }
        }
    }
}
