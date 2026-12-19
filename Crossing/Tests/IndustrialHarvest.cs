#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Constrain a field to its final loads without changing its location,
        // extraction quotes or ledger. Stage an exposed one-hit target and a
        // firing position, then require an actual ordered lethal volley.
        internal void HarvestRemainder(int node,int raw)
        {
            using var edit = new Scenario.Edit(this);
            mined[node]=layout.Deposit(Config,node)-raw;
            RefreshSeams();
        }

        internal int HarvestRaid(int id)
        {
            using var edit = new Scenario.Edit(this);
            var target=Find(id)!;
            int rival=1-target.Seat,tx=Round(target.X),ty=Round(target.Y);
            var gun=new Unit(-1,rival,Hull.Heavy,tx,ty,sides[rival]);
            for(int i=0;i<32;i++)
            {
                int x=tx+Round(11200*Math.Cos(i*Math.PI/16)),y=ty+Round(11200*Math.Sin(i*Math.PI/16));
                bool Exposed(int px,int py)
                {
                    var hit=RidgeTargeting.Point(target.Kind,px,py,target.FaceX,target.FaceY,x,y);
                    return CurrentPassages.FireLine(x,y,hit.X,hit.Y);
                }
                if(!RidgeOpen(gun,x,y) || !Exposed(tx,ty) || target.Returning && !Exposed(target.TargetX,target.TargetY))
                    continue;
                target.Health=1;
                return RidgeAdd(rival,Hull.Heavy,(x,y)).Id;
            }
            throw new InvalidOperationException($"No open firing position against {id}");
        }
        internal bool HarvestArrival(int id)
        {
            var u=Find(id)!;
            double step=(double)u.Speed/Rate;
            return u.Path?.Count==1 && Distance2(u,u.DeliveryX,u.DeliveryY)<=step*step;
        }
        // A visible shell can strike the near side of the hull. Keep the
        // actual centre for this assertion through removal of the casualty.
        internal Func<bool> HarvestAtDoor(int id)
        {
            var u=Find(id)!;
            int x=u.DeliveryX,y=u.DeliveryY;
            return ()=>u.Health<=0 && Distance2(u,x,y)<=1;
        }
        internal (int Cargo,int Source,int Receiver,int WorkTicks,int Left,int Face) HarvestSample(int id)
        {
            var u=Find(id)!;
            return (u.Cargo,u.LoadNode,u.Receiver,u.WorkTicks,u.Detail.Left,u.Slot);
        }
    }

    public static partial class DuelChecks
    {
        public static void IndustrialHarvest()=>ExerciseCollectors(false);

        internal static void ScaleHarvest()=>ExerciseCollectors(true);

        private static void ExerciseCollectors(bool scaled)
        {
            var map=RidgeMap.Generate(615,false).WithFrontier(true,true).WithWilds(RidgeMap.FeederVersion).WithCoast();
            if(scaled) map=map.AtScale();
            var cfg=Preset((GridField("startAlloy"),1600),(GridField("startingWorkers"),1),
                (GridField("startingGuards"),0),(GridField("weatherTicks"),0),(GridField("worksEnabled"),0),
                (GridField("gatherTicks"),15),(GridField("alloyRecovery"),125),(GridField("rareRecovery"),125));
            foreach(int seat in new[]{0,1})
            {
                HarvestBank(map,cfg,seat,false);
                HarvestBank(map,cfg,seat,true);
            }
        }

        // Stage the opening worker near the deposits. Both receivers, every
        // collector, all extraction, travel and deliveries use regular orders.
        private static void HarvestBank(RidgeMap map,RidgeConfig cfg,int seat,bool far)
        {
            var side=far ? Side.FarShore : Side.Custodians;
            var d=Scenario.Open(Arena.Ridge,seat==0 ? side : far ? Side.Custodians : Side.FarShore,
                side,cfg,false,map,freePlacement:true,worldScale:map.WorldScale);
            int node=seat*3+(far ? 2 : 1),raw=cfg.Load(far)+(far ? 2 : -1);
            var ore=map.Site(node);
            int sign=seat==0 ? -1 : 1;
            int worker=Own(d,seat,Hull.Worker).Id;
            d.StageReach(worker,map.PickupAt(node,2));
            d.HarvestRemainder(node,raw);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Collector readiness");
            DuelView V()=>d.View(seat);
            Contact A(int id)=>Actor(d,seat,id);
            Contact Packet(int id)=>ShelterPacket(d,seat).Units.Single(c=>c.Id==id);
            bool Refused(Maneuver action,int id,int x,int y=0)=>!d.Apply(seat,new Directive(action,id,x,y));
            void Raid(int target)
            {
                int gun=d.HarvestRaid(target);
                var exposed=ShelterPacket(d,1-seat).Units.Single(c=>c.Id==target);
                Require(exposed.Cargo==0 && exposed.Detail.Partner==0 && exposed.Detail.Target==0 &&
                    exposed.Detail.Left==0 && exposed.Detail.Total==0 && exposed.Detail.Charge==0,
                    "Visible target disclosed private cargo, contact clock or recipient");
                Order(d,1-seat,Maneuver.Stance,gun,(int)FirePolicy.Hold);
                Order(d,1-seat,Maneuver.Attack,gun,target);
                d.Step();
                var v=V();
                Require(!v.Units.Any(c=>c.Id==target) && v.Events.Any(e=>e.Tick==d.Tick && e.Target==target && e.Lethal),
                    "The staged raid never resolved its lethal hit");
            }
            int Place((int X,int Y) p)
            {
                var reason=RidgeSiting.Probe(V(),worker,Hull.Depot,p.X,p.Y);
                Require(reason.Length==0,$"Bank {seat} {side} collector depot {p} blocked {reason}");
                Order(d,seat,Maneuver.PlaceDepot,worker,p.X,p.Y);
                bool Here(Contact c)=>c.Seat==seat && c.Kind==Hull.Depot && At(c,p) && c.BuildTicks==0;
                Until(d,1800,()=>V().Units.Any(Here),$"Depot at {p} never opened");
                return V().Units.Single(Here).Id;
            }
            (int X,int Y) Yard(int across)
            {
                var v=V();
                foreach(int dy in new[]{22500,19200,27500,32200,38600})
                foreach(int dx in new[]{0,4200,-4200,8800,-8800})
                {
                    var p=(X:ore.X+sign*(across+dx),Y:ore.Y+dy);
                    if(RidgeSiting.Probe(v,worker,Hull.Depot,p.X,p.Y)=="") return p;
                }
                // On the coast the larger foundation can bridge the beach
                // between both old stands. Try the neighbouring full bays.
                if(map.WorldScale)
                {
                    var size=RidgeScale.Site(Hull.Depot);
                    for(int row=0;row<=4;row++)
                    foreach(int offset in new[]{0,1,-1,2,-2})
                    {
                        var p=(X:ore.X+sign*(across+offset*(size.Width+2*Clearance)),
                            Y:ore.Y+22500+row*(size.Depth+2*Clearance));
                        if(RidgeSiting.Probe(v,worker,Hull.Depot,p.X,p.Y)=="") return p;
                    }
                }
                throw new InvalidOperationException($"No collector yard at {across}");
            }
            var near=Yard(0);
            int depot=Place(near);
            var spare=Yard(21000);
            int backup=Place(spare);
            int Train(Hull kind)
            {
                int previous=V().Stock;
                Order(d,seat,Maneuver.Train,depot,(int)kind);
                Require(V().Stock==previous-cfg.Price(kind),$"Unpaid {kind}");
                bool ReadyCrew(Contact c)=>c.Seat==seat && c.Kind==kind;
                Until(d,cfg.Duration(kind)+Duel.Rate,()=>V().Units.Any(ReadyCrew),$"No {kind} exit");
                var u=V().Units.Single(ReadyCrew);
                Order(d,seat,Maneuver.Stop,u.Id);
                Require(RidgeConvoy.Fits(V().Layout,kind,u.X,u.Y),$"{kind} spawned inside the depot");
                return u.Id;
            }
            int rig=Train(far ? Hull.Sifter : Hull.Sluice);
            var start=Packet(rig);
            int unseen=22+(1-seat)*2;
            Require(!V().Observed(unseen) && !RidgeActions.HarvestAccess(V(),start,unseen) &&
                Refused(Maneuver.Gather,rig,unseen) && Refused(Maneuver.Gather,rig,map.DrySites) &&
                Refused(Maneuver.Gather,rig,node,1) && !d.Apply(1-seat,new Directive(Maneuver.Gather,rig,node)) &&
                Refused(Maneuver.Operate,rig,(int)FieldOp.Unload) && RidgeActions.HarvestAccess(V(),start,node),
                $"Collector authority on bank {seat} {side}");
            Order(d,seat,Maneuver.Gather,rig,node);
            Until(d,2400,()=>d.HarvestSample(rig).WorkTicks>0,$"{side} rig did not reach seam {node}");
            var quote=Packet(rig);
            Require(quote.WorkTicks==cfg.GatherTicks-1 && quote.Detail.Total==cfg.GatherTicks &&
                !At(quote,(start.X,start.Y)) && V().Remaining[node]==raw && quote.Cargo==0,"Premature debit");
            Order(d,seat,Maneuver.Stop,rig);
            Advance(d,cfg.GatherTicks);
            Require(V().Remaining[node]==raw && A(rig).Cargo==0 && A(rig).WorkTicks==0,"Stopped scoop took ore");
            Order(d,seat,Maneuver.Gather,rig,node);
            Until(d,90,()=>d.HarvestSample(rig).WorkTicks==1,"No final scoop tick");
            Order(d,seat,Maneuver.Gather,rig,node);
            Require(A(rig).WorkTicks==1 && V().Remaining[node]==raw,"Repeat gather changed a quote");
            d.Step();
            int first=Math.Min(raw,cfg.Load(far));
            var load=Packet(rig);
            Require(load.Cargo==first && load.CargoKind==(far ? 1 : 0) && d.HarvestSample(rig).Source==node &&
                V().Remaining[node]==raw-first && V().DeliveredRare==0 && V().Delivered==0,
                "Raw load changed kind, source, amount or credited remotely");
            int rider=rig;
            if(far)
            {
                rider=Train(Hull.Thimble);
                const int transfer=(int)FieldOp.Transfer;
                Require(Refused(Maneuver.Operate,rig,(int)FieldOp.Unload) &&
                    Refused(Maneuver.Operate,rig,transfer,worker) &&
                    Refused(Maneuver.Operate,rig,transfer,Own(d,1-seat,Hull.Worker).Id) &&
                    RidgeActions.HarvestNeed(V(),A(rig),FieldOp.Transfer,rider)=="","Wrong transfer target rules");
                Order(d,seat,Maneuver.Operate,rig,transfer,rider);
                Require(A(rider).State==Work.Move && A(rig).Detail.Partner==rider && A(rider).Detail.Partner==rig &&
                    A(rider).Cargo==0 && Refused(Maneuver.Operate,rig,transfer,rider),"Duplicate or remote handoff");
                Until(d,1800,()=>d.HarvestSample(rig).Left==1,"Waiting Thimble never reached bin");
                var rear=RidgeConvoy.Door(new RidgeSite(A(rig)),Hull.Thimble,d.HarvestSample(rider).Face);
                var receiving=Packet(rider);
                if(map.WorldScale)
                {
                    int delta=Math.Abs(A(rig).Heading-receiving.Heading);
                    Require(d.HarvestSample(rider).Face==3 && Math.Min(delta,3600-delta)<=1,
                        $"Bay alignment {A(rig).Heading} / {receiving.Heading} face {d.HarvestSample(rider).Face}");
                }
                Require(At(receiving,rear) && receiving.Detail.Left==1 && receiving.Detail.Partner==rig &&
                    receiving.Detail.Mode==FieldOp.Transfer && receiving.Cargo==0 && Packet(rig).Cargo==first,
                    "Thimble received material before physical handoff");
                Order(d,seat,Maneuver.Stop,rider);
                Advance(d,2);
                Require(A(rig).Detail.Mode==FieldOp.None && A(rider).Detail.Partner==0 &&
                    A(rig).Cargo==first && A(rider).Cargo==0,"Interrupted transfer lost or duplicated load");
                Order(d,seat,Maneuver.Operate,rig,transfer,rider);
                Until(d,90,()=>d.HarvestSample(rig).Left==1,"Handoff could not restart");
                Raid(rider);
                Require(A(rig).Cargo==first && A(rig).Detail.Partner==0 && A(rig).Detail.Left==0 &&
                    A(rig).Crew.Credits==0 && Refused(Maneuver.Operate,rig,transfer,rider),
                    "Killed Thimble took material or awarded service at handoff");
                rider=Train(Hull.Thimble);
                Order(d,seat,Maneuver.Operate,rig,transfer,rider);
                Until(d,1800,()=>d.HarvestSample(rider).Cargo!=0,"Replacement Thimble could not collect");
                Require(A(rig).Cargo==0 && A(rider).Cargo==first && A(rider).CargoKind==1 &&
                    Packet(rig).Detail.Charge==d.Tick && d.HarvestSample(rider).Source==node &&
                    V().DeliveredRare==0,"Transfer minted, lost or refined material");
            }
            else
            {
                Require(load.Detail.Charge==d.Tick,"Sluice did not mark its committed scoop");
                Order(d,seat,Maneuver.Stop,rig);
                Advance(d,Duel.Rate);
                Require(A(rig).Cargo==first && A(rig).State==Work.Idle && V().Delivered==0 &&
                    RidgeActions.HarvestNeed(V(),A(rig),FieldOp.Unload,0)=="","Held load was lost");
                Order(d,seat,Maneuver.Operate,rig,(int)FieldOp.Unload);
            }

            int stock=V().Stock,premium=V().Rare;
            Require(A(rider).State==Work.Return && d.HarvestSample(rider).Receiver==depot,"Wrong original receiver");
            Raid(depot);
            Require(Packet(rider).Cargo==first && d.HarvestSample(rider).Receiver==backup &&
                V().Stock==stock && V().Rare==premium,"Destroyed receiver settled or duplicated a load");
            Until(d,2400,()=>d.HarvestSample(rider).Cargo==0,"No delivery to backup");
            Require(Enumerable.Range(0,RidgeSite.Faces).Any(i=>At(A(rider),
                RidgeConvoy.Door(new RidgeSite(A(backup)),A(rider).Kind,i))),"Credit away from receiver");
            if(far)
            {
                Require(A(rig).Cargo==raw-first && A(rig).Detail.Partner==rider && V().DeliveredRare==first*125/100,
                    "Standing Sifter did not prepare the second load");
                Until(d,3600,()=>A(rider).Crew.Credits==2,"Last partial load never reached depot");
            }
            Advance(d,Duel.Rate);
            int credit=raw*125/100,fraction=raw*125%100;
            var end=V();
            Require(A(rig).State==Work.Idle && A(rig).Detail.Partner==0 && A(rider).Cargo==0 &&
                A(rider).Crew.Lineage==rider && A(rider).Crew.Credits==(far ? 2 : 1) &&
                A(rig).Crew.Lineage==rig && A(rig).Crew.Credits==(far ? 2 : 1) &&
                end.Stock==stock+(far ? 0 : credit) && end.Rare==premium+(far ? credit : 0) &&
                (far ? end.RareFraction : end.AlloyFraction)==fraction &&
                (far ? end.DeliveredRare : end.Delivered)==credit && (far || A(rider).Detail.Charge==0) &&
                Refused(Maneuver.Operate,rider,(int)FieldOp.Unload),"Final fractional receipt or release");
            if(far)
            {
                // The same named surveyor can hold a standing haul without a
                // Sifter. Its certified point must survive both deliveries.
                int alloy=node-1,amount=cfg.Load(false)+1;
                d.HarvestRemainder(alloy,amount);
                Order(d,seat,Maneuver.Operate,rider,(int)FieldOp.Survey);
                Require(Refused(Maneuver.Gather,rider,alloy),"A working surveyor was reassigned");
                Until(d,900,()=>A(rider).Detail.Deployed,"Survey never completed");
                var survey=A(rider);
                Order(d,seat,Maneuver.Gather,rider,alloy);
                Until(d,6500,()=>V().Delivered==amount*125/100,"Standing Thimble haul stalled");
                var after=Packet(rider);
                Require(after.Detail.Deployed && (after.Detail.SurveyX,after.Detail.SurveyY)==(survey.X,survey.Y) &&
                    after.Crew.Lineage==survey.Crew.Lineage && after.Crew.Credits==survey.Crew.Credits+2 &&
                    after.Cargo==0 && after.State==Work.Idle && V().DeliveredRare==credit &&
                    V().AlloyFraction==amount*125%100,"Standing haul lost survey, qualification or material");
            }
            else
            {
                // The carrier would unload this tick. Casualties resolve first.
                int rare=node+1;
                d.HarvestRemainder(rare,2);
                Order(d,seat,Maneuver.Gather,rig,rare);
                Until(d,4200,()=>d.HarvestSample(rig).Cargo==2 && d.HarvestArrival(rig),
                    "Loaded Sluice never reached the last delivery step");
                var atDoor=d.HarvestAtDoor(rig);
                Raid(rig);
                Require(atDoor(),"Sluice was killed away from the delivery face");
                Advance(d,Duel.Rate);
                Require(V().DeliveredRare==0 && V().Rare==premium,"Lethal arrival credited the cargo");
            }
            Console.WriteLine($"PASS bank {seat} {side} paid collectors, interrupted scoop and delivery, {raw} raw, {credit}.{fraction:00} refined");
        }
    }
}
