#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // The doctrine and two supports come from the convoy fixture. The
        // host buys the job normally and retains its original door throughout.
        private static void BayProject(RidgeMap board,int seat,Hull kind)
        {
            var own=RidgeDesigns.Get(kind).Side;
            var other=own==Side.Custodians ? Side.FarShore : Side.Custodians;
            var cfg=Preset((GridField("startAlloy"),1800),(GridField("startRare"),200),
                (GridField("basePower"),8),(GridField("baseCompute"),8),(GridField("fog"),1),
                (GridField("weatherTicks"),0),(GridField("deployTicks"),15));
            var d=new Duel(Arena.Ridge,seat==0 ? own : other,seat==1 ? own : other,
                cfg,false,board,freePlacement:true);
            using var recording=RecordProject(d);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Bay readiness");
            Order(d,seat,Maneuver.Found,0,(int)WorksAction.Commission);
            Advance(d,cfg.WorksSeat+2);
            int host=d.StageConvoy(seat,kind);
            recording.Staged();
            d.Step();

            // One opening supplies the alternate blocker and the two-host
            // targeting test. Both cuts are on the same tick as the payment.
            int tick=d.Tick, before=recording.InputCount;
            var door=BayOrder(d,seat,kind,host);
            int paid=recording.InputCount;
            var match=BayRelease(d,recording,seat,kind,host,door,
                kind==Hull.Procession ? Hull.Cradle : Hull.Shuttle);
            var crew=match.Fork(tick,paid);
            using var alternate=RecordProject(crew);
            BayRelease(crew,alternate,seat,kind,host,door,Hull.Worker);
            BayFire(match.Fork(tick,before),seat,kind,host);
        }

        private static (int X,int Y) BayOrder(Duel d,int seat,Hull kind,int host)
        {
            var door=RidgeConvoy.Door(new RidgeSite(Actor(d,seat,host)),kind,2);
            Order(d,seat,Maneuver.Rally,host,door.X,door.Y);
            var before=d.View(seat);
            Order(d,seat,Maneuver.Train,host,(int)kind);
            var after=d.View(seat);
            var producer=after.Units.Single(c=>c.Id==host);
            var paid=producer.Jobs.Single();
            Require(RidgeFabrication.Location(producer)==door && paid.Kind==kind &&
                before.Stock-after.Stock==paid.Alloy && before.Rare-after.Rare==paid.Rare,
                "Wrong reserved door or landmark payment");
            return door;
        }

        private static RecordedMatch BayRelease(Duel d,MatchRecording recording,int seat,Hull kind,
            int host,(int X,int Y) door,Hull blocker)
        {
            string context=$"{kind} bank {seat} {blocker}";
            int actor=d.StageLandmarkActor(seat,blocker,door.X,door.Y);
            recording.Staged();
            var producer=Actor(d,seat,host);
            var paid=producer.Jobs.Single();
            int assembly=d.Tick+paid.Duration/2;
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
            var occupied=BeforeFixture(d,recording);
            int threat=d.StageLandmarkActor(1-seat,Hull.Heavy,door.X,door.Y-Duel.Gap(blocker,Hull.Heavy)-500);
            recording.Staged();
            Require(Actor(d,seat,threat).Seat!=seat,$"{context} unseen threat");
            NoClearance("visible fire");
            d.DamagePost(threat,0);
            recording.Staged();
            d.Step();
            d.StageLandmarkActor(seat,Hull.Worker,post.X,post.Y);
            recording.Staged();
            Until(d,d.Config.ThinkTicks,()=>d.Config.PlanDue(d.Tick),"No bay planning turn");
            int blocked=d.Tick, cut=recording.InputCount;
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

            var match=ReplayProject(d,recording,assembly,-1,occupied,context);
            var part=Actor(match.Fork(assembly),seat,host);
            Require(part.Fabricated>0 && part.Fabricated<RidgeFabrication.Complete &&
                part.Jobs.Single().Equals(paid) && RidgeFabrication.Location(part)==door,
                $"{context} lost paid assembly at {assembly}");

            // Reapply just the recorded AI clearance in the release branch.
            // This excludes unrelated economic decisions from the comparison.
            var move=match.Inputs.Skip(cut).First(i=>i.Tick==blocked && i.Seat==seat && i.Accepted &&
                i.Origin==InputOrigin.Controller && i.Order.Action==Maneuver.March && i.Order.Unit==actor);
            var hold=match.Fork(blocked,cut);
            var release=match.Fork(blocked,cut);
            var cancel=match.Fork(blocked,cut);
            var balance=hold.View(seat);
            var refund=new Directive(Maneuver.CancelJob,host,paid.Id);
            Require(release.Apply(seat,move.Order) && cancel.Apply(seat,refund) && !cancel.Apply(seat,refund),
                $"{context} invalid release or duplicate refund");
            int window=final.Tick-blocked+Duel.Rate;
            Advance(hold,window);
            Advance(release,window);
            Advance(cancel,window);
            var held=hold.View(seat);
            var launched=release.View(seat);
            var stopped=cancel.View(seat);
            var waiting=Actor(hold,seat,host);
            Require(waiting.State==Work.Blocked && waiting.Fabricated==RidgeFabrication.Complete &&
                waiting.Jobs.Single().Equals(paid) &&
                RidgeFabrication.Location(waiting)==door && !held.Units.Any(c=>c.Seat==seat && c.Kind==kind) &&
                held.Stock==balance.Stock && held.Rare==balance.Rare,
                $"{context} hold changed the ticket or balance");
            var child=launched.Units.Single(c=>c.Seat==seat && c.Kind==kind);
            Require(At(child,door) && Actor(release,seat,host).Queued==0 && Actor(release,seat,host).Bay==0 &&
                !release.Apply(seat,refund) && launched.Stock==balance.Stock && launched.Rare==balance.Rare,
                $"{context} release failed or charged twice");
            Require(stopped.Cancelled.Equals(paid) && Actor(cancel,seat,host).Bay==0 &&
                Actor(cancel,seat,host).Queued==0 && !stopped.Units.Any(c=>c.Seat==seat && c.Kind==kind) &&
                stopped.Stock==balance.Stock+paid.Alloy && stopped.Rare==balance.Rare+paid.Rare,
                $"{context} cancellation lost its ticket or refund");
            return match;
        }

        private static void BayFire(Duel d,int seat,Hull kind,int host)
        {
            // Both support faces are 7 m away. The paid host has the
            // later identity, so the ordinary fallback favours its partner.
            using var recording=RecordProject(d,1); // Two ticks with several same-tick observations.
            var first=new RidgeSite(Actor(d,seat,host));
            int partner=d.View(seat).Units.Single(c=>c.Seat==seat && c.Kind==first.Kind && c.Id!=host).Id;
            d.DamagePost(partner,0);
            recording.Staged();
            d.DamagePost(host,0);
            recording.Staged();
            d.Step();
            int tick=d.Tick, cut=recording.InputCount;
            int gap=(seat==0 ? 2 : -2)*(first.HalfX+7000);
            d.StageLandmarkActor(seat,first.Kind,first.X+gap,first.Y);
            recording.Staged();
            int active=d.StageLandmarkActor(seat,first.Kind,first.X,first.Y);
            recording.Staged();
            var door=BayOrder(d,seat,kind,active);
            int shooter=1-seat;
            var site=new RidgeSite(Actor(d,seat,active));
            int idle=d.View(seat).Units.Single(c=>c.Seat==seat && c.Kind==site.Kind && c.Id!=active).Id;
            int sign=seat==0 ? 1 : -1;
            int offset=sign*(site.HalfX+7000);
            int gun=d.StageLandmarkActor(shooter,Hull.Heavy,site.X+offset,site.Y);
            recording.Staged();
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
            recording.Staged();
            Check(true,active);
            void Aim(int x,int y,int target)
            {
                d.SetObserverFixture(gun,(x,y));
                recording.Staged();
                Check(true,target);
            }
            Aim(site.X+offset+sign*2000,site.Y,idle);
            Aim(site.X+offset,site.Y,active);
            // Both faces remain visible here, but neither is within reach.
            Aim(site.X+offset,site.Y+site.HalfY+12000,idle);
            Aim(site.X+offset,site.Y,active);
            var observed=BeforeFixture(d,recording);
            d.DamagePost(eye,0);
            recording.Staged();
            d.Step();
            Check(false,idle);
            ReplayProject(d,recording,tick,cut,observed,$"{kind} bank {seat} paired supports");
        }

        internal static void BayTraffic()
        {
            var board=ConvoyBoard(ProjectSeed);
            foreach(int seat in new[]{0,1})
            foreach(var kind in new[]{Hull.Procession,Hull.Mover})
                BayProject(board,seat,kind);
            Console.WriteLine("PASS both banks, recorded assembly, idle bay clearance, hold, release, refund and visible equal-range support choice");
        }
    }
}
