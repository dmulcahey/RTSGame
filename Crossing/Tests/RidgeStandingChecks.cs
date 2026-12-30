#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    // A handful of controlled positions exercise the real order, visibility,
    // routing, payment and casualty paths without playing a complete match.
    public sealed partial class Duel
    {
        [ThreadStatic] private static int serviceRows, serviceWarnings;
        partial void CountServiceRow(bool roster)
        {
            if (roster) serviceRows++; else serviceWarnings++;
        }

        // This staged claim test deliberately ties distances. Keep the post
        // outside the actual headquarters footprint, on a visible work face.
        private (int X,int Y) ServicePost(int seat)
        {
            var home=SiteOf(units.First(u=>u.Seat==seat && u.Kind==Hull.Base));
            var field=CurrentPassages;
            return home.WorkFrontage(field).First(p=>field.Visible(p.X,p.Y,home.X,home.Y));
        }

        internal void ServiceCompetition(int seat, bool ammunition)
        {
            using var edit = new Scenario.Edit(this);
            var yard=units.First(u=>u.Seat==seat && u.Kind==Hull.Base);
            var p=ServicePost(seat);
            Unit Post()
            {
                var u=RidgeAdd(seat,Hull.Worker,p);
                u.PostX=p.X;
                u.PostY=p.Y;
                u.Duty=Duty.Service;
                return u;
            }
            var first=Post();
            var second=Post();
            var last=Post();
            Unit Target()
            {
                var t=RidgeAdd(seat,ammunition ? Hull.Heavy : Hull.Patrol,p);
                if(ammunition) t.Rounds=0;
                else t.Health--;
                return t;
            }
            var a=Target();
            var b=Target();
            yard.AmmoPack=Config.Magazine;
            stock[seat]=ammunition ? 0 : Config.RepairCost;
            serviceRows=serviceWarnings=0;
            StandingStep();
            if(serviceRows!=units.Count || first.Standby!=Standby.Ready)
                throw new Exception($"Service did not share its roster in one pass seat={seat} ammo={ammunition} rows={serviceRows}/{units.Count} response={first.Standby} at {p}");
            if(ammunition)
            {
                if(first.ResupplyId!=a.Id || first.Receiver!=yard.Id || first.Escrow!=0 ||
                   second.Standby!=Standby.Budget || last.Standby!=Standby.Budget ||
                   second.ResupplyId!=0 || last.ResupplyId!=0 || yard.AmmoPack!=Config.Magazine)
                    throw new Exception("Service reused a paid pack, skipped the first gun or charged twice");
            }
            else if(first.RepairId!=a.Id || second.RepairId!=b.Id || last.RepairId>=0 ||
                    last.Standby!=Standby.NoWork)
                throw new Exception("Service lost roster tie order or assigned the same repair twice");

            // Cancellation between passes must release the target and the pack.
            ReleaseTask(first);
            first.Duty=Duty.Off;
            last.CheckAt=0;
            StandingStep();
            if((ammunition ? last.ResupplyId : last.RepairId)!=a.Id ||
               ammunition && last.Receiver!=yard.Id)
                throw new Exception("Cancellation left a stale service claim");

            // Start a poll with a claim, then cancel it between two idle
            // workers. Only the later worker can use the released job.
            ReleaseTask(last);
            ReleaseTask(second);
            b.Health=b.Maximum;
            b.Rounds=Config.Magazine;
            first.Duty=Duty.Service;
            if(!(ammunition ? RidgeResupply(second,a.Id) : RidgeRepair(second,a.Id)))
                throw new Exception("Could not prepare a claimed service trip");
            second.SetPath(new());
            second.Path!.Push(ServicePost(1-seat));
            first.CheckAt=second.CheckAt=last.CheckAt=0;
            StandingStep();
            if(first.Standby!=Standby.NoWork || second.Standby!=Standby.Unsafe ||
               last.Standby!=Standby.Ready || (ammunition ? last.ResupplyId : last.RepairId)!=a.Id ||
               ammunition && last.Receiver!=yard.Id)
                throw new Exception("A service claim survived an unsafe trip in the same poll");
        }

        internal void ServiceSight(int seat)
        {
            using var edit=new Scenario.Edit(this);
            var p=ServicePost(seat);
            void Post()
            {
                var worker=RidgeAdd(seat,Hull.Worker,p);
                worker.PostX=p.X;
                worker.PostY=p.Y;
                worker.Duty=Duty.Service;
            }
            Post();
            var contact=layout.Approach(1,1-seat);
            int step=(seat==0 ? -1 : 1)*Scale.Gap(Hull.Scout,Hull.Patrol);
            var scout=RidgeAdd(seat,Hull.Scout,(contact.X+step,contact.Y));
            scout.Duty=Duty.ReturnOnContact;
            scout.PostX=contact.X+2*step;
            scout.PostY=contact.Y;
            RidgeAdd(1-seat,Hull.Patrol,contact);
            if(!RidgeConvoy.Clear(CurrentPassages,Hull.Scout,scout.MapX,scout.MapY,scout.PostX,scout.PostY) ||
                !Threat(seat,scout.MapX,scout.MapY))
                throw new Exception($"Service scout lacks a threat or open return on {layout.Code}, seat {seat}");
            Post();
            RidgeAdd(seat,Hull.Patrol,p).Health--;
            stock[seat]=0;
            serviceWarnings=0;
            StandingStep();
            if(scout.Standby!=Standby.Returning || (scout.TargetX,scout.TargetY)!=(scout.PostX,scout.PostY))
                throw new Exception($"Service scout did not return on {layout.Code}, seat {seat}: {scout.Standby}");
            if(serviceWarnings!=2)
                throw new Exception($"Service reused a warning across a scout's return: {serviceWarnings} checks");
        }

        internal void ServiceDemand(int seat, bool ammunition)
        {
            using var edit = new Scenario.Edit(this);
            var p=ServicePost(seat);
            const int width=16;
            for(int i=0;i<width;i++)
            {
                var worker=RidgeAdd(seat,Hull.Worker,p);
                worker.PostX=p.X;
                worker.PostY=p.Y;
                worker.Duty=Duty.Service;
                // Descending distances force every nearer target to be examined.
                var target=RidgeAdd(seat,ammunition ? Hull.Heavy : Hull.Patrol,(p.X+width-i,p.Y));
                if(ammunition) target.Rounds=0;
                else target.Health--;
            }
            stock[seat]=0;
            serviceRows=serviceWarnings=0;
            StandingStep();
            if(serviceRows!=units.Count || serviceWarnings!=width ||
               units.Count(u=>u.Duty==Duty.Service && u.Standby==Standby.Budget)!=width)
                throw new Exception($"Service expansion or budget changed: {serviceRows}/{units.Count}, {serviceWarnings}/{width}");
        }

        internal int ExtraWorks(int seat)
        {
            using var edit = new Scenario.Edit(this);
            int pad=RidgeLayout.Yard(seat);
            var d=RidgeAdd(seat,Hull.Depot,layout.Pad(pad));
            d.Pad=pad;
            return d.Id;
        }
        internal void PatchSite(int worker,int target)
        {
            using var edit = new Scenario.Edit(this);
            var w=Find(worker)!;
            var t=Find(target)!;
            // A nominal delivery slot may be inside the placed foundation.
            // Stage the patch on a free, visible face of the actual post.
            var field=CurrentPassages;
            var p=SiteOf(t).WorkFrontage(field).First(p=>RidgeOpen(w,p.X,p.Y) &&
                field.Visible(p.X,p.Y,t.MapX,t.MapY));
            w.X=p.X; w.Y=p.Y;
            RidgeStop(w);
            if(!RepairReach(w,t)) throw new InvalidOperationException($"No repair access at {p} on {field.Code}");
            t.Health-=Config.RepairAmount*3;
        }
        internal void CheckDefence(int id,int x,int y,int gap)
        {
            var guard=Find(id)!;
            SetObserverFixture(id,(x-gap,y));
            var victim=Find(StageLandmarkActor(1,Hull.Worker,x-gap,y+gap))!;
            void Set(FirePolicy rule)
            {
                if(!Apply(0,new Directive(Maneuver.Stance,id,(int)rule))) throw new Exception("stance");
            }
            Set(FirePolicy.ArmedOnly);
            if(RidgeAim(guard)!=null) throw new Exception("armed only shot unarmed worker");
            Set(FirePolicy.Free);
            if(RidgeAim(guard)!=victim) throw new Exception("free defence failed");
            var post=(X:x+2*gap,Y:y);
            var scout=Find(StageLandmarkActor(0,Hull.Scout,post.X,post.Y))!;
            if(!Apply(0,new Directive(Maneuver.Duty,scout.Id,(int)Duty.ReturnOnContact))) throw new Exception("withdraw order");
            SetObserverFixture(scout.Id,(x+gap,y));
            if(Threat(0,scout.MapX,scout.MapY)) throw new Exception("Unarmed worker or friendly guard triggered withdrawal");
            var hostile=Find(StageLandmarkActor(1,Hull.Patrol,x,y))!;
            Set(FirePolicy.ArmedOnly);
            if(RidgeAim(guard)!=hostile) throw new Exception("armed threat missed");
            Set(FirePolicy.Hold);
            if(RidgeAim(guard)!=null || !Apply(0,new Directive(Maneuver.Attack,id,victim.Id)) ||
                RidgeAim(guard)!=victim) throw new Exception("hold vs explicit target");
            if(!RidgeVisible(0,hostile) || !Threat(0,scout.MapX,scout.MapY))
                throw new Exception("Scout lacks a visible armed threat");
            using (new Scenario.Edit(this)) StandingStep();
            if(scout.Standby!=Standby.Returning || (scout.PostX,scout.PostY)!=post ||
                (scout.TargetX,scout.TargetY)!=post || !(scout.Path?.Count>0))
                throw new Exception($"Scout did not withdraw to {post}: {scout.Standby}");
        }
        // Only the staged scout placement reads the undisclosed geometry.
        // The order and the subsequent assertion use the seat's own report.
        internal int StageRareObserver(DuelView v,int guard,RidgeSite home)
        {
            var map=CurrentPassages;
            var post=(from id in Enumerable.Range(0,map.DrySites)
                      let site=map.Site(id)
                      where RidgeLayout.IsRare(site.Type) && map.Active(v.Config,id)
                      where home.Distance(site.X,site.Y)>2*(v.Config.Sight(Hull.Patrol)+v.Config.Sight(Hull.Base))
                      from slot in Enumerable.Range(0,RidgeLayout.SlotCount)
                      let p=map.PickupAt(id,slot)
                      where OpenForStage(guard,p.X,p.Y) && map.FireLine(p.X,p.Y,site.X,site.Y) &&
                          Battlefield.Length(p.X-site.X,p.Y-site.Y)<=v.SeamSurveyRange(id)
                      select (id,p)).First();
            SetObserverFixture(guard,post.p);
            return post.id;
        }
        internal bool SeesRare(int seat)
        {
            for(int i=0;i<remaining.Length;i++)
            {
                var p=layout.Site(i);
                if(RidgeLayout.IsRare(p.Type) && layout.Active(Config,i) &&
                    RidgeVisible(seat,p.X,p.Y)) return true;
            }
            return false;
        }
        internal void CheckUnsafeTrip(int id)
        {
            var w=Find(id)!;
            var near=units.First(u=>u.Kind==Hull.Base && u.Seat==w.Seat);
            int far=units.First(u=>u.Kind==Hull.Depot && u.Seat==w.Seat).Id;
            int source=RidgeLayout.HomeNode(homePads[w.Seat]);
            using (new Scenario.Edit(this))
            {
                mined[source]=InitialDeposit(layout,Config,source,SeatCount);
                RefreshSeams();
                // Blocking a delivery lane alone still leaves the HQ's
                // service stands. Cover its exposed flank too, keeping
                // the loaded worker and the paid depot's route clear.
                var home=SiteOf(near);
                w.Slot=RidgeLayout.SlotCount/2;
                var lane=home.Delivery(w.Slot,false);
                var side=Enumerable.Range(0,RidgeSite.Faces).Select(home.Approach)
                    .Where(p=>p.X>home.X+home.HalfX)
                    .OrderBy(p=>Math.Abs(p.Y-lane.Y)).First();
                int gap=Scale.Gap(Hull.Worker,Hull.Patrol);
                w.X=side.X+Config.Reach(Hull.Patrol)+gap; w.Y=home.Y;
                w.Cargo=7; w.LoadNode=w.NodeId=source;
                w.Duty=Duty.Alloy;
                var guard=RidgeAdd(1,Hull.Patrol,lane);
                var flank=RidgeAdd(1,Hull.Patrol,side);
                if(!RidgeConvoy.Fits(CurrentPassages,w.Kind,w.MapX,w.MapY) ||
                    !RidgeConvoy.Fits(CurrentPassages,guard.Kind,lane.X,lane.Y) ||
                    !RidgeConvoy.Fits(CurrentPassages,flank.Kind,side.X,side.Y) ||
                    !Threat(w.Seat,lane.X,lane.Y) || !Threat(w.Seat,side.X,side.Y) || Threat(w.Seat,w.MapX,w.MapY))
                    throw new Exception("Delivery warning did not isolate the headquarters approaches");
                RidgeReturn(w);
                if(w.Receiver!=far || !(w.Path?.Count>0) || !SafeTrip(w,w.Path))
                    throw new Exception($"expected safe alternate works {far}, got {w.Receiver} at {(w.TargetX,w.TargetY)}");
                w.Duty=Duty.Off;
                RidgeReturn(w);
                // A northern haul without a direct order retains its
                // reservation but waits for safety. Override on the same
                // source with the player's actual command, then delegate.
                if(w.Receiver!=near.Id || w.Cargo!=7 || w.RouteHeld &&
                    (w.Path?.Count>0 || w.Standby!=Standby.Unsafe))
                    throw new Exception($"Manual return lost the HQ reservation for {w.Id}: {w.Receiver} instead of {near.Id}, {w.Standby}, held={w.RouteHeld}, from {(w.MapX,w.MapY)} via {(w.TargetX,w.TargetY)}");
                if(!Apply(w.Seat,new Directive(Maneuver.Gather,w.Id,source,flags:OrderFlags.Direct)) ||
                    w.Receiver!=near.Id || !Committed(w) || !(w.Path?.Count>0) || SafeTrip(w,w.Path))
                    throw new Exception($"Direct haul failed for {w.Id} at {(w.TargetX,w.TargetY)}");
                if(!Apply(w.Seat,new Directive(Maneuver.Duty,w.Id,(int)Duty.Alloy)) || Committed(w))
                    throw new Exception("Resuming alloy duty retained the direct order");
                RidgeReturn(w);
                if(w.Receiver!=far || !(w.Path?.Count>0) || !SafeTrip(w,w.Path))
                    throw new Exception("Delegated haul lost the safe depot");
                var threat=RidgeAdd(1,Hull.Patrol,(w.MapX+gap,w.MapY));
                if(!RidgeConvoy.Fits(CurrentPassages,threat.Kind,threat.MapX,threat.MapY) ||
                    !Threat(w.Seat,w.MapX,w.MapY)) throw new Exception("Missing threat to the loaded worker");
                StandingStep();
                if(w.Standby!=Standby.Unsafe || w.Cargo!=7 || w.NodeId!=source || !w.Returning ||
                   w.Receiver>=0 || w.Path?.Count>0) throw new Exception("unsafe loaded worker did not hold");
                units.Remove(threat); units.Remove(flank); units.Remove(guard);
            }
            int before=stock[0];
            for(int i=0;i<=Rate+1;i++) Step();
            if(w.Receiver!=near.Id || w.Cargo!=7 || !(w.Path?.Count>0) || stock[0]!=before)
                throw new Exception($"Last load failed from {(w.MapX,w.MapY)} to {(w.TargetX,w.TargetY)}. HQ {near.Id} yard {far} receiver {w.Receiver} state {w.State} path {w.Path?.Count} cargo {w.Cargo} stock {stock[0]}/{before}");
            if(!Apply(0,new Directive(Maneuver.Stop,id)) ||
               !Apply(0,new Directive(Maneuver.Duty,id,(int)Duty.Alloy))) throw new Exception("resume order");
            using (new Scenario.Edit(this)) StandingStep();
            if(w.Cargo!=7 || w.Receiver!=near.Id || !w.Returning) throw new Exception("stopped load required fresh ore");
        }
    }

    public static partial class DuelChecks
    {
        private static void StandingYard(Duel d)
        {
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady,"Standing order opening");
            int worker=Own(d,0,Hull.Worker).Id;
            // The threatened worker stands beyond the HQ guard's weapon.
            // Pay for a genuinely more distant receiver on the same flank.
            var home=new RidgeSite(Own(d,0,Hull.Base));
            int reach=d.Config.Reach(Hull.Patrol)+home.Scale.Gap(Hull.Worker,Hull.Patrol);
            int origin=home.X+home.HalfX+home.ServiceOffset+reach;
            var p=LotPoint(d,0,worker,Hull.Depot,1,suitable:site=>
                site.X>origin && site.Distance(origin,home.Y)>origin-home.X+home.HalfY+home.ServiceOffset+site.ServiceOffset);
            Order(d,0,Maneuver.PlaceDepot,worker,p.X,p.Y);
            var claim=Actor(d,0,worker);
            var face=(claim.TargetX,claim.TargetY);
            Until(d,OrderedTravelTicks(d,0,worker,face)+Rate*60,
                ()=>new Duel.ScenarioPoll(d,0).OwnCount(Hull.Depot)==1,"standing orders builder did not reach the yard");
            int yard=Own(d,0,Hull.Depot).Id;
            Until(d,d.Config.Duration(Hull.Depot),()=>Actor(d,0,yard).BuildTicks==0,"standing orders need completed works");
            Require(At(Actor(d,0,yard),p) && d.View(0).Stock==d.Config.StartAlloy-d.Config.Price(Hull.Depot),
                "works placement or payment");
        }

        private static Duel StandingObserver(int deployment)
        {
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,CapacityRules(("startingGuards",1)),deployments:deployment);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady,"policy ready");
            var v=d.View(0);
            int guard=Own(d,0,Hull.Patrol).Id;
            var home=new RidgeSite(Own(d,0,Hull.Base));
            // Stage reconnaissance after deployment. Far seams can be
            // outside the assigned homeland. Require a real close survey
            // and a sight gap between the HQ and this lone observer.
            int prospect=d.StageRareObserver(v,guard,home);
            var surveyed=d.View(0);
            Require(surveyed.Observed(prospect) && surveyed.Remaining[prospect]>0,"Observer failed to survey the remote seam");
            return d;
        }

        private static void StandingDefence()
        {
            var d=DeployedMatch();
            var field=d.View(0).Layout;
            int gap=Math.Max(field.Scale.Gap(Hull.Scout,Hull.Patrol),
                Math.Max(field.Scale.Gap(Hull.Worker,Hull.Patrol),field.Scale.Gap(Hull.Patrol,Hull.Patrol)));
            // Stage combat on surveyed ground. Choose by fit, line of
            // sight and retreat clearance before testing threat or duty.
            var (x,y)=OpenStrip(field,2*gap,gap,across:true,accept:(a,b)=>
                d.OpenProjectStand(Hull.Patrol,a-gap,b) && d.OpenProjectStand(Hull.Patrol,a,b) &&
                d.OpenProjectStand(Hull.Worker,a-gap,b+gap) && d.OpenProjectStand(Hull.Scout,a+gap,b) &&
                d.OpenProjectStand(Hull.Scout,a+2*gap,b) && field.FireLine(a-gap,b,a-gap,b+gap) &&
                field.FireLine(a-gap,b,a,b) && field.FireLine(a,b,a+gap,b) &&
                RidgeConvoy.Clear(field,Hull.Scout,a+gap,b,a+2*gap,b));
            d.CheckDefence(Own(d,0,Hull.Patrol).Id,x,y,gap);
        }

        private static void StandingChecks()
        {
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                Match().ServiceSight(seat);
                foreach(bool ammunition in new[]{false,true})
                {
                    Match().ServiceCompetition(seat,ammunition);
                    Match().ServiceDemand(seat,ammunition);
                }
            }
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,
                CapacityRules(("startAlloy",1000),("startRare",100),("fog",0)));
            using var owned=d.Recording==null ? Scenario.Record(d) : null;
            StandingYard(d);
            int home=Own(d,0,Hull.Base).Id, worker=Own(d,0,Hull.Worker).Id;
            int yard=Own(d,0,Hull.Depot).Id, available=d.Config.StartAlloy-d.Config.Price(Hull.Depot);
            var placed=d.Recording!.Capture();
            placed.Verify();
            int placedTick=d.Tick;
            int guard=Own(d,0,Hull.Patrol).Id, count=d.Config.StartingGuards+1;
            int node=RidgeLayout.HomeNode(d.View(0).HomePad);
            byte[] guest=SeatPacket(d.View(1));
            Order(d,0,Maneuver.Reserve,0,available,d.Config.StartRare);
            Order(d,0,Maneuver.Maintain,home,(int)Hull.Patrol,count);
            Order(d,0,Maneuver.Maintain,yard,(int)Hull.Patrol,count);
            Order(d,0,Maneuver.RallyNode,home,node);
            Order(d,0,Maneuver.Stance,guard,(int)FirePolicy.Hold);
            Order(d,0,Maneuver.Duty,worker,(int)Duty.Alloy);
            Require(guest.SequenceEqual(SeatPacket(d.View(1))),"private standing instructions leaked under open vision");
            SeatPacket(d.View(0));
            Require(!d.Apply(1,new Directive(Maneuver.Duty,worker,(int)Duty.Alloy)) &&
                !d.Apply(0,new Directive(Maneuver.Stance,guard,256)) &&
                !d.Apply(0,new Directive(Maneuver.Duty,guard,(int)Duty.Alloy)) &&
                !d.Apply(0,new Directive(Maneuver.Reserve,0,RidgeStanding.ReserveMax+1,0)) &&
                !d.Apply(0,new Directive(Maneuver.Maintain,home,(int)Hull.Heavy,count)) &&
                !d.Apply(0,new Directive(Maneuver.Maintain,home,(int)Hull.Patrol,d.Config.Capacity+1)),
                "foreign, out-of-bounds or locked standing order");
            Order(d,0,Maneuver.Stop,worker);
            d.Step();
            Require(Actor(d,0,home).Standby==Standby.Budget && Actor(d,0,yard).Standby==Standby.Budget,"reserve not enforced");
            // A reserve may exceed inventory. It must not block units that
            // only cost the other currency.
            Order(d,0,Maneuver.Reserve,0,0,150);
            int Queued() => Actor(d,0,home).Queued+Actor(d,0,yard).Queued;
            Until(d,Rate,()=>Queued()>0,"no automatic payment");
            Require(Queued()==1 && d.View(0).Stock==available-d.Config.Price(Hull.Patrol),"producer double-spend");
            Order(d,0,Maneuver.Maintain,home,(int)Hull.Patrol,0);
            Require(Queued()==1 && Actor(d,0,home).RallyNode==node,"cancel deleted paid work or independent rally");
            Until(d,Rate*60,()=>Queued()==0,"automatic recruit blocked");
            // Keep the paid recruitment history intact. Only the casualty control injects a loss.
            var paid=d.Recording!.Capture();
            paid.Verify();
            d=Scenario.Fork(paid,d.Tick);
            Require(d.View(0).Units.Count(u=>u.Seat==0 && u.Kind==Hull.Patrol)==count &&
                Actor(d,0,yard).Maintain==count && Queued()==0,"replayed recruitment or replacement policy");
            d.StrikeSite(guard);
            Until(d,Rate,()=>Queued()>0,"lost guard not replaced");
            Require(Actor(d,0,yard).Queued==1 && d.View(0).Stock==available-2*d.Config.Price(Hull.Patrol),"loss payment");
            Order(d,0,Maneuver.Stop,yard);
            Require(Actor(d,0,yard).Maintain==0 && Queued()==1,"stop refunded paid order");
            StandingDefence();
            d=Scenario.Fork(placed,placedTick);
            d.CheckUnsafeTrip(Own(d,0,Hull.Worker).Id);
            // The forward guards can observe a seam across a corridor that the
            // worker cannot see. Remove those observers for the unknown case.
            var survey=RidgeMap.Reference;
            var primary=survey.PairedHomes(0);
            int reverse=RidgeDeployment.PairedDraw(survey,primary.Second,primary.First);
            Require(reverse>0,"Missing reversed homeland assignment");
            foreach(int deployment in new[]{0,reverse})
            {
                d=StandingObserver(deployment);
                worker=Own(d,0,Hull.Worker).Id;
                Require(d.SeesRare(0),"test needs forward observer");
                Order(d,0,Maneuver.Duty,worker,(int)Duty.Rare);
                d.Step();
                var idle=Actor(d,0,worker);
                Require(idle.NodeId<0 && idle.Cargo==0 && idle.Standby==Standby.Unsafe,
                    "known deposit beyond sight corridor should hold irrespective of hidden enemy start");
            }
            d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,CapacityRules(("startingGuards",0)));
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady,"hidden test ready");
            Order(d,0,Maneuver.Found,0,(int)WorksAction.Commission); // Far Shore needs a live kiln to unload.
            worker=Own(d,0,Hull.Worker).Id;
            Require(!d.SeesRare(0),"test needs hidden deposit");
            Order(d,0,Maneuver.Duty,worker,(int)Duty.Rare);
            d.Step();
            Require(Actor(d,0,worker).Standby==Standby.NoWork && Actor(d,0,worker).NodeId<0 &&
                Actor(d,0,worker).Cargo==0,"unobserved remote deposit was exploited");
            Order(d,0,Maneuver.Duty,worker,(int)Duty.Alloy);
            Until(d,Rate*30,()=>Actor(d,0,worker).Cargo>0,"no visible auto pickup");
            int aboard=Actor(d,0,worker).Cargo;
            Order(d,0,Maneuver.Stop,worker);
            Require(Actor(d,0,worker).Duty==Duty.Off && Actor(d,0,worker).Cargo==aboard,"manual stop lost load");
            Order(d,0,Maneuver.Duty,worker,(int)Duty.Alloy);
            Until(d,Rate*30,()=>Actor(d,0,worker).Cargo==0,"no automatic return");
            Order(d,0,Maneuver.Gather,worker,RidgeLayout.HomeNode(d.View(0).HomePad));
            Require(Actor(d,0,worker).Duty==Duty.Off,"manual order failed to override");
            d=Match();
            worker=Own(d,0,Hull.Worker).Id; home=Own(d,0,Hull.Base).Id;
            d.PatchSite(worker,home);
            int reserve=d.View(0).Stock-d.Config.RepairCost;
            int hp=Actor(d,0,home).Health;
            Order(d,0,Maneuver.Reserve,0,reserve,0);
            Order(d,0,Maneuver.Duty,worker,(int)Duty.Service);
            Until(d,Rate*10,()=>Actor(d,0,home).Health>hp,"service did not repair");
            for(int i=0;i<d.Config.RepairTicks+Rate;i++) d.Step();
            Require(Actor(d,0,home).Health==hp+d.Config.RepairAmount && d.View(0).Stock==reserve &&
                    Actor(d,0,worker).Standby==Standby.Budget,"second patch breached reserve");
            Order(d,0,Maneuver.Repair,worker,home);
            Until(d,Rate*10,()=>d.View(0).Stock<reserve,"manual service refused override");
            Console.WriteLine("PASS Ridge owner policies, shared live/paid target, replacement, guard, scout, cargo, safer receiver, unsafe hold, last load and service reserve");
        }
    }
}
