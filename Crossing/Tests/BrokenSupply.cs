#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Fixed permit boxes can block the actual outer face of a depot.
        // Place the completed depot on a surveyed lot in another sector.
        internal const int SupplySector=40000;
        internal int SupplyPost(int seat,int home)
        {
            var hq=Find(home)!;
            var map=CurrentPassages;
            int inward=BankOf(seat)==0 ? 1 : -1;
            const int pitch=RidgeMap.ReliefPitch;
            // The valley can run between the base and the main channel.
            // Survey both flanks, retaining the required lateral separation.
            foreach(int side in new[]{inward,-inward})
            for(int dx=SupplySector+pitch;dx<=2*SupplySector;dx+=pitch)
            for(int i=0;i<=2*(SupplySector/pitch);i++)
            {
                int x=hq.MapX+side*dx,y=hq.MapY+((i+1)/2)*(i%2==0 ? pitch : -pitch);
                var site=new RidgeSite(0,seat,Hull.Depot,x,y,scale:Scale,bank:BankOf(seat));
                if(!map.Fits(site) || units.Exists(u=>u.Health>0 && OnFootprint(layout,site,
                    sides[u.Seat],u.Kind,u.MapX,u.MapY,u.Heading,u.FaceX,u.FaceY)))continue;
                return StageLandmarkActor(seat,Hull.Depot,x,y);
            }
            throw new InvalidOperationException($"No legal remote depot for {seat} on {layout.Code}.");
        }

        // Use the producer's real opening and an unoccupied delivery leg.
        // No actor is relocated once the crew starts its paid assignment.
        internal void StageDepotSupply(int depot,int courier,int gun)
        {
            var worker=Find(courier)!;
            var heavy=Find(gun)!;
            var yard=Find(depot)!;
            var site=SiteOf(yard);
            var map=CurrentPassages;
            const int leg=7300;
            // Keep the attacker beside, never across the courier's path.
            var attack=Enumerable.Range(0,RidgeSite.ExitCount).Select(i=>site.ExitAt(i,3500))
                .First(a=>OpenProjectStand(Hull.Heavy,a.X,a.Y));
            foreach(var p in site.WorkFrontage(map).OrderBy(p=>Math.Abs(p.X-attack.X)+Math.Abs(p.Y-attack.Y)))
            {
                if(!RidgeOpen(worker,p.X,p.Y) || !map.Visible(p.X,p.Y,site.X,site.Y) ||
                    TargetOverlap(Hull.Worker,p.X,p.Y,Hull.Heavy,attack.X,attack.Y,Scale))continue;
                var wall=site.Nearest(p.X,p.Y);
                int x=p.X+(p.X==wall.X ? Math.Sign(p.X-attack.X)*leg : 0);
                int y=p.Y+(p.Y==wall.Y ? Math.Sign(p.Y-attack.Y)*leg : 0);
                long dx=x-attack.X,dy=y-attack.Y;
                if((x,y)==p || dx*dx+dy*dy>(long)Config.Reach(Hull.Heavy)*Config.Reach(Hull.Heavy) ||
                    !RidgeOpen(heavy,x,y) || !RidgeConvoy.Clear(map,Hull.Worker,p.X,p.Y,x,y))continue;
                StageReach(gun,(x,y));
                StageReach(courier,p);
                if(!RepairReach(worker,yard))throw new InvalidOperationException("Depot pickup beyond reach");
                return;
            }
            throw new InvalidOperationException($"No legal depot pickup on {map.Code} bank {worker.Seat}.");
        }
    }

    public static partial class DuelChecks
    {
        // Start with an empty Heavy and two operating sites. After pickup,
        // use a real hostile shot to remove the source. No teleporting a
        // loaded carrier, returning a credit or injecting the replacement.
        internal static void BrokenSupply()
        {
            foreach (int seat in new[] { 0, 1 })
            {
                int foe=1-seat;
                var cfg=Preset((GridField("startAlloy"),10),(GridField("packCost"),8),
                    (GridField("packTicks"),6),(GridField("magazine"),4));
                var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,true,RidgeMap.Generate(68231));
                Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.BothReady,"Supply readiness");
                int worker=Own(d,seat,Hull.Worker).Id, gun=d.EmptyGun(seat);
                int hq=Own(d,seat,Hull.Base).Id, yard=d.SupplyPost(seat,hq);
                var source=Actor(d,seat,yard);
                var receiving=Actor(d,seat,hq);
                d.StageDepotSupply(yard,worker,gun);
                Contact Crew()=>Actor(d,seat,worker);
                Contact Battery()=>Actor(d,seat,gun);
                var cost=d.Config.PackCost;
                var paid=d.Config.StartAlloy-cost;
                Order(d,seat,Maneuver.Duty,worker,(int)Duty.Service);
                Until(d,2*Duel.Rate,()=>Crew().AmmoPack==4,"The inland depot did not supply the post");
                Require(d.View(seat).Stock==paid && Battery().Rounds==0,"Pre-delivery balance");
                // The new capacity leaves two rounds aboard after handoff.
                Adjust(d,GridField("magazine"),2);
                int enemy=d.StageSiege(yard);
                Order(d,foe,Maneuver.Stance,enemy,(int)FirePolicy.Hold);
                d.DamagePost(yard,1);
                Order(d,foe,Maneuver.Attack,enemy,yard);
                d.Step();
                Require(d.View(seat).Events.Any(e=>e.Target==yard && e.Lethal) &&
                    d.View(seat).Units.All(u=>u.Id!=yard),"Blast failed to remove the source");
                Until(d,Duel.Rate,()=>Crew().Standby==Standby.Unsafe,"Automatic supply ignored danger");
                Require(Crew().AmmoPack==4 && Crew().Duty==Duty.Service && Battery().Rounds==0 &&
                    !d.Apply(seat,new Directive(Maneuver.Resupply,worker,yard)) &&
                    d.View(seat).Stock==paid,"Unsafe hold unloaded or refunded");
                Order(d,seat,Maneuver.Resupply,worker,gun);
                Require(Crew().Duty==Duty.Off,"Dispatch did not override the automatic hold");
                Until(d,8*Duel.Rate,()=>Battery().Rounds==2,"Manual handoff under threat");
                Require(Crew().AmmoPack==2 && d.View(seat).Stock==paid,"Paid pack was duplicated or discarded");
                Order(d,seat,Maneuver.Attack,gun,enemy);
                d.Step();
                Require(Battery().Rounds==1 && d.View(seat).Events.Any(e=>e.Source==gun && e.Target==enemy),
                    "Resupplied Heavy did not return fire");
                Order(d,seat,Maneuver.Stop,gun);
                Order(d,seat,Maneuver.Stance,gun,(int)FirePolicy.Hold);
                Order(d,seat,Maneuver.Resupply,worker,hq);
                int dx=Math.Abs(receiving.X-source.X);
                Require(dx>Duel.SupplySector && Crew().AmmoPack==2 && Actor(d,seat,hq).AmmoPack==0,
                    "Fallback must be a real trip to another sector");
                int limit=4*Duel.Rate*(dx+Math.Abs(receiving.Y-source.Y))/Crew().Speed;
                int start=d.Tick;
                // Check progress once a simulated second on the long leg.
                while(d.Winner<0 && d.Tick-start<limit && Crew().AmmoPack>0)
                    Advance(d,Duel.Rate);
                // The revised solo snapshot is sent only to the human. The bot consumes View directly.
                var end=seat==0?ShelterPacket(d,seat):d.View(seat);
                var returned=end.Units.Single(c=>c.Id==worker);
                // The HQ's side doors can be over nine metres from its
                // centre. Check two-axis reach from the actual wall.
                var footprint=new RidgeSite(receiving);
                var contact=footprint.Nearest(returned.X,returned.Y);
                long fx=returned.X-contact.X,fy=returned.Y-contact.Y;
                var returnedRounds=end.Units.Single(c=>c.Id==hq).AmmoPack;
                Require(returned.AmmoPack==0 && fx*fx+fy*fy<=(long)RidgeSite.Access*RidgeSite.Access &&
                    returnedRounds==2 && Battery().Rounds==1 &&
                    end.Stock==paid && !d.Apply(seat,new Directive(Maneuver.Resupply,worker,hq)),
                    $"Remaining rounds did not reach HQ once seat={seat} pack={returned.AmmoPack} " +
                    $"store={returnedRounds} gun={Battery().Rounds} stock={end.Stock}/{paid} " +
                    $"offset={returned.X-receiving.X},{returned.Y-receiving.Y} wall={fx},{fy} at {d.Tick-start}/{limit}");
                Console.WriteLine($"PASS seat {seat}: lost loaded supply point, safe hold, manual override, one hit, two rounds returned to HQ in {d.Tick-start} ticks for one charge of {cost}");
            }
        }
    }
}
