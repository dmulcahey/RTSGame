#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // The doctrine and two supports come from the convoy fixture. The
        // host buys the job normally and retains its original door throughout.
        private static (Duel Game,int Host,(int X,int Y) Door) BayOrder(RidgeMap board,int seat,Hull kind,bool paired=false)
        {
            var own=RidgeDesigns.Get(kind).Side;
            var other=own==Side.Custodians ? Side.FarShore : Side.Custodians;
            var cfg=Preset((GridField("startAlloy"),1800),(GridField("startRare"),200),
                (GridField("basePower"),8),(GridField("baseCompute"),8),(GridField("fog"),1),
                (GridField("weatherTicks"),0),(GridField("deployTicks"),15));
            var d=new Duel(Arena.Ridge,seat==0 ? own : other,seat==1 ? own : other,
                cfg,false,board,freePlacement:true);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Bay readiness");
            Order(d,seat,Maneuver.Found,0,(int)WorksAction.Commission);
            Advance(d,cfg.WorksSeat+2);
            int host=d.StageConvoy(seat,kind);
            d.Step();
            if(paired)
            {
                var site=new RidgeSite(Actor(d,seat,host));
                var partner=d.View(seat).Units.Single(c=>c.Seat==seat && c.Kind==site.Kind && c.Id!=host);
                d.DamagePost(partner.Id,0);
                d.DamagePost(host,0);
                d.Step();
                int gap=(seat==0 ? 2 : -2)*(site.HalfX+7000);
                d.StageLandmarkActor(seat,site.Kind,site.X+gap,site.Y);
                host=d.StageLandmarkActor(seat,site.Kind,site.X,site.Y);
            }
            var door=RidgeConvoy.Door(new RidgeSite(Actor(d,seat,host)),kind,2);
            Order(d,seat,Maneuver.Rally,host,door.X,door.Y);
            Order(d,seat,Maneuver.Train,host,(int)kind);
            Require(RidgeFabrication.Location(Actor(d,seat,host))==door,"Wrong reserved door");
            return (d,host,door);
        }

        private static void BayRelease(RidgeMap board,int seat,Hull kind,Hull blocker)
        {
            var (d,host,door)=BayOrder(board,seat,kind);
            string context=$"{kind} bank {seat} {blocker}";
            int actor=d.StageLandmarkActor(seat,blocker,door.X,door.Y);
            var producer=Actor(d,seat,host);
            var paid=producer.Jobs.Single();
            var lot=RidgeFabrication.Lot(new RidgeSite(producer),producer.Bay);
            var post=Enumerable.Range(0,RidgeSite.ExitCount).Select(i=>RidgeConvoy.Door(lot,blocker,i))
                .First(p=>d.OpenProjectStand(blocker,p.X,p.Y) &&
                    RidgeConvoy.Clear(d.View(seat).Layout,blocker,door.X,door.Y,p.X,p.Y));

            // Probe only the clearance command. Other ordinary economic
            // proposals are rejected here, then run normally below.
            void NoClearance(string scenario)
            {
                Duel.TrialOpponent()(ShelterPacket(d,seat),(owner,order)=>
                {
                    Require(owner==seat && !(order.Unit==actor && order.Action==Maneuver.March),
                        $"{context} unexpected clearance for {scenario}");
                    return false;
                });
            }
            NoClearance("unfinished job");
            Advance(d,paid.Duration+paid.DeployTicks);
            // A hot Far Shore plant may pause after the quoted work time.
            Until(d,3*paid.Duration,()=>Actor(d,seat,host).State==Work.Blocked,
                $"{context} missed deployment");
            Require(Actor(d,seat,host).Jobs.Single().Equals(paid),$"{context} blocked ticket changed");
            March(d,seat,actor,post);
            NoClearance("active march");
            Order(d,seat,Maneuver.Stop,actor);
            int threat=d.StageLandmarkActor(1-seat,Hull.Heavy,door.X,door.Y-Duel.Gap(blocker,Hull.Heavy)-500);
            Require(Actor(d,seat,threat).Seat!=seat,$"{context} unseen threat");
            NoClearance("visible fire");
            d.DamagePost(threat,0);
            d.Step();
            d.StageLandmarkActor(seat,Hull.Worker,post.X,post.Y);
            Until(d,d.Config.ThinkTicks,()=>d.Config.PlanDue(d.Tick),"No bay planning turn");
            d.Think(seat);
            var march=Actor(d,seat,actor);
            var launch=Actor(d,seat,host);
            Require(march.State==Work.Move && launch.State==Work.Blocked &&
                launch.Jobs.Single().Equals(paid) && RidgeFabrication.Location(launch)==door &&
                !Duel.TargetOverlap(kind,door.X,door.Y,march.Kind,march.TargetX,march.TargetY) &&
                !Duel.TargetOverlap(march.Kind,march.TargetX,march.TargetY,Hull.Worker,post.X,post.Y),
                $"{context} tick {d.Tick} blocked actor {march.State} to {march.TargetX},{march.TargetY}");
            int end=d.Tick+60*Duel.Rate;
            while(d.Tick<end && d.Winner<0 && Actor(d,seat,host).Queued!=0)
            {
                d.Step();
                d.Think(seat);
                if(!d.Config.PlanDue(d.Tick) || Actor(d,seat,host).Queued==0) continue;
                var moving=Actor(d,seat,actor);
                Require(moving.State==Work.Move && moving.TargetX==march.TargetX && moving.TargetY==march.TargetY,
                    $"{context} tick {d.Tick} clearance replaced by {moving.State}");
            }
            var final=ShelterPacket(d,seat);
            var cleared=final.Units.Single(c=>c.Id==actor);
            Require(final.Units.Count(c=>c.Seat==seat && c.Kind==kind)==1 &&
                At(final.Units.Single(c=>c.Seat==seat && c.Kind==kind),door) &&
                final.Units.Single(c=>c.Id==host).Bay==0 && final.Cancelled.Id!=paid.Id &&
                !Duel.TargetOverlap(kind,door.X,door.Y,cleared.Kind,cleared.X,cleared.Y),
                $"{context} tick {d.Tick} unreleased, actor {cleared.State} at {cleared.X},{cleared.Y}");
        }

        private static void BayFire(RidgeMap board,int seat,Hull kind)
        {
            // Both support faces are 7 m away. The paid host has the
            // later identity, so the ordinary fallback favours its partner.
            var (d,active,door)=BayOrder(board,seat,kind,true);
            int shooter=1-seat;
            var site=new RidgeSite(Actor(d,seat,active));
            int idle=d.View(seat).Units.Single(c=>c.Seat==seat && c.Kind==site.Kind && c.Id!=active).Id;
            int sign=seat==0 ? 1 : -1;
            int offset=sign*(site.HalfX+7000);
            int gun=d.StageLandmarkActor(shooter,Hull.Heavy,site.X+offset,site.Y);
            var bot=Duel.TrialOpponent();
            void Check(bool visible,int expected)
            {
                var v=ShelterPacket(d,shooter);
                var target=v.Units.Single(c=>c.Id==active);
                Require((target.Bay!=0)==visible && target.Jobs.Length==0 &&
                    v.Units.Any(c=>c.Id==idle && c.Bay==0),$"{kind} bank {seat} wrong bay disclosure");
                bot(v,(owner,order)=>owner==shooter && order.Unit==gun && d.Apply(owner,order));
                int actual=Actor(d,shooter,gun).AttackId;
                Require(actual==expected,$"{kind} bank {seat} visible {visible} expected {expected}, attacked {actual}");
            }
            Check(false,idle);
            int eye=d.StageLandmarkActor(shooter,Hull.Worker,door.X,door.Y);
            Check(true,active);
            d.SetObserverFixture(gun,(site.X+offset+sign*2000,site.Y));
            Check(true,idle);
            d.SetObserverFixture(gun,(site.X+offset,site.Y));
            Check(true,active);
            // Both faces remain visible here, but neither is within reach.
            d.SetObserverFixture(gun,(site.X+offset,site.Y+site.HalfY+12000));
            Check(true,idle);
            d.SetObserverFixture(gun,(site.X+offset,site.Y));
            Check(true,active);
            d.DamagePost(eye,0);
            d.Step();
            Check(false,idle);
        }

        internal static void BayTraffic()
        {
            var board=ConvoyBoard(68231);
            foreach(int seat in new[]{0,1})
            foreach(var kind in new[]{Hull.Procession,Hull.Mover})
            {
                BayRelease(board,seat,kind,kind==Hull.Procession ? Hull.Cradle : Hull.Shuttle);
                BayRelease(board,seat,kind,Hull.Worker);
                BayFire(board,seat,kind);
            }
            Console.WriteLine("PASS both banks, idle bay clearance, paid release and visible equal-range support choice");
        }
    }
}
