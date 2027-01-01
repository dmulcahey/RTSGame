#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal sealed record BayTrafficInputs(int Seat,Hull Kind,int Host,int Tick);

        private static readonly Lazy<RidgeMap> BayTrafficBoard=new(() =>
            Scenario.Situation.Proposals(ConvoyBoard(ProjectSeed)));

        private static string BayTrafficRecipe(int seat,Hull kind) =>
            $"bay-traffic-{seat}-{kind.ToString().ToLowerInvariant()}";

        private static RidgeConfig BayTrafficRules() => Preset((GridField("startAlloy"),1800),
            (GridField("startRare"),200),(GridField("basePower"),8),(GridField("baseCompute"),8),
            (GridField("fog"),1),(GridField("weatherTicks"),0),(GridField("deployTicks"),15));

        // The doctrine and two supports come from the convoy fixture. The
        // host buys the job normally and retains its original door throughout.
        internal static (Duel Game,BayTrafficInputs Inputs) AuthorBayTraffic(int seat,Hull kind)
        {
            var own=RidgeDesigns.Get(kind).Side;
            var other=own==Side.Custodians ? Side.FarShore : Side.Custodians;
            var cfg=BayTrafficRules();
            var d=new Duel(Arena.Ridge,seat==0 ? own : other,seat==1 ? own : other,
                cfg,false,BayTrafficBoard.Value,freePlacement:true);
            RecordProject(d,openingTerrain:d.CheckpointTerrain);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Bay readiness");
            Order(d,seat,Maneuver.Found,0,(int)WorksAction.Commission);
            Advance(d,cfg.WorksSeat+2);
            int host=d.StageConvoy(seat,kind);
            d.Step();
            return (d,new BayTrafficInputs(seat,kind,host,d.Tick));
        }

        internal static bool AtBayTrafficCut(Duel game,BayTrafficInputs inputs,int seat,Hull kind)
        {
            if(inputs.Seat!=seat || inputs.Kind!=kind || inputs.Tick!=game.Tick || game.Tick!=game.Config.WorksSeat+3 ||
                !game.StagedSource || !game.AllActiveSeatsReady || !game.Config.Equals(BayTrafficRules()) ||
                !game.CheckpointSurvey.MatchesDraw(ProjectSeed,false,game.Config.CoverCount))return false;
            var owner=game.View(seat);
            Hull producer=kind==Hull.Procession ? Hull.Substation : Hull.Crane;
            var hosts=owner.Units.Where(c=>c.Seat==seat && c.Kind==producer).ToArray();
            return owner.Own==RidgeDesigns.Get(kind).Side && hosts.Length==2 && hosts.Any(c=>c.Id==inputs.Host) &&
                hosts.All(c=>c.Queued==0 && c.Bay==0);
        }

        internal static void VerifyBayTrafficHistory(Duel game,RecordedMatch cut)
        {
            Require(cut.Staged && !cut.StagedAtStart && cut.Seed==ProjectSeed && cut.StartTick==0 &&
                cut.EndTick==game.Tick && cut.InputCount==4,"Bay prefix lost its original survey or staged yard");
            for(int seat=0;seat<2;seat++)
            {
                var ready=cut.Input(seat);
                Require(ready.Tick==0 && ready.Seat==seat && ready.Origin==InputOrigin.Player &&
                    ready.Accepted && ready.Order.Same(Ready),"Bay prefix lost a legal founding command");
            }
            var commission=cut.Input(2);
            var yard=cut.Input(3);
            Require(commission.Seat is 0 or 1,"Bay prefix has an invalid commissioning seat");
            var owner=game.View(commission.Seat);
            Hull host=owner.Own==RidgeDesigns.Get(Hull.Procession).Side ? Hull.Substation : Hull.Crane;
            Require(commission.Tick==0 &&
                commission.Origin==InputOrigin.Player && commission.Accepted &&
                commission.Order.Same(new Directive(Maneuver.Found,0,(int)WorksAction.Commission)) &&
                yard.Tick==game.Tick-1 && yard.Seat==-1 && yard.Origin==InputOrigin.Fixture && yard.Accepted &&
                owner.Units.Count(c=>c.Seat==commission.Seat && c.Kind==host)==2,
                "Bay prefix lost paid commissioning or the owner's yard");
        }

        private static void BayProject(int seat,Hull kind)
        {
            string recipe=BayTrafficRecipe(seat,kind);
            var (d,inputs)=Scenario.Situation.Load<BayTrafficInputs>(recipe,startGameplay:false);
            using var recording=d.Recording!;
            var ground=d.CheckpointTerrain.DepositGround();
            int host=inputs.Host;
            Require(inputs.Seat==seat && inputs.Kind==kind,"Saved bay traffic belongs to a different case");

            // One opening supplies the alternate blocker and the two-host
            // targeting test. Both cuts are on the same tick as the payment.
            int tick=d.Tick, before=recording.InputCount;
            (int X,int Y) door;
            using(Scenario.TimedGameplay(d,$"{recipe}-payment")) door=BayOrder(d,seat,kind,host);
            int paid=recording.InputCount;
            var match=BayRelease(d,recording,inputs,door,
                kind==Hull.Procession ? Hull.Cradle : Hull.Shuttle);
            // Seek back on one verified recording before either fork is
            // changed. Only the immutable survey is shared across the cuts.
            Duel crew,supports;
            using(Scenario.TimingVerification())
            {
                var opening=match.Timeline.Open(match.Timeline.At(tick,paid),ground);
                crew=opening.VerifiedGame;
                opening.Seek(tick,before);
                supports=opening.VerifiedGame;
                Require(!ReferenceEquals(crew,supports) && opening.Applied==before,
                    "Paid and unpaid bay controls share a mutable world or crossed the payment cursor");
            }
            using var alternate=RecordProject(crew,openingTerrain:ground);
            Scenario.Situation.CompareBranch(recipe,crew,"worker-release");
            BayRelease(crew,alternate,inputs,door,Hull.Worker,ground);
            BayFire(supports,seat,kind,host,ground);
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

        private static RecordedMatch BayRelease(Duel d,MatchRecording recording,BayTrafficInputs inputs,
            (int X,int Y) door,Hull blocker,RidgeMap? openingTerrain=null)
        {
            var (seat,kind,host,_)=inputs;
            string recipe=BayTrafficRecipe(seat,kind);
            string context=$"{kind} seat {seat} {blocker}";
            var producer=Actor(d,seat,host);
            var paid=producer.Jobs.Single();
            var lot=RidgeFabrication.Lot(producer);
            int assembly,actor,parked,blocked,cut;
            (int X,int Y) post;
            (int Tick,int Applied,byte[] State) occupied;
            DuelView final;
            using(Scenario.TimedGameplay(d,$"{recipe}-{blocker}-controller"))
            {
                // A jam pauses assembly itself. Block the exit during the paid
                // deployment countdown, after observing genuine partial work.
                Until(d,3*paid.Duration,()=>Actor(d,seat,host).Fabricated>0,$"{context} no assembly");
                assembly=d.Tick;
                Until(d,3*paid.Duration,()=>Actor(d,seat,host).DeployTicks>0,$"{context} no deployment");
                actor=d.StageLandmarkActor(seat,blocker,door.X,door.Y);
                post=Enumerable.Range(0,RidgeSite.ExitCount).Select(i=>RidgeConvoy.Door(lot,blocker,i))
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
                occupied=BeforeFixture(d,recording);
                int threat=d.StageLandmarkActor(1-seat,Hull.Heavy,door.X,door.Y-d.Scale.Gap(blocker,Hull.Heavy)-500);
                Require(Actor(d,seat,threat).Seat!=seat,$"{context} unseen threat");
                NoClearance("visible fire");
                d.DamagePost(threat,0);
                d.Step();
                parked=d.StageLandmarkActor(seat,Hull.Worker,post.X,post.Y);
                Until(d,d.Config.ThinkTicks,()=>d.Config.PlanDue(d.Tick),"No bay planning turn");
                blocked=d.Tick;
                cut=recording.InputCount;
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
                receiver.ReadSnapshot(d.View(seat),out final);
                var cleared=final.Units.Single(c=>c.Id==actor);
                Require(final.Units.Count(c=>c.Seat==seat && c.Kind==kind)==1 &&
                    At(final.Units.Single(c=>c.Seat==seat && c.Kind==kind),door) &&
                    final.Units.Single(c=>c.Id==host).Bay==0 && final.Cancelled.Id!=paid.Id &&
                    !At(cleared,door) && !Duel.IndustryOverlap(lot,final,cleared),
                    $"{context} tick {d.Tick} unreleased, actor {cleared.State} at {cleared.X},{cleared.Y}");
            }

            RecordedMatch match;
            Duel hold,release,cancel;
            using(Scenario.TimingVerification())
            {
                match=ReplayProject(d,recording,assembly,-1,occupied,context,openingTerrain);
                var ground=openingTerrain ?? d.CheckpointTerrain.DepositGround();
                var branches=match.Timeline.Open(match.Timeline.At(assembly),ground);
                var part=Actor(branches.VerifiedGame,seat,host);
                Require(part.Fabricated>0 && part.Fabricated<RidgeFabrication.Complete &&
                    part.Jobs.Single().Equals(paid) && RidgeFabrication.Location(part)==door,
                    $"{context} lost paid assembly at {assembly}");
                Scenario.ObserveOutcome($"{blocker}-assembly",new
                {
                    Seat=seat, Kind=kind.ToString(), Blocker=blocker.ToString(),
                    Board=ground.Code, Survey=ground.SurveyStamp, Host=host,
                    AssemblyTick=assembly, BlockedTick=blocked, ClearedTick=final.Tick,
                    Fabricated=part.Fabricated, Complete=RidgeFabrication.Complete,
                    Ticket=part.Jobs.Single().Id, ClearedBay=final.Units.Single(c=>c.Id==host).Bay,
                    Product=final.Units.Single(c=>c.Seat==seat && c.Kind==kind).Id
                });

                // Resolve the exact blocked cursor once. Every continuation
                // restores its own world and retains the verified seat knowledge.
                branches.Seek(blocked,cut);
                Require(branches.Tick==blocked && branches.Applied==cut,
                    $"{context} crossed the blocked order boundary");
                hold=branches.VerifiedGame;
                var checkpoint=hold.CaptureCheckpoint();
                var knowledge=hold.CaptureKnowledge();
                Duel Copy()
                {
                    var copy=checkpoint.Restore();
                    copy.RestoreKnowledge(knowledge);
                    Require(!ReferenceEquals(copy,hold) && checkpoint.State.SequenceEqual(copy.SaveState()) &&
                        Enumerable.Range(0,hold.SeatCount).All(i=>
                            SeatPacket(copy.View(i)).SequenceEqual(SeatPacket(hold.View(i)))),
                        $"{context} branch lost its exact blocked state or seat knowledge");
                    return copy;
                }
                release=Copy();
                cancel=Copy();
            }

            // Reapply just the recorded AI clearance in the release branch.
            // This excludes unrelated economic decisions from the comparison.
            var move=match.Inputs.Skip(cut).First(i=>i.Tick==blocked && i.Seat==seat && i.Accepted &&
                i.Origin==InputOrigin.Controller && i.Order.Action==Maneuver.March && i.Order.Unit==actor);
            var balance=hold.View(seat);
            var refund=new Directive(Maneuver.CancelJob,host,paid.Id);
            int window=final.Tick-blocked+Duel.Rate;

            (byte[],int) Evidence(object value,params (Directive Order,bool Accepted)[] commands)
            {
                using var bytes=new System.IO.MemoryStream();
                using var writer=new System.IO.BinaryWriter(bytes);
                writer.Write(seat);
                writer.Write(commands.Length);
                foreach(var command in commands)
                {
                    DirectiveCodec.Write(writer,command.Order);
                    writer.Write(command.Accepted);
                }
                writer.Write(ScenarioFiles.Json(value));
                return (bytes.ToArray(),commands.Length);
            }

            Scenario.Situation.CompareDirect(recipe,inputs,hold,$"hold-{blocker}",()=>
            {
                using var gameplay=Scenario.TimedGameplay(hold,$"{recipe}-{blocker}-hold");
                Advance(hold,window);
                var held=hold.View(seat);
                var waiting=Actor(hold,seat,host);
                Require(waiting.State==Work.Blocked && waiting.Fabricated==RidgeFabrication.Complete &&
                    waiting.Jobs.Single().Equals(paid) &&
                    RidgeFabrication.Location(waiting)==door && !held.Units.Any(c=>c.Seat==seat && c.Kind==kind) &&
                    held.Stock==balance.Stock && held.Rare==balance.Rare,
                    $"{context} hold changed the ticket or balance");
                Scenario.ObserveOutcome($"{blocker}-hold",new
                {
                    Ticket=waiting.Jobs.Single().Id, held.Tick, StockChange=held.Stock-balance.Stock,
                    RareChange=held.Rare-balance.Rare, Products=held.Units.Count(c=>c.Seat==seat && c.Kind==kind)
                });
                return Evidence(new { held.Tick, held.Stock, held.Rare, Ticket=waiting.Jobs.Single().Id });
            },validEndReport:true);

            Scenario.Situation.CompareDirect(recipe,inputs,release,$"release-{blocker}",()=>
            {
                using var gameplay=Scenario.TimedGameplay(release,$"{recipe}-{blocker}-release");
                Require(release.Apply(seat,move.Order),$"{context} invalid release");
                // The worker keeps the occupied post. Check every swept step
                // up to the physical release.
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
                // A Mover may already be following its rally at the end.
                Advance(release,until-release.Tick);
                var launched=release.View(seat);
                var child=launched.Units.Single(c=>c.Seat==seat && c.Kind==kind);
                Require(child.Id==emerged.Id && Actor(release,seat,host).Queued==0 && Actor(release,seat,host).Bay==0 &&
                    !release.Apply(seat,refund) && launched.Stock==balance.Stock && launched.Rare==balance.Rare,
                    $"{context} release failed or charged twice");
                Scenario.ObserveOutcome($"{blocker}-release",new
                {
                    Product=child.Id, Birth=emerged.Id, ArrivalTick=arrival.Tick,
                    Queue=Actor(release,seat,host).Queued, Bay=Actor(release,seat,host).Bay,
                    StockChange=launched.Stock-balance.Stock, RareChange=launched.Rare-balance.Rare
                });
                return Evidence(new { Child=child.Id, Arrival=arrival.Tick, launched.Stock, launched.Rare },
                    (move.Order,true),(refund,false));
            },validEndReport:true);

            Scenario.Situation.CompareDirect(recipe,inputs,cancel,$"cancel-{blocker}",()=>
            {
                using var gameplay=Scenario.TimedGameplay(cancel,$"{recipe}-{blocker}-cancel");
                Require(cancel.Apply(seat,refund) && !cancel.Apply(seat,refund),$"{context} invalid or duplicate refund");
                Advance(cancel,window);
                var stopped=cancel.View(seat);
                Require(stopped.Cancelled.Equals(paid) && Actor(cancel,seat,host).Bay==0 &&
                    Actor(cancel,seat,host).Queued==0 && !stopped.Units.Any(c=>c.Seat==seat && c.Kind==kind) &&
                    stopped.Stock==balance.Stock+paid.Alloy && stopped.Rare==balance.Rare+paid.Rare,
                    $"{context} cancellation lost its ticket or refund");
                Scenario.ObserveOutcome($"{blocker}-refund",new
                {
                    Ticket=stopped.Cancelled.Id, Queue=Actor(cancel,seat,host).Queued, Bay=Actor(cancel,seat,host).Bay,
                    Products=stopped.Units.Count(c=>c.Seat==seat && c.Kind==kind),
                    PaidAlloy=paid.Alloy, PaidRare=paid.Rare,
                    Alloy=stopped.Stock-balance.Stock, Rare=stopped.Rare-balance.Rare
                });
                return Evidence(new { Ticket=stopped.Cancelled.Id, stopped.Stock, stopped.Rare },(refund,true),(refund,false));
            },validEndReport:true);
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

        private static void BayFire(Duel d,int seat,Hull kind,int host,RidgeMap ground)
        {
            // Both support faces are 7 m away. The paid host has the
            // later identity, so the ordinary fallback favours its partner.
            using var recording=RecordProject(d,1,ground); // Two ticks with several same-tick observations.
            string recipe=BayTrafficRecipe(seat,kind);
            Scenario.Situation.CompareBranch(recipe,d,"paired-support-fire");
            using var gameplay=Scenario.TimedGameplay(d,$"{recipe}-paired-support-fire");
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
            void Check(string observation,bool visible,int expected)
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
                Scenario.ObserveOutcome(observation,new
                {
                    Seat=seat, Kind=kind.ToString(), Shooter=shooter, Board=ground.Code, Survey=ground.SurveyStamp,
                    Active=active, Idle=idle, Attacked=actual, Visible=target.Bay!=0,
                    ActiveRange=shot.Square, IdleRange=other.Square,
                    ActiveInReach=RidgeTargeting.Shot(v,heavy,target).InReach,
                    IdleInReach=RidgeTargeting.Shot(v,heavy,peer).InReach, JobsDisclosed=target.Jobs.Length
                });
            }
            Check("hidden-support",false,idle);
            int eye=d.StageLandmarkActor(shooter,Hull.Worker,door.X,door.Y);
            Check("visible-support",true,active);
            void Aim(string observation,int x,int y,int target)
            {
                d.SetObserverFixture(gun,(x,y));
                Check(observation,true,target);
            }
            Aim("nearer-idle",site.X+offset+Math.Sign(offset)*BayNudge,site.Y,idle);
            Aim("restored-tie",site.X+offset,site.Y,active);
            // Both faces remain visible here, but neither is within reach.
            Aim("out-of-reach",site.X+offset,site.Y+site.HalfY+BayRetreat,idle);
            Aim("restored-reach",site.X+offset,site.Y,active);
            var observed=BeforeFixture(d,recording);
            d.DamagePost(eye,0);
            d.Step();
            Check("lost-contact",false,idle);
            using(Scenario.TimingVerification())
                ReplayProject(d,recording,tick,cut,observed,$"{kind} seat {seat} paired supports",ground);
        }

        internal static IEnumerable<Checks.Family> BayTrafficFamilies()
        {
            foreach(int seat in new[]{0,1})
            foreach(var kind in new[]{Hull.Procession,Hull.Mover})
            {
                string name=$"DuelChecks.BayTraffic.{kind}.{seat}";
                yield return Checks.Family.Probe(()=>
                {
                    BayProject(seat,kind);
                    Console.WriteLine($"PASS {name} recorded assembly, bay clearance, hold, release, refund and visible equal-range support choice");
                },name);
            }
        }
    }
}
