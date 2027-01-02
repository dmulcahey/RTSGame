#nullable enable
using System;
using System.IO;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Probe the live crew, independently of the seat report and codec.
        internal int EmbarkedWorkTicks(int id) =>
            quarters.SelectMany(q=>q.Guests).Single(g=>g.Crew.Id==id).Crew.WorkTicks;
    }

    public static partial class DuelChecks
    {
        private static void RejectRecording(Action attempt, string label)
        {
            try { attempt(); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("Accepted " + label);
        }

        internal static void MatchProfileChecks()
        {
            MatchRulesProfiles();
            ProfileGangway();
            var baseline = RidgeScale.Default;
            var profile = RidgeCapacity.Resolve(80,45);
            var physical = baseline.With(new RidgeScaleEdit("CU-Base", width:16010)).WithProfile(profile);
            var fit = new RidgeScaleFit("CU-Base/gun", "Elevation", "Muzzle", RidgeFitPolicy.Battery, 300, null, null);
            var cosmetic = physical.WithFits(fit);
            Require(physical.PhysicalRevision == cosmetic.PhysicalRevision &&
                physical.PresentationRevision != cosmetic.PresentationRevision, "Cosmetics changed physical identity");
            var survey = RidgeMap.Generate(68231);
            Duel Start(RidgeScaleSnapshot scale) => new Duel(Arena.Ridge, Side.Custodians,
                Side.FarShore, RidgeConfig.Standard, true, survey.WithScale(scale), 7);
            using (var baselineRecord = Start(baseline).Record())
            {
                var original = baselineRecord.Capture().Encode();
                var verified = RecordedMatch.Decode(original,baseline.WithFits(fit));
                verified.Verify();
                Require(verified.SourceVersion==RecordedMatch.FileVersion && verified.StateVersion==Duel.StateFormat &&
                    verified.Encode().SequenceEqual(original), "Presentation edit changed a current recording");
                RejectRecording(()=>RecordedMatch.Decode(original,physical),"default recording under new dimensions");
                CheckRetiredArchives(original);
            }

            var game = Start(physical);
            using var record = game.Record(1, 1, watch:true);
            var opening = game.View(0);
            var hq = RidgeHomestead.FoundingHQ(opening,0)!;
            int heading = new[]{137,31,3599}.First(h => RidgeHomestead.Survey(opening,hq.X,hq.Y,h).Allowed);
            Require(game.Apply(0,new Directive(Maneuver.FoundHome,0,hq.X,hq.Y,heading)) &&
                game.Apply(0,Ready) && game.Apply(1,Ready), "Profile deployment");
            game.Step();
            var worker = game.View(0).Units.First(c => c.Seat == 0 && c.Kind == Hull.Worker);
            var march = new Directive(Maneuver.March,worker.Id,worker.X+2100,worker.Y,183,OrderFlags.Direct|OrderFlags.Exact);
            var tail = new Directive(Maneuver.March,worker.Id,worker.X,worker.Y,3599,OrderFlags.Cautious|OrderFlags.Append);
            Require(game.Apply(0,march) && game.Apply(0,tail), "Profile queue");
            Require(game.Apply(0,new Directive(Maneuver.Train,hq.Id,(int)Hull.Worker),out var paid) && paid.Ticket > 0,
                "Profile order identities");
            Order(game,0,Maneuver.Pause,1);
            int held = record.InputCount;
            var paused = record.Capture();
            Order(game,0,Maneuver.Step,0);
            byte[] state = game.SaveState();
            var bytes = record.Capture().Encode();
            var match = RecordedMatch.Decode(bytes,cosmetic,game.Config);
            Require(match.SourceVersion == RecordedMatch.FileVersion && match.StateVersion == Duel.StateFormat &&
                match.Encode().SequenceEqual(bytes) && match.InputCount == held+1, "Profile archive contract");
            match.Verify();
            var before = match.Fork(1,held);
            var after = match.Fork(1,held+1);
            Require(before.Paused && !before.StepPending && after.StepPending && after.Scale == cosmetic &&
                state.SequenceEqual(after.SaveState()) && after.Operation < game.Operation &&
                after.Config.Equals(game.Config) && after.Config.Capacity == profile.Mobile, "Paused applied boundary");
            var view = after.View(0);
            var site = view.Layout.Structures.Single(s => s.Id == hq.Id);
            Require(site.Scale == cosmetic && site.LocalHalfX == physical.Site(Hull.Base).HalfX &&
                site.LocalHalfY == physical.Site(Hull.Base).HalfY && site.Heading == heading &&
                view.Units.Single(c => c.Id == worker.Id).Orders.Single().Equals(tail) &&
                view.Units.Single(c => c.Id == hq.Id).Jobs.Single().Id == paid.Ticket, "Rotated footprint, job or queue changed");
            Require(SeatPacket(after.View(0)).SequenceEqual(SeatPacket(game.View(0))), "Solo seat mismatch");
            RejectRecording(() => SeatPacket(after.View(1)), "solo AI as a live seat");
            var watch = new RidgeWatch(match);
            watch.Seek(1,held);
            Require(!watch.WatchFixture.StepPending && watch.Display(RidgeWatch.All).IsAllSeatsObserver, "Watch before step");
            watch.Seek(1,held+1);
            Require(watch.WatchFixture.StepPending && watch.WatchFixture.Scale == cosmetic, "Watch after step");
            using (var continuation = after.Continue(match))
            {
                after.Step();
                Require(after.Tick == 2 && after.Paused, "Lost pending step");
                continuation.Capture().Verify();
            }
            match.VerifiedPrefix().Verify();
            match.Window(1,1,held,held+1).Verify();

            var ai = new Duel(Arena.Ridge, Side.Custodians, Side.FarShore, RidgeConfig.Standard,
                false, survey.WithScale(physical), 7);
            using (var trace = ai.Record(12,5,true))
            {
                using (Scenario.TimedGameplay(ai,"profile-ai-branch"))
                    for (int i=0;i<90;i++) ai.WatchTick();
                var played = RecordedMatch.Decode(trace.Capture().Encode(),physical);
                var replay = new RidgeWatch(played);
                replay.Seek(played.EndTick);
                foreach (int seat in new[]{0,1})
                    Require(SeatPacket(replay.Observe(seat)).SequenceEqual(SeatPacket(ai.View(seat))), "Seat mismatch");
                foreach (string mode in new[]{"recorded","both"})
                {
                    var fork = ScenarioCommand.Branch(played,30,-1,60,mode);
                    fork.Verify();
                    Require(fork.FinalFingerprint == played.FinalFingerprint &&
                        fork.Scale == physical && fork.InputCount > 0, "Profile branch " + mode);
                }
                Scenario.ObserveOutcome("profile-ai-branch",new {
                    played.StartTick, played.EndTick, played.InputCount, played.FinalFingerprint,
                    Physical = played.Scale.PhysicalRevision
                });
            }
            var temp = Directory.CreateTempSubdirectory("crossing-profile-");
            try
            {
                string root = PhysicalFolder(temp);
                var saves = new MatchLibrary(root, physical);
                var draft = new PlanRow { Revision = game.ConfigRevision };
                draft.Orders.Add(march);
                var a = saves.Store("Before", paused, new[]{draft});
                draft.Orders[0] = tail;
                var b = saves.Store("After", match, new[]{draft});
                var reopened = new MatchLibrary(root, cosmetic);
                foreach (var row in reopened.List())
                {
                    var saved = reopened.Read(row.Id);
                    Require((row.Id == a.Id || row.Id == b.Id) &&
                        row.Draft.Single().Orders.Single().Equals(row.Id == a.Id ? march : tail) &&
                        saved.EndTick == 1 && saved.InputCount == (row.Id == a.Id ? held : held+1) &&
                        saved.Fork(1).StepPending == (row.Id == b.Id), "Draft crossed operation boundary");
                }
                var incompatible = new MatchLibrary(root);
                Require(incompatible.List().Length == 2 && incompatible.List().All(row => !row.CanResume && !row.CanWatch),
                    "Offered incompatible profile");
                RejectRecording(() => incompatible.Read(a.Id), "wrong save profile");
                RejectRecording(() => incompatible.Store("Wrong",match), "wrong storage profile");
                draft.Orders.Clear();
                draft.Orders.AddRange(Enumerable.Repeat(march,profile.PlanBudget+1));
                RejectRecording(() => saves.Store("Oversized",match,new[]{draft}), "oversized local draft");
                Require(saves.List().Length == 2 && saves.Read(b.Id).Encode().SequenceEqual(bytes), "Changed prior save");
            }
            finally { temp.Delete(true); }
            RejectRecording(() => Duel.RestoreState(state), "implicit physical profile");
            RejectRecording(() => RecordedMatch.Decode(bytes), "implicit archive profile");
            RejectRecording(() => RecordedMatch.Decode(bytes,baseline.WithProfile(profile)), "different dimensions");
            RejectRecording(() => RecordedMatch.Decode(bytes,physical.WithProfile(RidgeCapacity.Default)), "different capacity");
            RejectRecording(() => RecordedMatch.Decode(bytes,physical,RidgeConfig.Standard), "different opening rules");
            // Corrupt a later state and recompute its outer hashes. A valid
            // envelope must not allow a reader to skip a bad checkpoint.
            int profileStart=5*sizeof(int);
            int west=profileStart+physical.PhysicalRevision.Length+RidgeScaleData.GroundedGeometry.Length+
                3*sizeof(int)+sizeof(byte); // aim, speed, arena, paired flag
            int east=west+sizeof(int);
            int rulesHash=east+2*sizeof(int)+2*sizeof(byte)+RidgeConfig.Count*sizeof(int); // east, solo, rules flag and ID
            var repeatedFaction=state.ToArray();
            Require(BinaryPrimitives.ReadInt32LittleEndian(state.AsSpan(west))==(int)Side.Custodians &&
                BinaryPrimitives.ReadInt32LittleEndian(state.AsSpan(east))==(int)Side.FarShore,"Wrong paired factions");
            state.AsSpan(west,sizeof(int)).CopyTo(repeatedFaction.AsSpan(east));
            RejectRecording(()=>Duel.CheckpointFormat(repeatedFaction,physical),"inconsistent paired roster in header");
            RejectRecording(()=>Duel.RestoreState(repeatedFaction,physical),"inconsistent paired roster in restore");
            Require(BinaryPrimitives.ReadInt32LittleEndian(state.AsSpan(rulesHash))==game.Config.Hash,
                "Wrong paired checkpoint rule digest offset");
            // Corrupt a public survey parameter after the rule digest. Both
            // the cheap header inspection and full restore must reject it.
            int planOffset=rulesHash+sizeof(int);
            var extension=planOffset+(RidgeMap.Fields-1)*sizeof(int);
            Require(BinaryPrimitives.ReadInt32LittleEndian(state.AsSpan(extension))==survey[RidgeMap.Fields-1],
                "Wrong saved survey offset");
            foreach(var (position,value) in new[]{(planOffset,int.MaxValue),(extension,0)})
            {
                var invalidPlan=state.ToArray();
                BinaryPrimitives.WriteInt32LittleEndian(invalidPlan.AsSpan(position),value);
                RejectRecording(()=>Duel.CheckpointFormat(invalidPlan,physical),"invalid survey in header");
                RejectRecording(()=>Duel.RestoreState(invalidPlan,physical),"invalid survey in restore");
            }
            int stampOffset=extension+sizeof(int);
            Require(BinaryPrimitives.ReadUInt64LittleEndian(state.AsSpan(stampOffset))==
                game.CheckpointSurvey.SurveyStamp,"Wrong generated survey stamp or field order");
            // Keep every plan field and both format versions intact. A cold
            // restore checks reconstructed content, and a reader skipping
            // a later checkpoint compares the stored opening identity.
            var different=state.ToArray();
            different[stampOffset]^=1;
            RejectRecording(()=>Duel.RestoreState(different,physical),"changed generation with unchanged plan");
            var brokenMark=new MatchMark(0,0,MatchRecording.Fingerprint(different),different);
            RejectRecording(()=>Duel.RestoreState(brokenMark,physical,game.CheckpointTerrain),
                "changed generation with unchanged plan and shared terrain");
            Duel.CheckpointIdentity identity=default;
            Duel.InspectCheckpoint(state,physical,null,ref identity);
            Duel.InspectCheckpoint(state,cosmetic,null,ref identity);
            RejectRecording(()=>Duel.InspectCheckpoint(different,physical,null,ref identity),
                "changed generation in a skipped checkpoint");
            int depositHeader=stampOffset+sizeof(ulong);
            int firstDeposit=depositHeader+2*sizeof(int);
            foreach (int offset in new[]{sizeof(int),profileStart,rulesHash,planOffset,stampOffset,
                depositHeader,depositHeader+sizeof(int),firstDeposit,firstDeposit+sizeof(int),firstDeposit+3*sizeof(int)})
            {
                var fault = RecordedMatch.Decode(bytes,physical);
                int index = Array.FindLastIndex(fault.Marks,m=>m.State != null);
                var old = fault.Marks[index];
                var bad = old.State!.ToArray();
                bad[offset] ^= 1;
                fault.Marks[index] = new MatchMark(old.Tick,old.Applied,MatchRecording.Fingerprint(bad),bad);
                RejectRecording(() => RecordedMatch.Decode(fault.Encode(),physical), "incompatible later checkpoint at " + offset);
            }
            Scenario.ObserveOutcome("rotated-founding-paid-queue-pending-step",new {
                site.Heading, paid.Ticket, Held = held, Total = match.InputCount,
                BeforePending = before.StepPending, AfterTick = after.Tick, after.Paused,
                Physical = physical.PhysicalRevision, Profile = profile.Identity
            });
            Console.WriteLine($"PASS current match profile {physical.PhysicalRevision}, {profile.Identity}, " +
                $"rules {game.Config.Digest}, tick 1/{held}–{held+1}, ticket {paid.Ticket}, physical and format rejection");
        }

        internal static void MatchRulesProfiles()
        {
            const int definitions=4097;
            int hp=GridField("Worker.hp"), speed=GridField("Worker.speedMm");
            var health=RidgeConfig.Setting(hp);
            var pace=RidgeConfig.Setting(speed);
            int healthChoices=(health.Max-health.Min)/health.Step+1;
            Require(RidgeScope.Supported(hp) && RidgeScope.Supported(speed) &&
                healthChoices*((pace.Max-pace.Min)/pace.Step+1)>=definitions,
                "Worker settings do not cover the historical profile boundary.");

            (int Hp,int Speed) Values(int id) =>
                (health.Min+id%healthChoices*health.Step,pace.Min+id/healthChoices*pace.Step);

            RidgeConfig Profile(int id)
            {
                var (hits,motion)=Values(id);
                var fields=RidgeConfig.Standard.ToArray();
                fields[hp]=hits;
                fields[speed]=motion;
                Require(RidgeConfig.TryCreate(fields,out var profile),"Rejected valid worker rules.");
                return profile;
            }

            const int referenceBytes=sizeof(byte)+sizeof(int);
            int profileBytes=referenceBytes+RidgeConfig.Count*sizeof(int);
            byte[] Encode()
            {
                using var bytes=new MemoryStream();
                using var output=new BinaryWriter(bytes);
                var writer=new MatchStream(output);
                for(int id=0;id<definitions;id++)
                    writer.Rules(Profile(id));
                Require(bytes.Position==(long)definitions*profileBytes,"Wrong rules definition width or count.");
                writer.Rules(Profile(definitions-1));
                writer.Rules(Profile(0));
                writer.Rules(null);
                Require(bytes.Position==(long)definitions*profileBytes+2*referenceBytes+sizeof(byte),
                    "Equal rules were emitted as definitions or null consumed an ID.");
                writer.ResetRecord();
                writer.Rules(Profile(definitions-1));
                Require(bytes.Position==(long)(definitions+1)*profileBytes+2*referenceBytes+sizeof(byte),
                    "Previous record supplied a rules ID.");
                return bytes.ToArray();
            }

            var encoded=Encode();
            using(var bytes=new MemoryStream(encoded,false))
            using(var input=new BinaryReader(bytes))
            {
                var reader=new MatchStream(input);
                RidgeConfig? first=null,last=null;
                for(int id=0;id<definitions;id++)
                {
                    var profile=reader.Rules(null);
                    var (hits,motion)=Values(id);
                    Require(profile!=null && profile[hp]==hits && profile[speed]==motion,
                        "Worker rules changed at definition "+id);
                    if(id==0) first=profile;
                    last=profile;
                }
                Require(ReferenceEquals(last,reader.Rules(null)) && ReferenceEquals(first,reader.Rules(null)) &&
                    reader.Rules(null)==null,"Rules reference did not preserve its definition.");
                reader.ResetRecord();
                var reset=reader.Rules(null);
                Require(reset!=null && reset.Equals(last) && !ReferenceEquals(reset,last) && reader.Exhausted,
                    "Rules definition escaped its record.");
            }

            var damaged=encoded.AsSpan(0,profileBytes).ToArray();
            void Reject(byte[] data,string label)
            {
                using var input=new BinaryReader(new MemoryStream(data,false));
                RejectRecording(()=>new MatchStream(input).Rules(null),label);
            }
            foreach(int invalidId in new[]{-1,1,int.MaxValue})
            {
                BinaryPrimitives.WriteInt32LittleEndian(damaged.AsSpan(1),invalidId);
                Reject(damaged,"nonsequential rules ID "+invalidId);
            }
            Reject(encoded.AsSpan(0,profileBytes-1).ToArray(),"new rules exceeding remaining payload bytes");
            BinaryPrimitives.WriteInt32LittleEndian(damaged.AsSpan(1),0);
            BinaryPrimitives.WriteInt32LittleEndian(damaged.AsSpan(referenceBytes+hp*sizeof(int)),int.MaxValue);
            Reject(damaged,"invalid worker HP in a complete rules definition");

            var game=StorageGame();
            OpenStorageGame(game);
            var worker=Own(game,0,Hull.Worker);
            var (targetHp,targetSpeed)=Values(definitions-1);
            if(targetHp==game.Config[hp]) targetHp=health.Min;
            if(targetSpeed==game.Config[speed]) targetSpeed=pace.Min;
            ChangeActor(game,worker.Id,"Worker.hp",targetHp);
            ChangeActor(game,worker.Id,"Worker.speedMm",targetSpeed);
            var saved=game.SaveState();
            int revision=game.ConfigRevision;
            Require(!game.Apply(0,new Directive(Maneuver.TuneActor,worker.Id,RidgeScope.Pack(hp,health.Max),revision-1)) &&
                game.ConfigRevision==revision && game.SaveState().SequenceEqual(saved),
                "Refused personal edit mutated the checkpoint.");
            var restored=Duel.RestoreState(saved);
            var actor=Actor(restored,0,worker.Id);
            Require(restored.ConfigRevision==revision && restored.Config.Equals(game.Config) &&
                actor.Maximum==targetHp && actor.Speed==targetSpeed && restored.SaveState().SequenceEqual(saved),
                "Owner checkpoint lost its accepted personal rules.");
            Console.WriteLine("PASS 4,095/4,096/4,097 worker rules, value interning, record reset, malformed input and Solo restore");
        }

        // These controls have a valid digest. Only the format declaration is
        // wrong, so rejection cannot be attributed to a damaged envelope.
        private static void CheckRetiredArchives(byte[] current)
        {
            foreach(var (offset,limit) in new[]{(sizeof(int), RecordedMatch.FileVersion),
                (2*sizeof(int),Duel.SimulationVersion),(3*sizeof(int),Duel.StateFormat),
                (4*sizeof(int),RidgeConfig.Version),(5*sizeof(int),RidgeMap.Version)})
                for(int version=0;version<limit;++version)
                {
                    var file=current.ToArray();
                    BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(offset),version);
                    int end=file.Length-SHA256.HashSizeInBytes;
                    SHA256.HashData(file.AsSpan(0,end),file.AsSpan(end));
                    byte[] retained=file.ToArray();
                    RejectRecording(()=>RecordedMatch.Decode(file),$"retired archive header {offset}/{version}");
                    RejectRecording(()=>RecordedMatch.Read(file),$"retired development recording {offset}/{version}");
                    Require(file.SequenceEqual(retained),"Rejected recording changed");
                }
        }

        // Use the same staged harbor and production boarding operation as
        // ScaleSea. On this longer ferry the first berth lies beyond the old
        // maximum, so checking a restored passenger against Default would fail.
        private static void ProfileGangway()
        {
            var scale = RidgeScale.Resolve(new RidgeScaleEdit("FS-Ferry", depth:18000));
            var chart = RidgeMap.Generate(68231,false).WithScale(scale);
            var game = PortTrial(chart,0,4);
            var map = game.View(0).Layout;
            var beach = FleetLanding(map,0);
            int ship = game.StageEstuary(0,Hull.Ferry,beach.LandingBerth);
            int actor = Own(game,0,Hull.Lead).Id;
            game.StageReach(actor,beach.At(-5000));
            int speed=game.View(0).Units.Single(c=>c.Id==actor).Speed;
            using (Scenario.TimedGameplay(game,"profile-gangway-board"))
            {
                Order(game,0,Maneuver.Shelter,actor,ship);
                Until(game,350,()=>game.View(0).Residents.Any(r=>r.Id==actor && r.Ramp>0),"Long profile ramp");
            }
            Require(game.EmbarkedWorkTicks(actor)==0,"Ramp distance entered the crew work timer.");
            var bytes = game.SaveState();
            var copy = Duel.RestoreState(bytes,scale);
            var restored = copy.View(0);
            int ramp = restored.Residents.Single(r=>r.Id==actor).Ramp;
            Require(ramp > RidgeGangway.Length(restored.Own,0) && ramp == RidgeGangway.Length(restored.Own,0,scale) &&
                restored.HomeWorks.Scale == scale && bytes.SequenceEqual(copy.SaveState()), "Saved berth, ramp or campus changed");
            using(Scenario.TimedGameplay(game,"profile-gangway-live")) game.Step();
            using(Scenario.TimedGameplay(copy,"profile-gangway-restored")) copy.Step();
            int walked=ramp-copy.View(0).Residents.Single(r=>r.Id==actor).Ramp;
            Require(copy.EmbarkedWorkTicks(actor)==0 && walked>=speed/Duel.Rate &&
                walked<=(speed+Duel.Rate-1)/Duel.Rate && walked>0,
                "Restored crossing consumed the wrong distance or a job tick.");
            Require(copy.SaveState().SequenceEqual(game.SaveState()), "Profile boarding diverged");
            Scenario.ObserveOutcome("ProfileGangway",new {
                Ramp = ramp, Walked = walked, Speed = speed, Live = game.Tick, Restored = copy.Tick,
                Work = copy.EmbarkedWorkTicks(actor)
            });
        }

        private static string PhysicalFolder(DirectoryInfo folder) => folder.LinkTarget != null ?
            folder.ResolveLinkTarget(true)!.FullName : folder.Parent == null ? folder.FullName :
            Path.Combine(PhysicalFolder(folder.Parent),folder.Name);
    }
}
