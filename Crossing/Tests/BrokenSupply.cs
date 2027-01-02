#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Select the depot, courier face and two Heavy stands together.
        // A foundation alone need not have a clear delivery lane beside it.
        internal const int SupplySector=40000;
        internal (int Yard,int Gun,(int X,int Y) Attack) StageDepotSupply(int seat,int home,int courier)
        {
            var hq=Find(home)!;
            var worker=Find(courier)!;
            var map=CurrentPassages;
            const int pitch=RidgeMap.ReliefPitch,leg=7300;
            int spacing=2*Scale.Gap(Hull.Worker,Hull.Heavy);
            var doors=Enumerable.Range(0,RidgeSite.Faces).Select(SiteOf(hq).Approach)
                .Where(p=>RidgeOpen(worker,p.X,p.Y) && map.Visible(p.X,p.Y,hq.MapX,hq.MapY)).ToArray();
            int lots=0,lanes=0;
            for(int dx=SupplySector+pitch;dx<=2*SupplySector;dx+=pitch)
            foreach(int side in new[]{1,-1})
            for(int i=0;i<=2*(dx/pitch);i++)
            {
                int x=hq.MapX+side*dx,y=hq.MapY+((i+1)/2)*(i%2==0 ? pitch : -pitch);
                var site=new RidgeSite(0,seat,Hull.Depot,x,y,scale:Scale);
                if(!map.Fits(site) || units.Exists(u=>u.Health>0 && OnFootprint(layout,site,
                    sides[u.Seat],u.Kind,u.MapX,u.MapY,u.Heading,u.FaceX,u.FaceY)))continue;
                lots++;
                var built=map.WithSites(map.Structures.Append(site).ToArray(),map.Supports);
                bool Stand(int a,int b)=>OpenProjectStand(Hull.Heavy,a,b) &&
                    RidgeConvoy.Fits(built,Hull.Heavy,a,b);
                var target=RidgeBody.From(Hull.Depot,x,y,0,0,0,sides[seat],Scale);
                foreach(var p in Enumerable.Range(0,RidgeSite.Faces).Select(site.Approach)
                    .OrderBy(p=>Distance2(hq,p.X,p.Y)))
                {
                    if(!RidgeOpen(worker,p.X,p.Y) || !RidgeConvoy.Fits(built,Hull.Worker,p.X,p.Y) ||
                        !built.Visible(p.X,p.Y,x,y))continue;
                    var wall=site.Nearest(p.X,p.Y);
                    int nx=Math.Sign(p.X-wall.X),ny=Math.Sign(p.Y-wall.Y);
                    int ax=p.X+nx*spacing,ay=p.Y+ny*spacing;
                    if(!Stand(ax,ay) || !RidgeBody.Point(ax,ay).To(target).Within(built,Config.Reach(Hull.Heavy)) ||
                        !built.FireLine(p.X,p.Y,ax,ay))continue;
                    // Keep the ambusher off the delivery lane. Search both
                    // directions along the frontage, outside the depot wall.
                    foreach(int run in new[]{leg,-leg})
                    {
                        int gx=ax+ny*run,gy=ay-nx*run;
                        if(!Stand(gx,gy) || !built.FireLine(gx,gy,ax,ay) || !map.FireLine(gx,gy,ax,ay) ||
                            !RidgeConvoy.Clear(built,Hull.Worker,p.X,p.Y,gx,gy))continue;
                        // The shot removes the depot. A surviving courier may
                        // need to turn around terrain on the longer trip home.
                        lanes++;
                        if(!doors.Any(q=>RidgeConvoy.Plan(map,Hull.Worker,gx,gy,q.X,q.Y)!=null))continue;
                        int yard=StageLandmarkActor(seat,Hull.Depot,x,y);
                        int gun=StageLandmarkActor(seat,Hull.Heavy,gx,gy);
                        StageEmptyMagazine(gun);
                        StageReach(courier,p);
                        if(!RepairReach(worker,Find(yard)!))throw new InvalidOperationException("Depot pickup beyond reach");
                        return (yard,gun,(ax,ay));
                    }
                }
            }
            throw new InvalidOperationException($"No remote supply lane with a firing line and HQ return on {map.Code} seat {seat}: {lots} foundations, {lanes} lanes, {doors.Length} doors.");
        }

        internal int StageSupplyAmbush(int yard,(int X,int Y) attack)
        {
            var post=Find(yard)!;
            int foe=1-post.Seat;
            int id=StageLandmarkActor(foe,Hull.Heavy,attack.X,attack.Y);
            // Check the occupied world for the wall, and the attacker's
            // actual sensor and firing solution before issuing its order.
            if(CurrentPassages.FireLine(attack.X,attack.Y,2*post.MapX-attack.X,2*post.MapY-attack.Y))
                throw new InvalidOperationException($"Transparent depot {yard} from {attack}");
            if(!RidgeVisible(foe,post) || !InFireRange(Find(id)!,post))
                throw new InvalidOperationException($"No Heavy shot at depot {yard} from {attack}");
            return id;
        }
    }

    public static partial class DuelChecks
    {
        // Start with an empty Heavy and two operating sites. After pickup,
        // use a real hostile shot to remove the source. No teleporting a
        // loaded carrier, returning a credit or injecting the replacement.
        internal static void BrokenSupply()
        {
            const string ticket="TACTICS.DuelChecks.BrokenSupply";
            foreach (int seat in new[] { 0, 1 })
            {
                int foe=1-seat;
                var cfg=Preset((GridField("startAlloy"),10),(GridField("packCost"),8),
                    (GridField("packTicks"),6),(GridField("magazine"),4));
                var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,true,RidgeMap.Generate(68231));
                Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady,"Supply readiness");
                int worker=Own(d,seat,Hull.Worker).Id,hq=Own(d,seat,Hull.Base).Id;
                var (yard,gun,attack)=d.StageDepotSupply(seat,hq,worker);
                string predicate=$"depot-loss/seat-{seat}";
                int began=d.Tick;
                using var gameplay=Scenario.TimedGameplay(d,predicate,casePrefix:ticket);
                Order(d,seat,Maneuver.Stance,gun,(int)FirePolicy.Hold);
                var source=Actor(d,seat,yard);
                var receiving=Actor(d,seat,hq);
                Contact Crew()=>Actor(d,seat,worker);
                Contact Battery()=>Actor(d,seat,gun);
                var cost=d.Config.PackCost;
                var paid=d.Config.StartAlloy-cost;
                Order(d,seat,Maneuver.Duty,worker,(int)Duty.Service);
                Until(d,Duel.Rate,()=>Crew().ResupplyId==gun,"Missing standing supply dispatch");
                Require(d.HarvestSample(worker).Receiver==yard && Crew().AmmoPack==0 &&
                    d.View(seat).Stock==paid,"Missing depot claim or pack debit");
                Until(d,Duel.Rate,()=>Crew().AmmoPack==4,"The inland depot did not supply the post");
                Require(d.View(seat).Stock==paid && Battery().Rounds==0 &&
                    WorkLegTicks(d,seat,Crew())>0,"Pre-delivery balance or route");
                // The new capacity leaves two rounds aboard after handoff.
                Adjust(d,GridField("magazine"),2);
                int enemy=d.StageSupplyAmbush(yard,attack);
                Order(d,foe,Maneuver.Stance,enemy,(int)FirePolicy.Hold);
                d.DamagePost(yard,1);
                Order(d,foe,Maneuver.Attack,enemy,yard);
                d.Step();
                Require(d.View(seat).Events.Any(e=>e.Source==enemy && e.Target==yard && e.Lethal) &&
                    d.View(seat).Units.All(u=>u.Id!=yard),"Blast failed to remove the source");
                Until(d,Duel.Rate,()=>Crew().Standby==Standby.Unsafe,"Automatic supply ignored danger");
                Require(d.View(seat).ReportedContact(enemy)!=null,"Automatic service reacted to an unseen gun");
                Require(Crew().AmmoPack==4 && Crew().Duty==Duty.Service && Battery().Rounds==0 &&
                    !d.Apply(seat,new Directive(Maneuver.Resupply,worker,yard)) &&
                    d.View(seat).Stock==paid,"Unsafe hold unloaded or refunded");
                Order(d,seat,Maneuver.Resupply,worker,gun);
                Require(Crew().Duty==Duty.Off && WorkLegTicks(d,seat,Crew())>0,
                    "Dispatch did not override the automatic hold with a real handoff route");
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
                var footprint=new RidgeSite(receiving);
                var loaded=Crew();
                Require(Enumerable.Range(0,RidgeSite.Faces).Any(i=>footprint.Approach(i)==(loaded.TargetX,loaded.TargetY)) &&
                    WorkLegTicks(d,seat,loaded)<=limit,"Missing ordered return to an HQ face");
                int start=d.Tick;
                // Check progress once a simulated second on the long leg.
                while(d.Winner<0 && d.Tick-start<limit && Crew().AmmoPack>0)
                    Advance(d,Duel.Rate);
                // The revised solo snapshot is sent only to the human. The bot consumes View directly.
                var end=seat==0?ShelterPacket(d,seat):d.View(seat);
                var returned=end.Units.Single(c=>c.Id==worker);
                // The HQ's side doors can be over nine metres from its
                // centre. Check two-axis reach from the actual wall.
                var contact=footprint.Nearest(returned.X,returned.Y);
                long fx=returned.X-contact.X,fy=returned.Y-contact.Y;
                var returnedRounds=end.Units.Single(c=>c.Id==hq).AmmoPack;
                Require(returned.AmmoPack==0 && fx*fx+fy*fy<=(long)RidgeSite.Access*RidgeSite.Access &&
                    returnedRounds==2 && Battery().Rounds==1 &&
                    end.Stock==paid && !d.Apply(seat,new Directive(Maneuver.Resupply,worker,hq)),
                    $"Remaining rounds did not reach HQ once seat={seat} pack={returned.AmmoPack} " +
                    $"store={returnedRounds} gun={Battery().Rounds} stock={end.Stock}/{paid} " +
                    $"offset={returned.X-receiving.X},{returned.Y-receiving.Y} wall={fx},{fy} at {d.Tick-start}/{limit}");
                Scenario.ObserveOutcome(predicate,new { Seat=seat,Depot=yard,Receiver=hq,Worker=worker,
                    Heavy=gun,Started=began,Ended=d.Tick },casePrefix:ticket);
                Console.WriteLine($"PASS seat {seat}: lost loaded supply point, safe hold, manual override, one hit, two rounds returned to HQ in {d.Tick-start} ticks for one charge of {cost}");
            }
        }
    }
}
