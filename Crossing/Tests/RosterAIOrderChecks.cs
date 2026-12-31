#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal static void CheckSharedReturnBend(Duel game)
        {
            const int start=748,end=780,seat=1,node=11;
            var loaded=game.Find(17) ?? throw new InvalidOperationException("Missing the second opening load.");
            var empty=game.Find(14) ?? throw new InvalidOperationException("Missing the returning crew's next shift.");
            var home=(X:904300,Y:-11950);
            var pickup=(X:906100,Y:1150);
            var throat=(X:904092,Y:-3508);
            Check(game.Tick==start && game.SeatCount==8 && game.AllActiveSeatsReady && game.SourceSeed==68231 &&
                game.CurrentPassages.SurveyStamp==0x3E30B2F3B5B68536UL &&
                (loaded.MapX,loaded.MapY)==(904172,-6757) && (empty.MapX,empty.MapY)==(905221,-8253) &&
                loaded.Path is { Count:1 } incoming && incoming.Peek()==home &&
                empty.Path is { Count:3 } outgoing &&
                outgoing.ToArray().SequenceEqual(new[]{throat,(904092,1008),pickup}) &&
                game.layout.PickupAt(node,1)==pickup,"The occupied return bend or either pending route changed");
            int stock=game.stock[seat], delivered=game.StudyStatus(seat).Delivered;
            Check(delivered>0,"The first crew has not yet paid at the return bend");
            double startDistance=Battlefield.Length(loaded.X-home.X,loaded.Y-home.Y);
            while(true)
            {
                Check(loaded.Seat==seat && loaded.Kind==Hull.Worker && loaded.State==Work.Return &&
                    loaded.NodeId==node && loaded.Slot==0 && loaded.Receiver==12 && loaded.Cargo==8 &&
                    (loaded.TargetX,loaded.TargetY)==home && !loaded.RouteHeld &&
                    empty.Seat==seat && empty.Kind==Hull.Worker && empty.State==Work.Gather &&
                    empty.NodeId==node && empty.Slot==1 && empty.Receiver<0 && empty.Cargo==0 &&
                    (empty.TargetX,empty.TargetY)==pickup && !empty.RouteHeld &&
                    game.stock[seat]==stock && game.StudyStatus(seat).Delivered==delivered,
                    $"The second load or either crew's pending claim changed at tick {game.Tick}");
                if((game.Tick-start)%4==0)
                    Console.WriteLine($"CHECK shared return t={game.Tick} " +
                        $"loaded=({loaded.MapX},{loaded.MapY}) first={(loaded.Path?.Count>0 ? loaded.Path.Peek() : home)} stalled={loaded.Stalled} " +
                        $"empty=({empty.MapX},{empty.MapY}) first={(empty.Path?.Count>0 ? empty.Path.Peek() : pickup)} stalled={empty.Stalled}");
                if(game.Tick==end) break;

                int tick=game.Tick,deposit=game.remaining[node],debit=0;
                foreach(var worker in game.units)
                    if(worker!=loaded && worker!=empty && worker.Kind==Hull.Worker && worker.State==Work.Gather &&
                        worker.NodeId==node && worker.Cargo==0 && worker.WorkTicks==1 && !(worker.Path?.Count>0))
                        debit+=worker.GatherLoad;
                var a=(loaded.X,loaded.Y);
                var b=(empty.X,empty.Y);
                game.Step();
                Check(game.Tick==tick+1 && game.remaining[node]==Math.Max(0,deposit-debit) &&
                    SharedHaulStride(loaded,a) && SharedHaulStride(empty,b),
                    $"The yielding step exceeded its physical stride or debited unfinished work at tick {game.Tick}");
            }
            double progress=startDistance-Battlefield.Length(loaded.X-home.X,loaded.Y-home.Y);
            Check(loaded.Path is { Count:>0 } && empty.Path is { Count:>0 } &&
                !(game.SharedHaulBlocksNext(loaded,empty) && game.SharedHaulBlocksNext(empty,loaded)) &&
                progress>=1200,$"The loaded worker gained only {progress:F0} mm through the return bend");

            static void Check(bool condition,string failure)
            {
                if(!condition) throw Scenario.Assertion(failure,
                    "The second load advances physically through the recorded return bend while both claims survive");
            }
        }

        private bool SharedHaulBlocksNext(Unit mover,Unit blocker)
        {
            var step=new Stride(mover.X,mover.Y,mover.Path!.Peek(),mover.Speed);
            return RidgeFleet.Obstructs(blocker.X,blocker.Y,mover.X,mover.Y,step.X,step.Y,Gap(mover,blocker));
        }

        private static bool SharedHaulStride(Unit worker,(double X,double Y) before)
        {
            double dx=worker.X-before.X,dy=worker.Y-before.Y;
            double bound=(double)worker.Speed/Rate+2;
            return dx*dx+dy*dy<=bound*bound;
        }

        internal void CheckSharedReceivingClaim()
        {
            const int hauler=17, claimant=14, receiver=12, node=11;
            var game=CaptureCheckpoint().Restore();
            var loaded=game.Find(hauler) ?? throw new InvalidOperationException("Missing the loaded berth control");
            var reserved=game.Find(claimant) ?? throw new InvalidOperationException("Missing the berth claimant");
            var yard=game.Find(receiver) ?? throw new InvalidOperationException("Missing the founding receiver");
            var site=game.SiteOf(yard);
            var preferred=(X:904300,Y:-11950);
            var alternate=site.Delivery(RidgeLayout.SlotCount-1,north:false);
            if((loaded.TargetX,loaded.TargetY)!=preferred || reserved.Seat!=loaded.Seat ||
                Distance2(loaded,alternate.X,alternate.Y)<=Distance2(loaded,preferred.X,preferred.Y))
                throw Scenario.Assertion("The recorded return no longer offers a shorter founding berth",
                    "The bounded receiving control distinguishes a claimed berth from a released berth");

            var requested=(reserved.TargetX,reserved.TargetY);
            (reserved.TargetX,reserved.TargetY)=preferred;
            (loaded.TargetX,loaded.TargetY)=alternate;
            (loaded.DeliveryX,loaded.DeliveryY)=alternate;
            var route=new Stack<(int X,int Y)>();
            route.Push(alternate);
            loaded.SetPath(route);
            game.PreferReleasedReceivingLane(loaded);
            Check(alternate,"A same-seat claimant was displaced from the shorter berth");

            (reserved.TargetX,reserved.TargetY)=requested;
            game.PreferReleasedReceivingLane(loaded);
            Check(preferred,"The shorter legal berth was not restored after releasing its claim");

            void Check((int X,int Y) door,string failure)
            {
                if(loaded.Receiver!=receiver || loaded.LoadNode!=node || loaded.NodeId!=node ||
                    loaded.Slot!=0 || loaded.Cargo!=8 || !loaded.Returning || loaded.State!=Work.Return ||
                    (loaded.TargetX,loaded.TargetY)!=door || (loaded.DeliveryX,loaded.DeliveryY)!=door ||
                    loaded.Path is not { Count:1 } path || path.Peek()!=door)
                    throw Scenario.Assertion(failure,
                        "The bounded receiving control distinguishes a claimed berth from a released berth");
            }
        }

        internal static void CheckSharedHaulApproach(Duel game,bool reversed)
        {
            const int start=366,node=11;
            int seat=reversed ? 6 : 1;
            int homeId=RidgeHomestead.InitialHQ(seat,paired:false);
            var home=game.Find(homeId) ?? throw new InvalidOperationException("Missing the shared founding receiver.");
            var first=game.Find(homeId+2) ?? throw new InvalidOperationException("Missing the first loaded hauler.");
            var second=game.Find(homeId+5) ?? throw new InvalidOperationException("Missing the second opening hauler.");
            var corner=(X:904092,Y:1008);
            var pickup=(X:904300,Y:1150);
            Check(game.Tick==start && game.SeatCount==8 && game.AllActiveSeatsReady &&
                game.SourceSeed==68231 && game.CurrentPassages.SurveyStamp==0x3E30B2F3B5B68536UL &&
                home.Kind==Hull.Base && home.Seat==seat && (home.MapX,home.MapY)==(907900,-19250) &&
                first.Seat==seat && first.Kind==Hull.Worker && first.NodeId==node && first.Slot==1 &&
                first.State==Work.Return && first.Receiver==homeId && first.Cargo==8 &&
                second.Seat==seat && second.Kind==Hull.Worker && second.NodeId==node && second.Slot==0 &&
                second.State==Work.Gather && second.Receiver<0 && second.Cargo==0 &&
                first.Path is { Count:>1 } inbound && inbound.Peek()==corner &&
                second.Path is { Count:>1 } outbound && outbound.Peek()==corner &&
                game.layout.PickupAt(node,0)==pickup && (second.TargetX,second.TargetY)==pickup,
                "The original loaded and empty routes no longer converge before the recorded bend");

            var site=game.SiteOf(home);
            var doors=Enumerable.Range(0,RidgeLayout.SlotCount)
                .SelectMany(i=>new[]{site.Delivery(i,true),site.Delivery(i,false)})
                .Concat(Enumerable.Range(0,RidgeSite.Faces).Select(site.Approach)).ToArray();
            int slowest=Enumerable.Range(0,game.SeatCount).Min(s=>game.Config.Speed(Hull.Worker,game.Participants[s].Faction));
            int deadline=game.Config.GatherTicks+checked((2*RidgeHomestead.Radius*Rate+slowest-1)/slowest);
            double nearestDoor=doors.Min(p=>Battlefield.Length(p.X-pickup.X,p.Y-pickup.Y));
            int fastestReturn=(int)Math.Ceiling(Math.Max(0,nearestDoor-1)*Rate/second.Speed);
            int workStart=-1,loadedAt=-1,firstPaid=-1,secondPaid=-1;
            int returnStops=0,firstStop=-1;
            string returnRoute="unloaded";
            (int Tick,int X,int Y)? firstDetour=null;
            var firstStart=(first.MapX,first.MapY);
            while(game.Tick<deadline && (firstPaid<0 || secondPaid<0))
            {
                int tick=game.Tick;
                var a=(first.X,first.Y);
                var b=(second.X,second.Y);
                var firstDoor=(first.TargetX,first.TargetY);
                var secondDoor=(second.TargetX,second.TargetY);
                int firstCargo=first.Cargo,secondCargo=second.Cargo;
                int beforeCredit=game.StudyStatus(seat).Delivered;
                game.WatchTick();
                Check(game.Tick==tick+1 && SharedHaulStride(first,a) && SharedHaulStride(second,b),
                    $"A hauler exceeded its physical stride at tick {game.Tick}");
                int credit=game.StudyStatus(seat).Delivered-beforeCredit;
                if(firstPaid<0 && first.Cargo==0)
                    firstPaid=Paid(first,firstDoor,firstCargo,credit);
                if(secondPaid<0 && secondCargo>0 && second.Cargo==0)
                    secondPaid=Paid(second,secondDoor,secondCargo,credit);
                if(secondPaid<0 && secondCargo>0 && (second.X,second.Y)==b)
                {
                    returnStops++;
                    if(firstStop<0) firstStop=game.Tick;
                }
                Check(firstPaid>=0 || ReturningHome(first,slot:1),
                    $"The first hauler lost its original claim or legal return at tick {game.Tick}");
                Check(secondPaid>=0 || (second.Cargo>0 ? ReturningHome(second,slot:0) :
                    second.NodeId==node && second.Slot==0 && second.State==Work.Gather &&
                    (second.TargetX,second.TargetY)==pickup && !second.RouteHeld),
                    $"The second hauler lost its original claim or legal return at tick {game.Tick}");
                if(firstDetour==null && second.Cargo==0 && second.Path is { Count:>1 } travel)
                {
                    var next=travel.Peek();
                    if(next!=corner) firstDetour=(game.Tick,next.X,next.Y);
                }
                if(workStart<0 && second.WorkTicks>0)
                {
                    Check(second.State==Work.Gather && second.Cargo==0 && Distance2(second,pickup.X,pickup.Y)<=1,
                        "The second hauler started extraction away from its assigned face");
                    workStart=game.Tick;
                }
                if(loadedAt<0 && second.Cargo>0)
                {
                    Check(workStart>=0 && Distance2(second,pickup.X,pickup.Y)<=1 && second.LoadNode==node,
                        "The second hauler acquired cargo outside its original extraction face");
                    loadedAt=game.Tick;
                    if(second.Path is {} route)
                        returnRoute=$"{route.Count} turns {string.Join(" ",route.Take(4))}";
                }
                if(loadedAt<0 && (game.Tick+Math.Max(1,second.WorkTicks)+fastestReturn>deadline)) break;
            }
            Check((first.MapX,first.MapY)!=firstStart && first.MapY<corner.Y && workStart>=0 &&
                loadedAt>=workStart && firstPaid>=0 && secondPaid>=0 && firstPaid!=secondPaid,
                $"Seat {seat} at tick {game.Tick}: extraction began {workStart}, load at {loadedAt}, " +
                $"credited home returns at {firstPaid} and {secondPaid}, deadline {deadline}. " +
                $"First detour {firstDetour}; loaded ({first.MapX},{first.MapY}); empty ({second.MapX},{second.MapY}), " +
                $"work remaining {second.WorkTicks}. Second return {returnRoute}, {returnStops} stopped ticks " +
                $"starting at {firstStop}, final target ({second.TargetX},{second.TargetY}).");
            Console.WriteLine($"PASS shared approach seat {seat}, extraction began {workStart}, loaded {loadedAt}, " +
                $"home deliveries at {firstPaid} and {secondPaid}");

            bool ReturningHome(Unit worker,int slot) => worker.NodeId==node && worker.Slot==slot &&
                worker.State==Work.Return && worker.Returning && worker.LoadNode==node && worker.Cargo==8 &&
                worker.Receiver==homeId && doors.Contains((worker.TargetX,worker.TargetY)) && !worker.RouteHeld;

            int Paid(Unit worker,(int X,int Y) door,int priorCargo,int credit)
            {
                Check(priorCargo==8 && worker.Receiver<0 && worker.LoadNode<0 && !worker.Returning &&
                    doors.Contains(door) && Distance2(worker,door.X,door.Y)<=1 && credit>0,
                    $"Hauler {worker.Id} lost its load without paying at the founding receiver at tick {game.Tick}");
                return game.Tick;
            }

            static void Check(bool condition,string failure)
            {
                if(!condition) throw Scenario.Assertion(failure,
                    "Both recorded haulers keep their claims, extract and credit separate home deliveries by the opening deadline");
            }
        }

        internal static void CheckSharedHaulBoundary(Duel game)
        {
            const int start=388,end=420,seat=1,node=11;
            var loaded=game.Find(14) ?? throw new InvalidOperationException("Missing original loaded worker.");
            var empty=game.Find(17) ?? throw new InvalidOperationException("Missing original empty worker.");
            var other=game.Find(7) ?? throw new InvalidOperationException("Missing the other crew's mining worker.");
            var corner=(X:904092,Y:1008);
            var backTurn=(X:904092,Y:-3508);
            var home=(X:906100,Y:-11950);
            var pickup=(X:904300,Y:1150);
            Check(game.Tick==start && game.SeatCount==8 && game.AllActiveSeatsReady && game.SourceSeed==68231 &&
                game.CurrentPassages.SurveyStamp==0x3E30B2F3B5B68536UL,"The occupied shared haul cut changed");
            Check((loaded.MapX,loaded.MapY)==(904753,1055) && (empty.MapX,empty.MapY)==(903480,-81) &&
                loaded.Path is { Count:3 } inbound && inbound.ToArray().SequenceEqual(new[]{corner,backTurn,home}) &&
                empty.Path is { Count:2 } outbound && outbound.ToArray().SequenceEqual(new[]{corner,pickup}),
                "The original loaded and empty routes no longer meet at the same physical bend");
            Check(game.layout.PickupAt(node,0)==pickup && game.Find(12) is { Kind:Hull.Base, Seat:seat } &&
                other.Seat==0 && other.Kind==Hull.Worker && other.NodeId==node &&
                other.State==Work.Gather && other.WorkTicks==2 && other.Cargo==0,
                "Missing the exact receiving face or the other crew's legitimate extraction");

            int deposit=game.remaining[node],stock=game.stock[seat];
            int delivered=game.StudyStatus(seat).Delivered,otherLoad=game.Config.Load(rare:false);
            for(int tick=start;tick<=end;tick++)
            {
                var a=(loaded.X,loaded.Y);
                var b=(empty.X,empty.Y);
                if(tick>start) game.Step();
                Check(game.Tick==tick &&
                    loaded.Seat==seat && loaded.Kind==Hull.Worker && loaded.State==Work.Return &&
                    loaded.NodeId==node && loaded.Slot==1 && loaded.Receiver==12 && loaded.Cargo==8 &&
                    (loaded.TargetX,loaded.TargetY)==home && !loaded.RouteHeld &&
                    empty.Seat==seat && empty.Kind==Hull.Worker && empty.State==Work.Gather &&
                    empty.NodeId==node && empty.Slot==0 && empty.Receiver<0 && empty.Cargo==0 &&
                    (empty.TargetX,empty.TargetY)==pickup && !empty.RouteHeld,
                    $"A shared haul lost its task, claim or physical load at tick {tick}");
                Check(game.stock[seat]==stock && game.StudyStatus(seat).Delivered==delivered &&
                    game.remaining[node]==deposit-(tick>=start+2 ? otherLoad : 0),
                    $"A worker debited the seam or credited the HQ out of order at tick {tick}");
                Check(SharedHaulStride(loaded,a) && SharedHaulStride(empty,b),
                    $"A shared hauler exceeded its physical stride at tick {tick}");
                if((tick-start)%4==0)
                    Console.WriteLine($"CHECK shared throat t={tick} " +
                        $"loaded=({loaded.MapX},{loaded.MapY}) first={loaded.Path?.Count}:{(loaded.Path?.Count>0 ? loaded.Path.Peek() : home)} " +
                        $"stalled={loaded.Stalled} retry={loaded.Retry} " +
                        $"empty=({empty.MapX},{empty.MapY}) first={empty.Path?.Count}:{(empty.Path?.Count>0 ? empty.Path.Peek() : pickup)} " +
                        $"stalled={empty.Stalled} retry={empty.Retry}");
            }

            Check(loaded.MapY<corner.Y && loaded.Path is { Count:>0 } && empty.Path is { Count:>0 } &&
                !(game.SharedHaulBlocksNext(loaded,empty) && game.SharedHaulBlocksNext(empty,loaded)),
                $"The crews still contest the bend at tick {game.Tick}, " +
                $"loaded ({loaded.MapX},{loaded.MapY}), empty ({empty.MapX},{empty.MapY})");

            static void Check(bool condition,string failure)
            {
                if(!condition) throw Scenario.Assertion(failure,
                    "The loaded worker clears the recorded encounter through live travel with both legal claims");
            }
        }

        internal void CheckSharedOpeningLanes(int first,int second,int node)
        {
            int Claims(int seat)
            {
                int slots=0;
                foreach(var worker in units)
                    if(worker.Seat==seat && worker.Kind==Hull.Worker && worker.NodeId==node && worker.Slot>=0)
                        slots|=1<<worker.Slot;
                return slots;
            }
            int a=Claims(first),b=Claims(second);
            if(a==0 || b==0 || (a&b)!=0)
                throw Scenario.Assertion($"Shared opening {node} assigned pickup masks {a} and {b} to seats {first}/{second}",
                    "Both visible allied crews hold different physical pickup faces after their first dispatch");
        }

        internal void CheckSharedFrontageReport(int seat,int ally,int node)
        {
            const uint all=(1u<<RidgeLayout.SlotCount)-1;
            var view=View(seat);
            int alliedYard=RidgeHomestead.InitialHQ(ally,view.Paired);
            uint pair=(1u<<seat)|(1u<<ally);
            var complete=SharedPickupFrontage(view,node);
            if(view.ReportedContact(alliedYard) is not { Kind:Hull.Base } || !complete.Shared ||
                (complete.Yards&pair)!=pair || complete.Preferred==0 || complete.Preferred==all ||
                (complete.Preferred&(1u<<complete.ApproachSlot))==0)
                throw Scenario.Assertion("The occupied opening did not offer a distinct shared pickup approach",
                    "A visible completed allied founding yard participates in the authorized pickup frontage");

            var rows=view.Units.ToArray();
            view.Units=rows.Where(c=>c.Seat==seat || c.Kind!=Hull.Worker).ToArray();
            if(!SharedPickupFrontage(view,node).Equals(complete))
                throw Scenario.Assertion("Removing foreign workers changed an otherwise identical yard report",
                    "Hidden workers and their tasks do not influence the pickup frontage");

            view.Units=rows.Where(c=>c.Seat==seat || c.Kind!=Hull.Base).ToArray();
            var unseen=SharedPickupFrontage(view,node);
            if(view.ReportedContact(alliedYard)!=null || unseen.Shared || unseen.Yards!=0 || unseen.Preferred!=all)
                throw Scenario.Assertion("An unreported founding yard influenced the pickup frontage",
                    "Visible foreign workers alone do not disclose a hidden shared yard");
        }

        internal void CheckSharedGuardApron(int seat,int guardId,(int X,int Y) from,(int X,int Y) crossed)
        {
            var view=View(seat);
            var guard=view.ReportedContact(guardId) ?? throw new InvalidOperationException("Missing the opening guard");
            var site=Deployment!.Home(seat).Site;
            var berth=new RidgeOpponent.GuardBerths(view,true,site.Id);
            var middle=view.Layout.PickupAt(RidgeLayout.HomeNode(view.HomePad),RidgeLayout.SlotCount/2);
            bool north=site.ToLocal(middle.X,middle.Y).Y<0;
            var planned=RidgeSiting.Site(view.Layout,0,seat,Hull.Base,site.X,site.Y,site.Heading);
            var center=site.Delivery(RidgeLayout.SlotCount/2,north);
            if(site.Id<=0 || planned.Id!=0 || !berth.BlocksReceiving(site,guard.Kind,center) ||
                new RidgeOpponent.GuardBerths(view,true).BlocksReceiving(planned,guard.Kind,center))
                throw Scenario.Assertion("A real shared receiving apron and an id-zero foundation were not distinguished",
                    "Only the established shared receiver reserves its apron from guard stations");

            var position=guard.Fork();
            (position.X,position.Y)=from;
            if(berth.SharedBerthApproach(site,position,crossed))
                throw Scenario.Assertion("The guard still accepted its blocked cross-frontage shortcut",
                    "A blocked guard shortcut is refused before issuing a march");
            position=guard.Fork();
            var route=Find(guardId)?.Path?.ToArray() ?? Array.Empty<(int X,int Y)>();
            foreach(var waypoint in route)
            {
                if(!berth.SharedBerthApproach(site,position,waypoint))
                    throw Scenario.Assertion($"The installed guard route entered the receiving apron at {waypoint}",
                        "The accepted guard march leaves the actual worker approach available");
                (position.X,position.Y)=waypoint;
            }
            if((position.X,position.Y)!=(guard.TargetX,guard.TargetY))
                throw Scenario.Assertion("The guard route failed to reach the accepted muster station",
                    "The accepted guard march leaves the actual worker approach available");
        }

        internal void TraceSharedOpeningHaul(int workerId,bool cut,
            System.Collections.Generic.HashSet<(int Worker,Work Job)> firstStalls)
        {
            var worker=Find(workerId);
            if(worker==null || !cut && (worker.NodeId<0 || worker.Stalled<Rate/2 ||
                !firstStalls.Add((worker.Id,worker.State)))) return;
            var route=worker.Path;
            var next=route is { Count:>0 } ? route.Peek() : (X:worker.MapX,Y:worker.MapY);
            string blocker="none";
            if(worker.Stalled>0 && route is { Count:>0 })
            {
                var step=new Stride(worker.X,worker.Y,next,worker.Speed);
                if(Conflict(worker,step.X,step.Y) is Unit current)
                    blocker=$"{current.Id}/{current.Seat}/{current.Kind}@({current.MapX},{current.MapY})";
            }
            Console.WriteLine($"CHECK shared haul {(cut ? "cut" : "first stall")} t={Tick} seat={worker.Seat} " +
                $"worker={worker.Id} {worker.State}/{worker.Standby}@({worker.MapX},{worker.MapY}) " +
                $"node={worker.NodeId} slot={worker.Slot} target=({worker.TargetX},{worker.TargetY}) " +
                $"turns={route?.Count ?? 0} first={next} work={worker.WorkTicks} cargo={worker.Cargo} " +
                $"receiver={worker.Receiver} stalled={worker.Stalled} avoid={worker.AvoidId} nextBlocker={blocker}");
        }

        // Hold the selected bay out of a real loaded worker's retry. A
        // clear nearby lane must beat even the straight-line lower bound
        // for going around to the opposite door with that slot number.
        internal bool CheckDeliveryRetry()
        {
            foreach(var worker in units)
            {
                if(worker.Kind!=Hull.Worker || worker.Cargo<=0 || !worker.Returning || worker.Slot<0 ||
                    worker.RouteHeld || Find(worker.Receiver) is not Unit host || host.Kind!=Hull.Base) continue;
                int x=worker.MapX,y=worker.MapY;
                if(layout.PickupAt(worker.NodeId,worker.Slot)!=(x,y)) continue;
                var site=SiteOf(host);
                bool north=site.ToLocal(x,y).Y<0;
                var assigned=site.Delivery(worker.Slot,north);
                if(assigned!=(worker.DeliveryX,worker.DeliveryY)) continue;
                var map=PassagePlan(worker,x,y);
                bool Open((int X,int Y) p)=>!map.Blocked(p.X,p.Y) && map.Visible(p.X,p.Y,site.X,site.Y) &&
                    !Assigned(worker,p.X,p.Y);
                var opposite=site.Delivery(worker.Slot,!north);
                if(!Open(opposite) || FieldRoute(x,y,opposite.X,opposite.Y,map)==null) continue;
                long limit=RidgeSpan(x,y,opposite.X,opposite.Y);
                for(int slot=0;slot<RidgeLayout.SlotCount;slot++)
                {
                    var adjacent=site.Delivery(slot,north);
                    if(slot==worker.Slot || !Open(adjacent) || RidgeSpan(x,y,adjacent.X,adjacent.Y)>=limit ||
                        !RidgeConvoy.Clear(map,Hull.Worker,x,y,adjacent.X,adjacent.Y)) continue;
                    if(!TryReceiver(worker,worker.NodeId,worker.Slot,x,y,out int id,out var end,out _,out double cost,
                        ReceiverSearch.Retry) || id!=host.Id || end==assigned || cost*cost>=limit)
                        throw new Exception($"Worker {worker.Id} circled the HQ despite open frontage at {adjacent}");
                    return true;
                }
            }
            return false;
        }

        internal void CheckGuardReservations(DuelView view,Contact guard,RidgeSite site,int preferred,int first) =>
            RidgeOpponent.CheckGuardReservations(view,guard,site,preferred,first);

        // The planner may refresh an accepted build's destination only for
        // its owner. Even delegated control doesn't disclose an allied target.
        internal void CheckBuilderAccess(DuelView owner,Contact worker,int teammate,bool shared)
        {
            var writer=new PlanWriter(this);
            var current=View(owner.Seat).ReportedContact(worker.Id)!;
            var reported=writer.Builder(owner,worker);
            if(reported==null || reported.Seat!=owner.Seat || reported.State!=Work.Build ||
                (reported.TargetX,reported.TargetY)!=(current.TargetX,current.TargetY) ||
                default(PlanWriter).Builder(owner,worker)!=null)
                throw new Exception("Wrong confirmed build destination");
            var ally=View(teammate);
            if(teammate==owner.Seat || !ally.Friendly(owner.Seat) ||
                ally.Controls(owner.Seat)!=shared || shared && ally.ReportedContact(worker.Id)==null ||
                writer.Builder(ally,worker)!=null)
                throw new Exception("Consulted a foreign builder");
            var forged=worker.Fork();
            forged.Seat=ally.Seat;
            if(writer.Builder(ally,forged)!=null) throw new Exception("Trusted an unconfirmed worker owner");
        }

        internal void CheckBuilderClaims(DuelView view,Contact prior,int node,int free) =>
            RidgeOpponent.CheckBuilderClaims(this,view,prior,node,free);

        internal void CheckBuilderPickupThreat(int seat,int id,int node,int hostile)
        {
            var worker=Find(id)!;
            var view=View(seat);
            if(!SupplyKnown(seat,node,worker) || view.ReportedContact(hostile) is not Contact enemy)
                throw new InvalidOperationException("Missing legal home knowledge or observed patrol on the pickup refusal");
            int slot=RidgeLane(worker,node);
            if(slot<0) throw new InvalidOperationException("Every physical pickup face was reserved before the threat check");
            var goal=layout.PickupAt(node,slot);
            var ground=TravelFor(seat);
            var clear=ground.PickupApproach(this,Hull.Worker,worker.X,worker.Y,goal.X,goal.Y);
            if(clear==null) throw new InvalidOperationException($"No physical approach to pickup {node}/{slot} before checking threats");
            // The staged patrol alone covers the otherwise passable route.
            // The actual order still uses the full authorized threat report.
            view.Units=new[]{enemy};
            if(FrontierCampus.Safe(view,worker.Speed,worker.X,worker.Y,clear) ||
                FrontierCampus.Plan(NorthReport(worker,ground),worker.Speed,worker.X,worker.Y,goal.X,goal.Y,game:this)!=null ||
                Apply(seat,new Directive(Maneuver.Gather,id,node)))
                throw new InvalidOperationException($"Exposed pickup {node}/{slot} remained actionable after the builder and the patrol");
        }

        private sealed partial class RidgeOpponent
        {
            // Put the old target on an otherwise open pickup. Exercise both
            // lookup paths and a remembered return on detached reports.
            internal static void CheckBuilderClaims(Duel game,DuelView view,Contact prior,int node,int free)
            {
                var map=view.Layout;
                var old=map.PickupAt(node,RidgeLayout.SlotCount-1);
                var far=map.Homelands.ToArray().Select(map.Pad)
                    .OrderByDescending(q=>RidgeSpan(q.X,q.Y,old.X,old.Y)).First();
                var columns=new Columns();
                foreach(int count in new[]{CandidateGrid.MinRoster-1,CandidateGrid.MinRoster})
                {
                    var ai=new RidgeOpponent();
                    var builder=prior.Fork();
                    builder.State=Work.Gather;
                    builder.NodeId=node;
                    (builder.TargetX,builder.TargetY)=old;
                    view.Units=Enumerable.Range(1,count-1).Select(i=>new Contact(map.Scale)
                    {
                        Id=builder.Id+i,Seat=view.Seat,Kind=Hull.Worker,Health=1,TargetX=far.X,TargetY=far.Y
                    }).Prepend(builder).ToArray();
                    foreach(var state in new[]{Work.Gather,Work.Return})
                    {
                        builder.State=state;
                        if(state==Work.Return) (builder.TargetX,builder.TargetY)=far;
                        using var plan=new Decision(view,(_,_)=>false);
                        ai.ObservePickups(plan.Team);
                        var supply=new SupplyMap(plan,ai.exhausted,(_,_)=>false,ai.reconsider,columns,new PlanWriter(game));
                        supply.ReserveBuilder(builder);
                        pickupSurveys=0;
                        var worker=plan.Workers.Last();
                        for(int assigned=0;assigned<=RidgeLayout.SlotCount;assigned++)
                            if(supply.HasPickup(ai,worker,node,assigned)!=(assigned<free))
                                throw new Exception($"Old builder target or claim retained for {count} actors, {state}, {assigned}");
                        if(ai.pickups[builder.Id]!=(node,old) ||
                            (count>=CandidateGrid.MinRoster ? pickupSurveys!=RidgeLayout.SlotCount : pickupSurveys<=RidgeLayout.SlotCount))
                            throw new Exception("Changed recorded claims or missed pickup reuse");
                    }
                }
            }

            // Focused report controls for the cyclic slot order. Keep
            // another actor's private destination out of our reservations.
            internal static void CheckGuardReservations(DuelView view,Contact guard,RidgeSite site,int preferred,int first)
            {
                var producer=view.Units.Single(c=>c.Seat==view.Seat && c.Kind==Hull.Base);
                int nextId=view.Units.Max(c=>c.Id)+1;
                int foe=Enumerable.Range(0,view.SeatCount).First(view.Hostile);
                Contact Patrol(int seat,(int X,int Y) at,(int X,int Y) goal) => new Contact(view.Layout.Scale)
                {
                    Seat=seat,Id=nextId++,Kind=Hull.Patrol,Health=guard.Health,
                    X=at.X,Y=at.Y,TargetX=goal.X,TargetY=goal.Y,State=at==goal ? Work.Idle : Work.Move
                };
                var p=site.Muster(first);
                var home=(guard.X,guard.Y);
                var q=Enumerable.Range(1,RidgeLayout.BerthCount-1).Select(i=>site.Muster((first+i)%RidgeLayout.BerthCount))
                    .First(t=>t!=home && RidgeConvoy.Fits(view.Layout,guard.Kind,t.X,t.Y) &&
                        RidgeSpan(p.X,p.Y,t.X,t.Y)>=Squared(view.Layout.Scale.Gap(guard.Kind,guard.Kind)));
                var other=site.Muster(preferred+1);
                var second=Patrol(view.Seat,other,other);
                bool priorSurvey=false;
                GuardBerths Plan(params Contact[] blockers)
                {
                    view.Units=new[]{producer,guard,second}.Concat(blockers).ToArray();
                    return new GuardBerths(view,priorSurvey);
                }
                void Check(GuardBerths seats,Contact unit,(int X,int Y)? expected,bool accept=true,int? start=null)
                {
                    int count=0;
                    seats.Assign(unit,producer,(start??preferred)+RidgeLayout.BerthCount,(seat,order)=>
                    {
                        if(expected==null || seat!=view.Seat || order.Unit!=unit.Id ||
                            order.Action!=Maneuver.March || expected.Value!=(order.X,order.Y))
                            throw new Exception($"Unexpected guard order to {order.X},{order.Y}, expected {expected}");
                        count++;
                        return accept;
                    });
                    if(count!=(expected.HasValue ? 1 : 0)) throw new Exception("Missing or repeated guard order");
                }
                // Exhaust the ground pairs independently, including both
                // orders, to reject a stale clearance in either direction.
                var map=view.Layout;
                var hulls=Enum.GetValues(typeof(Hull)).Cast<Hull>()
                    .Where(h=>RidgeStats.Mobile(h) && !RidgeStats.Marine(h)).ToArray();
                int Width(RidgeMap m) => hulls.Max(a=>hulls.Max(b=>m.Scale.Gap(a,b)));
                var wider=map.Survey.WithScale(map.Scale.With(new RidgeScaleEdit("CU-Procession",width:2*map.Scale.Get("CU-Procession").Width)));
                if(Width(wider)<=Width(map)) throw new Exception("Missing expanded ground clearance control");
                var held=Plan();
                foreach(var survey in new[]{map,wider,map})
                {
                    view.Layout=survey;
                    if(Plan().Clearance!=Width(survey) || held.Clearance!=Width(map))
                        throw new Exception("Stale station clearance after physical scale change");
                }
                var shared=Plan();
                Check(shared,guard,p,accept:false);
                Check(shared,second,p);
                Check(shared,guard,q);
                Check(Plan(Patrol(view.Seat,home,p)),guard,q);
                // A distant unit can still reserve a station. The same
                // hidden enemy destination must never reserve it for us.
                var far=(RidgeLayout.OriginX,p.Y);
                Check(Plan(Patrol(view.Seat,far,p)),guard,q);
                Check(Plan(Patrol(foe,far,p)),guard,p);
                Check(Plan(Patrol(foe,p,home)),guard,q);
                Check(Plan(Patrol(foe,home,p)),guard,p);
                Check(Plan(Patrol(view.Seat,p,home)),guard,p,start:first);
                Check(Plan(Patrol(foe,p,p)),guard,q,start:first);
                Check(Plan(Patrol(view.Seat,p,p)),guard,q,start:first);
                int gap=view.Layout.Scale.Gap(guard.Kind,guard.Kind);
                var near=(p.X+gap-1,p.Y);
                Check(Plan(Patrol(foe,near,near)),guard,q);
                Check(Plan(Patrol(view.Seat,near,near)),guard,q,start:first);
                Check(Plan(Patrol(view.Seat,home,near)),guard,p,start:first);
                Check(Plan(Patrol(view.Seat,home,near)),guard,q);
                Check(Plan(Patrol(view.Seat,home,p)),guard,q,start:first);
                var full=Enumerable.Range(0,RidgeLayout.BerthCount)
                    .Select(i=>Patrol(view.Seat,site.Muster(i),site.Muster(i))).ToArray();
                Check(Plan(full),guard,null);
                Check(Plan(full),guard,null,start:first);

                // A later survey must still reject a former assignment
                // away from the station, at a blocked position or when
                // another order now has the same claim.
                priorSurvey=true;
                var away=Patrol(view.Seat,near,near);
                Check(Plan(away),away,q);
                var bad=site.Muster(preferred);
                var invalid=Patrol(view.Seat,bad,bad);
                Check(Plan(invalid),invalid,p);
                var arrived=Patrol(view.Seat,p,p);
                Check(Plan(arrived,Patrol(view.Seat,home,p)),arrived,q);
                Check(Plan(arrived,Patrol(foe,p,p)),arrived,q);
                int open=Enumerable.Range(0,RidgeLayout.BerthCount).Single(i=>site.Muster(i)==q);
                Check(Plan(arrived),arrived,q,start:open);
            }
        }

        // Find a legal stand beyond the Patrol's own reach. Another unit or
        // relay can still disclose it, so ask the real seat's sight query.
        internal (int X,int Y) HiddenFocusStand(int observer,int owner,(int X,int Y) lane,int direction)
        {
            const Hull kind=Hull.Patrol;
            int gap=Scale.Gap(kind,kind);
            int minimum=Math.Max(Config.Sight(kind),Config.Reach(kind));
            int raised=Math.Max(minimum,RidgeTactics.MaximumSight(Config,Config.Sight(kind)));
            foreach(int offset in new[]{minimum+gap,raised+gap,raised+4*gap,2*raised,3*raised}.Distinct())
            foreach(int side in new[]{0,gap,-gap,4*gap,-4*gap,minimum/2,-minimum/2})
            {
                var stand=(X:lane.X+direction*offset,Y:lane.Y+side);
                if(!OpenProjectStand(kind,stand.X,stand.Y)) continue;
                var probe=new Unit(0,owner,kind,stand.X,stand.Y,sides[owner]) { FaceX=1000 };
                if(!Detect(observer,probe,remember:false)) return stand;
            }
            throw new InvalidOperationException($"No undisclosed focus Patrol stand from {lane} on side {direction} " +
                $"outside reach {Config.Reach(kind)} and sight {Config.Sight(kind)} for seat {observer}");
        }

        // Compare the actual planner inputs against a direct scan of the
        // private report and the host's relationships. Preserve report order.
        internal void CheckBotContacts(DuelView view)
        {
            CheckViewerRows(view);
            using var plan=new RidgeOpponent.Decision(view,BotOrder);
            var enemies=view.Units.Where(c=>Hostile(view.Seat,c.Seat)).ToArray();
            if(!plan.Team.SequenceEqual(view.Units.Where(c=>c.Seat==view.Seat)) ||
                !plan.Seen.SequenceEqual(enemies) ||
                !plan.Guns.SequenceEqual(enemies.Where(c=>c.BuildTicks==0 && Config.Damage(c.Kind)>0)))
                throw new Exception($"Wrong planner contacts for seat {view.Seat} at tick {view.Tick}");
        }
    }

    public static partial class DuelChecks
    {
        private const int IncomeSeed=68231, IncomeSharedSeams=2;

        internal sealed record RosterAiIncomeInputs(bool Shared,bool Reversed);

        private static string RosterAiIncomeId(bool shared,bool reversed) =>
            $"roster-ai-income-{(shared ? "shared" : "independent")}-{(reversed ? "reversed" : "assigned")}";

        private static RidgeRoster IncomeRoster(bool reversed)
        {
            const int count=RidgeCapacity.Participants;
            var people=MatchFixtures.People(count,computers:true,teamSize:count/2);
            return new RidgeRoster(reversed ? people.Reverse().Select((p,i)=>
                new RidgeParticipant(i,p.Team,p.Faction,p.Controller)).ToArray() : people);
        }

        internal static (Duel Game,RosterAiIncomeInputs Inputs) AuthorRosterAiIncome(bool shared,bool reversed)
        {
            const int count=RidgeCapacity.Participants;
            var rules=MatchFixtures.Rules(count);
            Require(RidgeMap.TryRollBoard(IncomeSeed,true,rules.CoverCount,null,out var map) && map.AcceptsRoster(count),
                "Opening survey lacks room for independent founders");
            var survey=Scenario.Situation.Proposals(shared ? map.WithCapacity(count-IncomeSharedSeams) : map);
            var assigned=new RidgeDeployment(IncomeRoster(false),survey,rules);
            var host=reversed ? RidgeDeployment.Restore(IncomeRoster(true),assigned.Map,rules,
                Enumerable.Range(0,count).Reverse().Select(i=>assigned[i]).ToArray()) : assigned;
            var game=new Duel(host);
            Scenario.Record(game,watch:true,seed:IncomeSeed);
            return (game,new RosterAiIncomeInputs(shared,reversed));
        }

        internal static bool AtRosterAiIncomeCut(Duel game,RosterAiIncomeInputs inputs,bool shared,bool reversed) =>
            inputs.Shared==shared && inputs.Reversed==reversed && game.Tick==0 && !game.StagedSource &&
            !game.Solo && !game.AllActiveSeatsReady && game.CanWatch && game.SourceSeed==IncomeSeed &&
            game.Winner==RidgeOutcome.Playing && game.ActiveMask==game.Participants.All &&
            game.Participants.SameAs(IncomeRoster(reversed)) && game.Config.Equals(MatchFixtures.Rules(RidgeCapacity.Participants)) &&
            game.Deployment is RidgeDeployment host && host.Map.AutomaticDistricts!=shared &&
            host.Map.Capacity>=(shared ? RidgeCapacity.Participants-IncomeSharedSeams : RidgeCapacity.Participants) &&
            (!shared || host.Map.Capacity==RidgeCapacity.Participants-IncomeSharedSeams);

        // The late founders on this compact survey once went 1,800 ticks
        // without useful income. Exercise the ordinary opening and the
        // deliberately crowded six-district game, each in both seat orders.
        // Revisit this short witness if opening traffic or rates change.
        private static void OpeningIncome(bool shared,bool reversed)
        {
            const int count=RidgeCapacity.Participants;
            var seats=Enumerable.Range(0,count).ToArray();
            var rules=MatchFixtures.Rules(count);
            var people=MatchFixtures.People(count,computers:true,teamSize:count/2);
            int slowest=people.Min(p=>rules.Speed(Hull.Worker,p.Faction));
            int deadline=rules.GatherTicks+checked((2*RidgeHomestead.Radius*Duel.Rate+slowest-1)/slowest);
            int Node(RidgeStart start)=>RidgeLayout.HomeNode(start.Pad);
            var id=RosterAiIncomeId(shared,reversed);
            var (openingGame,_)=Scenario.Situation.Load<RosterAiIncomeInputs>(id,startGameplay:false);
            var selected=openingGame.Deployment!;
            var starts=seats.Select(i=>selected[i]).ToArray();
            if(shared)
                Require(!selected.Map.AutomaticDistricts && selected.Map.Capacity==count-IncomeSharedSeams &&
                    starts.GroupBy(Node).Count(g=>g.Count()>1)>=IncomeSharedSeams &&
                    starts.Select(s=>(s.X,s.Y)).Distinct().Count()==count,
                    "The explicit district limit did not exercise two shared work areas with separate HQs");
            else CheckIndependentDistricts(selected);
            if(shared) CheckSharedTrip(selected,reversed ? "reversed" : "assigned");
            if(reversed)
            {
                string companion=RosterAiIncomeId(shared,false);
                var (original,inputs)=Scenario.Situation.Load<RosterAiIncomeInputs>(companion,startGameplay:false,
                    openingTerrain:openingGame.CheckpointTerrain,compareRecording:false);
                Scenario.Situation.CompareDirect(companion,inputs,original,"occupied-opening-pair",()=>
                {
                    var assigned=original.Deployment!;
                    Require(assigned.Map.SameSurvey(selected.Map) && assigned.Map.SameDeposits(selected.Map) &&
                        seats.All(i=>assigned[i].Equals(starts[count-1-i])),
                        "Reversing seat order changed the occupied opening");
                    return (BitConverter.GetBytes(assigned.Map.SurveyStamp),0);
                },validEndReport:true);
            }
            Run(openingGame);

            void CheckSharedTrip(RidgeDeployment host,string order)
            {
                // An unobstructed first return is a necessary condition for
                // the existing live deadline. Traffic and paid delivery still
                // need the actual run and can make it slower.
                foreach(int seat in seats)
                {
                    double distance=host.Home(seat).Haul;
                    int speed=rules.Speed(Hull.Worker,host.Roster[seat].Faction);
                    double ticks=rules.GatherTicks+Math.Ceiling(distance*Duel.Rate/speed);
                    Require(ticks<=deadline,$"{IncomeSeed}C shared {order} seat {seat} at {Node(host[seat])} " +
                        $"has a {distance:F0} mm opening haul taking {ticks:F0} ticks before shared traffic, deadline {deadline}");
                }
            }

            void Run(Duel game)
            {
                string label=$"{IncomeSeed}C {(shared ? "shared" : "independent")} {(reversed ? "reversed" : "assigned")}";
                var host=game.Deployment!;
                using var journal=game.Recording!;
                var nodes=seats.Select(i=>Node(host[i])).ToArray();
                var crews=seats.Select(seat=>
                {
                    var view=game.View(seat);
                    Require(view.Units.All(c=>c.Seat==seat) && view.HomePads.Where((_,j)=>j!=seat).All(p=>p<0),
                        $"{label} disclosed a founder");
                    return view.Units.Where(c=>c.Kind==Hull.Worker).Select(c=>c.Id).ToArray();
                }).ToArray();
                var returning=new System.Collections.Generic.HashSet<int>();
                var firstLoad=new System.Collections.Generic.Dictionary<int,(int Tick,int Face)>();
                var firstStalls=new System.Collections.Generic.HashSet<(int Worker,Work Job)>();
                bool checkedRetry=false;
                var receivedHome=new bool[count];
                var last=new int[count];
                var paid=new int[count];
                var halfway=new int[count];
                const int minute=60*Duel.Rate;
                using(Scenario.TimedGameplay(game,RosterAiIncomeId(shared,reversed)))
                while(game.Winner==RidgeOutcome.Playing && (shared ? game.Tick<minute :
                    game.Tick<deadline && (paid.Any(n=>n<2) || receivedHome.Any(done=>!done))))
                {
                    game.WatchTick();
                    if(shared && game.Tick==2)
                    {
                        int first=reversed ? count-1 : 0, second=reversed ? count-2 : 1;
                        Require(nodes[first]==nodes[second],"The exact shared opening no longer shares a pickup");
                        game.CheckSharedOpeningLanes(first,second,nodes[first]);
                        using(Scenario.TimingVerification())
                            game.CheckSharedFrontageReport(second,first,nodes[second]);
                    }
                    if(shared && !reversed && game.Tick<=deadline)
                    {
                        bool cut=game.Tick is 2 or 419 or 420;
                        for(int seat=0;seat<2;seat++)
                            foreach(int worker in crews[seat]) game.TraceSharedOpeningHaul(worker,cut,firstStalls);
                        if(game.Tick==2) CheckSharedApron(game);
                    }
                    if(shared && !checkedRetry && game.Tick>=rules.GatherTicks && game.Tick<=deadline)
                        checkedRetry=game.CheckDeliveryRetry();
                    foreach(int seat in seats)
                    {
                        int now=game.StudyStatus(seat).Delivered;
                        // Require a real home return. Other legitimate
                        // deposits may contribute subsequent income.
                        bool unloaded=false;
                        if(!receivedHome[seat] && game.Tick<=deadline)
                        {
                            foreach(int worker in crews[seat])
                            {
                                var load=game.HarvestSample(worker);
                                if(load.Cargo>0 && load.Source==nodes[seat] && load.Receiver==host.Home(seat).Site.Id)
                                {
                                    if(returning.Add(worker)) firstLoad.TryAdd(worker,(game.Tick,load.Face));
                                }
                                else if(returning.Remove(worker) && load.Cargo==0) unloaded=true;
                            }
                        }
                        if(game.Tick<=deadline && now>last[seat])
                        {
                            receivedHome[seat]|=unloaded;
                            paid[seat]++;
                        }
                        if(game.Tick==minute/2) halfway[seat]=now;
                        last[seat]=now;
                    }
                    if(game.Tick==deadline)
                    {
                        for(int seat=0;seat<count;seat++)
                        {
                            if(receivedHome[seat] && paid[seat]>=2) continue;
                            var view=game.View(seat);
                            var workers=view.Units.Where(c=>crews[seat].Contains(c.Id)).Select(c=>
                            {
                                var load=game.HarvestSample(c.Id);
                                var route=game.OrderedNorth(c.Id);
                                string arrival=firstLoad.TryGetValue(c.Id,out var picked) ? $" first load={picked}" : "";
                                return $"{c.Id}:{c.State}({c.Standby})@{c.X},{c.Y}>{c.TargetX},{c.TargetY} " +
                                    $"node={c.NodeId} face={load.Face} cargo={load.Cargo} receiver={load.Receiver} work={load.WorkTicks}" +
                                    $"{arrival} route {route.Length} turns {string.Join(" ",route.Take(4))}";
                            });
                            var expected=host.Home(seat);
                            var failure=Scenario.Assertion($"{label} seat {seat} at {nodes[seat]} home={receivedHome[seat]}, " +
                                $"{paid[seat]} delivery ticks by {deadline}. " +
                                $"Occupied survey trip {expected.Haul:F0} mm by worker slot {expected.Hauler}, " +
                                $"pickup {expected.Pickup} to {expected.Receiver}. {string.Join(" | ",workers)}",
                                "Fixed opening deadline with two deliveries and a paid home return");
                            failure.Data["Match"]=game;
                            throw failure;
                        }
                    }
                }
                using var verification=Scenario.TimingVerification();
                // Verify every recorded decision from the opening once. Finish will
                // reuse that replay only if the final exported bytes still match.
                var (match,replay)=Scenario.ReplayExport(game,journal,game.CheckpointTerrain.DepositGround());
                Require(!shared || checkedRetry,$"{label} missing loaded worker with two open alternate receiving faces");
                Require(!match.Staged && journal.Error==null,$"{label} recording");
                foreach(int seat in seats)
                {
                    int node=nodes[seat];
                    var view=game.View(seat);
                    Require(RidgeLayout.HomeNode(view.HomePad)==node && receivedHome[seat] && paid[seat]>=2 &&
                        view.Delivered==last[seat] && match.Inputs.Any(row=>row.Seat==seat && row.Accepted &&
                            row.Origin==InputOrigin.Controller && row.Order.Action==Maneuver.Gather && row.Order.X==node),
                        $"{label} seat {seat} at {node} home={receivedHome[seat]}, {paid[seat]} delivery ticks by {deadline}");
                    if(shared) Require(game.Tick==minute && last[seat]>halfway[seat],
                        $"{label} seat {seat} stalled after first deliveries, alloy {halfway[seat]} to {last[seat]} at {game.Tick}");
                }
                Console.WriteLine($"{label} at tick {game.Tick} delivered {string.Join(",",last)}");
                var liveOpening=game.SaveState();
                Require(replay.Tick==game.Tick && replay.Applied==match.InputCount &&
                    replay.VerifiedGame.SaveState().SequenceEqual(liveOpening),
                    $"{label} full replay diverged from the live opening");
                Require(match.Fork(game.Tick).SaveState().SequenceEqual(liveOpening),
                    $"{label} yard heading, opening economy or controller replay changed");
            }

            static void CheckSharedApron(Duel game)
            {
                // This guard used to take the first cyclic station across
                // the headquarters just as the two freight crews left.
                const int seat=1, patrol=20;
                var ground=game.OccupiedFixtureGround;
                var guard=game.View(seat).ReportedContact(patrol);
                var site=game.Deployment!.Home(seat).Site;
                var from=(X:921800,Y:-14650);
                var crossed=(X:894000,Y:-14650);
                Require(ground.SurveyStamp==0x3E30B2F3B5B68536UL &&
                    guard is { Kind:Hull.Patrol, HasOwnerFacts:true } &&
                    !RidgeConvoy.Clear(ground,Hull.Patrol,from.X,from.Y,crossed.X,crossed.Y),
                    "The exact shared opening no longer exercises the blocked cross-frontage guard order");
                var destination=(X:guard!.TargetX,Y:guard.TargetY);
                Require(destination!=crossed && Enumerable.Range(0,RidgeLayout.BerthCount).Any(i=>site.Muster(i)==destination) &&
                    RidgeConvoy.Clear(ground,Hull.Patrol,from.X,from.Y,destination.X,destination.Y),
                    "Shared-opening defense sent the guard around the HQ instead of retaining a legal flank approach");
                using(Scenario.TimingVerification())
                    game.CheckSharedGuardApron(seat,patrol,from,crossed);
            }
        }

        internal sealed record RosterAiReadinessInputs(string Mode);

        private static string RosterAiReadinessId(string mode) => $"roster-ai-ready-{mode}";

        internal static (Duel Game,RosterAiReadinessInputs Inputs) AuthorRosterAiReadiness(string mode)
        {
            Duel game;
            if(mode=="mixed")
            {
                var roster=new RidgeRoster(MatchFixtures.People(4,mixed:true));
                var survey=Scenario.Situation.Proposals(RidgeMap.Reference.ForRoster(roster));
                game=new Duel(new RidgeDeployment(roster,survey,MatchFixtures.Rules(roster.Count)));
            }
            else if(mode is "solo" or "conflict")
                game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,solo:true,
                    survey:Scenario.Situation.Proposals(RidgeMap.Reference));
            else throw new ArgumentOutOfRangeException(nameof(mode));
            Scenario.Record(game,watch:mode=="conflict");
            return (game,new RosterAiReadinessInputs(mode));
        }

        internal static bool AtRosterAiReadinessCut(Duel game,RosterAiReadinessInputs inputs,string mode)
        {
            var mixed=mode=="mixed";
            var expected=mixed ? new RidgeRoster(MatchFixtures.People(4,mixed:true)) :
                RidgeRoster.Pair(Side.Custodians,Side.FarShore,true);
            return inputs.Mode==mode && game.Solo!=mixed && game.Tick==0 && !game.StagedSource &&
                game.Winner==RidgeOutcome.Playing && game.ActiveMask==game.Participants.All &&
                game.Participants.SameAs(expected) && game.CanWatch==(mode=="conflict") &&
                game.Config.Equals(mixed ? MatchFixtures.Rules(4) : RidgeConfig.Standard) &&
                Enumerable.Range(0,game.SeatCount).All(seat=>game.View(seat).Plan==0 && !game.View(seat).DeploymentConflict);
        }

        // A delayed human can leave the host at tick zero for many polls.
        // Count the journal itself, including refused attempts, before stepping.
        private static void ControllerReadiness()
        {
            foreach(string mode in new[]{"solo","mixed"})
            {
                string id=RosterAiReadinessId(mode);
                var (game,_)=Scenario.Situation.Load<RosterAiReadinessInputs>(id,startGameplay:false);
                using var history=game.Recording!;
                var bots=Enumerable.Range(0,game.SeatCount).Where(seat=>
                    game.Participants[seat].Controller==RidgeController.Computer).ToArray();
                using(Scenario.TimedGameplay(game,mode+"-waiting"))
                    for(int i=0;i<game.Config.ThinkTicks;i++) game.ThinkControllers();
                var waiting=history.Capture();
                Require(!game.AllActiveSeatsReady && bots.Length>0 && waiting.Inputs.Select(i=>i.Seat).SequenceEqual(bots) &&
                    waiting.Inputs.All(i=>i.Tick==0 && i.Origin==InputOrigin.Controller &&
                        i.Order.Action==Maneuver.Commit && i.Accepted),"Repeated or missing AI readiness during deployment");
                var restored=waiting.Fork(0);
                using(var resumed=Scenario.Record(restored))
                {
                    Scenario.Situation.CompareBranch(id,restored,"restored-ready");
                    using var timed=Scenario.TimedGameplay(restored,mode+"-restored-ready");
                    restored.ThinkControllers();
                    Require(resumed.InputCount==0 && restored.SaveState().SequenceEqual(game.SaveState()),
                        "Restoring a committed AI triggered a new attempt");
                }
                int next;
                using(Scenario.TimedGameplay(game,mode+"-opening"))
                {
                    Require(!game.Submit(bots[0],Ready,InputOrigin.Controller) && history.InputCount==bots.Length+1 &&
                        !history.Input(bots.Length).Accepted,"An explicit refused order disappeared from the journal");
                    ReadyHumans(game);
                    game.ThinkControllers();
                    Require(game.AllActiveSeatsReady && history.InputCount==game.SeatCount+1,
                        "Ready controllers resubmitted before the first live step");
                    game.Step();
                    if(game.Solo)
                    {
                        int field=GridField("thinkTicks");
                        Order(game,0,Maneuver.Tune,field,RidgeConfig.Setting(field).Min,game.ConfigRevision);
                    }
                    next=game.Tick+(game.Solo ? game.Config.ThinkTicks : 0);
                    while(game.Tick<=next) { game.ThinkControllers(); game.Step(); }
                }
                using var verification=Scenario.TimingVerification();
                var match=history.Capture();
                foreach(int seat in bots)
                    Require(match.Inputs.Any(i=>i.Tick==1 && i.Seat==seat && i.Origin==InputOrigin.Controller &&
                        i.Accepted && i.Order.Action!=Maneuver.Commit) && match.Inputs.Any(i=>i.Tick==next &&
                        i.Seat==seat && i.Origin==InputOrigin.Decision),"AI missed opening work or configured planning time");
                match.Verify();
                Require(match.Fork(game.Tick).SaveState().SequenceEqual(game.SaveState()),"Readiness replay changed");
            }

            // Deliberately stage the same blocked joint deployment as CrewCommitClearance.
            var (conflict,_)=Scenario.Situation.Load<RosterAiReadinessInputs>(RosterAiReadinessId("conflict"),startGameplay:false);
            var worker=conflict.View(0).Units.First(c=>c.Kind==Hull.Worker);
            var hq=conflict.View(1).Layout.Structures.Single();
            conflict.StageCrowdedFounder(worker.Id,hq.X+hq.HalfX+hq.Scale.Wall(worker.Kind),hq.Y);
            using var conflictTiming=Scenario.TimedGameplay(conflict,"conflict-recommit");
            conflict.ThinkControllers();
            Scenario.Order(conflict,0,Ready);
            Require(!conflict.AllActiveSeatsReady && conflict.View(0).DeploymentConflict && conflict.View(1).Plan==0,
                "Joint conflict failed to release readiness");
            Scenario.Order(conflict,0,new Directive(Maneuver.FoundHome,worker.Id,worker.X,worker.Y,flags:OrderFlags.Exact));
            conflict.ThinkControllers();
            Scenario.Order(conflict,0,Ready);
            Require(conflict.AllActiveSeatsReady,"AI failed to recommit after a joint conflict");
        }

        // Synthetic forks of the ordinary shared opening before each obstruction.
        private static Duel OpenSharedHaulBoundary(string id,int tick,int applied,
            string parent="ROSTER_AI_ORDERS.OpeningIncome.SharedAssigned")
        {
            var dir=new DirectoryInfo(Path.GetFullPath(Path.Combine("Tests","Fixtures","Scenarios",id)));
            ScenarioCase.RequireUnlinked(dir);
            var leaves=dir.GetFileSystemInfos();
            if(leaves.Any(f=>(f.Attributes&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0) ||
                !leaves.Select(f=>f.Name).OrderBy(name=>name,StringComparer.Ordinal)
                    .SequenceEqual(new[]{"original.rcm","source.json"}))
                throw new InvalidDataException("Incomplete or unlisted shared opening boundary source.");
            byte[] bytes=ScenarioFiles.Read(Path.Combine(dir.FullName,"original.rcm"),1<<20);
            var expected=ScenarioFiles.Json(new
            {
                format=1,origin="simulator-generated",recipe=id,seed=68231,tick,
                parent,applied,
                archiveSha256=ScenarioFiles.Hash(bytes).ToLowerInvariant()
            });
            if(ScenarioFiles.Text(ScenarioFiles.Read(Path.Combine(dir.FullName,"source.json"),1<<20))!=expected)
                throw new InvalidDataException("Changed shared opening boundary source.");
            var cut=RecordedMatch.Read(bytes);
            Require(!cut.Staged && cut.Seed==68231 && cut.StartTick==tick && cut.EndTick==tick && cut.InputCount==0,
                "Shared opening boundary must be a pure single-cursor cut");
            return cut.Open(tick,0).VerifiedGame;
        }

        private static void SharedHaulBoundary()
        {
            const string id="shared-opening-haul";
            var game=OpenSharedHaulBoundary(id,388,147);
            using var evidence=Scenario.Record(game,origin:id);
            Scenario.StartTimedGameplay(game);
            Duel.CheckSharedHaulBoundary(game);
            Console.WriteLine("PASS Shared opening bend from tick 388 through 420 with both active claims and paid cargo intact");
        }

        private static void SharedApproach(bool reversed)
        {
            string id=reversed ? "shared-approach-reversed" : "shared-approach-assigned";
            string parent=reversed ? "ROSTER_AI_ORDERS.OpeningIncome.SharedReversed" :
                "ROSTER_AI_ORDERS.OpeningIncome.SharedAssigned";
            var game=OpenSharedHaulBoundary(id,366,142,parent);
            using var evidence=Scenario.Record(game,watch:true,origin:id);
            Scenario.StartTimedGameplay(game);
            Duel.CheckSharedHaulApproach(game,reversed);
            using var verification=Scenario.TimingVerification();
            Require(evidence.Capture().Inputs.Any(row=>row.Origin==InputOrigin.Decision &&
                row.Seat==(reversed ? 6 : 1) && row.Tick>366),
                "The shared approach missed the fresh controller's scheduled decisions");
        }

        private static void SharedReturnBend()
        {
            const string id="shared-return-bend";
            var game=OpenSharedHaulBoundary(id,748,205);
            using(Scenario.TimingVerification()) game.CheckSharedReceivingClaim();
            using var evidence=Scenario.Record(game,origin:id);
            Scenario.StartTimedGameplay(game);
            Duel.CheckSharedReturnBend(game);
            Console.WriteLine("PASS Shared return bend from tick 748 through 780 with both legal claims and original cargo intact");
        }

        internal static void RosterAIOrders() => Checks.RunFamilies("ROSTER_AI_ORDERS");

        internal static IEnumerable<Checks.Family> RosterAIOrderFamilies()
        {
            yield return new("ControllerReadiness",ControllerReadiness);
            yield return new("SharedHaulBoundary",SharedHaulBoundary);
            yield return new("SharedReturnBend",SharedReturnBend);
            yield return new("SharedApproachAssigned",()=>SharedApproach(reversed:false));
            yield return new("SharedApproachReversed",()=>SharedApproach(reversed:true));
            yield return new("OpeningIncome.IndependentAssigned",()=>OpeningIncome(shared:false,reversed:false));
            yield return new("OpeningIncome.IndependentReversed",()=>OpeningIncome(shared:false,reversed:true));
            yield return new("OpeningIncome.SharedAssigned",()=>OpeningIncome(shared:true,reversed:false));
            yield return new("OpeningIncome.SharedReversed",()=>OpeningIncome(shared:true,reversed:true));
            yield return new("RosterOpeningOrders",RosterOpeningOrders);
            yield return new("RosterOpeningOrders.Yard",RosterYardOpeningOrders);
            yield return new("BotFocus",BotFocus);
        }

        private static void RosterYardOpeningOrders()
        {
            var (yard,yardInputs)=Scenario.Situation.Load<RosterAiOpeningInputs>(RosterAiOpeningId("yard"),startGameplay:false);
            var (yardHistory,yardReplay)=OrderHistory(yard,yardInputs,2);
            BuilderPickupOrders(yard.Deployment!,yardHistory,yardInputs,yardReplay.VerifiedGame.CheckpointTerrain.DepositGround());
            OccupiedOpening(yard);
            string companion=RosterAiOpeningId("bots");
            var (bots,inputs)=Scenario.Situation.Load<RosterAiOpeningInputs>(companion,startGameplay:false,
                openingTerrain:yard.CheckpointTerrain,compareRecording:false);
            Scenario.Situation.CompareDirect(companion,inputs,bots,"yard-opening-pair",()=>
            {
                SameOpening(yard.Deployment!,bots.Deployment!);
                return (BitConverter.GetBytes(bots.CheckpointTerrain.SurveyStamp),0);
            },validEndReport:true);
        }

        private static void RosterOpeningOrders()
        {
            var (guard,guardInputs)=Scenario.Situation.Load<RosterAiOpeningInputs>(RosterAiOpeningId("guard"),startGameplay:false);
            GuardBerthOrders(guard,guardInputs);
            var (bots,botInputs)=Scenario.Situation.Load<RosterAiOpeningInputs>(RosterAiOpeningId("bots"),startGameplay:false);
            var (opening,botReplay)=OrderHistory(bots,botInputs,2);
            CheckControllerOrders(opening,botReplay.VerifiedGame.CheckpointTerrain.DepositGround(),allBots:true);
            // Repeat the same legal starts with human and computer seats.
            var (mixed,_)=Scenario.Situation.Load<RosterAiOpeningInputs>(RosterAiOpeningId("mixed"),startGameplay:false,
                openingTerrain:bots.CheckpointTerrain);
            SameOpening(bots.Deployment!,mixed.Deployment!);
            using(var history=mixed.Recording!)
            {
                using(Scenario.TimedGameplay(mixed,"opening-mixed"))
                {
                    ReadyHumans(mixed);
                    mixed.WatchTick();
                    mixed.WatchTick();
                }
                using var verification=Scenario.TimingVerification();
                var (match,replay)=Scenario.ReplayExport(mixed,history,mixed.CheckpointTerrain.DepositGround());
                CheckControllerOrders(match,replay.VerifiedGame.CheckpointTerrain.DepositGround(),allBots:false);
            }

            Console.WriteLine("PASS 100 active mobiles across eight AI seats, mixed controllers and private orders");
        }

        private static void SameOpening(RidgeDeployment first,RidgeDeployment second)
        {
            Require(first.Map.SameSurvey(second.Map) && first.Map.SameDeposits(second.Map) &&
                Enumerable.Range(0,first.Roster.Count).All(i=>first[i].Equals(second[i])),
                "Opening variants changed the original occupied survey");
        }

        private static void BotFocus()
        {
            var first=BotFocus(sameCloser:true,hiddenDirection:1);
            var hidden=BotFocus(sameCloser:true,hiddenDirection:-1);
            Require(first.Report.SequenceEqual(hidden.Report) && first.Commands.SequenceEqual(hidden.Commands) &&
                first.Memory.SequenceEqual(hidden.Memory),"Unseen movement influenced AI orders or memory");
            BotFocus(sameCloser:false,hiddenDirection:1);
            Console.WriteLine("PASS multi-hostile focus, actual strike, and unchanged private orders and memory under hidden movement");
        }

        // Drive order checks with a compact live opening. Use the same
        // current deployment and both controllers' real knowledge. Only the
        // mixed traffic and the explicitly identified control actors are staged.
        private const int MixedOpeningMobiles=32*RidgeCapacity.Participants;
        private const int GuardPreferredBerth=3;

        internal sealed record RosterAiOpeningInputs(string Mode,int Mobiles,int GuardSeat);

        private static string RosterAiOpeningId(string mode) => $"roster-ai-opening-{mode}";

        // Preparation reuses the just-authored survey only with its exact
        // immutable scale instance. Cold reads use the same declared scale.
        private static readonly Lazy<RidgeScaleSnapshot> GuardOpeningScale=
            new(()=>RidgeScale.Default.With(new RidgeScaleEdit("FS-Patrol",depth:1700)));

        internal static RidgeScaleSnapshot RosterAiOpeningScale(string mode) =>
            mode=="guard" ? GuardOpeningScale.Value : RidgeScale.Default;

        private static RidgeConfig OpeningOrderRules()
        {
            const int n=RidgeCapacity.Participants;
            var init=MatchFixtures.Rules(n);
            Require(init.TrySet(RidgeConfig.IndexOf("capacity"),MixedOpeningMobiles/n,out var cfg),"Mixed order capacity");
            return cfg;
        }

        private static RidgeRoster OpeningOrderRoster(bool mixed)
        {
            const int count=RidgeCapacity.Participants;
            return new RidgeRoster(MatchFixtures.People(count,mixed:mixed,computers:!mixed,teamSize:count/2));
        }

        private static int OpeningOrderMobiles(string mode) => mode switch
        {
            "yard" or "guard" => MixedOpeningMobiles,
            "bots" => 100,
            "mixed" => 0,
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };

        internal static (Duel Game,RosterAiOpeningInputs Inputs) AuthorRosterAiOpening(string mode)
        {
            int active=OpeningOrderMobiles(mode);
            var rules=OpeningOrderRules();
            Require(RidgeMap.TryRollBoard(IncomeSeed,true,rules.CoverCount,null,out var map),"Order survey");
            var host=new RidgeDeployment(OpeningOrderRoster(false),Scenario.Situation.Proposals(map),rules);
            if(mode=="guard")
            {
                var (opening,seat)=GuardOpening(host,active);
                Scenario.Record(opening,watch:true);
                return (opening,new RosterAiOpeningInputs(mode,active,seat));
            }
            if(mode=="mixed") host=RidgeDeployment.Restore(OpeningOrderRoster(true),host.Map,rules,
                Enumerable.Range(0,host.Roster.Count).Select(i=>host[i]).ToArray());
            var game=new Duel(host);
            if(active>0)
            {
                game.WatchTick();
                game.StageWatchRoster(active,false);
            }
            if(mode=="yard") ArrangeBuilderWitness(game);
            Scenario.Record(game,watch:true);
            return (game,new RosterAiOpeningInputs(mode,active,-1));
        }

        internal static bool AtRosterAiOpeningCut(Duel game,RosterAiOpeningInputs inputs,string mode)
        {
            bool staged=mode!="mixed";
            if(inputs.Mode!=mode || inputs.Mobiles!=OpeningOrderMobiles(mode) || game.Tick!=(staged ? 1 : 0) ||
                game.StagedSource!=staged || game.AllActiveSeatsReady!=staged || game.Solo || !game.CanWatch ||
                game.SourceSeed!=IncomeSeed || game.Winner!=RidgeOutcome.Playing || game.ActiveMask!=game.Participants.All ||
                !game.Participants.SameAs(OpeningOrderRoster(!staged)) || !game.Config.Equals(OpeningOrderRules()) ||
                game.Scale.PhysicalRevision!=RosterAiOpeningScale(mode).PhysicalRevision) return false;
            return mode=="guard"
                ? game.IsParticipantSeat(inputs.GuardSeat) && game.Participants[inputs.GuardSeat].Faction==Side.FarShore &&
                    GuardBerthWitness(game.View(inputs.GuardSeat),game.Deployment!.Home(inputs.GuardSeat).Site)
                : inputs.GuardSeat==-1;
        }

        private static (RecordedMatch Match,MatchCursor End) OrderHistory(Duel game,RosterAiOpeningInputs inputs,
            int ticks,string? branch=null)
        {
            game.CheckWatchOpening(inputs.Mobiles);
            long damage=game.WatchDamage;
            using var trace=game.Recording!;
            using(Scenario.TimedGameplay(game,branch??"opening-"+inputs.Mode))
                for(int i=0;i<ticks;i++) game.WatchTick();
            using var verification=Scenario.TimingVerification();
            var (match,end)=Scenario.ReplayExport(game,trace,game.CheckpointTerrain.DepositGround());
            Require(match.StagedAtStart && match.StartTick==1 && match.EndTick==1+ticks &&
                game.WatchDamage>damage && match.Inputs.All(r=>r.Origin is InputOrigin.Controller or InputOrigin.Decision),
                "Mixed order check lacks active controlled forces");
            return (match,end);
        }

        private static MatchCursor OpenOrderHistory(RecordedMatch history,RidgeMap ground,int tick,int applied=-1) =>
            history.Timeline.Open(history.Timeline.At(tick,applied),ground);

        private static int BuilderFreePickups(DuelView view,Contact worker)
        {
            var ground=view.Layout;
            int seam=RidgeLayout.HomeNode(view.HomePad);
            long gap=ground.Scale.Gap(Hull.Worker,Hull.Worker);
            return Enumerable.Range(0,RidgeLayout.SlotCount).Select(i=>ground.PickupAt(seam,i))
                .Count(p=>!ground.Blocked(p.X,p.Y) &&
                    (long)(p.X-worker.TargetX)*(p.X-worker.TargetX)+(long)(p.Y-worker.TargetY)*(p.Y-worker.TargetY)>=gap*gap);
        }

        // The nominal ore draw can put every defensive tower's construction
        // stand outside the working row. Move one existing hostile Patrol to
        // a lawful approach to exercise defending the intake. A disposable
        // fork qualifies the paid builder's physical stand only. The saved
        // situation stays before the decision and must still prove the actual
        // dispatch, Gather count and all refusals in the live case.
        private static void ArrangeBuilderWitness(Duel game)
        {
            var checkpoint=game.CaptureCheckpoint();
            var reports=Enumerable.Range(0,game.SeatCount).Select(game.View).ToArray();
            bool WorkFaces(Duel fork)
            {
                var before=Enumerable.Range(0,fork.SeatCount).Select(fork.View).ToArray();
                using var decision=fork.Record();
                fork.ThinkControllers(watch:true);
                for(int i=0;i<decision.InputCount;i++)
                {
                    var row=decision.Input(i);
                    if(!row.Accepted || row.Origin!=InputOrigin.Controller || row.Order.Action!=Maneuver.PlaceTower) continue;
                    var report=before[row.Seat];
                    var worker=report.ReportedContact(row.Order.Unit)!;
                    var builder=fork.View(row.Seat).ReportedContact(row.Order.Unit)!;
                    if(BuilderFreePickups(report,worker)==RidgeLayout.SlotCount &&
                        BuilderFreePickups(report,builder) is >0 and <RidgeLayout.SlotCount) return true;
                }
                return false;
            }
            bool TryStand(int foe=0,(int X,int Y) point=default)
            {
                bool overlaps=false;
                Scenario.Isolated(()=>
                {
                    var trial=checkpoint.Restore();
                    if(foe!=0) trial.StageReach(foe,point);
                    overlaps=WorkFaces(trial);
                });
                return overlaps;
            }
            if(TryStand()) return;

            int range=game.Config.Reach(Hull.Patrol);
            var actors=reports.SelectMany(v=>v.Units.Where(c=>c.Seat==v.Seat && c.Kind==Hull.Patrol)).ToArray();
            foreach(var report in reports)
            {
                var home=game.Deployment!.Home(report.Seat).Site;
                int node=RidgeLayout.HomeNode(report.HomePad);
                var pickup=report.Layout.PickupAt(node,RidgeLayout.SlotCount/2);
                int facing=Math.Sign(pickup.Y-home.Y);
                if(facing==0) facing=1;
                var foe=actors.Where(c=>report.Hostile(c.Seat))
                    .OrderBy(c=>Battlefield.Length(c.X-home.X,c.Y-home.Y)).First();
                foreach(int dx in new[]{range,-range,range*3/2,-range*3/2})
                foreach(int y in new[]{home.Y+facing*range/2,home.Y+facing*range,
                    pickup.Y+facing*range,pickup.Y+facing*(range*3/2)}.Distinct())
                {
                    var point=(X:home.X+dx,Y:y);
                    if(!game.PressureStand(foe.Id,point.X,point.Y) || !TryStand(foe.Id,point)) continue;
                    game.StageReach(foe.Id,point);
                    return;
                }
            }
            throw new InvalidOperationException("No lawful defensive approach put the tower builder across part of a home pickup row.");
        }

        private static (MatchInput Row,int Index,Contact Builder) PickupTower(RidgeDeployment host,RecordedMatch history,
            RidgeMap ground)
        {
            // A seat number says nothing about the work stand. Find an
            // opening order that actually places a builder across a pickup.
            var opening=history.Inputs.Select((r,i)=>(r,i)).Where(p=>p.r.Tick==history.StartTick &&
                p.r.Origin==InputOrigin.Controller).ToArray();
            var reader=OpenOrderHistory(history,ground,history.StartTick,0);
            foreach(var (row,index) in opening)
            {
                if(row.Order.Action!=Maneuver.PlaceTower || !row.Accepted) continue;
                reader.Seek(history.StartTick,index);
                var prior=reader.Game.View(row.Seat);
                reader.Seek(history.StartTick,index+1);
                var stand=reader.Game.View(row.Seat).ReportedContact(row.Order.Unit)!;
                var original=prior.ReportedContact(row.Order.Unit)!;
                int available=BuilderFreePickups(prior,stand);
                if(BuilderFreePickups(prior,original)==RidgeLayout.SlotCount &&
                    available>0 && available<RidgeLayout.SlotCount) return (row,index,stand);
            }
            throw new InvalidOperationException($"No opening tower stand intersects usable work faces on {host.Map.Code}");
        }

        // Preserve the overrun witness. On the same ground, reinforce the
        // intake without moving the enemy, builder, site or pickup faces.
        private static void BuilderPickupOrders(RidgeDeployment host,RecordedMatch overrun,RosterAiOpeningInputs inputs,
            RidgeMap ground)
        {
            var blocked=PickupTower(host,overrun,ground);
            int seat=blocked.Row.Seat;
            var defended=OpenOrderHistory(overrun,ground,overrun.StartTick,0).VerifiedGame;
            var view=defended.View(seat);
            int home=RidgeLayout.HomeNode(view.HomePad);
            var deposit=view.Layout.Site(home);
            var ordersAtRisk=overrun.Inputs.Where(row=>row.Tick==overrun.StartTick &&
                row.Origin==InputOrigin.Controller && row.Seat==seat).ToArray();
            bool AnsweredThreat(MatchInput row)
            {
                if(!row.Accepted || row.Order.Action!=Maneuver.Attack ||
                    view.ReportedContact(row.Order.X) is not Contact enemy ||
                    !view.Hostile(enemy.Seat) || enemy.Kind!=Hull.Patrol) return false;
                int range=view.Config.Reach(enemy.Kind)+
                    FrontierCampus.ReactionSeconds*view.Config.Speed(enemy.Kind,view.FactionOf(enemy.Seat));
                return RidgeTargeting.PointLine(enemy,deposit.X,deposit.Y).Square<=(long)range*range;
            }
            Require(ordersAtRisk.Any(AnsweredThreat) &&
                ordersAtRisk.All(row=>row.Order.Action!=Maneuver.Gather || row.Order.X!=home),
                "An observed armed threat did not suppress gathering at the overrun home");
            var attack=overrun.Inputs.Select((row,index)=>(row,index))
                .First(p=>p.row.Tick==overrun.StartTick && p.row.Seat==seat &&
                    p.row.Origin==InputOrigin.Controller && AnsweredThreat(p.row) &&
                    view.ReportedContact(p.row.Order.Unit) is { Speed: >0 });
            int hostile=attack.row.Order.X;
            var enemy=view.ReportedContact(hostile)!;
            var armed=OpenOrderHistory(overrun,ground,overrun.StartTick,attack.index+1).VerifiedGame.View(seat);
            Require(view.ReportedContact(attack.row.Order.Unit)!.AttackId!=hostile &&
                armed.ReportedContact(attack.row.Order.Unit) is { State:Work.Attack } attacker &&
                attacker.AttackId==hostile && armed.ReportedContact(hostile)!=null,
                "The dense opening did not turn a visible hostile into an actual attack assignment");

            int side=Math.Sign(deposit.X-blocked.Row.Order.X);
            if(side==0) side=1;
            int guardRange=view.Config.Reach(Hull.Patrol);
            var escort=view.Units.Where(c=>c.Seat==seat && c.Kind==Hull.Patrol)
                .OrderBy(c=>Battlefield.Length(c.X-deposit.X,c.Y-deposit.Y)).Take(2).ToArray();
            Require(escort.Length==2,"Missing guards to defend the home pickup");
            for(int i=0;i<escort.Length;i++)
            {
                int x=deposit.X+side*(guardRange*5/3),y=deposit.Y+guardRange/2+i*guardRange/3;
                Require(defended.PressureStand(escort[i].Id,x,y),"No lawful flank for the defending guards");
                defended.StageReach(escort[i].Id,(x,y));
            }
            _=Scenario.Record(defended,watch:true);
            Scenario.Situation.CompareBranch(RosterAiOpeningId("yard"),defended,"defended-pickup");
            var (covered,_)=OrderHistory(defended,inputs,2,"defended-pickup");
            var coveredTower=PickupTower(host,covered,ground);
            Require(SameTower(coveredTower),"Reinforcing the home pickup changed the accepted tower or its work stand");
            var exposed=covered.Inputs.Select((row,index)=>(row,index)).Where(p=>p.row.Tick==covered.StartTick &&
                p.row.Seat==seat && p.row.Order.Action==Maneuver.Gather && p.row.Order.X==home).ToArray();
            Require(exposed.Length>0 && exposed.All(p=>!p.row.Accepted),
                "A supported but still exposed pickup did not exercise the host refusal");
            var refusal=OpenOrderHistory(covered,ground,covered.StartTick,exposed[0].index).VerifiedGame;
            using(var control=Scenario.Record(refusal,watch:true,openingTerrain:ground))
            {
                Scenario.Situation.CompareBranch(RosterAiOpeningId("yard"),refusal,"threatened-pickup-refusal");
                using(Scenario.TimedGameplay(refusal,"threatened-pickup-refusal"))
                    refusal.CheckBuilderPickupThreat(seat,exposed[0].row.Order.Unit,home,hostile);
            }

            // Move the same hostile along the same flank. Workers and the
            // accepted tower stay put while the pickup approach can clear.
            var clear=OpenOrderHistory(covered,ground,covered.StartTick,0).VerifiedGame;
            var direction=Math.Sign(enemy.X-host.Home(seat).Site.X);
            if(direction==0) direction=side;
            clear.StageReach(hostile,(enemy.X+direction*guardRange,enemy.Y));
            Require(clear.View(seat).ReportedContact(hostile)!=null,"The relocated patrol disappeared from the seat report");
            _=Scenario.Record(clear,watch:true);
            Scenario.Situation.CompareBranch(RosterAiOpeningId("yard"),clear,"clear-pickup");
            var (history,_)=OrderHistory(clear,inputs,2,"clear-pickup");
            var tower=PickupTower(host,history,ground);
            Require(SameTower(tower),"Clearing the approach changed the accepted tower or its work stand");
            bool SameTower((MatchInput Row,int Index,Contact Builder) found) =>
                found.Row.Seat==seat && found.Row.Order.Same(blocked.Row.Order) &&
                (found.Builder.TargetX,found.Builder.TargetY)==(blocked.Builder.TargetX,blocked.Builder.TargetY);
            var opening=history.Inputs.Select((r,i)=>(r,i)).Where(p=>p.r.Tick==history.StartTick &&
                p.r.Origin==InputOrigin.Controller).ToArray();
            var orders=opening.Where(p=>p.r.Seat==seat).ToArray();
            var towers=orders.Where(p=>p.r.Order.Action==Maneuver.PlaceTower).ToArray();
            Require(towers.Length==1,
                $"Seat {seat} on {host.Map.Code} expected one tower order, found {towers.Length} in "+
                string.Join(",",orders.Select(p=>p.r.Order.Action).Distinct()));
            var reader=OpenOrderHistory(history,ground,history.StartTick,tower.Index);
            var before=reader.Game.View(seat);
            var worker=before.ReportedContact(tower.Row.Order.Unit)!;
            reader.Seek(history.StartTick,tower.Index+1);
            var game=reader.Game;
            var builder=game.View(seat).ReportedContact(worker.Id)!;
            int node=RidgeLayout.HomeNode(before.HomePad);
            int free=BuilderFreePickups(before,builder);
            Require(tower.Row.Accepted && worker.State!=Work.Build && builder.State==Work.Build &&
                BuilderFreePickups(before,worker)==RidgeLayout.SlotCount && free>0 && free<BuilderFreePickups(before,worker),
                $"Missing tower stand across home pickups {node} {BuilderFreePickups(before,worker)} {free}");
            var gathers=orders.Where(p=>p.r.Order.Action==Maneuver.Gather && p.r.Order.X==node).ToArray();
            Require(gathers.Length==free && gathers.All(p=>p.i>tower.Index && p.r.Accepted),
                $"Defended home {node} expected {free} accepted pickup orders after the builder claim, found " +
                $"{gathers.Count(p=>p.r.Accepted)} accepted of {gathers.Length} requested");
            var ids=Enumerable.Range(0,host.Roster.Count);
            int teammate=ids.First(i=>i!=seat && host.Roster[i].Team==host.Roster[seat].Team);
            game.CheckBuilderAccess(before,worker,teammate,false);
            game.CheckBuilderClaims(before,worker,node,free);
            reader.Seek(history.StartTick,gathers[^1].i+1);
            var full=reader.Game;
            var unobserved=full.View(seat);
            // All founding hands can be booked when exactly one face is
            // blocked. The staged reserve marches hold no harvest or paid job.
            var spare=unobserved.Units.Where(c=>c.Seat==seat && c.Kind==Hull.Worker &&
                c.NodeId<0 && c.Cargo==0 && !c.Placement && c.State is Work.Idle or Work.Move)
                .OrderBy(c=>c.State!=Work.Idle).ThenBy(c=>c.Id).FirstOrDefault() ??
                throw new InvalidOperationException("No unbooked reserve worker for the extra pickup request");
            // Only the staging authority may locate an undiscovered deposit.
            // The worker still has to see it before the seat can order work.
            var field=full.ResourceFixtureMap;
            var alternate=(from id in Enumerable.Range(0,field.DrySites)
                let type=field.DepositClass(id).Type
                where type!=0 && !RidgeLayout.IsRare(type) && field.Active(full.Config,id) &&
                    !unobserved.KnownSeam(id)
                from i in Enumerable.Range(0,RidgeLayout.SlotCount)
                let p=field.PickupAt(id,i)
                where full.OpenForStage(spare.Id,p.X,p.Y)
                select (id,p)).First();
            full.StageReach(spare.Id,alternate.p);
            Require(full.View(seat).ReportedContact(spare.Id) is { State: Work.Idle, NodeId: -1, Cargo: 0 },
                "The extra worker arrived with a prior claim");
            using(var probe=Scenario.Record(full,watch:true))
            {
                Scenario.Situation.CompareBranch(RosterAiOpeningId("yard"),full,"alternate-pickup");
                using(Scenario.TimedGameplay(full,"alternate-pickup"))
                {
                    full.Step();
                    var seen=full.View(seat);
                    Require(seen.Observed(alternate.id) && RidgeStanding.SupplyReason(seen,alternate.id).Length==0 &&
                        seen.ReportedContact(worker.Id)!.State==Work.Build &&
                        !full.Apply(seat,new Directive(Maneuver.Gather,spare.Id,node)) &&
                        full.Apply(seat,new Directive(Maneuver.Gather,spare.Id,alternate.id)),
                        "Builder pickup changed host acceptance or alternate visibility");
                }
                using var verification=Scenario.TimingVerification();
                Scenario.ReplayExport(full,probe,ground);
            }
            var people=ids.Select(i=>{
                var p=host.Roster[i];
                int grant=i==teammate ? 1<<seat : 0;
                return new RidgeParticipant(i,p.Team,p.Faction,RidgeController.Human,sight:grant,control:grant);
            });
            var setup=RidgeDeployment.Restore(new RidgeRoster(people.ToArray()),host.Map,host.Config,ids.Select(i=>host[i]).ToArray());
            var allies=new Duel(setup);
            using var shared=Scenario.Record(allies);
            Scenario.Situation.CompareBranch(RosterAiOpeningId("yard"),allies,"shared-builder");
            CommitRoster(allies);
            var own=allies.View(seat);
            using(Scenario.TimedGameplay(allies,"shared-builder"))
            {
                Require(allies.Apply(seat,tower.Row.Order),"Missing shared construction control");
                allies.CheckBuilderAccess(own,own.ReportedContact(worker.Id)!,teammate,true);
            }
            using var sharedVerification=Scenario.TimingVerification();
            Scenario.ReplayExport(allies,shared,allies.CheckpointTerrain.DepositGround());
            Console.WriteLine($"PASS shared work stand blocks {RidgeLayout.SlotCount-free} pickups, accepted alternate {alternate.id}");
        }

        // Use the same occupied ground with the ordinary founding cohort.
        // The dense attack roster already exceeds the launch strength.
        // Put three founding workers in the local guards' preferred berths.
        private static void OccupiedOpening(Duel yard)
        {
            var (game,_)=Scenario.Situation.Load<RosterAiOpeningInputs>(RosterAiOpeningId("mixed"),
                startGameplay:false,openingTerrain:yard.CheckpointTerrain);
            SameOpening(yard.Deployment!,game.Deployment!);
            using var trace=game.Recording!;
            ReadyHumans(game);
            game.WatchTick();
            Require(game.Tick==1 && game.AllActiveSeatsReady,"Missing ordinary deployed garrison");
            int seat=Enumerable.Range(0,game.SeatCount).First(i=>
            {
                if(game.Participants[i].Controller!=RidgeController.Computer) return false;
                var home=game.Deployment!.Home(i);
                var first=home.Crew[RidgeLayout.SlotCount+1];
                return first==home.Site.Muster(1) && Enumerable.Range(2,game.Config.StartingGuards-1)
                    .All(slot=>{
                        var spot=home.Site.Muster(slot);
                        return RidgeConvoy.Fits(game.OccupiedFixtureGround,Hull.Worker,spot.X,spot.Y);
                    });
            });
            var site=game.Deployment!.Home(seat).Site;
            var crew=game.View(seat).Units.Where(c=>c.Seat==seat).ToArray();
            var guards=crew.Where(c=>c.Kind==Hull.Patrol).Take(game.Config.StartingGuards).ToArray();
            var workers=crew.Where(c=>c.Kind==Hull.Worker && c.State==Work.Idle).Take(guards.Length).ToArray();
            Require(guards.Length==3 && workers.Length==guards.Length &&
                (guards[0].X,guards[0].Y)==site.Muster(1),"Missing founding patrol and idle workers");
            var flank=Enumerable.Range(RidgeLayout.SlotCount+1,RidgeLayout.BerthCount-RidgeLayout.SlotCount-1)
                .Select(site.Muster).First(p=>game.OpenForStage(guards[0].Id,p.X,p.Y));
            game.StageReach(guards[0].Id,flank);
            for(int i=0;i<workers.Length;i++) game.StageReach(workers[i].Id,site.Muster(i+1));

            // Independent scan of the frozen bodies. Subsequent guards
            // must skip the previous guards' accepted orders as well.
            var view=game.View(seat);
            var roster=RidgeRecruitment.From(view);
            Require(roster.Occupied<roster.MobileLimit,
                "Local garrison fixture started with the assault roster");
            var open=Enumerable.Range(1,RidgeLayout.BerthCount-1).Where(slot=>
            {
                var p=site.Muster(slot);
                return RidgeConvoy.Fits(view.Layout,Hull.Patrol,p.X,p.Y) &&
                    view.Units.Where(c=>RidgeStats.Mobile(c.Kind)).All(c=>
                    {
                        long dx=(long)c.X-p.X,dy=(long)c.Y-p.Y,gap=game.Scale.Gap(Hull.Patrol,c.Kind);
                        return dx*dx+dy*dy>=gap*gap;
                    });
            }).Take(guards.Length).ToArray();
            Require(open.Length==guards.Length && open[0]>guards.Length,"Missing clear substitute berths");
            using(Scenario.TimedGameplay(game,"occupied-berths"))
                game.ThinkSelectedControllers(new[]{seat});
            using var verification=Scenario.TimingVerification();
            var (response,_)=Scenario.ReplayExport(game,trace,game.CheckpointTerrain.DepositGround());
            for(int i=0;i<guards.Length;i++)
            {
                int preferred=i+1,id=guards[i].Id;
                var target=site.Muster(open[i]);
                var orders=response.Inputs.Where(r=>r.Tick==game.Tick && r.Seat==seat &&
                    r.Origin==InputOrigin.Controller && r.Order.Unit==id && r.Order.Action==Maneuver.March).ToArray();
                Require(view.Units.Any(c=>c.Id==workers[i].Id && c.State==Work.Idle &&
                        (c.X,c.Y)==site.Muster(preferred)) && orders.Length==1 && orders[0].Accepted &&
                    (orders[0].Order.X,orders[0].Order.Y)==target,
                    $"Seat {seat} guard {id} expected substitute {open[i]} at {target}, got "+
                    string.Join(",",orders.Select(r=>$"{r.Order.X}/{r.Order.Y}/{r.Accepted}")));
            }
            Console.WriteLine($"PASS guards avoided occupied work berths, accepted {string.Join(",",open)}");
        }

        // Choose a legal founding position where the station centre clears
        // the deposit by one millimetre at point clearance. A turning patrol
        // needs more room. The board and authority still validate the entire
        // occupied proposal, including distinct working pickup/return lanes.
        private static (Duel Game,int Seat) GuardOpening(RidgeDeployment host,int active)
        {
            // With stock dimensions the wall and point clearances coincide.
            // A 1.7 m Far Shore hull makes a 1.2 m wall sweep while the
            // standard 2.3 m muster spacing still admits both guards.
            var scale=RosterAiOpeningScale("guard");
            Require(scale.Wall(Hull.Patrol)>RidgeLayout.Clearance,"Missing larger patrol control");
            var field=FixtureDeposits(host.Map,host.Map.Survey.WithScale(scale));
            var assigned=new RidgeDeployment(host.Roster,field,host.Config);
            var ground=assigned.Map.WithActiveDeposits(host.Config);
            var starts=Enumerable.Range(0,host.Roster.Count).Select(i=>assigned[i]).ToArray();
            const int preferred=GuardPreferredBerth,startBerth=5,next=6;
            for(int seat=0;seat<starts.Length;seat++)
            {
                if(host.Roster[seat].Faction!=Side.FarShore) continue;
                int pad=starts[seat].Pad,node=RidgeLayout.HomeNode(pad);
                var ore=ground.Site(node);
                int face=Math.Sign(ground.OpeningPickup(node,RidgeLayout.SlotCount/2).Y-ore.Y);
                var home=new RidgeSite(assigned.Home(seat).Site.Id,seat,Hull.Base,ore.X,ore.Y,scale:scale);
                int depth=Math.Abs(home.Muster(preferred).Y-home.Y);
                int offset=scale.DryOre(ore.Type).HalfY+RidgeLayout.Clearance+1;
                // Keep the clearance discriminator at the same depth.
                // Translating along the pickup row can leave the opposite
                // berth outside an unrelated bank or obstruction.
                foreach(int slot in Enumerable.Range(0,RidgeLayout.SlotCount).OrderBy(i=>Math.Abs(i-RidgeLayout.SlotCount/2)))
                {
                    var start=new RidgeStart(pad,ore.X+RidgeMap.Lane(slot,north:false),
                        ore.Y+face*(depth+offset),face>0 ? 0 : RidgeHeading.HalfTurn);
                    var proposal=RidgeHomestead.Survey(ground,seat,pad,host.Config,start.X,start.Y,start.Heading,home.Id);
                    var site=proposal.Site;
                    if(!proposal.Allowed || !proposal.Crew.Skip(1+RidgeLayout.SlotCount).Contains(site.Muster(preferred+1)) ||
                        !proposal.Crew.Skip(1+RidgeLayout.SlotCount).Contains(site.Muster(startBerth)) ||
                        proposal.Crew.Contains(site.Muster(next)) ||
                        !RidgeConvoy.Fits(ground,Hull.Patrol,site.Muster(next).X,site.Muster(next).Y)) continue;
                    starts[seat]=start;
                    RidgeDeployment setup;
                    try { setup=RidgeDeployment.Restore(host.Roster,assigned.Map,host.Config,starts); }
                    catch(ArgumentException) { continue; }
                    finally { starts[seat]=assigned[seat]; }

                    var game=new Duel(setup);
                    game.WatchTick();
                    game.StageWatchRoster(active,false);
                    var view=game.View(seat);
                    if(GuardBerthWitness(view,setup.Home(seat).Site)) return (game,seat);
                }
            }
            throw new Exception("No legal Far Shore opening for the guard wall clearance control");
        }

        private static bool GuardBerthWitness(DuelView view,RidgeSite site)
        {
            const int preferred=GuardPreferredBerth,start=5,next=6,earlier=2,sheltered=8;
            var bad=site.Muster(preferred);
            var goal=site.Muster(next);
            var origin=site.Muster(start);
            bool OwnGuard((int X,int Y) p)=>view.Units.Any(c=>c.Seat==view.Seat &&
                c.Kind==Hull.Patrol && (c.X,c.Y)==p);
            bool Fits((int X,int Y) p)=>RidgeConvoy.Fits(view.Layout,Hull.Patrol,p.X,p.Y);
            return view.Config.Fog && !view.Layout.Blocked(bad.X,bad.Y) && !Fits(bad) &&
                OwnGuard(site.Muster(preferred+1)) && OwnGuard(origin) &&
                view.Units.All(c=>(c.X,c.Y)!=goal) && Fits(goal) && Fits(site.Muster(earlier)) &&
                Fits(site.Muster(sheltered)) &&
                RidgeConvoy.Plan(view.Layout,Hull.Patrol,origin.X,origin.Y,goal.X,goal.Y)!=null;
        }

        private static void GuardBerthOrders(Duel opening,RosterAiOpeningInputs inputs)
        {
            const int preferred=GuardPreferredBerth,start=5,next=6,earlier=2;
            int seat=inputs.GuardSeat;
            string recipe=RosterAiOpeningId("guard");
            var (history,replay)=OrderHistory(opening,inputs,opening.Config.ThinkTicks+1);
            var ground=replay.VerifiedGame.CheckpointTerrain.DepositGround();
            var game=OpenOrderHistory(history,ground,history.StartTick,0).VerifiedGame;
            var view=game.View(seat);
            var site=game.Deployment!.Home(seat).Site;
            var guard=view.Units.Single(c=>c.Seat==seat && c.Kind==Hull.Patrol && (c.X,c.Y)==site.Muster(start));
            var bad=site.Muster(preferred);
            var goal=site.Muster(next);
            bool Taken(int slot) => view.Units.Any(c=>(c.X,c.Y)==site.Muster(slot));
            Require(GuardBerthWitness(view,site),
                $"Guard berth {bad} wall={game.Scale.Wall(guard.Kind)} blocked={view.Layout.Blocked(bad.X,bad.Y)} "+
                $"fits={RidgeConvoy.Fits(view.Layout,guard.Kind,bad.X,bad.Y)} "+
                $"occupied={Taken(preferred+1)}/{Taken(start)}/{Taken(next)}, goal={goal} "+
                $"fits={RidgeConvoy.Fits(view.Layout,guard.Kind,goal.X,goal.Y)}");
            var issued=history.Inputs.Where(row=>row.Origin==InputOrigin.Controller && row.Seat==seat &&
                row.Tick==history.StartTick && row.Order.Unit==guard.Id && row.Order.Action==Maneuver.March).ToArray();
            Require(issued.Length==1 && issued[0].Tick==history.StartTick && issued[0].Accepted && (issued[0].Order.X,issued[0].Order.Y)==goal,
                $"Expected accepted guard march to berth {next}, got "+
                string.Join(",",issued.Select(row=>$"{row.Order.X}/{row.Order.Y}/{row.Accepted}")));
            var neighbor=view.Units.Single(c=>c.Seat==seat && c.Kind==Hull.Patrol &&
                (c.X,c.Y)==site.Muster(preferred+1));
            var prior=history.Inputs.Where(row=>row.Origin==InputOrigin.Controller && row.Seat==seat &&
                row.Tick==history.StartTick && row.Order.Unit==neighbor.Id && row.Order.Action==Maneuver.March).ToArray();
            Require(prior.Length==1 && prior[0].Accepted && prior[0].Tick==history.StartTick &&
                (prior[0].Order.X,prior[0].Order.Y)==site.Muster(earlier),"Legal guard destination displaced");
            var after=OpenOrderHistory(history,ground,history.StartTick).VerifiedGame.View(seat).ReportedContact(guard.Id)!;
            Require((after.TargetX,after.TargetY)==goal && after.State==Work.Move,"Guard march did not install");
            GuardReconsideration(history,replay,ground,site,recipe,guard,neighbor,goal,site.Muster(earlier));
            GuardArrival(history,ground,guard,goal,contested:true);
            const int sheltered=8;
            GuardArrival(history,ground,guard,site.Muster(sheltered),contested:false);
            GuardPrivacy(history,ground,guard,goal);
            game.CheckGuardReservations(view,guard,site,preferred,next);
            // The host must still reject the unchanged bad destination.
            var signals=new System.Collections.Generic.List<RidgeRouteSignal>();
            game.RouteObserved+=(id,signal)=>{ if(id==guard.Id) signals.Add(signal); };
            using var control=Scenario.Record(game,watch:true);
            Scenario.Situation.CompareBranch(recipe,game,"guard-berth-admission");
            using(Scenario.TimedGameplay(game,"guard-berth-admission"))
                Require(!game.Apply(seat,new Directive(Maneuver.March,guard.Id,bad.X,bad.Y)) &&
                    signals.Contains(RidgeRouteSignal.DestinationInvalid) &&
                    game.Apply(seat,new Directive(Maneuver.March,guard.Id,goal.X,goal.Y)),
                    "Guard fix changed march validation");
            using var verification=Scenario.TimingVerification();
            Scenario.ReplayExport(game,control,ground);
            Console.WriteLine($"PASS guard clearance and occupied alternatives, berth {preferred} refused, {next} accepted");
        }

        private static void GuardReconsideration(RecordedMatch history,MatchCursor replay,RidgeMap ground,RidgeSite site,
            string recipe,Contact guard,
            Contact neighbor,(int X,int Y) goal,(int X,int Y) earlier)
        {
            int seat=guard.Seat, tick=history.EndTick-1;
            var orders=history.Inputs.Select((row,index)=>(row,index));
            var first=orders.First(x=>x.row.Tick==tick && x.row.Seat==seat &&
                x.row.Origin is InputOrigin.Controller or InputOrigin.Decision);
            var tower=history.Inputs.Single(row=>row.Tick==history.StartTick && row.Seat==seat &&
                row.Origin==InputOrigin.Controller && row.Order.Action==Maneuver.PlaceTower && row.Accepted);
            var clear=OpenOrderHistory(history,ground,tick,first.index).VerifiedGame;
            var before=clear.View(seat);
            int builderId=tower.Order.Unit;
            var builder=before.ReportedContact(builderId);
            Require(builder is { Placement:true, FoundationId:0, PlannedKind:Hull.Tower, PaidAlloy:>0 } &&
                (builder.PlannedX,builder.PlannedY)==(tower.Order.X,tower.Order.Y),
                "Missing the original unseated paid Tower that competes with the guard berths");
            var project=RidgeSiting.Site(before.Layout,0,seat,Hull.Tower,
                builder!.PlannedX,builder.PlannedY,builder.PlannedHeading);
            Require(Claimed(before,goal) && Claimed(before,earlier),
                "The accepted Tower no longer claims both pending guard berths");
            Require(RidgeConvoy.Fits(before.Layout,guard.Kind,goal.X,goal.Y) &&
                RidgeConvoy.Fits(before.Layout,neighbor.Kind,earlier.X,earlier.Y) &&
                OnLeg(before,guard,goal) && OnLeg(before,neighbor,earlier),
                "A guard never began the original legal march before the competing project");

            var displaced=replay.VerifiedGame.View(seat);
            CheckFallback(displaced,guard,5);
            CheckFallback(displaced,neighbor,4);

            using var control=Scenario.Record(clear,watch:true);
            Scenario.Situation.CompareBranch(recipe,clear,"clear-guard-berth");
            using(Scenario.TimedGameplay(clear,"clear-guard-berth"))
            {
                Scenario.Order(clear,seat,new Directive(Maneuver.Stop,builderId));
                var released=clear.View(seat);
                Require(released.ReportedContact(builderId) is { Placement:false } &&
                    !RidgeSiting.Claimed(RidgeSiting.PlannedSites(released),guard.Kind,goal.X,goal.Y) &&
                    !RidgeSiting.Claimed(RidgeSiting.PlannedSites(released),neighbor.Kind,earlier.X,earlier.Y) &&
                    OnLeg(released,guard,goal) && OnLeg(released,neighbor,earlier),
                    "Cancelling the unseated Tower did not release both guard berths");
                clear.ThinkSelectedControllers(new[]{seat});
                clear.Step();
            }
            using var verification=Scenario.TimingVerification();
            var (continued,_)=Scenario.ReplayExport(clear,control,ground);
            Require(continued.Inputs.Any(row=>row.Tick==tick && row.Seat==seat && row.Origin==InputOrigin.Decision) &&
                !continued.Inputs.Any(row=>row.Origin==InputOrigin.Controller && row.Seat==seat &&
                    row.Order.Action==Maneuver.March && (row.Order.Unit==guard.Id || row.Order.Unit==neighbor.Id)) &&
                OnLeg(clear.View(seat),guard,goal) && OnLeg(clear.View(seat),neighbor,earlier),
                "A guard reversed while marching to its still-legal substitute");

            bool Claimed(DuelView view,(int X,int Y) p) =>
                RidgeConvoy.Blocks(project,guard.Kind,p.X,p.Y) &&
                RidgeSiting.Claimed(RidgeSiting.PlannedSites(view),guard.Kind,p.X,p.Y);
            static bool OnLeg(DuelView view,Contact initial,(int X,int Y) p) =>
                view.ReportedContact(initial.Id) is { State:Work.Move, RouteHeld:false } actor &&
                (actor.X,actor.Y)!=(initial.X,initial.Y) && (actor.TargetX,actor.TargetY)==p;
            void CheckFallback(DuelView view,Contact initial,int berth)
            {
                var fallback=site.Muster(berth);
                var moves=history.Inputs.Where(row=>row.Tick==tick && row.Seat==seat &&
                    row.Origin==InputOrigin.Controller && row.Order.Unit==initial.Id &&
                    row.Order.Action==Maneuver.March).ToArray();
                Require(moves.Length==1 && moves[0].Accepted &&
                    (moves[0].Order.X,moves[0].Order.Y)==fallback &&
                    !Claimed(view,fallback) && RidgeConvoy.Fits(view.Layout,initial.Kind,fallback.X,fallback.Y) &&
                    view.ReportedContact(initial.Id) is { State:Work.Move } actor && (actor.TargetX,actor.TargetY)==fallback,
                    $"Guard {initial.Id} did not install the legal fallback after the paid Tower claimed its berth");
            }
        }

        // Stage a short final approach after the opening assignment. Let
        // the production route finish. A visible threat takes priority.
        // Without one, a guard at a legal station should stay and deploy.
        private static void GuardArrival(RecordedMatch history,RidgeMap ground,Contact guard,(int X,int Y) goal,bool contested)
        {
            int seat=guard.Seat;
            var game=OpenOrderHistory(history,ground,history.StartTick).VerifiedGame;
            int stride=game.Config.Speed(guard.Kind,game.View(seat).Own)/Duel.Rate;
            Require(stride>0,"Missing guard travel step");
            game.StageReach(guard.Id,(goal.X+stride,goal.Y));
            if(contested)
            {
                var report=game.View(seat);
                var other=game.WatchReport(RidgeWatch.All).Units.First(c=>report.Hostile(c.Seat) &&
                    c.Kind==Hull.Patrol && report.ReportedContact(c.Id)==null);
                int range=Math.Min(game.Config.Sight(guard.Kind),game.Config.Reach(guard.Kind));
                int gap=game.Scale.Gap(guard.Kind,other.Kind);
                var spot=(from i in Enumerable.Range(1,Math.Max(1,range/gap)).Reverse()
                    from point in new[]{(X:goal.X+i*gap,Y:goal.Y),(X:goal.X-i*gap,Y:goal.Y),
                        (X:goal.X,Y:goal.Y+i*gap),(X:goal.X,Y:goal.Y-i*gap)}
                    where game.PressureStand(other.Id,point.X,point.Y) &&
                        report.Layout.FireLine(goal.X,goal.Y,point.X,point.Y)
                    select point).First();
                game.StageReach(other.Id,spot);
            }
            using var control=Scenario.Record(game,watch:true);
            string branch=contested ? "contested-arrival" : "sheltered-arrival";
            Scenario.Situation.CompareBranch(RosterAiOpeningId("guard"),game,branch);
            DuelView view;
            using(Scenario.TimedGameplay(game,branch))
            {
                Scenario.Order(game,seat,new Directive(Maneuver.March,guard.Id,goal.X,goal.Y));
                Scenario.Advance(game,game.Config.ThinkTicks);
                view=game.View(seat);
                var before=view.ReportedContact(guard.Id)!;
                Require(before.State==Work.Idle && (before.X,before.Y)==goal && (before.TargetX,before.TargetY)==goal &&
                    !before.Detail.Deployed,"Guard never arrived at the substitute");
                game.ThinkSelectedControllers(new[]{seat});
            }
            using var verification=Scenario.TimingVerification();
            var (match,_)=Scenario.ReplayExport(game,control,ground);
            var orders=match.Inputs.Where(i=>i.Origin==InputOrigin.Controller && i.Seat==seat &&
                i.Order.Unit==guard.Id).ToArray();
            Require(orders.Length==1 && orders[0].Accepted,"Missing or repeated arrival decision");
            var order=orders[0].Order;
            if(contested)
                Require(order.Action==Maneuver.Attack && view.ReportedContact(order.X) is Contact foe &&
                    view.Hostile(foe.Seat),"Guard lost priority on a visible threat");
            else
                Require(order.Action==Maneuver.Operate && order.X==(int)FieldOp.Deploy &&
                    game.View(seat).ReportedContact(guard.Id)!.Detail.Deployed,
                    $"Arrived guard left its legal station for {order.Action} {order.X},{order.Y}");
        }

        private static void GuardPrivacy(RecordedMatch history,RidgeMap ground,Contact guard,(int X,int Y) goal)
        {
            int seat=guard.Seat;
            var first=OpenOrderHistory(history,ground,history.StartTick,0).VerifiedGame;
            var changed=OpenOrderHistory(history,ground,history.StartTick,0).VerifiedGame;
            var view=first.View(seat);
            var away=first.WatchReport(RidgeWatch.All).Units.Where(c=>view.Hostile(c.Seat) &&
                c.Kind==Hull.Patrol && view.ReportedContact(c.Id)==null);
            int gap=first.Scale.Gap(Hull.Patrol,Hull.Patrol);
            var move=away.SelectMany(c=>new[]{(c.Id,X:c.X+gap,Y:c.Y),(c.Id,X:c.X-gap,Y:c.Y)})
                .First(d=>!RidgeVision.Current(view,d.X,d.Y) && changed.PressureStand(d.Id,d.X,d.Y));
            changed.StageReach(move.Id,(move.X,move.Y));
            Require(changed.View(seat).ReportedContact(move.Id)==null &&
                SeatPacket(view).SequenceEqual(SeatPacket(changed.View(seat))),"Hidden guard control changed the seat report");
            MatchInputs Think(Duel branch,string name)
            {
                using var record=Scenario.Record(branch,watch:true);
                Scenario.Situation.CompareBranch(RosterAiOpeningId("guard"),branch,name);
                using(Scenario.TimedGameplay(branch,name))
                    branch.ThinkSelectedControllers(new[]{seat});
                using var verification=Scenario.TimingVerification();
                var (match,_)=Scenario.ReplayExport(branch,record,ground);
                Require(match.Inputs.Any(i=>i.Origin==InputOrigin.Controller && i.Accepted &&
                    i.Order.Unit==guard.Id && i.Order.Action==Maneuver.March &&
                    (i.Order.X,i.Order.Y)==goal),"Missing fresh guard choice");
                return match.Inputs;
            }
            var a=Think(first,"guard-privacy-control"); var b=Think(changed,"guard-hidden-relocation");
            Require(a.Length==b.Length && a.Zip(b,(x,y)=>SameReceipt(x,y)).All(x=>x) &&
                first.OpponentBytes(seat).SequenceEqual(changed.OpponentBytes(seat)),
                "Concealed patrol changed guard assignments, acceptance or controller memory");
        }

        private static void ReadyHumans(Duel game)
        {
            for(int seat=0;seat<game.SeatCount;seat++)
                if(game.Participants[seat].Controller==RidgeController.Human) Scenario.Order(game,seat,Ready);
        }

        // Inspect both sides of the first planning cut. A Commit, a decision
        // marker or a rejected or redundant order cannot satisfy this check.
        private static void CheckControllerOrders(RecordedMatch match,RidgeMap ground,bool allBots)
        {
            int tick=match.Inputs.First(i=>i.Origin==InputOrigin.Decision).Tick;
            var before=OpenOrderHistory(match,ground,tick,match.Position(tick,true)).VerifiedGame;
            var after=OpenOrderHistory(match,ground,tick).VerifiedGame;
            Require(tick>0 && before.AllActiveSeatsReady && !before.Participants.Paired &&
                before.SeatCount==RidgeCapacity.Participants,"Missing live roster decision");
            int bots=0;
            for(int seat=0;seat<before.SeatCount;seat++)
            {
                var inputs=match.Inputs.Where(i=>i.Seat==seat && i.Tick==tick &&
                    i.Origin is InputOrigin.Controller or InputOrigin.Decision).ToArray();
                if(before.Participants[seat].Controller==RidgeController.Human)
                {
                    Require(inputs.Length==0,$"AI acted for human seat {seat}");
                    continue;
                }
                ++bots;
                var view=before.View(seat);
                before.CheckBotContacts(view);
                var changed=after.View(seat);
                bool attacked=false,gathered=false;
                foreach(var input in inputs.Where(i=>i.Origin==InputOrigin.Controller))
                {
                    var order=input.Order;
                    if(order.Action is not (Maneuver.Attack or Maneuver.Gather)) continue;
                    var actor=view.ReportedContact(order.Unit);
                    var updated=changed.ReportedContact(order.Unit);
                    Require(actor?.Seat==seat && updated?.Seat==seat,$"Seat {seat} ordered another owner's crew");
                    if(order.Action==Maneuver.Attack)
                    {
                        Require(view.ReportedContact(order.X) is Contact target && view.Hostile(target.Seat),
                            $"Seat {seat} ordered an attack on undisclosed or protected actor {order.X}");
                        attacked|=input.Accepted && actor!.AttackId!=order.X && updated!.AttackId==order.X;
                    }
                    else gathered|=input.Accepted && actor!.NodeId!=order.X && updated!.NodeId==order.X;
                }
                Require(inputs.Count(i=>i.Origin==InputOrigin.Decision)==1 && (attacked || !allBots && gathered),
                    $"Seat {seat} did not execute a post-commit order at tick {tick}");
            }
            Require(allBots ? bots==before.SeatCount : bots>0 && bots<before.SeatCount,"Wrong controller mix");
        }

        // All guards stand on the same open span. A teammate and a neutral
        // are closer than either enemy. Keep actor IDs and insertion order
        // fixed while swapping which hostile is nearer.
        private const int FocusShooter=3,FocusAlly=5,FocusNeutral=2;
        private static RidgeDeployment FocusHomes()
        {
            const int shooter=FocusShooter,ally=FocusAlly,neutral=FocusNeutral;
            var people=MatchFixtures.People(RidgeCapacity.Participants);
            foreach(int seat in new[]{shooter,ally,neutral})
            {
                var p=people[seat];
                int truce=seat==shooter ? 1<<neutral : seat==neutral ? 1<<shooter : 0;
                people[seat]=new RidgeParticipant(seat,seat==ally ? shooter : seat,p.Faction,
                    seat==shooter ? RidgeController.Computer : RidgeController.Human,neutral:truce);
            }
            var survey=Scenario.Situation.Proposals(RidgeMap.Reference);
            return new RidgeDeployment(new RidgeRoster(people),survey,MatchFixtures.Rules(people.Length));
        }

        private const int FocusSame=0, FocusOther=4, FocusHidden=6;

        internal sealed record RosterAiFocusInputs(int Tick,int? Seed,string Rules,bool SameCloser,int HiddenDirection,
            int Gun,int Friend,int Bystander,int Same,int Other,int Hidden,int HiddenX,int HiddenY);

        internal static (Duel Game,RosterAiFocusInputs Inputs) AuthorRosterAiFocus(bool sameCloser,int hiddenDirection)
        {
            if(hiddenDirection!=1 && (hiddenDirection!=-1 || !sameCloser))
                throw new ArgumentOutOfRangeException(nameof(hiddenDirection));
            var game=new Duel(FocusHomes());
            ReadyHumans(game);
            game.WatchTick();
            int gap=game.Scale.Gap(Hull.Patrol,Hull.Patrol);
            int beyond=game.Config.Sight(Hull.Patrol)+gap;
            var ally=(X:gap,Y:gap);
            var neutral=(X:-gap,Y:-gap);
            var same=(X:-(sameCloser ? 2 : 3)*gap,Y:0);
            var other=(X:(sameCloser ? 3 : 2)*gap,Y:0);
            // Qualify the fitted target against the actual muzzle and terrain
            // sweep. Both hidden positions use the same visible formation.
            var lane=game.RosterGuardLane(FocusShooter,sameCloser ? FocusSame : FocusOther,
                sameCloser ? same : other,ally,neutral,sameCloser ? other : same,(-beyond,0),(beyond,0));
            (int X,int Y) At((int X,int Y) offset)=>(lane.X+offset.X,lane.Y+offset.Y);
            int gun=game.StageRosterGun(FocusShooter,lane,automatic:true);
            int friend=game.StageRosterGun(FocusAlly,At(ally));
            int bystander=game.StageRosterGun(FocusNeutral,At(neutral));
            int a=game.StageRosterGun(FocusSame,At(same));
            int b=game.StageRosterGun(FocusOther,At(other));
            var negative=game.HiddenFocusStand(FocusShooter,FocusHidden,lane,-1);
            var positive=game.HiddenFocusStand(FocusShooter,FocusHidden,lane,1);
            int hidden=game.StageRosterGun(FocusHidden,hiddenDirection<0 ? negative : positive);
            game.MarkStagedFixture();
            var unseen=game.View(FocusHidden).ReportedContact(hidden)!;
            Require(game.View(FocusShooter).ReportedContact(hidden)==null,
                $"Focus seat {FocusShooter} actually observed Patrol {hidden} at {(unseen.X,unseen.Y)} from {lane}");
            _=Scenario.Record(game,watch:true);
            return (game,new RosterAiFocusInputs(game.Tick,game.SourceSeed,game.Config.Digest,sameCloser,hiddenDirection,
                gun,friend,bystander,a,b,hidden,unseen.X,unseen.Y));
        }

        internal static bool AtRosterAiFocusCut(Duel game,RosterAiFocusInputs inputs,bool sameCloser,int hiddenDirection)
        {
            if(inputs.SameCloser!=sameCloser || inputs.HiddenDirection!=hiddenDirection ||
                game.Tick!=inputs.Tick || game.Tick!=1 || game.SourceSeed!=inputs.Seed ||
                game.Config.Digest!=inputs.Rules || inputs.Rules!=MatchFixtures.Rules(RidgeCapacity.Participants).Digest ||
                !game.StagedSource || !game.CanWatch || !game.AllActiveSeatsReady || game.Solo ||
                game.SeatCount!=RidgeCapacity.Participants || game.Participants.Paired ||
                game.ActiveMask!=game.Participants.All || game.Winner!=RidgeOutcome.Playing ||
                Enumerable.Range(0,game.SeatCount).Any(seat=>game.Participants[seat].Controller!=
                    (seat==FocusShooter ? RidgeController.Computer : RidgeController.Human))) return false;
            var view=game.View(FocusShooter);
            var hidden=game.View(FocusHidden).ReportedContact(inputs.Hidden);
            bool Patrol(int id,int seat)=>view.ReportedContact(id) is Contact c && c.Seat==seat && c.Kind==Hull.Patrol;
            if(!Patrol(inputs.Gun,FocusShooter) || !Patrol(inputs.Friend,FocusAlly) ||
                !Patrol(inputs.Bystander,FocusNeutral) || !Patrol(inputs.Same,FocusSame) || !Patrol(inputs.Other,FocusOther) ||
                view.ReportedContact(inputs.Hidden)!=null || hidden==null || hidden.Seat!=FocusHidden ||
                hidden.Kind!=Hull.Patrol || (hidden.X,hidden.Y)!=(inputs.HiddenX,inputs.HiddenY)) return false;
            var gun=view.ReportedContact(inputs.Gun)!;
            double Distance(int id)
            {
                var actor=view.ReportedContact(id)!;
                return Battlefield.Length(actor.X-gun.X,actor.Y-gun.Y);
            }
            double same=Distance(inputs.Same), other=Distance(inputs.Other);
            return same!=other && (same<other)==sameCloser &&
                Math.Max(Distance(inputs.Friend),Distance(inputs.Bystander))<Math.Min(same,other) &&
                Math.Sign(hidden.X-gun.X)==hiddenDirection &&
                Battlefield.Length(hidden.X-gun.X,hidden.Y-gun.Y)>Math.Max(gun.Reach,game.Config.Sight(Hull.Patrol));
        }

        private static (byte[] Report,(Directive,bool)[] Commands,byte[] Memory) BotFocus(bool sameCloser,int hiddenDirection)
        {
            const int shooter=FocusShooter,ally=FocusAlly,neutral=FocusNeutral,
                same=FocusSame,other=FocusOther,hidden=FocusHidden;
            string id=$"roster-ai-focus-{(sameCloser ? "same" : "other")}-{(hiddenDirection>0 ? "positive" : "negative")}";
            var (game,cut)=Scenario.Situation.Load<RosterAiFocusInputs>(id,startGameplay:false);
            Require(AtRosterAiFocusCut(game,cut,sameCloser,hiddenDirection),"Wrong saved situation before AI focus");
            var view=game.View(shooter);
            int gun=cut.Gun, friend=cut.Friend, bystander=cut.Bystander, a=cut.Same, b=cut.Other, unseen=cut.Hidden;
            game.CheckBotContacts(view);
            Require(view.Config.Fog && view.Friendly(ally) && !view.Hostile(neutral) && !view.Friendly(neutral) &&
                view.Hostile(same) && view.Hostile(other) && view.Hostile(hidden) &&
                view.Own==view.FactionOf(same) && view.Own!=view.FactionOf(other) &&
                view.ReportedContact(unseen)==null && game.View(hidden).ReportedContact(unseen)!=null &&
                new[]{friend,bystander,a,b}.All(id=>view.ReportedContact(id)!=null),
                "Focus fixture did not establish two hostile choices and a hidden guard");
            var report=SeatPacket(view);
            var journal=game.Recording!;
            using var timed=Scenario.TimedGameplay(game,id);
            game.WatchTick();
            MatchInput[] inputs;
            using(Scenario.TimingVerification())
                inputs=journal.Capture().Inputs.Where(i=>i.Seat==shooter).ToArray();
            var commands=inputs.Where(i=>i.Origin==InputOrigin.Controller).Select(i=>(i.Order,i.Accepted)).ToArray();
            int expected=sameCloser ? a : b;
            var focus=commands.Single(i=>i.Order.Unit==gun && i.Order.Action==Maneuver.Attack);
            Require(focus.Accepted && focus.Order.X==expected,
                $"Guard {gun} chose {focus.Order.X} instead of visible enemy {expected}");
            Require(CompleteGuardStrike(game,shooter,gun,expected,watch:true).Damage>0,
                $"Guard {gun} failed to hit visible enemy {expected}");
            return (report,commands,inputs.Single(i=>i.Origin==InputOrigin.Decision).Data!);
        }
    }
}
