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

        internal void ServiceCompetition(int seat, bool ammunition)
        {
            using var edit = new Scenario.Edit(this);
            var yard=units.First(u=>u.Seat==seat && u.Kind==Hull.Base);
            var p=layout.BuildAt(homePads[seat]);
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
                throw new Exception("Service did not share its roster in one pass");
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
            second.Path!.Push(layout.BuildAt(homePads[1-seat]));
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
            var p=layout.BuildAt(homePads[seat]);
            void Post()
            {
                var worker=RidgeAdd(seat,Hull.Worker,p);
                worker.PostX=p.X;
                worker.PostY=p.Y;
                worker.Duty=Duty.Service;
            }
            Post();
            var away=layout.BuildAt(homePads[1-seat]);
            var scout=RidgeAdd(seat,Hull.Scout,away);
            scout.Duty=Duty.ReturnOnContact;
            scout.PostX=away.X;
            scout.PostY=away.Y;
            scout.X+=3000;
            RidgeAdd(1-seat,Hull.Patrol,away);
            Post();
            RidgeAdd(seat,Hull.Patrol,p).Health--;
            stock[seat]=0;
            serviceWarnings=0;
            StandingStep();
            if(scout.Standby!=Standby.Returning || serviceWarnings!=2)
                throw new Exception("Service reused a warning across a scout's return");
        }

        internal void ServiceDemand(int seat, bool ammunition)
        {
            using var edit = new Scenario.Edit(this);
            var p=layout.BuildAt(homePads[seat]);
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
            var p=layout.DeliveryAt(t.Pad,2,false);
            w.X=p.X; w.Y=p.Y;
            RidgeStop(w);
            t.Health-=Config.RepairAmount*3;
        }
        internal void CheckDefence(int id)
        {
            var guard=Find(id)!;
            Unit victim;
            using (new Scenario.Edit(this)) victim=RidgeAdd(1,Hull.Worker,(Round(guard.X),Round(guard.Y)+2250));
            void Set(FirePolicy rule)
            {
                if(!Apply(0,new Directive(Maneuver.Stance,id,(int)rule))) throw new Exception("stance");
            }
            Set(FirePolicy.ArmedOnly);
            if(RidgeAim(guard)!=null) throw new Exception("armed only shot unarmed worker");
            Set(FirePolicy.Free);
            if(RidgeAim(guard)!=victim) throw new Exception("free defence failed");
            Unit hostile;
            using (new Scenario.Edit(this)) hostile=RidgeAdd(1,Hull.Patrol,(Round(guard.X)+2200,Round(guard.Y)));
            Set(FirePolicy.ArmedOnly);
            if(RidgeAim(guard)!=hostile) throw new Exception("armed threat missed");
            Set(FirePolicy.Hold);
            if(RidgeAim(guard)!=null || !Apply(0,new Directive(Maneuver.Attack,id,victim.Id)) ||
                RidgeAim(guard)!=victim) throw new Exception("hold vs explicit target");
            Unit scout;
            using (new Scenario.Edit(this)) scout=RidgeAdd(0,Hull.Scout,(Round(guard.X),Round(guard.Y)));
            if(!Apply(0,new Directive(Maneuver.Duty,scout.Id,(int)Duty.ReturnOnContact))) throw new Exception("withdraw order");
            using (new Scenario.Edit(this))
            {
                scout.X+=3000;
                StandingStep();
            }
            if(scout.Standby!=Standby.Returning || scout.TargetX!=scout.PostX) throw new Exception("withdraw on threat");
        }
        internal bool SeesRare(int seat)
        {
            for(int i=0;i<remaining.Length;i++)
            {
                var p=layout.Site(i);
                if(p.Seat==seat && RidgeLayout.IsRare(p.Type) && layout.Active(Config,i) &&
                    RidgeVisible(seat,p.X,p.Y)) return true;
            }
            return false;
        }
        internal void CheckUnsafeTrip(int id)
        {
            var w=Find(id)!;
            var near=units.First(u=>u.Kind==Hull.Base && u.Seat==w.Seat);
            int far=ExtraWorks(w.Seat);
            int source=RidgeLayout.HomeNode(near.Pad);
            using (new Scenario.Edit(this))
            {
                remaining[source]=0;
                var p=layout.DeliveryAt(near.Pad,2,false);
                w.X=p.X+16000; w.Y=p.Y;
                w.Cargo=7; w.LoadNode=w.NodeId=source; w.Slot=2;
                w.Duty=Duty.Alloy;
                var guard=RidgeAdd(1,Hull.Patrol,p);
                RidgeReturn(w);
                if(w.Receiver!=far) throw new Exception($"expected alternate works {far}, got {w.Receiver}");
                w.Duty=Duty.Off;
                RidgeReturn(w);
                if(w.Receiver!=near.Id) throw new Exception("manual haul not preserved");
                w.Duty=Duty.Alloy;
                RidgeReturn(w);
                var threat=RidgeAdd(1,Hull.Patrol,(Round(w.X)+2000,Round(w.Y)));
                StandingStep();
                if(w.Standby!=Standby.Unsafe || w.Cargo!=7 || w.NodeId!=source || !w.Returning ||
                   w.Receiver>=0 || w.Path?.Count>0) throw new Exception("unsafe loaded worker did not hold");
                units.Remove(threat); units.Remove(guard);
            }
            int before=stock[0];
            for(int i=0;i<=Rate+1;i++) Step();
            if(w.Receiver!=near.Id || w.Cargo!=7 || !(w.Path?.Count>0) || stock[0]!=before)
                throw new Exception("last load did not resume after threat");
            if(!Apply(0,new Directive(Maneuver.Stop,id)) ||
               !Apply(0,new Directive(Maneuver.Duty,id,(int)Duty.Alloy))) throw new Exception("resume order");
            using (new Scenario.Edit(this)) StandingStep();
            if(w.Cargo!=7 || w.Receiver!=near.Id || !w.Returning) throw new Exception("stopped load required fresh ore");
        }
    }

    public static partial class DuelChecks
    {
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
            var d=Match(Preset((0,1000),(1,100),(10,0)));
            // Managed probes already own a recorder. Only dispose one this case starts.
            using var owned=d.Recording==null ? Scenario.Record(d) : null;
            int home=Own(d,0,Hull.Base).Id, worker=Own(d,0,Hull.Worker).Id;
            int pad=RidgeLayout.Yard(0), available=d.Config.StartAlloy-d.Config.Price(Hull.Depot);
            int travel=TravelTicks(d,0,worker,d.View(0).Layout.BuildAt(pad));
            Order(d,0,Maneuver.Build,worker,pad,(int)Hull.Depot);
            Until(d,travel+Rate*60,()=>new Duel.ScenarioPoll(d,0).OwnCount(Hull.Depot)==1,
                "standing orders builder did not reach the yard");
            int yard=Own(d,0,Hull.Depot).Id;
            Until(d,d.Config.Duration(Hull.Depot),()=>Actor(d,0,yard).BuildTicks==0,"standing orders need completed works");
            Require(Actor(d,0,yard).Pad==pad && d.View(0).Stock==available,"works placement or payment");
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
            d=Match();
            d.CheckDefence(Own(d,0,Hull.Patrol).Id);
            d=Match(Preset((10,0)));
            d.CheckUnsafeTrip(Own(d,0,Hull.Worker).Id);
            // The forward guards can observe a seam across a corridor that the
            // worker cannot see. Remove those observers for the unknown case.
            for(int deployment=0;deployment<=RidgeMap.StartsPerBank;deployment+=RidgeMap.StartsPerBank)
            {
                d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,null,false,null,deployment, freePlacement:false);
                Require(d.Apply(0,Ready) && d.Apply(1,Ready),"policy ready");
                worker=Own(d,0,Hull.Worker).Id;
                Require(d.SeesRare(0),"test needs forward observer");
                Order(d,0,Maneuver.Duty,worker,(int)Duty.Rare);
                d.Step();
                var idle=Actor(d,0,worker);
                Require(idle.NodeId<0 && idle.Cargo==0 && idle.Standby==Standby.Unsafe,
                    "known deposit beyond sight corridor should hold irrespective of hidden enemy start");
            }
            d=Match(Preset((70,0)));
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
