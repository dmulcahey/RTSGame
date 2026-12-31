#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    // Test assembly only. Stage a damaged veteran just outside a real doorway,
    // then use ordinary orders, the actual traffic simulation and seat packets.
    public sealed partial class Duel
    {
        internal void StageDoor(int siteId, int actorId, int slot = 0, bool loaded = false)
        {
            var __semanticPoint = Scenario.SemanticSetup.Before(this);
            StageDoorSemanticCore(siteId, actorId, slot, loaded);
            if (__semanticPoint != null)
                Scenario.SemanticSetup.RecordGenerated(__semanticPoint, this, (tick, cursor, sha) =>
                    new Scenario.StageDoorPreparation(tick, cursor, sha, siteId, actorId, slot, loaded));
        }

        private void StageDoorSemanticCore(int siteId, int actorId, int slot = 0, bool loaded = false)
        {
            using var edit = new Scenario.Edit(this);
            var site = Find(siteId)!;
            var actor = Find(actorId)!;
            if((uint)slot>=RidgeSite.ExitCount) throw new ArgumentOutOfRangeException(nameof(slot));
            // Approach a real opening on this host. A fixed X offset may
            // put the crew inside a scaled or rotated foundation.
            var shape=SiteOf(site);
            const int approach=1500;
            bool staged=false;
            for(int i=0;i<RidgeSite.ExitCount;i++)
            {
                var p=SiteExit(site,(slot+i)%RidgeSite.ExitCount,actor.Kind);
                if(!GroundDoorOpen(site,actor,actor.Kind,p,false) || Assigned(actor,p.X,p.Y,site)) continue;
                var local=shape.ToLocal(p.X,p.Y);
                bool vertical=Math.Abs(local.Y)-shape.LocalHalfY>Math.Abs(local.X)-shape.LocalHalfX;
                var from=vertical ? shape.ToWorld(Round(local.X),Round(local.Y)+Math.Sign(local.Y)*approach) :
                    shape.ToWorld(Round(local.X)+Math.Sign(local.X)*approach,Round(local.Y));
                if(!RidgeOpen(actor,from.X,from.Y) ||
                    !RidgeConvoy.Clear(CurrentPassages,actor.Kind,from.X,from.Y,p.X,p.Y)) continue;
                actor.X=from.X;
                actor.Y=from.Y;
                staged=true;
                break;
            }
            if(!staged) throw new InvalidOperationException($"No clear approach for {actor.Kind} at {site.Kind} #{siteId}");
            actor.Health -= 5;
            actor.Veteran = 1;
            RidgeStop(actor);
            if (loaded)
            {
                actor.Cargo = 3;
                actor.LoadNode = RidgeLayout.HomeNode(homePads[actor.Seat]);
            }
        }

        internal int[] PlugDoors(int siteId, bool guardsOnly = false)
        {
            var __semanticPoint = Scenario.SemanticSetup.Before(this);
            var __semanticResult = PlugDoorsSemanticCore(siteId, guardsOnly);
            if (__semanticPoint != null)
                Scenario.SemanticSetup.RecordGenerated(__semanticPoint, this, (tick, cursor, sha) =>
                    new Scenario.PlugDoorsPreparation(tick, cursor, sha, siteId, guardsOnly, (int[])__semanticResult.Clone()));
            return __semanticResult;
        }

        private int[] PlugDoorsSemanticCore(int siteId, bool guardsOnly = false)
        {
            using var edit = new Scenario.Edit(this);
            var host = Find(siteId)!;
            // Occupy every usable physical opening. A broad body can
            // cover multiple neighbouring stands. Keep the actual IDs.
            var ids=new System.Collections.Generic.List<int>(RidgeSite.ExitCount);
            for(int i=0;i<RidgeSite.ExitCount;i++)
            {
                // A returning Patrol needs a wider opening than one Worker.
                // Put a Patrol at the first exit, so removing that single
                // body leaves room for either crew without moving neighbours.
                // A conversion test must keep every worker absent.
                var kind=guardsOnly || ids.Count==0 ? Hull.Patrol : Hull.Worker;
                var exit=SiteExit(host,i,kind);
                if(GroundDoorOpen(host,host,kind,exit,false))
                    ids.Add(RidgeAdd(host.Seat,kind,exit).Id);
            }
            if(ids.Count==0 || (!guardsOnly && ReleaseDoor(host,host,Hull.Worker,false,out _)) ||
                ReleaseDoor(host,host,Hull.Patrol,false,out _))
                throw new InvalidOperationException($"Fixture could not block the exits of #{siteId}");
            return ids.ToArray();
        }

        internal void DamagePost(int id, int hp)
        {
            var point = Scenario.SemanticSetup.Before(this);
            DamagePostSemanticCore(id, hp);
            if (point != null)
                Scenario.SemanticSetup.RecordGenerated(point, this, (tick, cursor, sha) =>
                    new Scenario.DamagePostPreparation(tick, cursor, sha, id, hp));
        }

        private void DamagePostSemanticCore(int id, int hp)
        {
            using var edit = new Scenario.Edit(this);
            Find(id)!.Health = hp;
        }
        // Preserve the last legal occupied checkpoint. Combat applies the
        // impact before the shelter phase settles blocked exits and losses.
        internal void StageFatalHit(int id)
        {
            var __semanticPoint = Scenario.SemanticSetup.Before(this);
            StageFatalHitSemanticCore(id);
            if (__semanticPoint != null)
                Scenario.SemanticSetup.RecordGenerated(__semanticPoint, this, (tick, cursor, sha) =>
                    new Scenario.StageFatalHitPreparation(tick, cursor, sha, id));
        }

        private void StageFatalHitSemanticCore(int id)
        {
            using var edit = new Scenario.Edit(this);
            var victim=Find(id)!;
            victim.Pending=victim.Health;
        }

        internal bool IsWalkingToPost(int id) => Find(id)?.State == Work.Board;

        internal int StageSiege(int siteId)
        {
            var __semanticPoint = Scenario.SemanticSetup.Before(this);
            var __semanticResult = StageSiegeSemanticCore(siteId);
            if (__semanticPoint != null)
                Scenario.SemanticSetup.RecordGenerated(__semanticPoint, this, (tick, cursor, sha) =>
                    new Scenario.StageSiegePreparation(tick, cursor, sha, siteId, __semanticResult));
            return __semanticResult;
        }

        private int StageSiegeSemanticCore(int siteId)
        {
            using var edit = new Scenario.Edit(this);
            var host = Find(siteId)!;
            // Require an actual unoccupied Heavy footprint and a shot at
            // this building, including on the opposite bank or a rotated lot.
            var site=SiteOf(host);
            var target=CombatBody(host);
            // Keep the usual close shot first. Released crews can occupy
            // that entire ring, so continue by one Heavy clearance to reach.
            for(int distance=3500;distance<=Config.Reach(Hull.Heavy);distance+=Scale.Wall(Hull.Heavy))
            for(int i=0;i<RidgeSite.ExitCount;i++)
            {
                var p=site.ExitAt(i,distance);
                if(!OpenProjectStand(Hull.Heavy,p.X,p.Y)) continue;
                var edge=target.Nearest(p.X,p.Y);
                var gun=RidgeBody.From(Hull.Heavy,p.X,p.Y,0,0,0,sides[1-host.Seat],Scale);
                if(CurrentPassages.FireLine(p.X,p.Y,edge.X,edge.Y) &&
                    gun.To(target).Within(CurrentPassages,Config.Reach(Hull.Heavy)))
                {
                    // A visible face must not turn the post transparent.
                    if(CurrentPassages.FireLine(p.X,p.Y,2*site.X-p.X,2*site.Y-p.Y))
                        throw new InvalidOperationException($"Shot passed through {host.Kind} #{siteId}");
                    var shooter=RidgeAdd(1-host.Seat,Hull.Heavy,p);
                    if(!RidgeVisible(shooter.Seat,host) || !InFireRange(shooter,host))
                        throw new InvalidOperationException($"Heavy cannot engage {host.Kind} #{siteId}");
                    return shooter.Id;
                }
            }
            throw new InvalidOperationException($"No clear Heavy shot at {host.Kind} #{siteId}");
        }
    }

    public static partial class DuelChecks
    {
        internal sealed record RawPreparationMarkerb90cd02232012e5f(int Depot, int Guard, int Worker);
        internal sealed record RawPreparationMarkerff6436f2975bbb00(int Depot, int A);
        internal sealed record RawPreparationMarker0f2ae0ffad22bb1f(int A, int Depot);

        private static int ShelterKey(string key) =>
            Enumerable.Range(0,RidgeConfig.Count).Single(i => RidgeConfig.Setting(i).Key == key);

        private static DuelView ShelterPacket(Duel d, int seat)
        {
            SeatPacket(d.View(seat),out var decoded);
            return decoded;
        }

        // Quote the decoded private report both ways, then submit the real
        // command. A retry keeps its own reservation even if the post is full.
        private static void ShelterAdmissionChecks()
        {
            ProcessionBoardingChecks();
            const string id="shelter-report-hq";
            var (d,cut)=Scenario.Situation.Load<ShelterHqInputs>(id,startGameplay:false);
            var home=Actor(d,0,cut.Home);
            int crew=cut.Crew,guard=cut.Guard;
            int threshold=(home.Maximum*d.Config.EvacPercent+99)/100;
            using var timed=Scenario.TimedGameplay(d,id);
            void Check(int expected)
            {
                var view=ShelterPacket(d,0);
                var post=view.Units.Single(c=>c.Id==home.Id);
                int guests=view.Residents.Count(r=>r.Host==home.Id);
                int inbound=view.Units.Count(c=>c.Seat==view.Seat && c.BoardingId==home.Id);
                var rival=ShelterPacket(d,1);
                Require(RidgeShelter.Available(view,post)==expected &&
                    RidgeShelter.Available(view,post,guests,inbound)==expected &&
                    RidgeShelter.Available(rival,rival.Units.Single(c=>c.Id==home.Id))==0,
                    $"Wrong shelter quote at {post.Health} HP, hold={post.HoldPost}, {guests} inside, {inbound} inbound");
            }
            d.DamagePost(home.Id,threshold-1);
            Check(0);
            Require(!d.Apply(0,new Directive(Maneuver.Shelter,crew,home.Id)),"Unsafe post accepted boarding");
            Order(d,0,Maneuver.HoldPost,home.Id,1);
            Check(1);
            Order(d,0,Maneuver.Shelter,crew,home.Id);
            Order(d,0,Maneuver.Shelter,crew,home.Id);
            Check(0);
            Require(!d.Apply(0,new Directive(Maneuver.Shelter,guard,home.Id)),"Overbooked last bunk");
            Order(d,0,Maneuver.HoldPost,home.Id,0);
            d.Step();
            Require(!d.IsWalkingToPost(crew) && d.View(0).Residents.Length==0,"Unsafe arrival kept reservation");
            d.DamagePost(home.Id,threshold);
            Check(1);
            Order(d,0,Maneuver.Shelter,crew,home.Id);
            Until(d,Rate*4,()=>d.View(0).Residents.Any(r=>r.Id==crew),"Threshold admission failed");
            Check(0);
            Require(!d.Apply(0,new Directive(Maneuver.Shelter,guard,home.Id)),"Occupied bunk admitted another crew");
        }

        internal sealed record ShelterHqInputs(int Home,int Crew,int Guard);

        internal static (Duel Game,ShelterHqInputs Inputs) AuthorShelterHq()
        {
            var config=Preset((ShelterKey("fog"),0),(ShelterKey("bunks"),1),(ShelterKey("evacPercent"),50));
            var survey=Scenario.Situation.Proposals(RidgeMap.Reference);
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,config,survey:survey);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady,"Deployment readiness");
            var home=Own(d,0,Hull.Base);
            int crew=Own(d,0,Hull.Worker).Id,guard=Own(d,0,Hull.Patrol).Id;
            d.StageDoor(home.Id,crew);
            return (d,new ShelterHqInputs(home.Id,crew,guard));
        }

        internal static bool AtShelterHqCut(Duel d,ShelterHqInputs cut)
        {
            if(d.Solo || !d.Participants.Paired || !d.AllActiveSeatsReady || !d.StagedSource ||
                d.Winner!=RidgeOutcome.Playing || d.Config.Fog || d.Config.Bunks!=1 || d.Config.EvacPercent!=50) return false;
            var view=d.View(0);
            return view.Residents.Length==0 &&
                view.ReportedContact(cut.Home) is { Seat:0,Kind:Hull.Base,HoldPost:false } &&
                view.ReportedContact(cut.Guard) is { Seat:0,Kind:Hull.Patrol,BoardingId:0 } &&
                view.ReportedContact(cut.Crew) is { Seat:0,Kind:Hull.Worker,State:Work.Idle,BoardingId:0,Veteran:1 } crew &&
                crew.Health==crew.Maximum-5;
        }

        private static void ProcessionBoardingChecks()
        {
            bool caught=false;
            try { RidgeShelter.CheckBoardingReport(Hull.Procession,Work.Idle,true); }
            catch(InvalidOperationException) { caught=true; }
            Require(caught,"Idle Procession with an active path escaped the projection check");

            const int seat=0;
            const string id="shelter-report-procession";
            var (d,cut)=Scenario.Situation.Load<ShelterProcessionInputs>(id,startGameplay:false);
            int host=cut.Host,crew=cut.Crew;
            var start=Actor(d,seat,host);
            using var timed=Scenario.TimedGameplay(d,id);
            ProjectOp(d,seat,host,FieldOp.Service);
            d.Step();
            void Check(Work state,int room)
            {
                var view=ShelterPacket(d,seat);
                var post=view.Units.Single(c=>c.Id==host);
                int inbound=view.Units.Count(c=>c.BoardingId==host && c.Seat==seat);
                Require(post.State==state && RidgeShelter.ReadyPost(post) &&
                    RidgeShelter.Available(view,post)==room &&
                    RidgeShelter.Available(view,post,0,inbound)==room,
                    $"Procession boarding preview disagreed with {state} and {inbound} incoming");
            }
            Check(Work.Idle,d.Config.Bunks);
            Order(d,seat,Maneuver.Shelter,crew,host);
            March(d,seat,host,(start.X,start.Y-8000));
            Order(d,seat,Maneuver.HoldPost,host,1);
            Check(Work.Move,0);
            Require(Actor(d,seat,host).HoldPost &&
                !d.Apply(seat,new Directive(Maneuver.Shelter,crew,host)),
                "Moving Procession lost hold access or allowed repeated boarding");
            d.Step();
            Require(!d.IsWalkingToPost(crew) && !d.View(seat).Residents.Any(r=>r.Id==crew) &&
                !d.Apply(seat,new Directive(Maneuver.Shelter,crew,host)),
                "Moving Procession admitted or reserved a crew");
            var rival=ShelterPacket(d,1).Units.Single(c=>c.Id==host);
            Require(rival.State==Work.Idle && !rival.HoldPost && rival.TargetX==rival.X && rival.TargetY==rival.Y,
                "The moving post disclosed private work, hold or destination");
            Order(d,seat,Maneuver.Stop,host);
            Check(Work.Idle,d.Config.Bunks);
            Order(d,seat,Maneuver.Shelter,crew,host);
            int budget=2*Rate*(1+WorkshopApproach/d.Config.Speed(Hull.Worker,d.View(seat).Own));
            Until(d,budget,()=>d.View(seat).Residents.Any(r=>r.Id==crew && r.Host==host),
                "Parked Procession did not admit the same crew");
        }

        internal sealed record ShelterProcessionInputs(int Host,int Crew);

        internal static (Duel Game,ShelterProcessionInputs Inputs) AuthorShelterProcession()
        {
            const int seat=0;
            var survey=Scenario.Situation.Proposals(RidgeMap.Generate(ProjectSeed));
            var (d,host,_,_,_)=ProjectRoad(seat,Hull.Procession,survey:survey);
            var start=Actor(d,seat,host);
            int crew=d.StageLandmarkActor(seat,Hull.Worker,start.X+WorkshopApproach,start.Y);
            return (d,new ShelterProcessionInputs(host,crew));
        }

        internal static bool AtShelterProcessionCut(Duel d,ShelterProcessionInputs cut)
        {
            if(d.Solo || !d.Participants.Paired || !d.AllActiveSeatsReady || !d.StagedSource ||
                d.Winner!=RidgeOutcome.Playing || d.Config.Fog || d.SourceSeed!=ProjectSeed) return false;
            var view=d.View(0);
            return view.Own==Side.Custodians && view.HomeWorks.Online && view.Residents.Length==0 &&
                view.ReportedContact(cut.Host) is { Seat:0,Kind:Hull.Procession,State:Work.Idle,HoldPost:false } host &&
                host.Detail.Mode==FieldOp.None &&
                view.ReportedContact(cut.Crew) is { Seat:0,Kind:Hull.Worker,State:Work.Idle,BoardingId:0 } crew &&
                (crew.X,crew.Y)==(host.X+WorkshopApproach,host.Y);
        }

        // Stage only the completed facility at a legal free-placement site.
        // Fixed permit boxes obstruct shots at a real depot's outer face.
        private static (Duel Game,int Depot) SiegePost(RidgeConfig config,int seat,bool solo,RidgeMap? survey=null)
        {
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,config,solo,survey ?? RidgeMap.Generate(68231));
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady,"Siege readiness");
            var worker=Own(d,seat,Hull.Worker);
            var field=d.OccupiedFixtureGround;
            // Shelter and siege use the occupied depot's exits and faces.
            // Look on either flank for a supported lot with a reachable work face.
            var lot=LotPoint(d,seat,worker.Id,Hull.Depot,direction:0,suitable:site=>
                field.Fits(site) && RidgeSiting.WorkFaces(field,site).Any(face=>
                    d.OpenForStage(worker.Id,face.X,face.Y) &&
                    Duel.FieldRoute(worker.X,worker.Y,face.X,face.Y,field,worker.Kind)!=null));
            return (d,d.StageLandmarkActor(seat,Hull.Depot,lot.X,lot.Y));
        }

        private static void ShelterFireChecks()
        {
            var (d,depot)=SiegePost(Preset((ShelterKey("startAlloy"),RidgeConfig.Standard.Price(Hull.Depot)),
                (ShelterKey("Heavy.damage"),10), (ShelterKey("siege"),100),
                (ShelterKey("coverPerGuard"),20)),0,solo:true);
            int guard = Own(d,0,Hull.Patrol).Id, worker = Own(d,0,Hull.Worker).Id;
            d.StageDoor(depot,guard);
            d.StageDoor(depot,worker,1,loaded:true);
            Order(d,0,Maneuver.Shelter,guard,depot);
            Order(d,0,Maneuver.Shelter,worker,depot);
            Until(d,Rate*4,()=>d.View(0).Residents.Length==2,"Guard and worker admission");
            Require(RidgeShelter.Reduction(0,d.Config)==0 && RidgeShelter.Reduction(3,d.Config)==50,
                "Protection cap");
            if (Scenario.Situation.WantsPreparationMarker("raw-shelterfirechecks-b90cd02232012e5f"))
                Scenario.Situation.MarkPreparation("raw-shelterfirechecks-b90cd02232012e5f",d,new RawPreparationMarkerb90cd02232012e5f(depot, guard, worker));
            int shooter = d.StageSiege(depot);
            Order(d,1,Maneuver.Attack,shooter,depot);
            void Shot(int expected)
            {
                int hp = Actor(d,0,depot).Health;
                Until(d,d.Config.Period(Hull.Heavy)+1,()=>Actor(d,0,depot).Health<hp,"No siege shot");
                var v = d.View(0);
                var hit = v.Events.Single(e=>e.Tick==v.Tick && e.Target==depot);
                Require(hit.Source==shooter && hit.Damage==expected && hp-Actor(d,0,depot).Health==expected &&
                    v.Events.All(e=>e.Source!=guard && e.Source!=worker), "Shot and protected HP mismatch or resident fired");
            }
            Shot(10);
            Order(d,0,Maneuver.HoldPost,depot,1);
            Shot(8);
            Order(d,0,Maneuver.Tune,ShelterKey("coverPerGuard"),10,d.ConfigRevision);
            Shot(9);
            Order(d,0,Maneuver.Evacuate,depot,guard);
            d.Step();
            Order(d,0,Maneuver.Stance,guard,(int)FirePolicy.Hold);
            Shot(10);
            Require(d.View(0).Residents.Single().Id==worker && d.View(0).Delivered==0 &&
                d.View(0).Units.Count(c=>c.Id==guard)==1, "Evacuation duplicated a guard or sold cargo");
            Order(d,0,Maneuver.Evacuate,depot,0);
            d.Step();
            Require(Actor(d,0,worker).Cargo==3 && d.View(0).Evacuated==2, "Sheltered cargo changed under fire");
        }

        // Reproduce the actual paused opening from the HUD without drawing
        // intervening frames. Each patrol starts afresh in both deployments.
        private static void OpeningShelterChecks()
        {
            var map = RidgeMap.Generate(615,true);
            for (int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            for (int index=0;index<RidgeConfig.Standard.StartingGuards;index++)
            {
                var d = Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,null,true,map,5);
                Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Opening shelter readiness");
                Advance(d,30);
                var v = d.View(seat);
                var baseId = Own(d,seat,Hull.Base).Id;
                var guard = v.Units.Where(c=>c.Seat==seat && c.Kind==Hull.Patrol).ElementAt(index);
                Order(d,0,Maneuver.Pause,1);
                Order(d,seat,Maneuver.Grid,0,RidgeGrid.Defence);
                Order(d,seat,Maneuver.HoldPost,baseId,1);
                Order(d,seat,Maneuver.Shelter,guard.Id,baseId);
                Order(d,0,Maneuver.Pause,0);
                var moving = Actor(d,seat,guard.Id);
                // The route from the muster to the HQ can wind around whole inlets.
                // Budget the issued march, then require actual admission and release.
                int march = OrderedTravelTicks(d,seat,guard.Id,(moving.TargetX,moving.TargetY));
                int start = d.Tick;
                int budget = checked(march*2+4*Duel.Rate);
                for (int i=0; i<budget && d.IsWalkingToPost(guard.Id) && d.Winner<0; i++) d.Step();
                var arrived = d.View(seat);
                var actor = arrived.Units.FirstOrDefault(c=>c.Id==guard.Id);
                Require(arrived.Residents.Any(r=>r.Id==guard.Id && r.Host==baseId) && actor==null,
                    $"Opening guard {guard.Id} failed to reach post {baseId}, march={march}, elapsed={arrived.Tick-start}, state={actor?.State}, pos={actor?.X},{actor?.Y}");
                Order(d,seat,Maneuver.Evacuate,baseId,guard.Id);
                d.Step();
                var released = d.View(seat);
                Require(released.Residents.Length==0 && released.Evacuated==1 &&
                    released.Units.Count(c=>c.Id==guard.Id && c.Kind==Hull.Patrol && c.Seat==seat)==1,
                    "Opening patrol failed to leave under its own identity");
                Console.WriteLine($"Ridge shelter seat={seat} guard={guard.Id} host={baseId} march={march} elapsed={arrived.Tick-start} boarded={arrived.Tick} released={released.Tick}");
            }
        }

        private static void TrappedResident()
        {
            // Use the other seat's depot. The first safe exit must be the
            // actual hole in traffic. A second resident remains trapped.
            var (d,depot)=SiegePost(Preset((ShelterKey("startAlloy"),RidgeConfig.Standard.Price(Hull.Depot)),
                (ShelterKey("fog"),0),(ShelterKey("evacPercent"),50)),1,solo:false);
            int a=Own(d,1,Hull.Worker).Id, b=Own(d,1,Hull.Patrol).Id;
            d.StageDoor(depot,a);
            d.StageDoor(depot,b,1);
            Order(d,1,Maneuver.Shelter,a,depot);
            Until(d,Rate*4,()=>d.View(1).Residents.Length==1,"Depot first arrival");
            Order(d,1,Maneuver.Shelter,b,depot);
            Until(d,Rate*4,()=>d.View(1).Residents.Length==2,"Depot second arrival");
            int[] plugs = d.PlugDoors(depot);
            int half = Actor(d,1,depot).Maximum/2;
            d.DamagePost(depot,half);
            d.Step();
            Require(!Actor(d,1,depot).Evacuating, "Evacuation began at equality");
            Order(d,1,Maneuver.HoldPost,depot,1);
            d.DamagePost(depot,half-1);
            d.Step();
            Require(!Actor(d,1,depot).Evacuating && d.View(1).Residents.All(r=>!r.Leaving),
                "Explicit hold ignored under damage");
            Order(d,1,Maneuver.HoldPost,depot,0);
            d.Step();
            var alarm = ShelterPacket(d,1);
            var site = alarm.Units.Single(c=>c.Id==depot);
            var unseen = ShelterPacket(d,0).Units.Single(c=>c.Id==depot);
            Require(site.BlockedExit && site.Evacuating && alarm.Residents.Length==2 &&
                alarm.Residents.All(r=>r.Leaving) && !unseen.BlockedExit && !unseen.Evacuating &&
                d.View(0).Residents.Length==0 && alarm.Evacuated==0, "Blocked warning or privacy");
            Order(d,1,Maneuver.HoldPost,depot,1);
            Order(d,1,Maneuver.Evacuate,depot,b);
            d.Step();
            Require(d.View(1).Residents.Single(r=>r.Leaving).Id==b && Actor(d,1,depot).BlockedExit,
                "Hold failed to stop automatic evacuation or cancelled a manual exit");
            var opening = Actor(d,1,plugs[0]);
            d.StageFatalHit(opening.Id);
            d.Step();
            Require(At(Actor(d,1,b),(opening.X,opening.Y)) &&
                d.View(1).Evacuated==1 && d.View(1).Residents.Single().Id==a &&
                d.View(0).Evacuated==0, "Cleared doorway did not release only the requested passenger");
            Order(d,1,Maneuver.HoldPost,depot,0);
            d.Step();
            Require(Actor(d,1,depot).BlockedExit && d.View(1).Residents.Single().Leaving,
                "Second crew overlapped first evacuee");
            if (Scenario.Situation.WantsPreparationMarker("raw-trappedresident-ff6436f2975bbb00"))
                Scenario.Situation.MarkPreparation("raw-trappedresident-ff6436f2975bbb00",d,new RawPreparationMarkerff6436f2975bbb00(depot, a));
            d.StageFatalHit(depot);
            var fork=d.CaptureCheckpoint().Restore();
            d.Step();
            fork.Step();
            Require(d.SaveState().SequenceEqual(fork.SaveState()),
                "Pending collapse diverged after restoring the occupied depot");
            if (Scenario.Situation.WantsPreparationMarker("raw-trappedresident-0f2ae0ffad22bb1f"))
                Scenario.Situation.MarkPreparation("raw-trappedresident-0f2ae0ffad22bb1f",d,new RawPreparationMarker0f2ae0ffad22bb1f(a, depot));
            Require(d.View(1).LostCrew==1 && d.View(1).Residents.Length==0 &&
                d.View(1).Units.All(c=>c.Id!=a) && d.View(0).LostCrew==0 &&
                d.Winner<0 && !d.Apply(1,new Directive(Maneuver.Evacuate,depot,0,0)), "Collapse leaked or revived a trapped crew");
        }

        internal sealed record ShelterLastWorkerMarkerOutputs(int Hq,int Crew);

        private static void ShelterChecks()
        {
            var d = DeployedMatch(Preset((ShelterKey("fog"),0), (ShelterKey("bunks"),1),
                (ShelterKey("capacity"),9)));
            int hq = Own(d,0,Hull.Base).Id, other = Own(d,1,Hull.Base).Id;
            int crew = Own(d,0,Hull.Worker).Id, lead = Own(d,0,Hull.Lead).Id;
            d.StageDoor(hq,crew,loaded:true);
            var before = Actor(d,0,crew);
            int stock = d.View(0).Stock;
            bool Denied(int seat, Maneuver action, int actor, int x, int y = 0) =>
                !d.Apply(seat,new Directive(action,actor,x,y));
            Require(Denied(1,Maneuver.Shelter,crew,hq) && Denied(0,Maneuver.Shelter,crew,other) &&
                Denied(0,Maneuver.Shelter,crew,lead) && Denied(0,Maneuver.Shelter,hq,hq) &&
                Denied(0,Maneuver.Shelter,crew,hq,1) && Denied(0,Maneuver.HoldPost,hq,2) &&
                Denied(1,Maneuver.HoldPost,hq,1), "Invalid site, passenger, argument or owner accepted");
            byte[] rival = SeatPacket(d.View(1));
            Order(d,0,Maneuver.HoldPost,hq,1);
            Order(d,0,Maneuver.Shelter,crew,hq);
            Order(d,0,Maneuver.Shelter,crew,hq);
            Require(rival.SequenceEqual(SeatPacket(d.View(1))) && Denied(0,Maneuver.Shelter,lead,hq),
                "Reservation leaked or oversubscribed one bunk");
            var boarding = ShelterPacket(d,0).Units.Single(c=>c.Id==crew);
            Require(boarding.State==Work.Board && boarding.BoardingId==hq, "Missing boarding acknowledgment");
            d.Step();
            Require(Actor(d,0,crew).State==Work.Board && d.View(0).Residents.Length==0,
                "Boarding teleported before arrival");
            Order(d,0,Maneuver.Stop,crew);
            d.Step();
            Require(Actor(d,0,crew).BoardingId==0 && d.View(0).Residents.Length==0,
                "Stop admitted a passenger");
            Order(d,0,Maneuver.Shelter,crew,hq);
            Until(d,Rate*4,()=>d.View(0).Residents.Length==1,"Failed to reach the door");
            var inside = ShelterPacket(d,0);
            var guest = inside.Residents.Single();
            Require(guest.Id==crew && guest.Host==hq && guest.Health==before.Health &&
                guest.Veteran==1 && !guest.Leaving && inside.Units.All(c=>c.Id!=crew) &&
                inside.Stock==stock && inside.Delivered==0 && Actor(d,0,hq).HoldPost,
                "Crew duplicated, healed, lost rank or deposited cargo on entry");
            var opponent = ShelterPacket(d,1);
            Require(opponent.Residents.Length==0 && opponent.Units.All(c=>c.Id!=crew) &&
                !opponent.Units.Single(c=>c.Id==hq).HoldPost &&
                Denied(1,Maneuver.Evacuate,hq,crew) && Denied(1,Maneuver.Evacuate,other,crew) &&
                Denied(0,Maneuver.Evacuate,hq,lead) && Denied(0,Maneuver.March,crew,before.X,before.Y) &&
                Denied(0,Maneuver.Train,hq,(int)Hull.Worker), "Private roster, capacity or command leak");
            Order(d,0,Maneuver.Maintain,hq,(int)Hull.Worker,d.Config.StartingWorkers);
            d.Step();
            Require(Actor(d,0,hq).Standby==Standby.Enough && d.View(0).Stock==stock,
                "Automatic replacement treated a sheltered worker as a casualty");

            // Solo has a single public wire seat. Exercise admin edits in a
            // fresh skirmish, never forge a multiplayer guest on a solo link.
            d = DeployedMatch(solo:true);
            hq = Own(d,0,Hull.Base).Id;
            crew = Own(d,0,Hull.Worker).Id;
            d.StageDoor(hq,crew,loaded:true);
            before = Actor(d,0,crew);
            stock = d.View(0).Stock;
            Order(d,0,Maneuver.HoldPost,hq,1);
            Order(d,0,Maneuver.Shelter,crew,hq);
            Until(d,Rate*4,()=>d.View(0).Residents.Length==1,"Solo admission");
            Order(d,0,Maneuver.Pause,1);
            Order(d,0,Maneuver.Tune,ShelterKey("healthPercent"),200,d.ConfigRevision);
            Require(d.View(0).Residents.Single().Health==before.Health*2,"Resident missed live HP edit");
            Order(d,0,Maneuver.Evacuate,hq,crew);
            d.Step();
            Require(d.View(0).Residents.Single().Leaving && d.View(0).Evacuated==0,
                "Paused evacuation advanced");
            Order(d,0,Maneuver.Step,0);
            d.Step();
            var returned = Actor(d,0,crew);
            Require(returned.Health==before.Health*2 && returned.Veteran==1 && returned.Cargo==3 &&
                returned.NodeId<0 && d.View(0).Stock==stock && d.View(0).Delivered==0 &&
                d.View(0).Evacuated==1 && d.View(0).Residents.Length==0 &&
                Enumerable.Range(0,RidgeSite.ExitCount).Any(i=>At(returned,
                    RidgeConvoy.Door(new RidgeSite(Actor(d,0,hq)),returned.Kind,i))),
                "Manual evacuation failed to override hold or changed cargo, rank, health or location");

            TrappedResident();

            d = DeployedMatch(Preset((ShelterKey("startAlloy"),0),(ShelterKey("startingWorkers"),1)));
            hq = Own(d,0,Hull.Base).Id;
            crew = Own(d,0,Hull.Worker).Id;
            d.StageDoor(hq,crew);
            if (Scenario.Situation.WantsPreparationMarker("shelter-last-worker-before-admission"))
                Scenario.Situation.MarkPreparation("shelter-last-worker-before-admission",d,new ShelterLastWorkerMarkerOutputs(hq,crew));
            Order(d,0,Maneuver.Shelter,crew,hq);
            Until(d,Rate*4,()=>d.View(0).Residents.Length==1,"Last worker admission");
            Require(!RidgeEconomy.CanRetrain(d.View(0)) && d.View(0).LostCrew==0 &&
                d.View(0).Evacuated==0 && !Actor(d,0,hq).HoldPost, "Fresh match or emergency recovery leak");
            if (Scenario.Situation.WantsPreparationMarker("shelter-last-worker-admitted"))
                Scenario.Situation.MarkPreparation("shelter-last-worker-admitted",d,new ShelterLastWorkerMarkerOutputs(hq,crew));
            d.DamagePost(hq,1);
            d.Step();
            Require(d.View(0).Evacuated==1 && Actor(d,0,hq).Evacuating &&
                Actor(d,0,crew).Health>0 && d.View(0).Residents.Length==0, "Automatic evacuation failed");
            ShelterFireChecks();
            OpeningShelterChecks();
            Console.WriteLine("PASS Ridge physical boarding, private residents, capacity, armed hold, blocked retry, collapse and cargo");
        }
    }
}
