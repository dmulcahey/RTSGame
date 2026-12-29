#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // A second element approaches the same crossing. The actual formation
        // planner must narrow it at a standing root and deliver both hulls to
        // distinct slots. Check cover on the moving footprints, not just a ray.
        private static (int Heavy,int Scout,int X,int Y,int Pitch) StageCoveredColumn(
            Duel game,int seat,AmbushStand bridge)
        {
            var map=game.View(seat).Layout;
            int pitch=Math.Max(map.Scale.Gap(Hull.Heavy,Hull.Scout),RidgeFormation.DefaultPitch);
            int wall=Math.Max(map.Scale.Wall(Hull.Heavy),map.Scale.Wall(Hull.Scout));
            Require(map.PublicSpan(bridge.Span) && map.Open(bridge.Span),
                "The column must approach the same occupied crossing as the ambush");
            int x=map.SpanX(bridge.Span),y=map.SpanY(bridge.Span);
            int leg=3*RidgeMap.ReliefPitch;
            long Distance((int X,int Y) p,int ax,int ay)=>(long)(p.X-ax)*(p.X-ax)+(long)(p.Y-ay)*(p.Y-ay);
            // Keep the new element outside the first scout's detection
            // experiment, on the nearer of the two wooded approaches.
            int buffer=RidgeTactics.MaximumSight(game.Config,game.Config.Sight(Hull.Scout))+3*leg;
            foreach(var tree in map.HighlandForest().OrderBy(t=>Distance((t.X,t.Y),x,y)))
            {
                if(Distance(bridge.Spot,tree.X,tree.Y)<(long)buffer*buffer || !map.StandingTree(tree.X,tree.Y)) continue;
                int flare=Math.Clamp((2*tree.Radius*RidgeMap.FlareMmPerMetre+500)/1000,
                    RidgeMap.MinFlare,RidgeMap.MaxFlare);
                int edge=tree.Y+wall+flare+1,origin=tree.X-leg,goal=tree.X+leg;
                if(map.Overhead(tree.X,edge)!=RidgeMap.Canopy.Continuous ||
                    !RidgeConvoy.Clear(map,Hull.Heavy,origin,edge,goal,edge) ||
                    !RidgeConvoy.Clear(map,Hull.Scout,origin,edge+pitch,goal,edge+pitch) ||
                    !game.OpenProjectStand(Hull.Heavy,origin,edge) || !game.OpenProjectStand(Hull.Scout,origin,edge+pitch)) continue;
                var pair=new[]{new RidgeFormation.Member(1,Hull.Heavy,origin,edge),
                    new RidgeFormation.Member(2,Hull.Scout,origin,edge+pitch)};
                var route=RidgeFormation.PlanRoute(map,pair,goal,edge,RidgeFormation.RouteChoice.Fastest,OrderFlags.Direct);
                if(!route.Narrowed || !route.Guided) continue;
                int heavy=game.StageLandmarkActor(seat,Hull.Heavy,origin,edge);
                int scout=game.StageLandmarkActor(seat,Hull.Scout,origin,edge+pitch);
                Console.WriteLine($"COLUMN stem {tree.X},{tree.Y}, heavy {heavy}, scout {scout}, entry {origin},{edge}, exit {goal},{edge}");
                return (heavy,scout,goal,edge,pitch);
            }
            throw new InvalidOperationException($"Missing a covered mixed lane on {map.Code}.");
        }

        private static void MarchCoveredColumn(Duel game,int seat,AmbushProof proof,(int Heavy,int Scout,int X,int Y,int Pitch) column)
        {
            var view=game.View(seat);
            var known=view.Layout;
            int[] group={column.Heavy,column.Scout};
            var packet=MarchGroup(1,1,group,column.X,column.Y,heading:0,spacing:column.Pitch);
            var session=new RidgeArmyGesture.Session(game,seat,ArmyEpoch);
            var decision=session.Receive(packet)??throw new InvalidOperationException("Mixed ambush march was refused.");
            Require(decision.Complete && decision.Outcomes.All(o=>o.Stage==RidgeOrderStage.Accepted) &&
                decision.Plan.Route.Narrowed && decision.Orders.Count==group.Length &&
                decision.Orders.All(o=>(o.Flags&OrderFlags.Via)!=0) &&
                decision.Orders.Select(o=>(o.X2,o.Y2)).Distinct().Count()==1 &&
                decision.Orders.Select(o=>(o.X,o.Y)).Distinct().Count()==group.Length,
                "Mixed patrol lost a member, a common turn or its reformation slots.");
            bool[] covered=new bool[group.Length];
            int first=-1;
            Until(game,30*Duel.Rate,()=>
            {
                bool arrived=true;
                for(int i=0;i<group.Length;i++)
                {
                    var u=Actor(game,seat,group[i]);
                    var order=decision.Orders.Single(o=>o.Unit==u.Id);
                    if(At(u,(order.X,order.Y))) continue;
                    arrived=false;
                    if(u.X==view.ReportedContact(u.Id)!.X || known.Overhead(u.X,u.Y)!=RidgeMap.Canopy.Continuous) continue;
                    if(!covered[i]) Console.WriteLine($"Covered in motion {u.Id} at {u.X},{u.Y}, tick {game.Tick}");
                    covered[i]=true;
                    if(first<0) { first=game.Tick; proof.Mark(); }
                }
                return arrived;
            },"Mixed patrol did not reform.");
            Require(covered.All(c=>c) && known.SameCuts(game.View(seat).Layout),
                $"Mixed column failed to enter uncut continuous cover. Heavy {covered[0]}, scout {covered[1]}.");
            proof.Mark();
            Console.WriteLine($"PASS covered mixed column seat {seat} reformed at tick {game.Tick}");
        }

        // The observer behind the trunk must initially have no ray to the
        // full-roof target. Later move around the same tree below the crown.
        private static (int Eye,(int X,int Y) To,(int X,int Y) From) ApproachCover(Duel game,int seat,int subject)
        {
            var map=game.View(seat).Layout;
            var target=Actor(game,seat,subject);
            int step=RidgeMap.ReliefPitch/2;
            for(int i=-6;i<=6;i++)
            for(int j=-6;j<=6;j++)
            {
                int x=target.X+i*step,y=target.Y+j*step;
                if(!game.OpenProjectStand(Hull.Scout,x,y) || map.WoodlandSight(x,y,target.X,target.Y) ||
                    !map.Visible(x,y,target.X,target.Y)) continue;
                for(int a=-4;a<=4;a++)
                for(int b=-4;b<=4;b++)
                {
                    int tx=target.X+a*step,ty=target.Y+b*step;
                    if(!game.OpenProjectStand(Hull.Scout,tx,ty) ||
                        map.Overhead(tx,ty)==RidgeMap.Canopy.Open ||
                        !map.FireLine(tx,ty,target.X,target.Y) ||
                        map.SupportGrade(tx,ty)+RidgeTactics.SensorHeight>=map.SupportGrade(target.X,target.Y)+map.CanopyHeight ||
                        !RidgeConvoy.Clear(map,Hull.Scout,x,y,tx,ty) ||
                        !RidgeConvoy.Clear(map,Hull.Scout,tx,ty,x,y)) continue;
                    int eye=game.StageLandmarkActor(1-seat,Hull.Scout,x,y);
                    Console.WriteLine($"COVER subject {subject} at {target.X},{target.Y}, ground scout {eye} from {x},{y} to {tx},{ty}");
                    return (eye,(tx,ty),(x,y));
                }
            }
            throw new InvalidOperationException($"No blind and sighted approaches under {map.Code} guard {subject}");
        }

        private static void CompareCrownSight(Duel game,int seat,AmbushProof proof,
            (int Gun,int Watch) patchy,(int Gun,int Watch) full,(int Eye,(int X,int Y) To,(int X,int Y) From) scout)
        {
            int other=1-seat;
            bool Sees(int id)=>game.View(other).ReportedContact(id)!=null;
            bool Shot(int id)=>game.View(seat).Events.Any(e=>e.Source==id && e.Tick==game.Tick &&
                e.Phase is RidgeEventPhase.Launch or RidgeEventPhase.Instant);
            Require(!Sees(full.Gun) && !Sees(patchy.Gun) && !game.Apply(other,new Directive(Maneuver.Attack,full.Watch,full.Gun)),
                "High observer or screened scout acquired a hidden guard before it fired.");
            foreach(var pair in new[]{patchy,full})
                Order(game,seat,Maneuver.Attack,pair.Gun,pair.Watch);
            game.Step();
            int fired=game.Tick;
            Require(Shot(patchy.Gun) && Shot(full.Gun) && Sees(patchy.Gun) && !Sees(full.Gun),
                "A shot did not expose its source through patchy crowns or leaked through a closed roof.");
            proof.Mark();
            foreach(var pair in new[]{patchy,full}) Order(game,seat,Maneuver.Stop,pair.Gun);
            Advance(game,game.Config.ShotRevealTicks-1);
            Require(Sees(patchy.Gun) && !Sees(full.Gun),"Early expiry or unearned contact.");
            game.Step();
            Require(!Sees(patchy.Gun) && !Sees(full.Gun) && Actor(game,seat,patchy.Gun).Health>0 &&
                !game.Apply(other,new Directive(Maneuver.Attack,patchy.Watch,patchy.Gun)),
                "Expired firing exposure remained targetable.");
            proof.Mark();
            Console.WriteLine($"PASS high observers seat {other}, patchy guard {patchy.Gun} visible {fired} to {game.Tick-1}, continuous guard {full.Gun} hidden.");
            March(game,other,scout.Eye,scout.To);
            Until(game,8*Duel.Rate,()=>At(Actor(game,other,scout.Eye),scout.To),"Ground scout never acquired the observation stand.");
            game.Step();
            Require(Sees(full.Gun) && !Sees(patchy.Gun),"Ground scout did not identify just the guard below the crown.");
            proof.Mark();
            Console.WriteLine($"PASS ground scout {scout.Eye} spots previously hidden guard {full.Gun} at tick {game.Tick}.");
            March(game,other,scout.Eye,scout.From);
            Until(game,8*Duel.Rate,()=>At(Actor(game,other,scout.Eye),scout.From),"Ground scout could not withdraw.");
            game.Step();
            Require(!Sees(full.Gun) && !game.Apply(other,new Directive(Maneuver.Attack,full.Watch,full.Gun)),
                "High observer retained ground contact after spotter withdrawal.");
            proof.Mark();
        }
    }
}
