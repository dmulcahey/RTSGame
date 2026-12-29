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
            d.Step();

            // One opening supplies the alternate blocker and the two-host
            // targeting test. Both cuts are on the same tick as the payment.
            int tick=d.Tick, before=recording.InputCount;
            var door=BayOrder(d,seat,kind,host);
            int paid=recording.InputCount;
            var match=BayRelease(d,recording,seat,kind,host,door,
                kind==Hull.Procession ? Hull.Cradle : Hull.Shuttle);
            // Seek back on one verified recording before either fork is
            // changed. Only the immutable survey is shared across the cuts.
            var opening=match.Open(tick,paid);
            var crew=opening.Game;
            opening.Seek(tick,before);
            using var alternate=RecordProject(crew);
            BayRelease(crew,alternate,seat,kind,host,door,Hull.Worker);
            BayFire(opening.Game,seat,kind,host);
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
            string context=$"{kind} seat {seat} {blocker}";
            var producer=Actor(d,seat,host);
            var paid=producer.Jobs.Single();
            var lot=RidgeFabrication.Lot(producer);
            // A jam pauses assembly itself. Block the exit during the paid
            // deployment countdown, after observing genuine partial work.
            Until(d,3*paid.Duration,()=>Actor(d,seat,host).Fabricated>0,$"{context} no assembly");
            int assembly=d.Tick;
            Until(d,3*paid.Duration,()=>Actor(d,seat,host).DeployTicks>0,$"{context} no deployment");
            int actor=d.StageLandmarkActor(seat,blocker,door.X,door.Y);
            var post=Enumerable.Range(0,RidgeSite.ExitCount).Select(i=>RidgeConvoy.Door(lot,blocker,i))
                .First(p=>d.OpenProjectStand(blocker,p.X,p.Y) &&
                    RidgeConvoy.Clear(d.View(seat).Layout,blocker,door.X,door.Y,p.X,p.Y));

            var receiver=new SeatReceiver();
            // Probe only the clearance command. Other ordinary economic
            // proposals are rejected here, then run normally below.
            void NoClearance(string scenario)
            {
                receiver.ReadSnapshot(d.View(seat),out var view);
                Duel.TrialOpponent()(view,(owner,order)=>
                {
                    Require(owner==seat && !(order.Unit==actor && order.Action==Maneuver.March),
                        $"{context} unexpected clearance for {scenario}");
                    return false;
                });
            }
            NoClearance("before obstruction is reported");
            Until(d,3*paid.Duration,()=>Actor(d,seat,host).State==Work.Blocked,
                $"{context} missed deployment");
            Require(Actor(d,seat,host).Jobs.Single().Equals(paid),$"{context} blocked ticket changed");
            March(d,seat,actor,post);
            NoClearance("active march");
            Order(d,seat,Maneuver.Stop,actor);
            var occupied=BeforeFixture(d,recording);
            int threat=d.StageLandmarkActor(1-seat,Hull.Heavy,door.X,door.Y-d.Scale.Gap(blocker,Hull.Heavy)-500);
            Require(Actor(d,seat,threat).Seat!=seat,$"{context} unseen threat");
            NoClearance("visible fire");
            d.DamagePost(threat,0);
            d.Step();
            int parked=d.StageLandmarkActor(seat,Hull.Worker,post.X,post.Y);
            Until(d,d.Config.ThinkTicks,()=>d.Config.PlanDue(d.Tick),"No bay planning turn");
            int blocked=d.Tick, cut=recording.InputCount;
            d.Think(seat);
            var march=Actor(d,seat,actor);
            var launch=Actor(d,seat,host);
            // The parked product owns its oriented body. The departing
            // blocker still needs room to turn, and a free leg past the post.
            Require(march.State==Work.Move && launch.State==Work.Blocked &&
                launch.Jobs.Single().Equals(paid) && RidgeFabrication.Location(launch)==door &&
                lot.Distance(march.TargetX,march.TargetY)>=d.Scale.Radius(blocker) &&
                !RidgeFleet.Obstructs(post.X,post.Y,door.X,door.Y,march.TargetX,march.TargetY,
                    d.Scale.Gap(blocker,Hull.Worker)),
                $"{context} tick {d.Tick} blocked actor {march.State} to {march.TargetX},{march.TargetY}");
            int end=d.Tick+60*Duel.Rate;
            while(d.Tick<end && d.Winner<0 && Actor(d,seat,host).Queued!=0)
            {
                d.Step();
                d.Think(seat);
                if(!d.Config.PlanDue(d.Tick) || Actor(d,seat,host).Queued==0) continue;
                var moving=Actor(d,seat,actor);
                // Ordinary duties can resume once the body is clear, even
                // while deployment or cooling keeps the ticket in the queue.
                if(!Duel.IndustryOverlap(lot,RidgeDesigns.Get(kind).Side,blocker,moving.X,moving.Y,moving.Heading)) continue;
                Require(moving.State==Work.Move && moving.TargetX==march.TargetX && moving.TargetY==march.TargetY,
                    $"{context} tick {d.Tick} clearance replaced by {moving.State}");
            }
            receiver.ReadSnapshot(d.View(seat),out var final);
            var cleared=final.Units.Single(c=>c.Id==actor);
            Require(final.Units.Count(c=>c.Seat==seat && c.Kind==kind)==1 &&
                At(final.Units.Single(c=>c.Seat==seat && c.Kind==kind),door) &&
                final.Units.Single(c=>c.Id==host).Bay==0 && final.Cancelled.Id!=paid.Id &&
                !At(cleared,door) && !Duel.IndustryOverlap(lot,final,cleared),
                $"{context} tick {d.Tick} unreleased, actor {cleared.State} at {cleared.X},{cleared.Y}");

            var match=ReplayProject(d,recording,assembly,-1,occupied,context);
            var branches=match.Open(assembly);
            var part=Actor(branches.Game,seat,host);
            Require(part.Fabricated>0 && part.Fabricated<RidgeFabrication.Complete &&
                part.Jobs.Single().Equals(paid) && RidgeFabrication.Location(part)==door,
                $"{context} lost paid assembly at {assembly}");

            // Reapply just the recorded AI clearance in the release branch.
            // This excludes unrelated economic decisions from the comparison.
            var move=match.Inputs.Skip(cut).First(i=>i.Tick==blocked && i.Seat==seat && i.Accepted &&
                i.Origin==InputOrigin.Controller && i.Order.Action==Maneuver.March && i.Order.Unit==actor);
            Duel AtBlock()
            {
                branches.Seek(assembly);
                branches.Seek(blocked,cut);
                return branches.Game;
            }
            var hold=AtBlock();
            var release=AtBlock();
            var cancel=AtBlock();
            var balance=hold.View(seat);
            var refund=new Directive(Maneuver.CancelJob,host,paid.Id);
            Require(release.Apply(seat,move.Order) && cancel.Apply(seat,refund) && !cancel.Apply(seat,refund),
                $"{context} invalid release or duplicate refund");
            int window=final.Tick-blocked+Duel.Rate;
            Advance(hold,window);
            // In this branch the worker keeps the occupied post. Check actual
            // travel, including every swept step, up to the physical release.
            var previous=Actor(release,seat,actor);
            int until=release.Tick+window;
            while(release.Tick<until && Actor(release,seat,host).Queued!=0)
            {
                release.Step();
                var current=Actor(release,seat,actor);
                Require(At(Actor(release,seat,parked),post) &&
                    !RidgeFleet.Obstructs(post.X,post.Y,previous.X,previous.Y,current.X,current.Y,
                        d.Scale.Gap(blocker,Hull.Worker)),
                    $"{context} crossed occupied post at {release.Tick}");
                previous=current;
            }
            var arrival=release.View(seat);
            var emerged=arrival.Units.Single(c=>c.Seat==seat && c.Kind==kind);
            Require(At(emerged,door) && !At(previous,door) && !Duel.IndustryOverlap(lot,arrival,previous),
                $"{context} did not walk clear of the launch at {arrival.Tick}");
            // A Mover may already be following its rally by the end of the
            // common comparison window. Check its identity after emergence.
            Advance(release,until-release.Tick);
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
            Require(child.Id==emerged.Id && Actor(release,seat,host).Queued==0 && Actor(release,seat,host).Bay==0 &&
                !release.Apply(seat,refund) && launched.Stock==balance.Stock && launched.Rare==balance.Rare,
                $"{context} release failed or charged twice");
            Require(stopped.Cancelled.Equals(paid) && Actor(cancel,seat,host).Bay==0 &&
                Actor(cancel,seat,host).Queued==0 && !stopped.Units.Any(c=>c.Seat==seat && c.Kind==kind) &&
                stopped.Stock==balance.Stock+paid.Alloy && stopped.Rare==balance.Rare+paid.Rare,
                $"{context} cancellation lost its ticket or refund");
            return match;
        }

        // Millimetres for the tied, nearer and out-of-reach firing controls.
        private const int BayFace=7000, BayNudge=2000, BayRetreat=12000;

        // The launch yard guarantees one host, not a foundation on its
        // inland flank. Find a pair on accessible ground before staging either.
        private static (RidgeSite Lot,int Offset) BayPair(Duel d,int seat,Hull kind,RidgeSite first)
        {
            var view=d.View(seat);
            var map=view.Layout;
            var directions=new[]{1,-1};
            RidgeSite Site(int x,int y)=>new RidgeSite(0,seat,first.Kind,x,y,scale:d.Scale);
            bool Clear(RidgeSite lot)=>map.Fits(lot) && d.IndustrialFootprintClear(lot) &&
                RidgeSiting.WorkFaces(map,lot).Any(p=>map.MainlandAccess(view.HomePad,p.X,p.Y));
            foreach(var p in map.MainlandSites(view.HomePad).Prepend((X:first.X,Y:first.Y)))
            {
                var host=Site(p.X,p.Y);
                if(!Clear(host)) continue;
                var door=RidgeConvoy.Door(host,kind,2);
                if(!d.OpenProjectStand(kind,door.X,door.Y)) continue;
                foreach(int sign in directions)
                {
                    int offset=sign*(host.HalfX+BayFace), gun=p.X+offset;
                    var peer=Site(p.X+2*offset,p.Y);
                    if(!Clear(peer)) continue;
                    var yard=map.WithSites(map.Structures.Append(host).Append(peer).ToArray(),map.Supports);
                    bool Aim(int x,int y)=>RidgeConvoy.Fits(yard,Hull.Heavy,x,y) &&
                        d.OpenProjectStand(Hull.Heavy,x,y) &&
                        map.FireLine(x,y,host.X,host.Y) && map.FireLine(x,y,peer.X,peer.Y);
                    if(RidgeConvoy.Fits(yard,kind,door.X,door.Y,host.Heading) &&
                        Aim(gun,p.Y) && Aim(gun+sign*BayNudge,p.Y) && Aim(gun,p.Y+host.HalfY+BayRetreat))
                        return (host,offset);
                }
            }
            throw new InvalidOperationException($"{kind} home {view.HomePad} lacks a legal equal-range pair");
        }

        private static void BayFire(Duel d,int seat,Hull kind,int host)
        {
            // Both support faces are 7 m away. The paid host has the
            // later identity, so the ordinary fallback favours its partner.
            using var recording=RecordProject(d,1); // Two ticks with several same-tick observations.
            var first=new RidgeSite(Actor(d,seat,host));
            int partner=d.View(seat).Units.Single(c=>c.Seat==seat && c.Kind==first.Kind && c.Id!=host).Id;
            d.DamagePost(partner,0);
            d.DamagePost(host,0);
            d.Step();
            int tick=d.Tick, cut=recording.InputCount;
            var (site,offset)=BayPair(d,seat,kind,first);
            int idle=d.StageLandmarkActor(seat,site.Kind,site.X+2*offset,site.Y);
            int active=d.StageLandmarkActor(seat,site.Kind,site.X,site.Y);
            var door=BayOrder(d,seat,kind,active);
            // Opponents can observe actual work, never an unstarted ticket.
            Until(d,Duel.Rate,()=>RidgeFabrication.Started(Actor(d,seat,active)),
                $"{kind} seat {seat} assembly never started");
            int shooter=1-seat;
            int gun=d.StageLandmarkActor(shooter,Hull.Heavy,site.X+offset,site.Y);
            var bot=Duel.TrialOpponent();
            var receiver=new SeatReceiver();
            void Check(bool visible,int expected)
            {
                receiver.ReadSnapshot(d.View(shooter),out var v);
                var target=v.Units.Single(c=>c.Id==active);
                var peer=v.Units.Single(c=>c.Id==idle);
                var heavy=v.Units.Single(c=>c.Id==gun);
                Require((target.Bay!=0)==visible && target.Jobs.Length==0 && peer.Bay==0,
                    $"{kind} seat {seat} wrong bay disclosure");
                var shot=RidgeTargeting.FireLine(v,heavy,target);
                var other=RidgeTargeting.FireLine(v,heavy,peer);
                bool midpoint=heavy.X==site.X+offset;
                bool close=heavy.Y==site.Y;
                Require((midpoint ? shot.Square==other.Square : shot.Square>other.Square) &&
                    RidgeTargeting.Shot(v,heavy,target).InReach==close &&
                    RidgeTargeting.Shot(v,heavy,peer).InReach==close,
                    $"{kind} seat {seat} invalid firing comparison at {heavy.X},{heavy.Y}");
                bot(v,(owner,order)=>owner==shooter && order.Unit==gun && d.Apply(owner,order));
                int actual=Actor(d,shooter,gun).AttackId;
                Require(actual==expected,$"{kind} seat {seat} visible {visible} expected {expected}, attacked {actual}");
            }
            Check(false,idle);
            int eye=d.StageLandmarkActor(shooter,Hull.Worker,door.X,door.Y);
            Check(true,active);
            void Aim(int x,int y,int target)
            {
                d.SetObserverFixture(gun,(x,y));
                Check(true,target);
            }
            Aim(site.X+offset+Math.Sign(offset)*BayNudge,site.Y,idle);
            Aim(site.X+offset,site.Y,active);
            // Both faces remain visible here, but neither is within reach.
            Aim(site.X+offset,site.Y+site.HalfY+BayRetreat,idle);
            Aim(site.X+offset,site.Y,active);
            var observed=BeforeFixture(d,recording);
            d.DamagePost(eye,0);
            d.Step();
            Check(false,idle);
            ReplayProject(d,recording,tick,cut,observed,$"{kind} seat {seat} paired supports");
        }

        internal static void BayTraffic()
        {
            var board=ConvoyBoard(ProjectSeed);
            foreach(int seat in new[]{0,1})
            foreach(var kind in new[]{Hull.Procession,Hull.Mover})
                BayProject(board,seat,kind);
            Console.WriteLine("PASS both seats, recorded assembly, idle bay clearance, hold, release, refund and visible equal-range support choice");
        }
    }
}
