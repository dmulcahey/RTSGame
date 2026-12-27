#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Catch fields accidentally written around the pooled page by a
        // BinaryWriter overload. Use real in-flight state with nonzero bearings.
        internal byte[] PlainCheckpoint()
        {
            using var buffer=new MemoryStream();
            using var writer=new BinaryWriter(buffer);
            Transfer(new MatchStream(writer),this,Scale);
            writer.Flush();
            return buffer.ToArray();
        }

        // Deliberately stage only the archive boundary. Use fitted launch
        // geometry, actual speed and captured rules. Two departed guns fired
        // in the same tick in reverse ID order. The other seat saw neither.
        internal void CheckArchiveFlights()
        {
            using var edit=new Scenario.Edit(this);
            if(audience==null || audienceSerial!=0 || shotSerial[0]!=0 || SeatCount!=2 ||
                !RidgeMountGeometry.TryPatrol(Scale,Side.Custodians,out var mount))
                throw new InvalidOperationException("Expected quiet paired Patrol launch.");
            int x=RidgeLayout.OriginX,y=layout.MainY,z=layout.Grade(x,y);
            int reach=Config.Range(Hull.Patrol);
            var aim=new RidgeFlightSweep.Segment(x,y,z,x+reach,y,z+mount.PivotUp+mount.PortUp);
            if(!mount.TryAim(aim,1,0,out var bore) ||
                !RidgeFlightPath.TryPlan(layout,x,y,reach,GuardSpeedMmPerSecond,bore,out var path) ||
                path.Steps<2 || Tick<=path.Steps)
                throw new InvalidOperationException("Missing multi-step launch control.");
            const long retired=(long)uint.MaxValue+1;
            retiredEffects[0]=retired;
            shotSerial[0]=audienceSerial=retired+2;
            int low=AllocateId(0),high=AllocateId(0);
            var first=new GuardRound {
                Tick=Tick-1, Source=high, Seat=0, Fringe=-1, StationX=x, StationY=y,
                FaceX=1, FaceY=0, AimX=aim.TX, AimY=aim.TY, AimZ=aim.TZ,
                Reach=reach, Path=path, Launch=Config.CaptureLaunch(Hull.Patrol,Config.Damage(Hull.Patrol),CombatRules),
                Links=new FlightLinks { All=retired+1,A=retired+1 }
            };
            var second=first;
            second.Source=low;
            second.Links.All=second.Links.A=retired+2;
            // A legal counter can round to zero. The direct shot itself
            // must still originate from a working Patrol weapon.
            second.Launch=Config.CaptureLaunch(Hull.Patrol,1,CombatRules);
            if(second.Launch.structure!=0) throw new InvalidOperationException("Missing zero structure counter.");
            flights=new FlightLedger { rounds=new[]{first,second,default},count=2 };

            // Independent grammar, including one unused storage slot which
            // must never appear on disk. The absent seat receives no link.
            byte[] Tail(GuardRound row,int speed,int count=2,bool replaceFirst=false,
                Duel? cohort=null)
            {
                using var bytes=new MemoryStream();
                using var writer=new BinaryWriter(bytes);
                writer.Write(count);
                void Row(GuardRound item)
                {
                    writer.Write(item.Tick); writer.Write(item.Source); writer.Write(item.Seat);
                    writer.Write(item.Fringe); writer.Write(item.StationX); writer.Write(item.StationY);
                    writer.Write(item.Reach); writer.Write(speed);
                    writer.Write(item.FaceX); writer.Write(item.FaceY);
                    writer.Write(item.AimX); writer.Write(item.AimY); writer.Write(item.AimZ);
                    writer.Write((byte)item.Launch.Attacker); writer.Write((byte)item.Launch.Rules);
                    writer.Write(item.Launch.Damage); writer.Write(item.Launch.special); writer.Write(item.Launch.structure);
                    writer.Write(item.Links.All); writer.Write(item.Links.A); writer.Write(item.Links.B);
                }
                if(cohort==null)
                {
                    Row(replaceFirst ? row : first);
                    Row(replaceFirst ? second : row);
                }
                else for(int i=0;i<count;i++)
                {
                    row.Source=cohort.AllocateId(0);
                    row.Links=default;
                    Row(row);
                }
                return bytes.ToArray();
            }
            var state=SaveState();
            var tail=Tail(second,GuardSpeedMmPerSecond);
            var restored=RestoreState(state,Scale);
            if(!state.AsSpan(state.Length-tail.Length).SequenceEqual(tail) ||
                restored.flights is not { count:2 } ledger || ledger.rounds.Length!=2 ||
                !ledger.rounds[0].Equals(first) || !ledger.rounds[1].Equals(second) ||
                !restored.SaveState().SequenceEqual(state))
                throw new InvalidOperationException("Flight prefix, order or captured terms changed on restore.");
            void Reject(GuardRound bad,string reason,int? speed=null,int count=2,bool replaceFirst=false)
            {
                var bytes=Tail(bad,speed??GuardSpeedMmPerSecond,count,replaceFirst);
                using var reader=new BinaryReader(new MemoryStream(bytes,false));
                try { restored.FlightState(new MatchStream(reader)); }
                catch(InvalidDataException) { return; }
                throw new InvalidOperationException("Accepted flight "+reason);
            }
            Reject(second,"over capacity",count:FlightLimit+1);
            Reject(second,"with a different speed",GuardProjectileSpeed.Max);
            var invalid=second; invalid.Tick=Tick+1; Reject(invalid,"from the future");
            invalid=first; invalid.Tick=Tick-path.Steps; Reject(invalid,"at expiry",replaceFirst:true);
            invalid=second; invalid.Tick=first.Tick-1; Reject(invalid,"out of launch order");
            invalid=second; invalid.Source=first.Source; Reject(invalid,"duplicate launch");
            invalid=second; invalid.Seat=SeatCount; Reject(invalid,"outside the roster");
            invalid=second; invalid.Fringe=RidgeFeature.Service(0); Reject(invalid,"with relay cover");
            invalid=second; invalid.Reach=RidgeConfig.MaximumGuardReach+1; Reject(invalid,"beyond catalogued reach");
            invalid=second; invalid.StationX=int.MaxValue; Reject(invalid,"outside the survey");
            foreach(int height in new[]{int.MinValue,int.MaxValue})
            {
                invalid=second; invalid.AimZ=height;
                Reject(invalid,"at impossible altitude "+height);
            }
            invalid=second; invalid.AimX=x+reach+1; Reject(invalid,"outside the gun envelope");
            invalid=second; invalid.AimX=x; Reject(invalid,"without a forward bore");
            invalid=second; invalid.FaceX=0; Reject(invalid,"without a bearing");
            // A checkpoint can name an aim, never the muzzle or the
            // endpoint. A westward aim must generate a westward muzzle,
            // and a target nearer than full range cannot truncate travel.
            void Refit(int sign)
            {
                var probe=RestoreState(state,Scale);
                var entry=second;
                entry.AimX=x+sign*(reach*2/3);
                using var reader=new BinaryReader(new MemoryStream(Tail(entry,GuardSpeedMmPerSecond),false));
                probe.FlightState(new MatchStream(reader));
                var ray=probe.flights!.rounds[1].Path.Ray;
                if((ray.X-x)*sign<=0 || ray.TX!=x+sign*reach || ray.TY!=y)
                    throw new InvalidOperationException("Detached muzzle or premature endpoint.");
            }
            Refit(1); Refit(-1);
            // The total ledger bound assumes a bounded launch cohort even
            // when all guns depart immediately. Exercise the actual stream.
            foreach(int count in new[]{RidgeCapacity.Walkers,RidgeCapacity.Walkers+1})
            {
                var probe=RestoreState(state,Scale);
                using var reader=new BinaryReader(new MemoryStream(
                    Tail(second,GuardSpeedMmPerSecond,count,cohort:probe),false));
                try { probe.FlightState(new MatchStream(reader)); }
                catch(InvalidDataException e) when(count>RidgeCapacity.Walkers &&
                    e.Message.Contains("Too many launches in one tick")) { continue; }
                if(count>RidgeCapacity.Walkers || probe.flights!.count!=count ||
                    probe.flights.rounds[count-1].Tick!=second.Tick)
                    throw new InvalidOperationException("Wrong Guard cohort boundary.");
            }
            invalid=second; invalid.Source=nextId[0]; Reject(invalid,"unissued source");
            invalid=second; invalid.Source=FoundingId(0); Reject(invalid,"headquarters firing patrol weapon");
            invalid=second; invalid.Launch=new RidgeLaunchContext(Hull.Patrol,0,CombatRules,0,0);
            Reject(invalid,"without direct damage");
            invalid=second; invalid.Launch=Config.CaptureLaunch(Hull.Patrol,1,RidgeCombatRules.District);
            Reject(invalid,"with another launch profile");
            invalid=second; invalid.Launch=new RidgeLaunchContext(Hull.Patrol,1,CombatRules,int.MaxValue,0);
            Reject(invalid,"with an impossible counter");
            invalid=second; invalid.Links.All=first.Links.All; Reject(invalid,"with duplicate Full link");
            invalid=first; invalid.Links.A=retired; Reject(invalid,"with a revoked link",replaceFirst:true);
            invalid=second; invalid.Links.B=1; Reject(invalid,"with a future seat link");
            if(!restored.SaveState().SequenceEqual(state)) throw new InvalidOperationException("Partial flight restore.");
        }

        // A deliberate late-match fence, then an ordinary service notice.
        // Do not generate billions of artificial events to reach the boundary.
        internal void StageArchiveFence(long value)
        {
            using var edit=new Scenario.Edit(this);
            if(audience==null || audienceSerial!=0 || shotSerial[0]!=0)
                throw new InvalidOperationException("Expected empty event streams.");
            retiredEffects[0]=shotSerial[0]=audienceSerial=value;
        }

        // Deliberate condition-only control. No projectile or service is implied.
        internal void StageArchivedBraces(int id,GuardBrace value)
        {
            using var edit=new Scenario.Edit(this);
            var actor=Find(id) ?? throw new InvalidOperationException("Missing condition control");
            var detail=actor.Detail;
            detail.DamagedBraces=value;
            actor.Detail=detail;
        }

        internal byte[] WriteArchiveEvents(params BattleEvent[] items)
        {
            var queue=new BattleHistory();
            foreach(var item in items) queue.Enqueue(item,items.Length);
            using var bytes=new MemoryStream();
            using var writer=new BinaryWriter(bytes);
            EventState(new MatchStream(writer),queue,items.Length);
            return bytes.ToArray();
        }

        internal BattleEvent ReadArchiveEvent(byte[] bytes)
        {
            var queue=new BattleHistory();
            using var reader=new BinaryReader(new MemoryStream(bytes,false));
            EventState(new MatchStream(reader),queue,1);
            if(queue.Count!=1 || reader.BaseStream.Position!=bytes.Length)
                throw new InvalidDataException("Wrong event width.");
            return queue.Peek();
        }
    }

    public static partial class DuelChecks
    {
        // Independent archive and packet oracle. Transit and Braced
        // recorded this launch fit before Grounded bound contact as well.
        private const int FittedAimRevision=2;
        private const string LaunchGeometry="73e907a47130865906b68a7c39a5ae8b9b0f384cd2bc7b09c7f7a3aadbc4ebc4";
        private static string RecordedGeometry(RidgeCombatRules rules) =>
            rules==RidgeCombatRules.Grounded ? RidgeScaleData.GroundedGeometry : LaunchGeometry;

        private static int GeometryOffset(ReadOnlySpan<byte> bytes,RidgeCombatRules rules)
        {
            int index=bytes.IndexOf(System.Text.Encoding.ASCII.GetBytes(RecordedGeometry(rules)));
            Require(index>=sizeof(int) && BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(index-sizeof(int)))==FittedAimRevision,
                $"Missing {rules} geometry or changed launch revision");
            return index;
        }

        private static void ReplaceGeometry(Span<byte> bytes,RidgeCombatRules from,RidgeCombatRules to) =>
            System.Text.Encoding.ASCII.GetBytes(RecordedGeometry(to)).AsSpan().CopyTo(bytes.Slice(GeometryOffset(bytes,from)));

        // Same seed, distinct public surveys. Reopen all after storing the
        // newer game to catch a reader rerolling terrain or sharing its cache.
        // Keep this small resume check with the save owner on survey changes.
        private static void SurveySaves(string folder,int seed,RidgeCombatRules combat)
        {
            var prior=RidgeMap.Generate(seed).WithFrontier(true,true).WithCoast().WithBights();
            var library=new MatchLibrary(folder);
            var games=new[]{prior,prior.WithRelief(),prior.WithCapes(),prior.WithHeadlands(),prior.WithGullies(),prior.WithOutcrops(),
                prior.WithForeland(),prior.WithTerraces(),prior.WithFolds(),prior.WithEstuary()}.Select(map=>
            {
                var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,solo:true,survey:map,combatRules:combat);
                using var record=game.Record(Duel.Rate,Duel.Rate,watch:true);
                Require(game.Apply(0,Ready) && game.Apply(1,Ready),"Survey save deployment");
                Advance(game,Duel.Rate);
                Order(game,0,Maneuver.Pause,1);
                Order(game,0,Maneuver.Step,0);
                var match=record.Capture();
                var entry=library.Store("Survey "+map.BoardVersion,match);
                return (game,map,match,entry);
            }).ToArray();
            Require(games.Select(row=>row.entry.Board).Distinct().Count()==games.Length,
                "Two surveys share one save identity");
            var reopened=new MatchLibrary(folder);
            foreach(var (game,map,match,entry) in games)
            {
                var loaded=reopened.Read(entry.Id);
                loaded.Verify();
                var cut=loaded.Open(loaded.EndTick,loaded.InputCount);
                var resumed=cut.Game;
                var bytes=loaded.Encode();
                Require(loaded.CombatRules==combat && cut.Game.CombatRules==combat &&
                    loaded.Fork(loaded.StartTick,0).CombatRules==combat &&
                    resumed.View(0).CombatRules==combat && resumed.View(1).CombatRules==combat &&
                    match.BufferedArchive(out _).SequenceEqual(bytes),
                    "Survey, compression or seek changed combat rules");
                // The simulation rule occupies the third Int32 in both
                // envelopes. Reject even a correctly digested mixed version.
                const int rulesOffset=2*sizeof(int);
                Require(BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(rulesOffset))==(int)combat,
                    "Envelope lost combat identity");
                foreach(int bad in new[]{0,257,combat==RidgeCombatRules.Original ? 2 : 1})
                {
                    byte[] mismatched=(byte[])bytes.Clone();
                    BinaryPrimitives.WriteInt32LittleEndian(mismatched.AsSpan(rulesOffset),bad);
                    int length=mismatched.Length-SHA256.HashSizeInBytes;
                    SHA256.HashData(mismatched.AsSpan(0,length)).CopyTo(mismatched,length);
                    RejectRecording(()=>RecordedMatch.Decode(mismatched),"mixed archive combat rules");
                }
                var state=game.SaveState();
                Require(Duel.RestoreState(state).CombatRules==combat,"Save lost immutable rules");
                BinaryPrimitives.WriteInt32LittleEndian(state.AsSpan(rulesOffset),257);
                RejectRecording(()=>Duel.RestoreState(state),"narrowed combat version");
                Require(entry.CanResume && entry.Board==map.Code && loaded.Seed==seed &&
                    loaded.Encode().SequenceEqual(match.Encode()) && cut.RestoredTick==game.Tick &&
                    resumed.View(0).Layout.SameSurvey(map.AtScale()) && resumed.StepPending,
                    "Saved survey, checkpoint or pending step changed");
                game.Step();
                resumed.Step();
                // Only the human seat connects over the solo lobby wire.
                Require(game.Tick==loaded.EndTick+1 && game.SaveState().SequenceEqual(resumed.SaveState()) &&
                    SeatPacket(resumed.View(0)).SequenceEqual(SeatPacket(game.View(0))) &&
                    ObservationBytes(resumed.View(1)).SequenceEqual(ObservationBytes(game.View(1))),
                    "Restored survey changed the next tick, player packet or bot observation");
            }
            Console.WriteLine($"PASS {combat} shared seed {seed}, isolated solo saves {string.Join(", ",games.Select(row=>row.map.Code))}");
        }

        // A quiet opening shares the preset, survey, seat and cursor.
        // Only simulation identity can distinguish the two issue sources.
        private static void CombatIssues(string folder)
        {
            var original=CaptureImpact(0,false);
            var district=ScenarioCommand.RecordCombat(original.Encode(),RidgeCombatRules.District);
            bool refused=false;
            try { ScenarioCommand.RecordCombat(district.Encode(),RidgeCombatRules.District); }
            catch(InvalidDataException) { refused=true; }
            Require(refused,"District replay recycled as its own Original baseline");
            var old=original.Window(0,0,0,0);
            var next=district.Window(0,0,0,0);
            var library=new MatchLibrary(Path.Combine(folder,"issues"));
            static string Serialize(MatchIssue issue) => JsonSerializer.Serialize(issue,
                new JsonSerializerOptions { IncludeFields=true, IgnoreReadOnlyProperties=true });
            static MatchIssue Note(RecordedMatch source) => new MatchIssue(
                source.Open(source.EndTick,source.InputCount).Observe(0),0,Array.Empty<int>(),0,IssueTest.None,source.InputCount);
            foreach(var (source,other) in new[]{(old,next),(next,old)})
            {
                string id=library.StageIssue(source);
                var wrong=Note(other);
                Require(wrong.eventSerial==0 && Note(source).eventSerial==0,"Expected quiet issue controls");
                RejectRecording(()=>library.FinishIssue(id,wrong,Serialize),"quiet issue from another simulation");
                Require(wrong.sourceSha256=="" && wrong.finalFingerprint=="","Assigned a mismatched archive");
                library.FinishIssue(id,Note(source),Serialize);
            }
            static string Full(RecordedMatch source) =>
                RidgeWatchWorkload.ObservationHash(source.Fork(source.EndTick).AudienceView());
            Require(Full(old)!=Full(next),"Full Watch lost quiet simulation identity");

            // Reuse the paid, unstaged pilot to check the actual private export.
            var note=Note(district);
            string key=library.StageIssue(district);
            library.FinishIssue(key,note,Serialize);
            using var json=JsonDocument.Parse(File.ReadAllText(Path.Combine(folder,MatchLibrary.IssueFolder,key,"issue.json")));
            var fields=json.RootElement;
            Require(fields.GetProperty("simulation").GetInt32()==(int)RidgeCombatRules.District &&
                fields.GetProperty("events").EnumerateArray().Any(e=>e.GetProperty("outcome").GetString()=="ZeroHull" &&
                    e.GetProperty("damage").GetInt32()==0 && e.GetProperty("repaired").GetInt32()==0),
                "Issue lost the zero-hull contact or rules");
            var replay=district.Fork(district.EndTick);
            using var recent=JsonDocument.Parse(ScenarioFiles.Json(ScenarioFiles.Recent(district,replay)));
            Require(recent.RootElement.GetProperty("simulation").GetInt32()==fields.GetProperty("simulation").GetInt32() &&
                recent.RootElement.GetProperty("seats")[0].GetProperty("events").EnumerateArray()
                    .Any(e=>e.GetProperty("Outcome").GetString()=="ZeroHull"),"Failure diagnostics lost combat identity");
            var full=replay.AudienceView();
            var rows=full.Events.ToArray();
            int index=Array.FindIndex(rows,e=>e.Outcome==RidgeImpactOutcome.ZeroHull);
            Require(index>=0,"Missing zero-hull control");
            rows[index].Outcome=RidgeImpactOutcome.None;
            Require(RidgeWatchWorkload.ObservationHash(full)!=RidgeWatchWorkload.ObservationHash(full.WithEvents(rows)),
                "Full Watch ignored an outcome-only corruption");
            Console.WriteLine("PASS quiet cross-rules issue refusal, paid impact export and Full Watch identity");
        }

        // Compare one event against its independent byte contract. A matching
        // writer/reader mistake must still fail before historical replay.
        private static void ArchiveEventGrammar(Duel game)
        {
            bool transit=game.CombatRules.Travels();
            var item=new BattleEvent {
                Tick=game.Tick, Serial=transit ? (long)uint.MaxValue+2 : int.MaxValue,
                Source=-1, Target=1, X=600, Y=-700, TX=600, TY=-700, Damage=1,
                Outcome=game.CombatRules==RidgeCombatRules.Original ? RidgeImpactOutcome.None : RidgeImpactOutcome.Hull
            };
            if(transit)
            {
                item.Phase=RidgeEventPhase.Impact;
                item.LaunchSerial=item.Serial-1;
                item.Z=item.TZ=800;
            }
            using var bytes=new MemoryStream();
            using var w=new BinaryWriter(bytes);
            w.Write(1);
            if(transit) w.Write(item.Serial);
            else w.Write(checked((int)item.Serial));
            w.Write(item.Tick); w.Write(item.Source); w.Write(item.Target);
            w.Write(item.X); w.Write(item.Y); w.Write(item.TX); w.Write(item.TY);
            w.Write(item.Damage); w.Write(item.Repaired); w.Write(item.Lethal);
            if(game.CombatRules!=RidgeCombatRules.Original) w.Write((byte)item.Outcome);
            if(transit)
            {
                w.Write((byte)item.Phase); w.Write(item.LaunchSerial); w.Write(item.Z); w.Write(item.TZ);
            }
            var expected=bytes.ToArray();
            Require(game.WriteArchiveEvents(item).SequenceEqual(expected) && game.ReadArchiveEvent(expected).Equals(item),
                "Wrong saved event grammar for "+game.CombatRules);
            if(!transit)
            {
                item.Serial++;
                RejectRecording(()=>game.WriteArchiveEvents(item),"narrowed historical event cursor");
                return;
            }
            var invalid=expected.AsSpan(expected.Length-2*sizeof(int)-sizeof(long));
            BinaryPrimitives.WriteInt64LittleEndian(invalid,item.Serial+1);
            RejectRecording(()=>game.ReadArchiveEvent(expected),"future launch reference");
            BinaryPrimitives.WriteInt64LittleEndian(invalid,-1);
            RejectRecording(()=>game.ReadArchiveEvent(expected),"negative launch reference");
        }

        private static void WideArchiveFence(Duel game)
        {
            const long retired=(long)uint.MaxValue+1;
            using var record=game.Record(1,1,watch:true);
            Require(game.Apply(0,Ready) && game.Apply(1,Ready),"Wide cursor deployment");
            game.Step();
            game.StageArchiveFence(retired);
            game.ServiceNotice(0);
            var tape=record.Capture();
            var clip=RecordedMatch.Read(tape.Window(game.Tick,game.Tick).Encode());
            clip.Verify();
            var restored=clip.Fork(clip.EndTick);
            var service=restored.EventsSince(0,retired);
            Require(clip.Staged && clip.Timeline.Knowledge.WindowBytes>0 &&
                restored.SaveState().SequenceEqual(game.SaveState()) && service.Through==retired+1 &&
                service.Revoked==retired && service.Events.Single().Serial==retired+1 &&
                restored.AudienceView().EventSerial==retired+1 && restored.View(1).EventSerial==0,
                "Wide cursor changed through checkpoint, clip or private observation");
        }

        // Replay the paid coastal opening's placement and hold orders on
        // its v15 survey. Branch before the dock order with two explicit
        // attacks. Use the minimum legal speed to observe a full travel cut.
        internal static RecordedMatch LegalGuardTransit(Action<Duel>? observe=null,RidgeCombatRules rules=RidgeCombatRules.Transit)
        {
            const int seed=ScenarioRules.DefaultSeed,west=17,east=16;
            var map=RidgeMap.Generate(seed).WithFrontier(true,true).WithCoast().WithCapes();
            var config=CapacityRules(("startAlloy",310),("weatherTicks",40*Duel.Rate));
            var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,config,survey:map,
                combatRules:rules,guardProjectileSpeed:Duel.GuardProjectileSpeed.Min);
            using var history=Scenario.Record(game,1,1,watch:true,seed:seed);
            PlaceBridgeCrew(game,0,5,-218950,-428000);
            PlaceBridgeCrew(game,1,east,-235150,-436900);
            PlaceBridgeCrew(game,0,15,-8600,-11000);
            PlaceBridgeCrew(game,0,west,-242550,-436900);
            Scenario.Order(game,0,Ready);
            Scenario.Order(game,1,Ready);
            Order(game,1,Maneuver.Stance,east,(int)FirePolicy.Hold);
            Order(game,0,Maneuver.Stance,west,(int)FirePolicy.Hold);
            Order(game,0,Maneuver.Attack,west,east);
            Order(game,1,Maneuver.Attack,east,west);
            // One launch, a level shot's full range and two quiet ticks.
            int speed=game.GuardSpeedMmPerSecond;
            int ticks=1+(game.Config.Range(Hull.Patrol)*Duel.Rate+speed-1)/speed+2;
            for(int i=0;i<ticks;i++)
            {
                game.Step();
                observe?.Invoke(game);
            }
            var tape=history.Capture();
            Require(!tape.Staged && tape.InputCount==10 && tape.EndTick==ticks &&
                tape.Inputs.All(i=>i.Origin==InputOrigin.Player && i.Accepted) &&
                game.BoardVersion==RidgeMap.CapeVersion && game.BoardCode=="C2376D5A" && game.Config.Digest=="1109314F",
                $"Unexpected coastal opening {game.BoardCode}/{game.Config.Digest}, {tape.InputCount} inputs, tick {game.Tick}");
            return tape;
        }

        // A clip made after a segment must carry both shots. Starting the
        // clip here prevents a reader silently recreating missing
        // rounds by replaying the commands or loading a later checkpoint.
        private static void LiveFlightArchive(string folder,RidgeCombatRules rules)
        {
            var live=new List<(byte[] state,string full,byte[] west,byte[] east)>();
            int cut=-1;
            var tape=LegalGuardTransit(game=>{
                var full=game.AudienceView();
                if(cut<0 && full.Events.Count(e=>e.Tick==game.Tick && e.Phase==RidgeEventPhase.Segment)==2 &&
                    !full.Events.Any(e=>e.Phase is RidgeEventPhase.Impact or RidgeEventPhase.Expire))
                    cut=game.Tick;
                if(cut>=0)
                {
                    var state=game.SaveState();
                    Require(state.SequenceEqual(game.PlainCheckpoint()),"Buffered and direct checkpoint fields differ");
                    live.Add((state,RidgeWatchWorkload.ObservationHash(full),
                        ObservationBytes(game.View(0)),ObservationBytes(game.View(1))));
                }
            },rules);
            Require(tape.CombatRules==rules && cut>0 && cut<tape.EndTick,"Missing simultaneous in-flight cut");
            // The last live round ends with Full and each seat's launch link.
            // A newer segment is within the cursor and still strictly ordered,
            // but it cannot stand in for that launch.
            var intact=live[0].state;
            var inFlight=Duel.RestoreState(intact);
            foreach(var label in new[]{RidgeCombatRules.Transit,RidgeCombatRules.Braced,RidgeCombatRules.Grounded})
            {
                if(label==rules) continue;
                var relabelled=(byte[])intact.Clone();
                ReplaceGeometry(relabelled,rules,label); // Reach the flight ledger with a valid header.
                BinaryPrimitives.WriteInt32LittleEndian(relabelled.AsSpan(2*sizeof(int)),(int)label);
                RejectRecording(()=>Duel.RestoreState(relabelled),$"{rules} flight relabelled as {label}");
            }
            Require(inFlight.Tick==cut && inFlight.SaveState().SequenceEqual(intact),"Valid launch links failed restore");
            for(int pov=RidgeWatch.All;pov<inFlight.SeatCount;pov++)
            {
                var lens=pov==RidgeWatch.All ? inFlight.AudienceView() : inFlight.View(pov);
                var launch=lens.Events.Last(e=>e.Phase==RidgeEventPhase.Launch);
                var segment=lens.Events.First(e=>e.Phase==RidgeEventPhase.Segment && e.LaunchSerial==launch.Serial);
                int offset=intact.Length-(inFlight.SeatCount-pov)*sizeof(long);
                Require(BinaryPrimitives.ReadInt64LittleEndian(intact.AsSpan(offset))==launch.Serial &&
                    launch.Serial<segment.Serial && segment.Serial<=lens.EventSerial,"Wrong retained launch control");
                var altered=(byte[])intact.Clone();
                BinaryPrimitives.WriteInt64LittleEndian(altered.AsSpan(offset),segment.Serial);
                RejectRecording(()=>Duel.RestoreState(altered),$"Guard link to retained segment for POV {pov}");
            }
            var decoded=RecordedMatch.Decode(tape.Encode());
            decoded.Verify();
            var loaded=RecordedMatch.Decode(decoded.Window(cut,tape.EndTick).Encode());
            var library=new MatchLibrary(folder);
            RejectRecording(()=>library.Store("Unfinished",loaded),"unfinished multiplayer save");
            var reader=loaded.Open(cut);
            Require(loaded.InputCount==0 && !loaded.Staged && loaded.Timeline.Knowledge.WindowBytes>0 &&
                reader.RestoredTick==cut && reader.LoadedMark==0,"Missing mid-flight clip or its knowledge");
            var seek=decoded.Open(cut);
            Require(seek.RestoredTick==cut,"Missed mid-flight checkpoint");

            // Only a solo practice branch may enter the library here.
            // Compare its restored continuation to its own unbroken game.
            var practice=decoded.Practice(cut);
            using var history=practice.Record(watch:true);
            var saved=library.Store("Guard practice",history.Capture());
            var resumed=new MatchLibrary(folder).Read(saved.Id).Fork(cut);
            Require(saved.CanResume && resumed.Solo && !reader.VerifiedGame.Solo,"Wrong Guard save authority");
            for(int tick=cut;tick<=tape.EndTick;tick++)
            {
                if(tick>cut) { practice.Step(); resumed.Step(); }
                reader.Advance(tick,0);
                seek.Advance(tick,decoded.InputCount);
                Require(practice.Tick==tick && resumed.SaveState().SequenceEqual(practice.SaveState()) &&
                    resumed.AudienceView().Events.SequenceEqual(reader.VerifiedGame.AudienceView().Events),
                    $"Guard practice restore changed state or flight events at {tick}");
                var expected=live[tick-cut];
                foreach(var cursor in new[]{reader,seek})
                {
                    var game=cursor.VerifiedGame;
                    Require(expected.state.SequenceEqual(game.SaveState()) &&
                        expected.full==RidgeWatchWorkload.ObservationHash(game.AudienceView()) &&
                        expected.west.SequenceEqual(ObservationBytes(game.View(0))) &&
                        expected.east.SequenceEqual(ObservationBytes(game.View(1))),
                        $"Guard {(cursor==reader ? "clip" : "seek")} changed state or audience at {tick}");
                }
            }
            var events=reader.VerifiedGame.AudienceView().Events;
            var starts=events.Where(e=>e.Phase==RidgeEventPhase.Launch).ToArray();
            foreach(var start in starts)
            {
                // The private bearing matches the next actual displacement.
                // Only a visible launch carries it, never a future target.
                var span=events.First(e=>e.Phase==RidgeEventPhase.Segment && e.LaunchSerial==start.Serial);
                double dx=span.TX-span.X,dy=span.TY-span.Y,dz=span.TZ-span.Z;
                double norm=Math.Sqrt(dx*dx+dy*dy+dz*dz);
                double part=norm/short.MaxValue;
                double ex=dx-part*start.BoreX,ey=dy-part*start.BoreY,ez=dz-part*start.BoreZ;
                double length=Math.Sqrt((double)start.BoreX*start.BoreX+
                    (double)start.BoreY*start.BoreY+(double)start.BoreZ*start.BoreZ);
                // The fitted muzzle and two successively rounded endpoints
                // can each differ by a millimetre on each axis.
                Require(Math.Abs(length-short.MaxValue)<=Math.Sqrt(3)/2 && norm>0 &&
                    Math.Sqrt(ex*ex+ey*ey+ez*ez)<=Math.Sqrt(3)*(3+part/2) &&
                    start.X==start.TX && start.Y==start.TY && start.Z==start.TZ && start.Target==-1,
                    "Launch bearing did not match its flight.");
                var bad=start;
                bad.BoreX=bad.BoreY=bad.BoreZ=0;
                Require(!bad.ValidPayload(rules),"Zero launch bearing");
                bad.BoreY=short.MinValue;
                Require(!bad.ValidPayload(rules),"Unrepresentable launch bearing");
                bad.BoreX=bad.BoreY=short.MaxValue;
                Require(!bad.ValidPayload(rules),"Oversized launch bearing");
                bad=span;
                bad.BoreX=1;
                Require(!bad.ValidPayload(rules),"Nonlaunch exposed a bearing");
            }
            var ends=events.Where(e=>e.Phase is RidgeEventPhase.Impact or RidgeEventPhase.Expire).ToArray();
            Require(starts.Length==2 && starts.Select(e=>e.Source).Distinct().Count()==2 &&
                ends.Length==2 && starts.All(s=>s.Tick<cut && ends.Count(e=>e.Tick>cut &&
                    e.LaunchSerial==s.Serial && e.Phase==RidgeEventPhase.Impact)==1),
                $"Expected two linked impacts after {cut}, saw {starts.Length} launches, {ends.Length} terminals");
            // Both rounds have finished. The active flight table can no
            // longer catch a history that points an impact at a segment or
            // pays the same launch twice. Change just that archived link.
            byte[] completed=live[ends[1].Tick-cut].state;
            var settled=Duel.RestoreState(completed);
            var retained=settled.AudienceView().Events.ToArray();
            byte[] block=settled.WriteArchiveEvents(retained);
            int startOfBlock=completed.AsSpan().IndexOf(block);
            Require(startOfBlock>=0 && settled.SaveState().SequenceEqual(completed),
                "missing intact completed Guard history");
            void Mislink(BattleEvent terminal,long replacement,string reason)
            {
                var row=settled.WriteArchiveEvents(terminal).AsSpan(sizeof(int));
                int position=block.AsSpan().IndexOf(row);
                int index=Array.FindIndex(retained,e=>e.Serial==terminal.Serial);
                Require(position>=0 && index>=0 && terminal.LaunchSerial!=replacement,
                    "missing completed Guard terminal");
                var bad=(BattleEvent[])retained.Clone();
                bad[index].LaunchSerial=replacement;
                Require(bad[index].ValidPayload(rules),"invalid terminal control row");
                RejectRecording(()=>settled.WriteArchiveEvents(bad),reason+" written");
                int link=startOfBlock+position+row.Length-2*sizeof(int)-sizeof(long);
                var changed=(byte[])completed.Clone();
                Require(BinaryPrimitives.ReadInt64LittleEndian(changed.AsSpan(link))==terminal.LaunchSerial,
                    "wrong archived impact offset");
                BinaryPrimitives.WriteInt64LittleEndian(changed.AsSpan(link),replacement);
                RejectRecording(()=>Duel.RestoreState(changed),reason+" restored");
            }
            var preceding=retained.Last(e=>e.Serial<ends[0].Serial && e.Phase==RidgeEventPhase.Segment);
            Mislink(ends[0],preceding.Serial,"completed impact linked to retained segment");
            Mislink(ends[1],ends[0].LaunchSerial,"second completed impact for one launch");
            Console.WriteLine($"PASS legal {rules} Guard solo save at {cut}, clip, seek and both seats through {tape.EndTick}, impacts {ends[0].Tick}/{ends[1].Tick}");
        }

        // This tests persistence and audience scope, independently of the
        // physical exposure and repair checks. Start at a played deployment.
        // Stage one field only so a missing condition cannot hide behind
        // a different posture, health, clock or event cursor.
        private static void BracedArchive(RecordedMatch candidate,RecordedMatch other,RecordedMatch transit,MatchLibrary library)
        {
            var profile=candidate.CombatRules;
            var saved=library.Store(profile.ToString(),candidate);
            var loaded=new MatchLibrary(library.Folder).Read(saved.Id);
            loaded.Verify();
            var game=loaded.Fork(loaded.EndTick);
            Require(!loaded.Staged && saved.CanResume && saved.CombatRules==profile && game.CombatRules==profile &&
                loaded.Encode().SequenceEqual(candidate.Encode()) && game.GuardSpeedMmPerSecond==transit.GuardSpeedMmPerSecond &&
                game.View(0).CombatRules==profile && game.View(1).CombatRules==profile,$"Lost {profile} save profile");
            var full=game.AudienceView();
            var note=new MatchIssue(game.View(0),0,Array.Empty<int>(),0,IssueTest.None,loaded.InputCount);
            const int simulation=2*sizeof(int);
            var untouched=game.SaveState();
            string quiet=RidgeWatchWorkload.ObservationHash(full);
            // The earlier Grounded trial used the same ID, aim and speed
            // with only the launch fit. Refuse it and the inverse mismatch
            // even when the archive checksums are valid.
            string geometry=RecordedGeometry(profile);
            var stale=(byte[])untouched.Clone();
            ReplaceGeometry(stale,profile,other.CombatRules);
            RejectRecording(()=>Duel.RestoreState(stale),$"{profile} with foreign contact geometry");
            int last=Array.FindLastIndex(candidate.Marks,m=>m.State!=null && m.Tick>0);
            Require(last>0,$"Missing later {profile} checkpoint");
            var mark=candidate.Marks[last];
            var bytes=mark.State!.ToArray();
            ReplaceGeometry(bytes,profile,other.CombatRules);
            candidate.Marks[last]=new MatchMark(mark.Tick,mark.Applied,MatchRecording.Fingerprint(bytes),bytes);
            try
            {
                RejectRecording(()=>RecordedMatch.Decode(candidate.Encode()),$"{profile} with stale geometry in a later mark");
                RejectRecording(()=>library.Store("Stale",candidate),$"{profile} save with stale geometry");
            }
            finally { candidate.Marks[last]=mark; }

            // A summary can be read without decoding the game. Substitute
            // the other fit in just the private test file's header.
            string file=Directory.GetFiles(library.Folder,saved.Id+".*").Single();
            var initial=File.ReadAllBytes(file);
            var changed=(byte[])initial.Clone();
            int size=BinaryPrimitives.ReadInt32LittleEndian(changed);
            ReplaceGeometry(changed.AsSpan(sizeof(int),size),profile,other.CombatRules);
            SHA256.HashData(changed.AsSpan(sizeof(int),size),changed.AsSpan(sizeof(int)+size));
            try
            {
                File.WriteAllBytes(file,changed);
                Require(library.List().Single(e=>e.Id==saved.Id).Error.Length>0,"Listed a stale contact profile as playable");
                RejectRecording(()=>library.Read(saved.Id),$"{profile} with stale summary geometry");
            }
            finally { File.WriteAllBytes(file,initial); }

            // Same legal opening and speed. Only the simulation word and
            // its fixed-width geometry binding may differ before contact.
            foreach(var witness in new[]{transit,other})
            {
                var alternate=witness.Fork(witness.EndTick);
                var expected=alternate.SaveState();
                Require(BinaryPrimitives.ReadInt32LittleEndian(expected.AsSpan(simulation))==(int)witness.CombatRules &&
                    quiet!=RidgeWatchWorkload.ObservationHash(alternate.AudienceView()),"Quiet flight identity lost");
                ReplaceGeometry(expected,witness.CombatRules,profile);
                BinaryPrimitives.WriteInt32LittleEndian(expected.AsSpan(simulation),(int)profile);
                Require(untouched.SequenceEqual(expected),$"Quiet {profile} checkpoint changed layout");
                RejectRecording(()=>note.Bind(witness,"wrong"),$"{profile} issue on {witness.CombatRules} history");

                // Substitute a correctly digested foreign mark. A seek may
                // skip it, so the archive and save both check the profile.
                var foreign=witness.Marks.Last(m=>m.State!=null && m.Tick>0);
                int index=Array.FindLastIndex(candidate.Marks,m=>m.State!=null && m.Tick==foreign.Tick && m.Applied==foreign.Applied);
                Require(index>0,$"Missing {profile} checkpoint");
                var original=candidate.Marks[index];
                candidate.Marks[index]=foreign;
                try
                {
                    RejectRecording(()=>RecordedMatch.Decode(candidate.Encode()),$"{profile} recording with {witness.CombatRules} mark");
                    RejectRecording(()=>library.Store("Mixed",candidate),$"{profile} save with {witness.CombatRules} mark");
                }
                finally { candidate.Marks[index]=original; }
            }
            Require(note.simulation==(int)profile && note.aimRevision==RidgeMountGeometry.AimRevision &&
                note.patrolGeometry==geometry && note.guardSpeedMmPerSecond==game.GuardSpeedMmPerSecond,
                "Issue lost flight identity");
            note.patrolGeometry=RecordedGeometry(other.CombatRules);
            RejectRecording(()=>note.Bind(loaded,"stale"),$"{profile} issue with foreign geometry");
            note.patrolGeometry=geometry;
            note.Bind(loaded,"right");
            foreach(var report in new[]{ScenarioFiles.Summary(loaded),ScenarioFiles.Recent(loaded,game)})
            {
                using var details=JsonDocument.Parse(ScenarioFiles.Json(report));
                Require(details.RootElement.GetProperty("patrolGeometry").GetString()==geometry &&
                    details.RootElement.GetProperty("simulation").GetInt32()==(int)profile,"Inspector changed contact profile");
            }
            ArchiveEventGrammar(game);

            var east=game.View(1);
            var patient=game.View(0).Units.First(c=>c.Seat==0 && c.Kind==Hull.Patrol && east.ReportedContact(c.Id)==null);
            int id=patient.Id;
            var hidden=ObservationBytes(east);
            using var record=Scenario.Record(game,1,1,watch:true);
            game.StageArchivedBraces(id,GuardBrace.Both);
            var damaged=game.SaveState();
            int flag=Enumerable.Range(0,untouched.Length).Single(i=>untouched[i]!=damaged[i]);
            Require(damaged.Length==untouched.Length && untouched[flag]==0 && damaged[flag]==3 &&
                hidden.SequenceEqual(ObservationBytes(game.View(1))) &&
                quiet!=RidgeWatchWorkload.ObservationHash(game.AudienceView()),
                "One hidden condition changed other state, leaked or escaped the Full digest");
            var opened=Duel.RestoreState(damaged);
            Require(opened.SaveState().SequenceEqual(damaged) &&
                opened.View(0).ReportedContact(id)!.Detail.DamagedBraces==GuardBrace.Both,"Packed Patrol lost both brace flags");
            var bad=(byte[])damaged.Clone();
            bad[flag]=4;
            RejectRecording(()=>Duel.RestoreState(bad),"unassigned actor condition bit");
            bad=(byte[])damaged.Clone();
            ReplaceGeometry(bad,profile,RidgeCombatRules.Transit);
            foreach(int invalid in new[]{(int)RidgeCombatRules.Transit,6,256+(int)profile})
            {
                BinaryPrimitives.WriteInt32LittleEndian(bad.AsSpan(simulation),invalid);
                RejectRecording(()=>Duel.RestoreState(bad),$"brace on legacy or unknown profile {invalid}");
            }
            var legacy=transit.Fork(transit.EndTick);
            legacy.StageArchivedBraces(id,GuardBrace.Port);
            RejectRecording(()=>legacy.SaveState(),"saving Transit brace");
            var wrong=Duel.RestoreState(untouched);
            wrong.StageArchivedBraces(game.View(0).Units.First(u=>u.Seat==0 && u.Kind==Hull.Worker).Id,GuardBrace.Port);
            RejectRecording(()=>wrong.SaveState(),"saving worker brace");

            int damagedAt=record.InputCount;
            game.StageArchivedBraces(id,GuardBrace.None);
            var staged=RecordedMatch.Read(record.Capture().Encode());
            staged.Verify();
            Require(staged.Staged && staged.InputCount==damagedAt+1,"Missing condition-only staged control");
            var cursor=staged.Open(game.Tick,staged.InputCount);
            void Check(int at,GuardBrace value)
            {
                cursor.Seek(game.Tick,at);
                Require(cursor.Observe(0).ReportedContact(id)!.Detail.DamagedBraces==value &&
                    cursor.Observe(RidgeWatch.All).ReportedContact(id)!.Detail.DamagedBraces==value &&
                    cursor.Observe(1).ReportedContact(id)==null,"Same-tick seek crossed a brace or seat boundary");
            }
            Check(staged.InputCount,GuardBrace.None);
            Check(damagedAt,GuardBrace.Both);
            Check(0,GuardBrace.None);
            Check(damagedAt,GuardBrace.Both);
            Check(staged.InputCount,GuardBrace.None);
            var fixture=staged.Inputs.First(i=>i.Origin==InputOrigin.Fixture).Data!;
            ReplaceGeometry(fixture,profile,other.CombatRules);
            BinaryPrimitives.WriteInt32LittleEndian(fixture.AsSpan(simulation),(int)other.CombatRules);
            RejectRecording(()=>RecordedMatch.Read(staged.Encode()),"same-width fixture changed contact rules");
            Console.WriteLine($"PASS {profile} save, mixed profile refusal, staged same-tick condition, Full and hidden seat");
        }

        // Transit v1 aimed at Dock clearance. Its otherwise valid packets,
        // checkpoints and issue notes must never adopt the fitted surfaces.
        private const int ClearanceAimRevision=1;

        // Quiet legal orders expose metadata drift even before any Patrol
        // shoots. Keep this with the archive reader when launch fields change.
        private static void TransitArchive(string folder)
        {
            const RidgeCombatRules transit=RidgeCombatRules.Transit;
            var speed=Duel.GuardProjectileSpeed;
            var prior=RidgeMap.Generate(ScenarioRules.DefaultSeed).WithFrontier(true,true).WithCoast().WithBights();
            var relief=prior.WithRelief();
            Duel Start(RidgeMap map,RidgeCombatRules rules,int? value=null) =>
                new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,solo:true,survey:map,
                    combatRules:rules,guardProjectileSpeed:value);
            static void Refuse(Func<Duel> start)
            {
                try { start(); }
                catch(ArgumentException e) when(e.ParamName is "combatRules" or "guardProjectileSpeed") { return; }
                throw new Exception("Admitted invalid Transit setup");
            }
            Refuse(()=>Start(prior,transit));
            // A positive fitted port can still lack a usable arc. The
            // catalogue owns the exact geometric boundaries and proof.
            var collapsed=RidgeScale.Default.With(new RidgeScaleEdit("FS-Patrol",height:3));
            Refuse(()=>Start(relief.WithScale(collapsed),transit));
            Refuse(()=>Start(relief,RidgeCombatRules.Original,speed.Initial));
            Refuse(()=>Start(relief,RidgeCombatRules.District,speed.Initial));
            foreach(int bad in new[]{speed.Min-speed.Step,speed.Min+1,speed.Max+speed.Step})
                Refuse(()=>Start(relief,transit,bad));
            using var json=JsonDocument.Parse(ScenarioRules.Describe(RidgeConfig.Standard,speed.Key,null));
            foreach(var inactive in new[]{RidgeCombatRules.Original,RidgeCombatRules.District,(RidgeCombatRules)byte.MaxValue})
            {
                try { _=RidgeMountGeometry.Identity(inactive); }
                catch(ArgumentOutOfRangeException) { continue; }
                throw new InvalidOperationException($"Assigned a flight fit to {inactive}");
            }
            var profiles=json.RootElement.GetProperty("profiles").EnumerateArray().ToArray();
            var fit=RecordedGeometry(RidgeCombatRules.Grounded);
            Require(fit!=LaunchGeometry && fit.Length==LaunchGeometry.Length &&
                fit.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f'),"Missing distinct Grounded contact identity");
            Require(profiles.Select(row=>row.GetProperty("simulation").GetInt32()).SequenceEqual(new[]{
                (int)RidgeCombatRules.Transit,(int)RidgeCombatRules.Braced,(int)RidgeCombatRules.Grounded}),
                "Launch rules must list only Transit, Braced and Grounded");
            foreach(var row in profiles)
            {
                var rules=(RidgeCombatRules)row.GetProperty("simulation").GetInt32();
                Require(row.GetProperty("name").GetString()==rules.ToString() &&
                    row.GetProperty("patrolGeometry").GetString()==RecordedGeometry(rules),$"Wrong {rules} fit in rules");
            }
            var field=json.RootElement.GetProperty("fields")[0];
            Require(field.GetProperty("initial").GetInt32()==speed.Initial &&
                !field.GetProperty("live").GetBoolean() && field.GetProperty("unit").GetString()?.Trim()=="mm/s" &&
                json.RootElement.GetProperty("aimRevision").GetInt32()==RidgeMountGeometry.AimRevision,
                "Launch rules lost launch scope or geometry");

            RecordedMatch Original(RidgeMap map)
            {
                var game=Start(map,RidgeCombatRules.Original);
                using var record=game.Record(1,1,watch:true);
                Require(game.Apply(0,Ready) && game.Apply(1,Ready),"Transit control deployment");
                game.Step();
                return record.Capture();
            }
            RejectRecording(()=>ScenarioCommand.RecordCombat(Original(prior).Encode(),transit),"non-relief Transit baseline");
            var source=Original(relief);
            var baseline=source.Encode();
            var usual=ScenarioCommand.RecordCombat(baseline,transit);
            var fast=ScenarioCommand.RecordCombat(baseline,transit,speed.Max);
            ArchiveEventGrammar(source.Fork(source.EndTick));
            ArchiveEventGrammar(Start(relief,RidgeCombatRules.District));
            ArchiveEventGrammar(fast.Fork(fast.EndTick));
            WideArchiveFence(Start(relief,transit));
            var flying=Start(relief.WithCapes(),transit,speed.Min);
            using(var ledger=flying.Record(watch:true))
            {
                Require(flying.Apply(0,Ready) && flying.Apply(1,Ready),"Flight archive deployment");
                Advance(flying,Duel.Rate);
                flying.CheckArchiveFlights();
                var flightClip=RecordedMatch.Read(ledger.Capture().Encode());
                flightClip.Verify();
                Require(flightClip.Staged && flightClip.Fork(flightClip.EndTick).SaveState().SequenceEqual(flying.SaveState()),
                    "Replaying a staged ledger changed a flight");
            }
            Require(source.GuardSpeedMmPerSecond==0 && usual.GuardSpeedMmPerSecond==speed.Initial &&
                fast.GuardSpeedMmPerSecond==speed.Max,"Record selected the wrong Transit speed");
            RejectRecording(()=>ScenarioCommand.RecordCombat(fast.Encode(),transit),"Transit as its own baseline");
            var library=new MatchLibrary(Path.Combine(folder,"transit"));
            var saved=library.Store("Transit",fast);
            var entry=library.List().Single();
            var match=library.Read(saved.Id);
            match.Verify();
            var end=match.Fork(match.EndTick);
            Require(entry.CombatRules==transit && entry.GuardSpeedMmPerSecond==speed.Max &&
                match.Fork(0,0).GuardSpeedMmPerSecond==speed.Max && end.GuardSpeedMmPerSecond==speed.Max &&
                end.View(0).GuardSpeedMmPerSecond==speed.Max && end.View(1).GuardSpeedMmPerSecond==speed.Max &&
                end.AudienceView().GuardSpeedMmPerSecond==speed.Max &&
                match.Encode().SequenceEqual(fast.Encode()),"Resume or seek changed the launch profile");
            var braced=ScenarioCommand.RecordCombat(baseline,RidgeCombatRules.Braced,speed.Max);
            var grounded=ScenarioCommand.RecordCombat(baseline,RidgeCombatRules.Grounded,speed.Max);
            Require(braced.CombatRules==RidgeCombatRules.Braced && grounded.CombatRules==RidgeCombatRules.Grounded,
                "Re-recording changed the requested contact law");
            BracedArchive(braced,grounded,fast,library);
            BracedArchive(grounded,braced,fast,library);
            var quiet=usual.Fork(0,0);
            var other=fast.Fork(0,0);
            Require(RidgeWatchWorkload.ObservationHash(quiet.AudienceView())!=
                RidgeWatchWorkload.ObservationHash(other.AudienceView()),"Watch ignored a speed-only change");
            var note=new MatchIssue(quiet.View(0),0,Array.Empty<int>(),0,IssueTest.None,0);
            RejectRecording(()=>note.Bind(fast.Window(0,0,0,0),"wrong"),"issue bound to a different speed");
            var window=usual.Window(0,0,0,0);
            int revision=note.aimRevision;
            note.aimRevision=ClearanceAimRevision;
            RejectRecording(()=>note.Bind(window,"stale"),"v1 Transit issue with current recording");
            note.aimRevision=revision;
            note.Bind(window,"right");
            Require(note.boardVersion==relief.BoardVersion && note.aimRevision==RidgeMountGeometry.AimRevision &&
                note.guardSpeedMmPerSecond==speed.Initial && note.patrolGeometry==LaunchGeometry,
                "Lost Transit profile in issue");

            var capes=relief.WithCapes();
            var coast=ScenarioCommand.RecordCombat(Original(capes).Encode(),transit,speed.Max);
            var savedCoast=library.Store("Capes",coast);
            var reopened=library.Read(savedCoast.Id);
            reopened.Verify();
            var headland=reopened.Fork(reopened.EndTick);
            Require(saved.Board==relief.Code && savedCoast.Board==capes.Code && saved.Board!=savedCoast.Board &&
                end.BoardVersion==RidgeMap.ReliefVersion && headland.BoardVersion==RidgeMap.CapeVersion &&
                end.View(0).Layout.SameSurvey(relief.AtScale()) && headland.View(0).Layout.SameSurvey(capes.AtScale()) &&
                reopened.Encode().SequenceEqual(coast.Encode()),"Lost exact Transit survey on restore");
            using var summary=JsonDocument.Parse(ScenarioFiles.Json(ScenarioFiles.Summary(reopened)));
            var fields=summary.RootElement;
            Require(fields.GetProperty("BoardVersion").GetInt32()==capes.BoardVersion &&
                fields.GetProperty("BoardCode").GetString()==capes.Code &&
                fields.GetProperty("aimRevision").GetInt32()==RidgeMountGeometry.AimRevision &&
                fields.GetProperty("patrolGeometry").GetString()==LaunchGeometry &&
                fields.GetProperty("guardSpeedMmPerSecond").GetInt32()==speed.Max,
                "Recording summary lost survey or launch profile");

            // The gully family crosses the byte boundary. Use real orders
            // and a fresh library reader so a narrowed survey cannot pass
            // through a cached entry, a shared board code or a rebuilt map.
            var lastShape=RidgeMap.Generate(RidgeMap.ShelfVariants-1);
            var firstShape=RidgeMap.Generate(615,true);
            var bank=relief.WithHeadlands();
            foreach(var (map,extension) in new[]{
                (bank,bank[RidgeMap.Fields-1]),
                (lastShape.WithFrontier(false,true).WithCoast().WithGullies(),(int)byte.MaxValue),
                (firstShape.WithFrontier(true,false).WithCoast().WithGullies(),byte.MaxValue+1),
                (lastShape.WithFrontier(true,true).WithCoast().WithGullies(),265),
                (firstShape.WithFrontier(false,false).WithCoast().WithOutcrops(),266),
                (lastShape.WithFrontier(true,true).WithCoast().WithOutcrops(),285),
                (firstShape.WithFrontier(false,false).WithCoast().WithForeland(),286),
                (lastShape.WithFrontier(true,true).WithCoast().WithForeland(),305),
                (firstShape.WithFrontier(false,false).WithCoast().WithTerraces(),306),
                (lastShape.WithFrontier(true,true).WithCoast().WithTerraces(),325),
                (firstShape.WithFrontier(false,false).WithCoast().WithFolds(),326),
                (lastShape.WithFrontier(true,true).WithCoast().WithFolds(),345),
                (firstShape.WithFrontier(false,false).WithCoast().WithEstuary(),346),
                (lastShape.WithFrontier(true,true).WithCoast().WithEstuary(),365) })
            {
                var test=ScenarioCommand.RecordCombat(Original(map).Encode(),transit);
                var item=library.Store("Transit "+map.Code,test);
                var reload=new MatchLibrary(library.Folder).Read(item.Id);
                reload.Verify();
                var restored=reload.Fork(reload.EndTick);
                SeatPacket(restored.View(0),out var packet);
                Require(item.Board==map.Code && reload.Encode().SequenceEqual(test.Encode()) &&
                    restored.CombatRules==transit && restored.BoardVersion==map.BoardVersion &&
                    packet.CombatRules==transit && packet.Layout.SameSurvey(map.AtScale()) &&
                    packet.Layout.Headlands && packet.Layout.Gullies==(map!=bank) &&
                    packet.Layout.Outcrops==(map.BoardVersion>=RidgeMap.OutcropVersion) &&
                    packet.Layout.Foreland==(map.BoardVersion>=RidgeMap.ForelandVersion) &&
                    packet.Layout.Terraces==(map.BoardVersion>=RidgeMap.TerraceVersion) &&
                    packet.Layout.Folded==(map.BoardVersion>=RidgeMap.FoldVersion) &&
                    packet.Layout.Estuary==(map.BoardVersion==RidgeMap.EstuaryVersion) &&
                    packet.Layout[RidgeMap.Fields-1]==extension,
                    $"Lost Transit survey {map.Code} at extension {extension}");
            }

            // Corrupt inner data while regenerating the outer digests. The
            // alternate valid speed must also fail on a skipped mark or edit.
            static int Geometry(byte[] state) => GeometryOffset(state,RidgeCombatRules.Transit);
            static void ChangeSpeed(byte[] state,int value) => BinaryPrimitives.WriteInt32LittleEndian(
                state.AsSpan(Geometry(state)+LaunchGeometry.Length),value);
            static void ChangeRevision(byte[] state,int value)
            {
                var field=state.AsSpan(Geometry(state)-sizeof(int));
                Require(BinaryPrimitives.ReadInt32LittleEndian(field)==RidgeMountGeometry.AimRevision,
                    "Missing current Transit aim revision");
                BinaryPrimitives.WriteInt32LittleEndian(field,value);
            }
            var current=end.SaveState();
            Require(Duel.RestoreState(current).SaveState().SequenceEqual(current),"Current Transit checkpoint changed");
            foreach(int invalid in new[]{ClearanceAimRevision,RidgeMountGeometry.AimRevision+1})
            {
                var altered=(byte[])current.Clone();
                ChangeRevision(altered,invalid);
                RejectRecording(()=>Duel.RestoreState(altered),$"Transit aim revision {invalid}");
            }
            var badState=end.SaveState();
            ReplaceGeometry(badState,transit,RidgeCombatRules.Grounded);
            RejectRecording(()=>Duel.RestoreState(badState),"Grounded fit on Transit");
            badState=end.SaveState();
            badState[Geometry(badState)]^=1;
            RejectRecording(()=>Duel.RestoreState(badState),"unknown Patrol mount geometry");
            badState=end.SaveState();
            ChangeSpeed(badState,speed.Min+1);
            RejectRecording(()=>Duel.RestoreState(badState),"off-step Guard speed");
            int last=Array.FindLastIndex(match.Marks,m=>m.State!=null && m.Tick>0);
            Require(last>0,"Missing later Transit checkpoint");
            var old=match.Marks[last];
            var stale=old.State!.ToArray();
            ChangeRevision(stale,ClearanceAimRevision);
            match.Marks[last]=new MatchMark(old.Tick,old.Applied,MatchRecording.Fingerprint(stale),stale);
            RejectRecording(()=>RecordedMatch.Decode(match.Encode()),"v1 Transit checkpoint in current history");
            var alternate=coast.Marks.Single(m=>m.Tick==old.Tick && m.Applied==old.Applied && m.State!=null);
            match.Marks[last]=alternate;
            RejectRecording(()=>RecordedMatch.Decode(match.Encode()),"mixed Transit surveys");
            RejectRecording(()=>library.Store("Cross survey",match),"save with a changed relief survey");
            var mixed=old.State!.ToArray();
            ChangeSpeed(mixed,speed.Initial);
            match.Marks[last]=new MatchMark(old.Tick,old.Applied,MatchRecording.Fingerprint(mixed),mixed);
            RejectRecording(()=>RecordedMatch.Decode(match.Encode()),"mixed Transit speeds");
            RejectRecording(()=>library.Store("Mixed",match),"save with mixed Transit speeds");

            var staged=Start(relief,transit,speed.Min);
            using var edit=staged.Record(1,1,watch:true);
            using(new Scenario.Edit(staged)) { }
            var fixture=RecordedMatch.Read(edit.Capture().Encode());
            Require(fixture.GuardSpeedMmPerSecond==speed.Min,"Lost minimum Transit speed");
            ChangeSpeed(fixture.Inputs.Single(i=>i.Origin==InputOrigin.Fixture).Data!,speed.Max);
            RejectRecording(()=>RecordedMatch.Read(fixture.Encode()),"fixture changed the launch speed");
            Console.WriteLine("PASS scaled relief Transit replay, save, Watch, issue, mount and speed controls");
        }

        internal static void CombatArchive()
        {
            var temporary=Directory.CreateTempSubdirectory("Crossing-CombatSave-");
            try
            {
                SurveySaves(Path.Combine(temporary.FullName,"district"),ScenarioRules.DefaultSeed,RidgeCombatRules.District);
                CombatIssues(temporary.FullName);
                LiveFlightArchive(Path.Combine(temporary.FullName,"travelling"),RidgeCombatRules.Transit);
                LiveFlightArchive(Path.Combine(temporary.FullName,"braced"),RidgeCombatRules.Braced);
                LiveFlightArchive(Path.Combine(temporary.FullName,"grounded"),RidgeCombatRules.Grounded);
                TransitArchive(temporary.FullName);
            }
            finally { temporary.Delete(true); }
            foreach(var mode in new[]{(RidgeCombatRules)0,(RidgeCombatRules)6,RidgeCombatRules.District,RidgeCombatRules.Transit,
                RidgeCombatRules.Braced,RidgeCombatRules.Grounded})
            {
                try
                {
                    _=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,worldScale:false,combatRules:mode);
                    throw new Exception("Invalid rules reached an unscaled host");
                }
                catch(ArgumentException ex) when(ex.ParamName is "rules" or "combatRules") {}
            }
        }

        internal static void MatchLibraryChecks()
        {
            static void Reject<T>(Action action, string label) where T : Exception
            {
                try { action(); }
                catch (T) { return; }
                throw new InvalidOperationException("Library accepted " + label);
            }

            // macOS exposes its system temporary directory through /var.
            static string Physical(DirectoryInfo dir)
            {
                if (dir.LinkTarget != null) return dir.ResolveLinkTarget(true)!.FullName;
                return dir.Parent == null ? dir.FullName : Path.Combine(Physical(dir.Parent), dir.Name);
            }

            var temporary = Directory.CreateTempSubdirectory("Crossing-MatchLibrary-");
            try
            {
                string root = Physical(temporary);
                string folder = Path.Combine(root, "private", "matches");
                var library = new MatchLibrary(folder);
                Require(library.Folder == folder && library.List().Length == 0 && !Directory.Exists(folder),
                    "Opening an empty library created files");
                Reject<ArgumentException>(() => new MatchLibrary("local"), "relative folder");
                const int seed = 68231;
                SurveySaves(Path.Combine(root,"survey"),seed,RidgeCombatRules.Original);
                var live = new Duel(Arena.Ridge, Side.FarShore, Side.Custodians, solo:true,
                    survey:RidgeMap.Generate(seed).WithFrontier(true, true), deployments:7);
                using var recording = live.Record(30, 12, watch:true);
                Require(live.Apply(0, Ready), "Solo deployment");
                var waiting = recording.Capture();
                Require(live.Apply(1, Ready), "Opponent deployment");
                Advance(live, 71);
                Order(live, 0, Maneuver.Pause, 1);
                Order(live, 0, Maneuver.Step, 0);
                var saved = recording.Capture();
                foreach (string invalid in new[]{"", " ", " a", "a\r", "<b>Hidden", "a\u2028b", new string('a', MatchLibrary.TitleLimit+1)})
                    Reject<ArgumentException>(() => library.Store(invalid, saved), "invalid title");
                Reject<InvalidDataException>(() => library.Store("Waiting", waiting), "an unready save");
                Require(!Directory.Exists(folder), "Failed admission created library files");

                const string title = "Côte / ../solo";
                var writer = Task.Run(() => new MatchLibrary(folder).Store(title, saved));
                var first = library.Store(title, saved);
                var again = writer.GetAwaiter().GetResult();
                string FileFor(MatchEntry entry) => Directory.GetFiles(folder, entry.Id + ".*").Single();
                if (!OperatingSystem.IsWindows())
                {
                    const UnixFileMode owner = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                    Require((File.GetUnixFileMode(folder) & ~(owner | UnixFileMode.UserExecute)) == 0 &&
                        (File.GetUnixFileMode(FileFor(first)) & ~owner) == 0, "Non-private match storage");
                }
                string original = FileFor(first);
                byte[] initial = File.ReadAllBytes(original);
                Require(first.Id != again.Id && first.Title == title && first.CreatedUtc.Kind == DateTimeKind.Utc &&
                    first.West == Side.FarShore && first.Board == live.BoardCode && first.StartTick == 0 &&
                    first.EndTick == live.Tick && first.CanWatch && first.CanWatchAll && first.CanResume && first.Error == "" &&
                    first.Solo && first.Winner == -1 && !Path.GetFileName(original).Contains("solo"),
                    "Lost solo summary, exposed the title in a path or reused an identifier");
                var reopened = new MatchLibrary(folder);
                var loaded = reopened.Read(first.Id);
                loaded.Verify();
                Require(loaded.Seed == seed && loaded.FinalFingerprint == saved.FinalFingerprint &&
                    loaded.Open(71).RestoredTick == 60, "Wrong checkpoint, seed or state after reopening");
                var resumed = loaded.Fork(loaded.EndTick);
                using var next = resumed.Continue(loaded);
                live.Step(); resumed.Step();
                Require(resumed.Tick == 72 && resumed.SaveState().SequenceEqual(live.SaveState()), "Pending step lost");
                Order(resumed, 0, Maneuver.Concede, 0);
                var soloEnd = reopened.Store("Complete", next.Capture());
                Require(!soloEnd.CanResume && soloEnd.CanWatch && soloEnd.Solo && soloEnd.Winner == 1,
                    "Finished solo allowed resume");
                var clip = reopened.Store("Clip", saved.Window(38, 70));
                Require(clip.StartTick == 38 && clip.EndTick == 70 && clip.CanResume, "Clip boundaries lost");

                var pair = new Duel(Arena.Ridge, Side.Custodians, Side.FarShore);
                using var both = pair.Record(10, 4, watch:true);
                Require(pair.Apply(0, Ready) && pair.Apply(1, Ready), "Pair deployment");
                Advance(pair, 12);
                var unfinished = both.Capture();
                Order(pair, 1, Maneuver.Concede, 0);
                var completed = reopened.Store("Paired", both.Capture());
                Require(!completed.CanResume && !completed.Solo && completed.Winner == 0 && completed.CanWatch,
                    "Incorrect completed multiplayer permissions");
                var solo = new Duel(Arena.Ridge, Side.Custodians, Side.FarShore, solo:true);
                using var blind = solo.Record();
                Require(solo.Apply(0, Ready) && solo.Apply(1, Ready), "Solo only");
                Advance(solo, 3);
                var plain = library.Store("Solo only", blind.Capture());
                Require(plain.CanResume && plain.CanWatch && !plain.CanWatchAll, "Seat-only report availability");
                Order(solo, 1, Maneuver.Concede, 0);
                var seats = library.Store("Finished seat reports", blind.Capture());
                Require(seats.CanWatch && !seats.CanWatchAll && !seats.CanResume, "Finished seat reports inaccessible");
                blind.Staged();
                var fixture = blind.Capture();
                using var inherited = fixture.Fork(3).Record();
                var early = new Duel(Arena.Ridge, Side.Custodians, Side.FarShore);
                using var dropped = early.Record();
                Require(early.Apply(0, Ready) && early.Apply(1, new Directive(Maneuver.Concede)), "Early departure");
                // Keep the envelope and checkpoint fingerprint valid so it
                // is the retired arena that disqualifies this recording.
                var foreign = RecordedMatch.Decode(saved.Encode());
                var opening = foreign.Marks[0];
                Duel.ReplaceArena(opening.State!, 1);
                foreign.Marks[0] = new MatchMark(opening.Tick, opening.Applied,
                    MatchRecording.Fingerprint(opening.State!), opening.State);

                string unrelated = Path.Combine(folder, "prior.sav");
                File.WriteAllBytes(unrelated, initial);
                File.WriteAllBytes(original + ".partial", initial[..9]);
                File.WriteAllBytes(Path.Combine(folder, "host-" + first.Id + ".rcm"), saved.Encode());
                File.WriteAllText(Path.Combine(folder, "nickname" + Path.GetExtension(original)), "unrelated");
                foreach (string id in new[]{"", ".", "..", first.Id + ".sav", "../" + first.Id,
                    Path.GetFileName(original), original, first.Id + "\0", new string('A',32)})
                    Reject<ArgumentException>(() => library.Read(id), "noncanonical id");
                var valid = reopened.List();
                Require(valid.Length == 7 && valid.All(row => row.Error == "") &&
                    valid.Select(row => row.CreatedUtc).SequenceEqual(valid.Select(row => row.CreatedUtc).OrderByDescending(d => d)),
                    "Incorrect menu ordering or unrelated save opened");
                foreach (var entry in valid)
                {
                    var match = new MatchLibrary(folder).Read(entry.Id);
                    match.Verify();
                    Require(entry.StartTick == match.StartTick && entry.EndTick == match.EndTick,
                        "Incorrect summary after reopening");
                }

                // Re-sign the outer header deliberately. A valid checksum is
                // insufficient to admit an ineligible or mislabelled match.
                string probe = FileFor(again);
                byte[] bytes = File.ReadAllBytes(probe);
                int size = BinaryPrimitives.ReadInt32LittleEndian(bytes);
                int start = 4 + size + SHA256.HashSizeInBytes;
                byte[] hash = SHA256.HashData(bytes.AsSpan(start));
                int digest = bytes.AsSpan(0, 4 + size).IndexOf(hash);
                Require(digest > 4, "Missing payload binding");
                void Sign(byte[] data) => SHA256.HashData(data.AsSpan(4, size), data.AsSpan(4 + size));
                void Replace(RecordedMatch record)
                {
                    byte[] body = record.Encode();
                    byte[] changed = bytes.Take(start).Concat(body).ToArray();
                    BinaryPrimitives.WriteInt32LittleEndian(changed.AsSpan(digest - 4), body.Length);
                    SHA256.HashData(body, changed.AsSpan(digest, SHA256.HashSizeInBytes));
                    Sign(changed);
                    File.WriteAllBytes(probe, changed);
                }
                var divergent = RecordedMatch.Decode(saved.Encode());
                divergent.Marks[^1].Hash[0] ^= 1;
                foreach (var denied in new[]{waiting, unfinished, dropped.Capture(), fixture, inherited.Capture(),
                    foreign, divergent})
                {
                    Reject<InvalidDataException>(() => library.Store("Invalid", denied), "ineligible match");
                    Replace(denied);
                    Reject<InvalidDataException>(() => library.Read(again.Id), "repackaged ineligible match");
                }
                Replace(both.Capture());
                Reject<InvalidDataException>(() => library.Read(again.Id), "valid body with inconsistent summary");
                byte[] altered = bytes.ToArray();
                altered[^1] ^= 1;
                File.WriteAllBytes(probe, altered);
                Require(reopened.List().Single(e => e.Id == again.Id).Error == "", "Menu loaded a match body");
                Reject<InvalidDataException>(() => library.Read(again.Id), "damaged body");
                void Damaged(byte[] bad, string cause)
                {
                    File.WriteAllBytes(probe, bad);
                    var rows = reopened.List();
                    var row = rows.Single(e => e.Id == again.Id);
                    Require(rows.Length == valid.Length && rows.Count(e => e.Error != "") == 1 &&
                        row.Error.Length > 0 && !row.CanWatch && !row.CanResume, "Bad menu for " + cause);
                    try { library.Read(again.Id); throw new Exception("Loaded " + cause); }
                    catch (Exception e) when (e is InvalidDataException or IOException) { }
                }
                Damaged(initial, "renamed entry");
                Damaged(bytes[..2], "truncated file");
                Damaged(bytes[..^1], "short payload");
                Damaged(bytes.Append((byte)0).ToArray(), "trailing bytes");
                altered = bytes.ToArray();
                BinaryPrimitives.WriteInt32LittleEndian(altered, int.MaxValue);
                Damaged(altered, "unbounded header");
                altered = bytes.ToArray();
                altered[4 + size] ^= 1;
                Damaged(altered, "broken summary checksum");
                altered = bytes.ToArray();
                altered[4 + size - 1] = 255;
                Sign(altered);
                Damaged(altered, "invalid title encoding");
                altered = bytes.ToArray();
                altered[8] ^= 1;
                Sign(altered);
                Damaged(altered, "unsupported library format");
                Require(library.List().Single(e => e.Id == again.Id).Error.Contains("Incompatible"),
                    "Compatibility error was obscured");
                File.WriteAllBytes(probe, bytes);
                if (!OperatingSystem.IsWindows())
                {
                    string target = Path.Combine(root, "elsewhere");
                    File.Move(probe, target);
                    File.CreateSymbolicLink(probe, target);
                    Reject<IOException>(() => library.Read(again.Id), "linked match file");
                    Require(reopened.List().Single(e => e.Id == again.Id).Error.Length != 0, "Listed linked file as playable");
                    File.Delete(probe);
                    File.Move(target, probe);
                    string alias = Path.Combine(root, "alias");
                    Directory.CreateSymbolicLink(alias, Path.GetDirectoryName(folder)!);
                    var indirect = new MatchLibrary(Path.Combine(alias, "matches"));
                    Reject<IOException>(() => indirect.List(), "linked ancestor while listing");
                    Reject<IOException>(() => indirect.Read(first.Id), "linked ancestor while reading");
                    Reject<IOException>(() => indirect.Store("Linked", saved), "linked ancestor while saving");
                    Reject<IOException>(() => new MatchLibrary(alias).List(), "linked folder");
                }
                Require(library.List().Length == valid.Length && File.ReadAllBytes(unrelated).SequenceEqual(initial) &&
                    File.ReadAllBytes(original).SequenceEqual(initial) && File.ReadAllBytes(original + ".partial").SequenceEqual(initial[..9]) &&
                    File.ReadAllBytes(probe).SequenceEqual(bytes), "Library removed or rewrote an existing file");
                // A private plan is metadata. It never becomes a simulated
                // action merely because a player saves, watches or reopens it.
                var draft = new PlanRow { Revision = live.ConfigRevision, Foundation = 4 };
                draft.Orders.Add(new Directive(Maneuver.March, 5, -81000, 2300));
                draft.Orders.Add(new Directive(Maneuver.March, 8, -84000, 2100));
                var copy = library.Store("In review", saved, new[] { draft });
                draft.Orders.Clear();
                var reopenedPlan = new MatchLibrary(folder).List().Single(e => e.Id == copy.Id).Draft.Single();
                Require(reopenedPlan.Foundation == 4 && reopenedPlan.Revision == live.ConfigRevision &&
                    reopenedPlan.Orders.Count == 2 && reopenedPlan.Orders[1].X == -84000 &&
                    reopenedPlan.Orders[0].Unit == 5 && reopened.Read(copy.Id).FinalFingerprint == saved.FinalFingerprint,
                    "Local plan changed recorded state or lost formation details");
                var rows = new[] { reopenedPlan };
                Reject<InvalidDataException>(() => library.Store("Not paused",saved.Window(31,35),rows),"unpaused draft");
                Reject<InvalidDataException>(() => library.Store("Finished",next.Capture(),rows),"finished draft");
                Reject<InvalidDataException>(() => PlanRow.Encode(Enumerable.Repeat(reopenedPlan,PlanRow.Limit+1).ToArray()),
                    "too many gestures");
                reopenedPlan.Revision++;
                Reject<InvalidDataException>(() => library.Store("Old rules",saved,rows),"stale revision");
                reopenedPlan.Revision--;
                reopenedPlan.Orders.Add(new Directive(Maneuver.Stop,8));
                Reject<InvalidDataException>(() => PlanRow.Encode(rows),"mixed actions");
                reopenedPlan.Orders.Clear();
                reopenedPlan.Orders.Add(new Directive(Maneuver.Concede));
                Reject<InvalidDataException>(() => PlanRow.Encode(rows),"hidden surrender");
                reopenedPlan.Orders.Clear();
                for(int i=0;i<RidgeCapacity.Command.Orders;i++) reopenedPlan.Orders.Add(new Directive(Maneuver.Stop,5+i));
                var encoded = PlanRow.Encode(rows);
                Require(PlanRow.Read(new BinaryReader(new MemoryStream(encoded))).Single().Orders.Count==RidgeCapacity.Command.Orders,
                    "maximum plan size");
                // Mutate the first action byte after the two counts,
                // revision and foundation, leaving the rest of the row intact.
                const int actionOffset = sizeof(byte) + 2 * sizeof(int) +
                    (RidgeCapacity.Command.Orders>PlanRow.CompactOrders ? sizeof(ushort) : sizeof(byte));
                Require(encoded[actionOffset]==(byte)Maneuver.Stop,"plan action offset");
                encoded[actionOffset]=(byte)Maneuver.Tune;
                Reject<InvalidDataException>(() => PlanRow.Read(new BinaryReader(new MemoryStream(encoded))),"invalid plan operation");
                reopenedPlan.Orders.Add(new Directive(Maneuver.Stop,4));
                Reject<InvalidDataException>(() => PlanRow.Encode(rows),"command budget");

                // Recreate the v1 envelope around the same body. Only the
                // absent draft count and library version differ.
                int slot = 4 + size - System.Text.Encoding.UTF8.GetByteCount(title) - 1;
                Require(bytes[slot]==0, "unexpected old save layout");
                byte[] legacy = bytes.Take(slot).Concat(bytes.Skip(slot+1)).ToArray();
                BinaryPrimitives.WriteInt32LittleEndian(legacy, size-1);
                BinaryPrimitives.WriteInt32LittleEndian(legacy.AsSpan(8),1);
                SHA256.HashData(legacy.AsSpan(4,size-1),legacy.AsSpan(3+size,SHA256.HashSizeInBytes));
                File.WriteAllBytes(probe, legacy);
                var retired = reopened.List().Single(e => e.Id == again.Id);
                Require(!retired.CanResume && !retired.CanWatch && retired.Error.Contains("Incompatible"),
                    "Offered a retired library format");
                Reject<InvalidDataException>(() => reopened.Read(again.Id), "retired library format");
                var imported = reopened.UpgradeCopy(again.Id, legacy, out byte[] converted);
                Require(converted.SequenceEqual(bytes) && imported.FinalFingerprint == saved.FinalFingerprint &&
                    File.ReadAllBytes(probe).SequenceEqual(legacy), "v1 save recovery");
                var current = File.ReadAllBytes(FileFor(copy));
                reopened.UpgradeCopy(copy.Id, current, out byte[] unchanged);
                Require(unchanged.SequenceEqual(current), "Current save upgrade changed a draft");
                Reject<InvalidDataException>(() => reopened.UpgradeCopy(first.Id, legacy, out _), "renamed old save");
                legacy[4+size-1] ^= 1;
                Reject<InvalidDataException>(() => reopened.UpgradeCopy(again.Id, legacy, out _), "bad old summary");
                legacy[4+size-1] ^= 1;
                legacy[^1] ^= 1;
                Reject<InvalidDataException>(() => reopened.UpgradeCopy(again.Id, legacy, out _), "bad old payload");
                Console.WriteLine("PASS offline v1 solo save, pending gestures, confirmation boundary and invalid draft rejection");
                Console.WriteLine($"PASS library {valid.Length} full replays, seed {seed}, board {first.Board}, " +
                    "resume, finished play, eligibility, integrity, version, path and retention checks");
            }
            finally { temporary.Delete(true); }
        }
    }
}
