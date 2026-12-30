#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // A negotiated load is not yet cargo. It must survive until the final tick.
        internal int ScopedGatherLoad(int worker) => Find(worker)!.GatherLoad;

        internal RidgeConfig? PaidProfile(int works,int index)
        {
            foreach(var job in Find(works)!.Training)
                if(index--==0) return job.Stats;
            throw new ArgumentOutOfRangeException(nameof(index));
        }
    }

    public static partial class DuelChecks
    {
        private static void ChangeActor(Duel d, int id, string key, int value)
        {
            int field=GridField(key), revision=d.ConfigRevision;
            var before=d.Config;
            var order=new Directive(Maneuver.TuneActor,id,RidgeScope.Pack(field,value),revision);
            Require(d.Apply(0,order) && d.ConfigRevision==revision+1 && before.Equals(d.Config) &&
                !d.Apply(0,order), $"Actor {id} {key} edit, scope or stale replay");
        }

        private static void FutureTerm(Duel d, string key, int value)
        {
            int field=GridField(key), revision=d.ConfigRevision;
            var before=d.Config;
            Order(d,0,Maneuver.TuneFuture,field,value,revision);
            var v=ShelterPacket(d,0);
            Require(v.Config.Equals(before) && v.FutureStats[field]==value && v.ConfigRevision==revision+1,
                $"Future quote {key} changed the base or failed to cross the wire");
        }

        internal static void LiveScopes()
        {
            var terms=Preset((GridField("startAlloy"),RidgeConfig.Standard.Price(Hull.Depot)));
            var (d,site)=SiegePost(terms,0,solo:true);
            int id=Own(d,0,Hull.Worker).Id;
            d.StageDoor(site,id);
            d.Step();
            var start=Actor(d,0,id);
            int max=start.Maximum;
            Require(start.Health<max && start.Health>0,"Expected a wounded crew");
            ChangeActor(d,id,"Worker.hp",2*max);
            var edited=ShelterPacket(d,0);
            var one=edited.Units.Single(c=>c.Id==id);
            Require(one.Maximum==2*max && one.Health==start.Health*2 && one.Crew.Equals(start.Crew) &&
                edited.Units.Where(c=>c.Kind==Hull.Worker && c.Id!=id).All(c=>c.Maximum==max) &&
                Own(d,1,Hull.Worker).Maximum==max && edited.Events.Length==0,
                "Personal health edit leaked to peers, altered personnel or emitted a false hit");
            Order(d,0,Maneuver.Shelter,id,site);
            Until(d,120,()=>d.View(0).Residents.Any(r=>r.Id==id),"Scope shelter");
            var inside=ShelterPacket(d,0).Residents.Single(r=>r.Id==id);
            Require(inside.Maximum==2*max && inside.Health==2*start.Health,
                "Personal profile lost while boarding");
            var invalid=new Directive(Maneuver.TuneActor,id,RidgeScope.Pack(GridField("Worker.hp"),3*max),d.ConfigRevision);
            Require(!d.Apply(0,invalid),"Invisible crew accepted a stale individual edit");
            int hp=GridField("Worker.hp");
            FutureTerm(d,"Worker.hp",3*max);
            Require(ShelterPacket(d,0).Residents.Single(r=>r.Id==id).Maximum==2*max,
                "Future HP leaked to a sheltered unit");
            // The ordinary type reset must clear an override even when the
            // base already equals the requested value.
            Adjust(d,hp,max);
            inside=ShelterPacket(d,0).Residents.Single(r=>r.Id==id);
            Require(inside.Maximum==max && inside.Health==start.Health && d.View(0).FutureStats[hp]==max,
                "Type reset missed the shelter or a future override");
            Order(d,0,Maneuver.Evacuate,site,id);
            Until(d,120,()=>d.View(0).Residents.Length==0,"Scope exit");
            Require(Actor(d,0,id).Health==start.Health && Actor(d,0,id).Crew.Equals(start.Crew),
                "Exit restored a stale maximum or rewrote the crew");
            int rival=Own(d,1,Hull.Worker).Id;
            foreach (var bad in new[] {
                new Directive(Maneuver.TuneActor,rival,RidgeScope.Pack(hp,2*max),d.ConfigRevision),
                new Directive(Maneuver.TuneActor,id,RidgeScope.Pack(GridField("Patrol.hp"),300),d.ConfigRevision),
                new Directive(Maneuver.TuneFuture,GridField("startAlloy"),500,d.ConfigRevision) })
                Require(!d.Apply(0,bad),"Guest actor, mismatched class or economy edit escaped scope");
            var match=DeployedMatch();
            match.Step();
            foreach(int seat in new[] {0,1})
            {
                var own=Own(match,seat,Hull.Worker);
                Require(!match.Apply(seat,new Directive(Maneuver.TuneActor,own.Id,RidgeScope.Pack(hp,2*max),0)) &&
                    !match.Apply(seat,new Directive(Maneuver.TuneFuture,hp,2*max,0)) &&
                    match.ConfigRevision==0 && own.Maximum==max,"Scoped edits escaped solo");
            }
            FutureQueue();
            SharedWorkerQuotes();
            ScopedDonor();
            LiveHarvestTerms();
            LiveScoutSight();
            Console.WriteLine("PASS personal wounded worker, shelter, type reset, competitive denial, future quote order and retained donor identity");
        }

        private static void LiveHarvestTerms()
        {
            int opening=GridField("startAlloy");
            var limits=RidgeConfig.Setting(opening);
            foreach(int amount in new[]{limits.Min,limits.Max})
            {
                var fresh=CapacityGame(CapacityRules((limits.Key,amount)));
                using var journal=Scenario.Record(fresh);
                CapacityStart(fresh);
                var initial=MatchRecording.Fingerprint(fresh);
                Require(fresh.View(0).Stock==amount && fresh.View(1).Stock==amount &&
                    !fresh.Apply(0,new Directive(Maneuver.Tune,opening,limits.Initial,fresh.ConfigRevision)) &&
                    initial.SequenceEqual(MatchRecording.Fingerprint(fresh)),"Opening stock changed after admission");
            }

            var game=CapacityGame();
            using var record=Scenario.Record(game);
            CapacityStart(game);
            var start=game.View(0);
            int worker=Own(game,0,Hull.Worker).Id, node=RidgeLayout.HomeNode(start.HomePad);
            var fields=new[]{"gatherTicks","alloyLoad","gatherPercent","yieldPercent"}.Select(GridField).ToArray();
            void Begin(RidgeConfig? stale=null)
            {
                Order(game,0,Maneuver.Gather,worker,node);
                Until(game,game.Config.GatherTicks,()=>Actor(game,0,worker).WorkTicks>0,"Home pickup");
                var actor=ShelterPacket(game,0).ReportedContact(worker)!;
                bool Matches(RidgeConfig cfg) => actor.WorkTicks==cfg.GatherTicks-1 &&
                    game.ScopedGatherLoad(worker)==cfg.Load(false);
                Require(Matches(game.Config) && (stale==null || !Matches(stale)) && actor.Cargo==0,
                    $"Stale extraction terms at revision {game.ConfigRevision}");
            }
            void Change(Func<RidgeSetting,int> value,bool restart)
            {
                var prior=game.Config;
                foreach(int field in fields)
                    Adjust(game,field,value(RidgeConfig.Setting(field).AtScale(game.Scale.Profile)));
                Require(Actor(game,0,worker).WorkTicks==prior.GatherTicks-1 &&
                    game.ScopedGatherLoad(worker)==prior.Load(false),"Live edit rewrote committed work");
                if(!restart) return;
                Order(game,0,Maneuver.Stop,worker);
                Begin(prior);
            }

            Begin();
            Change(f=>f.Max,true);
            int timer=GridField("gatherTicks"), revision=game.ConfigRevision;
            var time=RidgeConfig.Setting(timer);
            var state=MatchRecording.Fingerprint(game);
            Require(!game.Apply(0,new Directive(Maneuver.Tune,timer,time.Min,revision-1)) &&
                !game.Apply(0,new Directive(Maneuver.Tune,timer,time.Max+time.Step,revision)) &&
                state.SequenceEqual(MatchRecording.Fingerprint(game)),"Invalid edit disturbed an active extraction");
            Change(f=>f.Min,true);
            int duration=game.Config.GatherTicks, load=game.Config.Load(false);
            Change(f=>start.Config[GridField(f.Key)],false);
            Advance(game,duration-1);
            var end=ShelterPacket(game,0);
            Require(end.Config.Equals(start.Config) && end.Stock==start.Config.StartAlloy &&
                end.ReportedContact(worker)!.Cargo==load && game.ScopedGatherLoad(worker)==0 &&
                end.Remaining[node]==start.Remaining[node]-load && game.View(1).Stock==start.Stock,
                "Restored rules repriced the active load, paid early or changed rival stock");
            CapacityReplay(record,game);
            Console.WriteLine("PASS fresh opening budgets and default, maximum, minimum and restored extraction contracts");
        }

        private static void LiveScoutSight()
        {
            int field=GridField("Scout.sightMm");
            var rules=CapacityRules(("fog",1),("weatherTicks",0),("highSight",0),
                ("sightPercent",RidgeConfig.Setting(GridField("sightPercent")).Min));
            var game=CapacityGame(rules);
            using var record=Scenario.Record(game);
            CapacityStart(game);
            game.StageSensorReserve();
            var limit=RidgeConfig.Setting(field).AtScale(game.Scale.Profile);
            Require(rules.TrySet(field,limit.Max,out var raised),"Missing scout sight ceiling");
            int gap=(rules.Sight(Hull.Scout)+raised.Sight(Hull.Scout))/2;
            var lot=ScaleLot(game,Hull.Depot,gap);
            // Neither actor is armed. Hold fire is not a legal owner order for either.
            int house=game.StageScaleActor(1,Hull.Depot,(lot.X,lot.Y));
            int eye=game.StageScaleActor(0,Hull.Scout,lot.ToWorld(-lot.LocalHalfX-gap,0));
            int gun=Own(game,0,Hull.Patrol).Id;
            var attack=new Directive(Maneuver.Attack,gun,house);
            Order(game,0,Maneuver.Pause,1);
            var publish=game.NetworkPublisher();
            int tick=game.Tick;
            var cuts=new System.Collections.Generic.List<(int Applied,byte[] State,byte[] Packet)>();
            // Read held and current generations with the same membership test.
            bool Sees(DuelView view) => view.ReportedContact(house)!=null;
            DuelView Check(bool live)
            {
                var cut=publish(game.Participants.All);
                var owner=cut.View(0);
                var scan=CompareSensors(game,0);
                game.CheckKnowledgeRows();
                Require(game.Tick==tick && owner.Config.Equals(game.Config) && Sees(owner)==live &&
                    Sees(scan)==live && (RidgeAdvance.Sight(owner,owner.ReportedContact(eye)!)>=gap)==live &&
                    Sees(cut.View(1)) && game.Apply(0,attack)==live,
                    $"Stale private sight or command at revision {game.ConfigRevision}");
                var packet=SeatPacket(game.View(0),out var decoded);
                Require(Sees(decoded)==live && decoded.ReportedContact(gun)!.AttackId==(live?house:-1),
                    "Lost focus or retained a hidden target");
                cuts.Add((record.InputCount,MatchRecording.Fingerprint(game),packet));
                return owner;
            }
            var missed=Check(false);
            Adjust(game,field,limit.Max);
            var exposed=Check(true);
            PausedMovementScopes(game,record,gun,house,field,limit.Min);
            int revision=game.ConfigRevision;
            var state=MatchRecording.Fingerprint(game);
            Require(!game.Apply(0,new Directive(Maneuver.Tune,field,limit.Min,revision-1)) &&
                !game.Apply(1,new Directive(Maneuver.Tune,field,limit.Min,revision)) &&
                !game.Apply(0,new Directive(Maneuver.Tune,field,limit.Max+limit.Step,revision)) &&
                !game.Apply(0,new Directive(Maneuver.TuneFuture,field,limit.Min,revision)) &&
                !game.Apply(0,new Directive(Maneuver.TuneActor,eye,RidgeScope.Pack(field,limit.Min),revision)) &&
                state.SequenceEqual(MatchRecording.Fingerprint(game)),"Invalid sight edit changed authority");
            Adjust(game,field,limit.Min);
            var lost=Check(false);
            Adjust(game,field,limit.Max);
            var reacquired=Check(true);
            Require(!exposed.ReportedContact(house)!.SameSighting(reacquired.ReportedContact(house)),
                "A private sighting spanned an intervening loss at the same tick");
            Adjust(game,field,rules[field]);
            Check(false);
            Require(!Sees(missed) && Sees(exposed) && !Sees(lost) &&
                !missed.Layout.Structures.Any(s=>s.Id==house) && lost.Layout.Structures.Any(s=>s.Id==house),
                "A retained report changed, or the hidden building lost its authorized history");
            var history=record.Capture();
            history.Verify();
            var cursor=history.Open(tick,cuts[0].Applied);
            foreach(var cut in cuts.Concat(cuts.AsEnumerable().Reverse()))
            {
                cursor.Seek(tick,cut.Applied);
                Require(cut.State.SequenceEqual(MatchRecording.Fingerprint(cursor.Game)) &&
                    cut.Packet.SequenceEqual(SeatPacket(cursor.Game.View(0))),
                    $"Paused sight diverged at input {cut.Applied}");
            }
            Console.WriteLine("PASS paused scout sight, direct scan, private host cuts, focus, rejection and rewind");
        }

        // The staged sight boundary above leaves a real enemy in view. At
        // this paused tick a paid quote or march edit must neither retire
        // that sighting nor re-index the army. Keep an independent full
        // scan for each accepted edit, including a reset to the base value.
        private static void PausedMovementScopes(Duel game,MatchRecording record,int gun,int house,int vision,int minimum)
        {
            var oracle=record.Capture().Fork(game.Tick,record.InputCount);
            var sight=game.KnownSighting(0,house);
            var start=game.View(0);
            int speed=GridField("Patrol.speedMm"),factor=GridField("speedPercent");
            int Different(int key)
            {
                var field=RidgeConfig.Setting(key).AtScale(game.Scale.Profile);
                return start.Config[key]==field.Min ? field.Max : field.Min;
            }
            static bool SameEyes(DuelView a,DuelView b) => a.Exploration!.SameCoverage(b.Exploration) &&
                a.Units.Count()==b.Units.Count() && a.Units.Zip(b.Units,(x,y)=>x.SameSighting(y)).All(s=>s);
            long visits=0,forced=0;
            DuelView Edit(Maneuver action,int field,int value)
            {
                int revision=game.ConfigRevision;
                var order=action==Maneuver.TuneActor
                    ? new Directive(action,gun,RidgeScope.Pack(field,value),revision)
                    : new Directive(action,field,value,revision);
                var before=game.KnowledgeWork;
                var origins=game.KnowledgeIndexWork;
                Scenario.Order(game,0,order);
                var after=game.KnowledgeWork;
                Scenario.Order(oracle,0,order);
                var baseline=oracle.KnowledgeWork;
                oracle.CheckUnpublished(scan:true);
                var full=oracle.KnowledgeWork;
                visits+=after.Visits-before.Visits;
                forced+=full.Visits-baseline.Visits;
                Require(full.Full-baseline.Full==game.SeatCount && full.Tests>baseline.Tests &&
                    before.Full==after.Full && before.Tests==after.Tests && origins==game.KnowledgeIndexWork &&
                    after.Visits-before.Visits<game.ActorMembership.Field,
                    $"Paused {action} field {field} rebuilt knowledge {before} -> {after}, direct {baseline} -> {full}");
                game.CheckKnowledgeRows();
                Require(game.ConfigRevision==revision+1 && game.KnownSighting(0,house)==sight &&
                    game.SaveState().SequenceEqual(oracle.SaveState()),"Movement edit changed sight or authority");
                // Solo transport serves the human seat only. Compare both
                // local perspectives, including each uninterrupted sighting.
                var owner=game.View(0);
                Require(SeatPacket(owner).SequenceEqual(SeatPacket(oracle.View(0))) &&
                    SameEyes(owner,oracle.View(0)) && SameEyes(game.View(1),oracle.View(1)),
                    $"Paused {action} changed disclosure vs full scan");
                return owner;
            }
            int Speed(DuelView view) => view.ReportedContact(gun)!.Speed;
            int prior=Speed(start),different=Different(speed);
            var future=Edit(Maneuver.TuneFuture,speed,different);
            var personal=Edit(Maneuver.TuneActor,speed,different);
            var reset=Edit(Maneuver.Tune,speed,start.Config[speed]);
            var role=Edit(Maneuver.Tune,speed,different);
            var restored=Edit(Maneuver.Tune,speed,start.Config[speed]);
            var scaled=Edit(Maneuver.Tune,factor,Different(factor));
            var end=Edit(Maneuver.Tune,factor,start.Config[factor]);
            Require(Speed(start)==prior && Speed(future)==prior && future.FutureStats[speed]==different &&
                Speed(personal)!=prior && personal.Config.Equals(start.Config) &&
                Speed(reset)==prior && reset.FutureStats[speed]==start.Config[speed] &&
                Speed(role)==Speed(personal) && Speed(restored)==prior && Speed(scaled)!=prior &&
                Speed(end)==prior && end.Config.Equals(start.Config),"Paused movement scope or held report changed");
            // Deliberately compare a stale positive after a real sight loss.
            Adjust(oracle,vision,minimum);
            Require(!oracle.KnowsActor(0,house) && end.ReportedContact(house)!=null &&
                !SameEyes(end,oracle.View(0)),"Stale scout sight survived a live reduction");
            Console.WriteLine($"PASS paused movement knowledge visits={visits} forced full={forced}");
        }

        // A repeated order used to rescan every setting and duplicate the
        // same immutable terms on every job and subsequent live edit.
        private static void SharedWorkerQuotes()
        {
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,solo:true);
            CapacityStart(d);
            int home=Own(d,0,Hull.Base).Id, hp=GridField("Worker.hp"), basis=d.Config[hp];
            void Buy() => Order(d,0,Maneuver.Train,home,(int)Hull.Worker);
            FutureTerm(d,"Patrol.hp",2*d.Config[GridField("Patrol.hp")]);
            FutureTerm(d,"Worker.hp",2*basis);
            Buy();
            Buy();
            var initial=d.PaidProfile(home,0);
            Require(initial!=null && initial[hp]==2*basis && initial[GridField("Patrol.hp")]==d.Config[GridField("Patrol.hp")] &&
                ReferenceEquals(initial,d.PaidProfile(home,1)),"Repeated purchases did not share exactly the worker terms");
            FutureTerm(d,"Worker.hp",3*basis);
            Require(ReferenceEquals(initial,d.PaidProfile(home,0)),"A future edit changed a paid order");
            var checkpoint=d.CaptureCheckpoint();
            var cold=checkpoint.Restore();
            using var restored=Scenario.Record(cold);
            Require(checkpoint.State.SequenceEqual(cold.SaveState()) && cold.PaidProfile(home,1)!.Equals(initial),
                    "Cold restore lost paid terms or serialized a derived lookup");
            int health=GridField("healthPercent");
            var scale=RidgeConfig.Setting(health);
            Adjust(d,health,scale.Max);
            Adjust(cold,health,scale.Max);
            var revised=d.PaidProfile(home,0);
            Require(revised!=null && revised[hp]==2*basis && revised[health]==scale.Max &&
                ReferenceEquals(revised,d.PaidProfile(home,1)) && !ReferenceEquals(initial,revised) &&
                initial![health]==scale.Initial,"Shared global rebase mutated or duplicated a paid profile");
            Advance(d,d.Config.Duration(Hull.Worker));
            Advance(cold,cold.Config.Duration(Hull.Worker));
            Buy();
            Order(cold,0,Maneuver.Train,home,(int)Hull.Worker);
            Require(cold.SaveState().SequenceEqual(d.SaveState()),"Cold and warm purchases diverged");
            var next=d.PaidProfile(home,1);
            Require(next!=null && next[hp]==3*basis && next[health]==scale.Max &&
                !ReferenceEquals(next,revised),"A new worker inherited stale terms after future and global edits");
            Adjust(d,hp,basis);
            Adjust(cold,hp,basis);
            Require(cold.SaveState().SequenceEqual(d.SaveState()),"Cold and warm resets diverged");
            Require(d.PaidProfile(home,0)![hp]==basis && d.PaidProfile(home,1)![hp]==basis,
                    "Whole-role reset missed a pending order");
        }

        private static void FutureQueue()
        {
            var d=DeployedMatch(Preset((GridField("Worker.ticks"),30)),solo:true);
            d.Step();
            int hp=GridField("Worker.hp"), max=d.Config[hp];
            int[] homes={Own(d,0,Hull.Base).Id,Own(d,1,Hull.Base).Id};
            var ids=new [] {0,1}.Select(s=>d.View(s).Units.Select(c=>c.Id).ToHashSet()).ToArray();
            void Buy()
            {
                for(int s=0;s<2;s++) Order(d,s,Maneuver.Train,homes[s],(int)Hull.Worker);
            }
            Buy();
            FutureTerm(d,"Worker.hp",2*max);
            Buy();
            FutureTerm(d,"Worker.hp",3*max);
            for(int i=1;i<=2;i++)
            {
                Advance(d,30);
                for(int s=0;s<2;s++)
                {
                    var u=d.View(s).Units.Single(c=>c.Seat==s && c.Kind==Hull.Worker && !ids[s].Contains(c.Id));
                    ids[s].Add(u.Id);
                    Require(u.Maximum==max*i && u.Health==u.Maximum,"Future HP retroactively changed a paid worker");
                }
            }
            Buy();
            Adjust(d,hp,4*max);
            Advance(d,30);
            foreach(int s in new[] {0,1})
            {
                var v=d.View(s);
                Require(v.Units.Count(c=>c.Seat==s && c.Kind==Hull.Worker && !ids[s].Contains(c.Id))==1 &&
                    v.Units.Where(c=>c.Seat==s && c.Kind==Hull.Worker).All(c=>c.Maximum==4*max) &&
                    v.Stock==d.Config.StartAlloy-3*d.Config.Price(Hull.Worker),
                    "Whole-type edit missed a living or pending worker, or changed fees");
            }
        }

        private static void ScopedDonor()
        {
            var d=DeployedMatch(Preset((GridField("startAlloy"),0),(GridField("startingWorkers"),1),
                (GridField("startingGuards"),1),(GridField("Worker.ticks"),30)),solo:true);
            int hq=Own(d,0,Hull.Base).Id, guard=Own(d,0,Hull.Patrol).Id;
            d.StrikeSite(Own(d,0,Hull.Worker).Id);
            d.Step();
            int hp=GridField("Patrol.hp"), old=d.Config[hp];
            ChangeActor(d,guard,"Patrol.hp",old*2);
            void Donate() => Order(d,0,Maneuver.Train,hq,(int)Hull.Worker,guard);
            void Restore()
            {
                var job=Actor(d,0,hq).Jobs.Single();
                Require(job.DonorId==guard && job.Alloy==0,"Refit did not reserve the original donor");
                Order(d,0,Maneuver.CancelJob,hq,job.Id);
                Until(d,120,()=>d.View(0).Units.Any(u=>u.Id==guard),"Canceled donor did not return");
            }
            Donate();
            Restore();
            Require(Actor(d,0,guard).Maximum==2*old,"Same returning guard lost its personal profile");
            Donate();
            Adjust(d,hp,old);
            Restore();
            Require(Actor(d,0,guard).Maximum==old,"Held donor missed type reset");
            ChangeActor(d,guard,"Patrol.hp",2*old);
            Donate();
            Advance(d,d.Config.Duration(Hull.Worker));
            var result=Own(d,0,Hull.Worker);
            Require(result.Id!=guard && result.Crew.Lineage==guard && result.Maximum==d.Config.Hits(Hull.Worker) &&
                d.View(0).Units.All(c=>c.Id!=guard),"New hull inherited the old actor override or lost lineage");
        }
    }
}
