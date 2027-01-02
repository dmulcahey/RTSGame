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
                Reach=reach, Path=path, Launch=Config.CaptureLaunch(Hull.Patrol,Config.Damage(Hull.Patrol)),
                Links=new FlightLinks { All=retired+1,A=retired+1 }
            };
            var second=first;
            second.Source=low;
            second.Links.All=second.Links.A=retired+2;
            // A legal counter can round to zero. The direct shot itself
            // must still originate from a working Patrol weapon.
            second.Launch=Config.CaptureLaunch(Hull.Patrol,1);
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
                    writer.Write((byte)item.Launch.Attacker);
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
            var ground=restored.CheckpointTerrain.DepositGround();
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
            invalid=second; invalid.Fringe=layout.ServiceId(homePads[0]); Reject(invalid,"with relay cover");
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
                var probe=RestoreState(state,Scale,ground);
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
                var probe=RestoreState(state,Scale,ground);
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
            invalid=second; invalid.Launch=new RidgeLaunchContext(Hull.Patrol,0,0,0);
            Reject(invalid,"without direct damage");
            invalid=second; invalid.Launch=new RidgeLaunchContext(Hull.Patrol,1,int.MaxValue,0);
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
        // Independent archive and packet oracle. The old fit digest is only
        // an invalid control. A stale payload has the same width as today's.
        private const int FittedAimRevision=3;
        private const string LaunchGeometry="73e907a47130865906b68a7c39a5ae8b9b0f384cd2bc7b09c7f7a3aadbc4ebc4";
        private static int GeometryOffset(ReadOnlySpan<byte> bytes)
        {
            int index=bytes.IndexOf(System.Text.Encoding.ASCII.GetBytes(RidgeScaleData.GroundedGeometry));
            Require(index>=sizeof(int) && BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(index-sizeof(int)))==FittedAimRevision,
                "Missing contact geometry or changed launch revision");
            return index;
        }

        private static void ReplaceGeometry(Span<byte> bytes) =>
            System.Text.Encoding.ASCII.GetBytes(LaunchGeometry).AsSpan().CopyTo(bytes.Slice(GeometryOffset(bytes)));

        // Same seed, distinct public surveys. Reopen all after storing the
        // newer game to catch a reader rerolling terrain or sharing its cache.
        // Keep this small resume check with the save owner on survey changes.
        private static void SurveySaves(string folder,int seed)
        {
            var library=new MatchLibrary(folder);
            var games=new[]{RidgeMap.Generate(seed),RidgeMap.Generate(seed,true)}.Select((map,index)=>
            {
                var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,solo:true,survey:map);
                using var record=game.Record(Duel.Rate,Duel.Rate,watch:true);
                Require(game.Apply(0,Ready) && game.Apply(1,Ready),"Survey save deployment");
                Advance(game,Duel.Rate);
                Order(game,0,Maneuver.Pause,1);
                Order(game,0,Maneuver.Step,0);
                var frozen=record.Freeze();
                var match=frozen.Export();
                string title="Survey "+map.Code;
                var entry=index==0 ? library.StoreOwnerPrefix(title,frozen,null,game.CheckpointTerrain) :
                    library.Store(title,match);
                return (game,map,match,entry,frozen);
            }).ToArray();
            Require(games.Select(row=>row.entry.Board).Distinct().Count()==games.Length,
                "Two surveys share one save identity");
            CheckOwnerPrefixAdmission(library,games[0].frozen,games[0].game,games[1].game.CheckpointTerrain);
            var reopened=new MatchLibrary(folder);
            foreach(var (game,map,match,entry,_) in games)
            {
                var loaded=reopened.Read(entry.Id);
                loaded.Verify();
                var cut=loaded.Open(loaded.EndTick,loaded.InputCount);
                var resumed=cut.Game;
                var bytes=loaded.Encode();
                Require(match.BufferedArchive(out _).SequenceEqual(bytes) &&
                    loaded.Fork(loaded.StartTick,0).GuardSpeedMmPerSecond==Duel.GuardProjectileSpeed.Initial,
                    "Survey, compression or seek changed launch speed");
                // The simulation rule occupies the third Int32 in both
                // envelopes. Reject even a correctly digested mixed version.
                const int rulesOffset=2*sizeof(int);
                Require(BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(rulesOffset))==Duel.SimulationVersion,
                    "Envelope lost combat identity");
                foreach(int bad in new[]{0,256+Duel.SimulationVersion,Duel.SimulationVersion-1})
                {
                    byte[] mismatched=(byte[])bytes.Clone();
                    BinaryPrimitives.WriteInt32LittleEndian(mismatched.AsSpan(rulesOffset),bad);
                    int length=mismatched.Length-SHA256.HashSizeInBytes;
                    SHA256.HashData(mismatched.AsSpan(0,length)).CopyTo(mismatched,length);
                    RejectRecording(()=>RecordedMatch.Decode(mismatched),"mixed archive combat rules");
                }
                var state=game.SaveState();
                Require(Duel.RestoreState(state).SaveState().SequenceEqual(state),"Save lost immutable rules");
                BinaryPrimitives.WriteInt32LittleEndian(state.AsSpan(rulesOffset),257);
                RejectRecording(()=>Duel.RestoreState(state),"narrowed combat version");
                Require(entry.CanResume && entry.Board==map.Code && loaded.Seed==seed &&
                    loaded.Encode().SequenceEqual(match.Encode()) && cut.RestoredTick==game.Tick &&
                    resumed.View(0).Layout.SameSurvey(map) && resumed.StepPending,
                    "Saved survey, checkpoint or pending step changed");
                game.Step();
                resumed.Step();
                // Only the human seat connects over the solo lobby wire.
                Require(game.Tick==loaded.EndTick+1 && game.SaveState().SequenceEqual(resumed.SaveState()) &&
                    SeatPacket(resumed.View(0)).SequenceEqual(SeatPacket(game.View(0))) &&
                    ObservationBytes(resumed.View(1)).SequenceEqual(ObservationBytes(game.View(1))),
                    "Restored survey changed the next tick, player packet or bot observation");
            }
            Scenario.ObserveOutcome("SurveySaves/wide-and-compact",new {
                Seed = seed, Boards = games.Select(row=>row.entry.Board).ToArray(),
                EndTicks = games.Select(row=>row.match.EndTick).ToArray(),
                Continued = games.Select(row=>row.game.Tick).ToArray()
            },"SCENARIOS.DuelChecks.MatchLibraryChecks");
            Console.WriteLine($"PASS shared seed {seed}, isolated solo saves {string.Join(", ",games.Select(row=>row.map.Code))}");
        }

        internal static void CheckOwnerPrefixAdmission(MatchLibrary library,MatchTimeline prefix,Duel owner,RidgeMap otherSurvey)
        {
            var terrain=owner.CheckpointTerrain;
            var seat=owner.View(0).Layout;
            var ids=Enumerable.Range(0,terrain.SiteTotal);
            var rows=ids.Select(id =>
            {
                var site=terrain.Site(id);
                return (id,site.X,site.Y);
            }).ToArray();
            var yields=ids.Select(terrain.DepositYield).ToArray();
            yields[0]=(ushort)(yields[0]^1);
            var changedDeposits=terrain.Survey.WithDeposits(rows,true,yields);
            Require(!terrain.SameSurvey(otherSurvey) && !seat.HasPrivateDeposits &&
                terrain.SameSurvey(changedDeposits) && !terrain.SameDeposits(changedDeposits),
                "Owner save rejection controls do not differ as specified");

            int count=library.List().Length;
            RejectRecording(()=>library.StoreOwnerPrefix("Wrong survey",prefix,null,otherSurvey),
                "different immutable survey in owner save");
            RejectRecording(()=>library.StoreOwnerPrefix("Seat view",prefix,null,seat),
                "public projection in owner save");
            RejectRecording(()=>library.StoreOwnerPrefix("Wrong deposits",prefix,null,changedDeposits),
                "different private deposits on the same owner survey");
            Require(library.List().Length==count,"Rejected owner save published a slot");
        }

        private sealed record CombatArchiveRecipe(string Owner,int Version,int Seed,int? Seat,bool? Tie,
            int? WestGuard,int? EastGuard);

        private sealed record CombatArchiveOrder(int Tick,int Seat,string Origin,string Action,int Unit,int X,int Y,
            int Heading,int Flags,int X2,int Y2,bool Accepted)
        {
            internal bool Matches(MatchInput input) => Tick==input.Tick && Seat==input.Seat &&
                Origin==input.Origin.ToString() && Accepted==input.Accepted && Action==input.Order.Action.ToString() &&
                Unit==input.Order.Unit && X==input.Order.X && Y==input.Order.Y && Heading==input.Order.Heading &&
                Flags==(int)input.Order.Flags && X2==input.Order.X2 && Y2==input.Order.Y2;
        }

        private sealed record CombatArchiveEvent(int Tick,long Serial,int Source,int Target,long LaunchSerial,
            string Phase,string Outcome,int Damage,int Repaired,bool Lethal)
        {
            internal static CombatArchiveEvent From(BattleEvent e) => new(e.Tick,e.Serial,e.Source,e.Target,e.LaunchSerial,
                e.Phase.ToString(),e.Outcome.ToString(),e.Damage,e.Repaired,e.Lethal);
        }

        private sealed record CombatArchiveMark(int Tick,int Applied,string Fingerprint);
        private sealed record CombatContactSource(string Sha256,string OriginalArchive,int StartTick,int EndTick,
            CombatArchiveOrder[] Orders,CombatArchiveMark[] Marks);
        private sealed record CombatArchiveSource(int Version,string Origin,string Case,string Sha256,
            int StartTick,int EndTick,int Inputs,string OriginalArchive,string ExpectedFinalFingerprint,
            CombatArchiveRecipe Recipe,CombatArchiveOrder[] Orders,CombatArchiveEvent[]? Events,CombatContactSource? Contact);

        private static void CheckCombatArchiveOrders(RecordedMatch tape,CombatArchiveOrder[] expected,int count)
        {
            Require(tape.InputCount==count && expected.Length==count && tape.Inputs.All(i=>i.Origin==InputOrigin.Player && i.Accepted) &&
                tape.Inputs.Zip(expected,(actual,order)=>order.Matches(actual)).All(same=>same),
                "Combat archive changed an exact original order or its admission.");
        }

        private static string CombatFixtureFolder(string fixture) => Path.Combine("Tests","Fixtures","Scenarios",fixture);

        private static CombatArchiveSource ReadCombatArchiveSource(string fixture,string test,int inputs)
        {
            string folder=CombatFixtureFolder(fixture);
            ScenarioCase.RequireUnlinked(new DirectoryInfo(Path.GetFullPath(folder)));
            return DecodeCombatArchiveSource(ScenarioFiles.Text(
                ScenarioFiles.Read(Path.Combine(folder,"source.json"),1<<20)),test,inputs);
        }

        private static CombatArchiveSource DecodeCombatArchiveSource(string json,string test,int inputs)
        {
            using var document=ScenarioScript.Document(json);
            var source=document.RootElement.Deserialize<CombatArchiveSource>() ??
                throw new InvalidDataException("Missing original combat archive source.");
            Require(source.Version==2 && source.Origin=="simulator-generated" && source.Case=="COMBAT_ARCHIVE."+test &&
                source.Recipe.Version==1 && source.Recipe.Seed==ScenarioRules.DefaultSeed && source.OriginalArchive.Length>0 &&
                source.Inputs==inputs && source.Orders?.Length==inputs && source.StartTick==0,
                "Invalid synthetic combat archive recipe.");
            return source;
        }

        private static void CheckCombatArchiveSource(string fixture,string test,int inputs,CombatArchiveSource expected)
        {
            string path=Path.Combine(CombatFixtureFolder(fixture),"source.json");
            string json=ScenarioFiles.Text(ScenarioFiles.Read(path,1<<20));
            using var document=ScenarioScript.Document(json);
            var root=document.RootElement;
            string original=root.GetRawText();
            string recipe=root.GetProperty(nameof(CombatArchiveSource.Recipe)).GetRawText();
            string duplicateRecipe=original.Replace(recipe,"{\"Seed\":0,"+recipe[1..],StringComparison.Ordinal);
            Require(duplicateRecipe!=original,"The duplicate recipe control did not change the companion.");
            RejectRecording(()=>DecodeCombatArchiveSource("{\"Version\":0,"+original[1..],test,inputs),
                "a conflicting duplicate combat archive version");
            RejectRecording(()=>DecodeCombatArchiveSource(duplicateRecipe,test,inputs),
                "a conflicting duplicate combat archive recipe seed");

            using var reordered=new MemoryStream();
            using(var writer=new Utf8JsonWriter(reordered))
            {
                writer.WriteStartObject();
                foreach(var property in root.EnumerateObject().Reverse()) property.WriteTo(writer);
                writer.WriteEndObject();
            }
            var actual=DecodeCombatArchiveSource(ScenarioFiles.Text(reordered.ToArray()),test,inputs);
            Require(JsonSerializer.SerializeToUtf8Bytes(actual).SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(expected)),
                "Reordered combat archive companion changed its typed identity.");
        }

        private static (RecordedMatch Tape,CombatArchiveSource Source) CombatArchiveInput(string fixture,string test,int inputs)
        {
            var source=ReadCombatArchiveSource(fixture,test,inputs);
            var bytes=ScenarioFiles.Read(Path.Combine(CombatFixtureFolder(fixture),"original.rcm"));
            Require(string.Equals(source.Sha256,ScenarioFiles.Hash(bytes),StringComparison.OrdinalIgnoreCase),
                "Combat archive differs from its simulator source.");
            var tape=RecordedMatch.Decode(bytes);
            Require(!tape.Staged && tape.Seed==source.Recipe.Seed && tape.StartTick==source.StartTick &&
                tape.EndTick==source.EndTick && string.Equals(tape.FinalFingerprint,source.ExpectedFinalFingerprint,
                    StringComparison.OrdinalIgnoreCase),"Combat archive lost its natural game or original terminal cursor.");
            CheckCombatArchiveOrders(tape,source.Orders,inputs);
            var opening=tape.Fork(0,0).CheckpointTerrain.DepositGround();
            // Received surveys can omit the seed annotation. Recreate the
            // recorded draw and compare both its fields and the private rows.
            var survey=RidgeMap.Generate(source.Recipe.Seed);
            var ground=Scenario.Situation.DepositSurvey(survey,fixture,source.Case);
            Require(opening.SameSurvey(ground) && opening.SameDeposits(ground),
                "The combat recipe differs from the recorded survey or its deposit rows.");
            return (tape,source);
        }

        internal static string PrepareCombatArchive(string fixture,string outputRoot)
        {
            const string issues="combat-archive-issues";
            var source=fixture switch
            {
                issues => ReadCombatArchiveSource(fixture,nameof(CombatIssues),15),
                GuardApproachFixture => ReadCombatArchiveSource(fixture,nameof(LiveFlightArchive),6),
                _ => throw new InvalidDataException("Unknown synthetic combat archive recipe.")
            };
            var survey=RidgeMap.Generate(source.Recipe.Seed);
            var ground=Scenario.Situation.DepositSurvey(survey,fixture,source.Case);
            RecordedMatch archive;
            byte[]? contactBytes=null;
            CombatContactSource? contactSource=null;
            if(fixture==issues)
            {
                var game=ImpactOpening(ground,ImpactRules(false),0).Game;
                using var record=Scenario.Record(game,watch:true,seed:source.Recipe.Seed);
                foreach(var order in source.Orders)
                {
                    Require(order.Tick>=game.Tick,"Paid impact commands are out of order");
                    Advance(game,order.Tick-game.Tick);
                    Require(game.Tick==order.Tick,"Paid impact did not reach the original command cursor");
                    var action=Enum.Parse<Maneuver>(order.Action);
                    var previous=action==Maneuver.Train ? game.View(order.Seat) : null;
                    Scenario.Order(game,order.Seat,new Directive(action,order.Unit,
                        order.X,order.Y,order.Heading,(OrderFlags)order.Flags,order.X2,order.Y2));
                    if(previous!=null)
                    {
                        var current=game.View(order.Seat);
                        Require(order.X==(int)Hull.Heavy && previous.Stock-current.Stock==game.Config.Price(Hull.Heavy) &&
                            previous.Rare-current.Rare==game.Config.RareCost(Hull.Heavy),
                            "The original issue archive did not pay the ordinary Heavy price");
                    }
                }
                Advance(game,source.EndTick-game.Tick);
                archive=record.Capture();
                VerifyPaidImpactEvents(archive,source);
            }
            else
            {
                var (approach,contact)=CaptureLegalGuardTransit(ground);
                archive=approach;
                var expected=source.Contact ?? throw new InvalidDataException("Missing original Guard contact expectations.");
                CheckCombatArchiveOrders(contact,expected.Orders,2);
                Require(contact.StartTick==expected.StartTick && contact.EndTick==expected.EndTick &&
                    contact.Marks.Length==expected.Marks.Length &&
                    contact.Marks.Zip(expected.Marks,(mark,prior)=>mark.HasState &&
                        mark.Tick==prior.Tick && mark.Applied==prior.Applied).All(same=>same),
                    "Guard contact changed its exact per-tick cursor coverage");
                VerifyCombatArchiveApproach(archive,contact.Fork(contact.StartTick,0));
                contact.Verify();
                contactBytes=contact.Encode();
                contactSource=expected with
                {
                    Sha256=ScenarioFiles.Hash(contactBytes).ToLowerInvariant(),
                    Marks=contact.Marks.Select(mark=>new CombatArchiveMark(mark.Tick,mark.Applied,
                        RecordedMatch.Hex(mark.Hash))).ToArray()
                };
            }
            Require(!archive.Staged && archive.Seed==source.Recipe.Seed && archive.StartTick==source.StartTick &&
                archive.EndTick==source.EndTick,"Synthetic combat archive changed its natural setup or terminal cut");
            CheckCombatArchiveOrders(archive,source.Orders,source.Inputs);
            var bytes=archive.Encode();
            var folder=ScenarioFiles.DirectoryFor(Path.Combine(ScenarioFiles.NewFolder("fixture-candidates",outputRoot),fixture));
            ScenarioFiles.Save(Path.Combine(folder,"original.rcm"),bytes);
            if(contactBytes!=null) ScenarioFiles.Save(Path.Combine(folder,"contact.rcm"),contactBytes);
            ScenarioFiles.Save(Path.Combine(folder,"deposits.json"),
                ScenarioFiles.Read(Path.Combine(CombatFixtureFolder(fixture),"deposits.json"),1<<20));
            ScenarioFiles.Write(folder,"source.json",source with
            {
                Sha256=ScenarioFiles.Hash(bytes).ToLowerInvariant(), ExpectedFinalFingerprint=archive.FinalFingerprint,
                Contact=contactSource
            });
            return folder;
        }

        private static MatchCursor VerifyPaidImpactEvents(RecordedMatch impact,CombatArchiveSource evidence)
        {
            var expected=evidence.Events ?? throw new InvalidDataException("Missing expected paid impacts.");
            Require(expected.Length==4 && expected.Where(e=>e.Phase==nameof(RidgeEventPhase.Impact)).Count(e=>
                e.Target==21 && e.Outcome==nameof(RidgeImpactOutcome.ZeroHull) && e.Damage==0 &&
                e.Repaired==0 && !e.Lethal)==2 && expected[^1].Tick+1==impact.EndTick,
                "Paid impact expectations lost the two zero-hull hits and their final tick.");
            var end=new MatchCursor(impact);
            end.Advance(impact.EndTick,impact.InputCount);
            for(int seat=0;seat<end.VerifiedGame.SeatCount;seat++)
                Require(end.Observe(seat).Events.Where(e=>e.Phase is RidgeEventPhase.Launch or RidgeEventPhase.Impact)
                    .Select(CombatArchiveEvent.From).SequenceEqual(expected),$"Paid impact order or links changed for seat {seat}.");
            return end;
        }

        // A mismatched simulation word alone invalidates an issue note.
        private static void CombatIssues(string folder)
        {
            const string fixture="combat-archive-issues";
            const int inputs=15;
            var (impact,evidence)=CombatArchiveInput(fixture,nameof(CombatIssues),inputs);
            CheckCombatArchiveSource(fixture,nameof(CombatIssues),inputs,evidence);
            Require(evidence.Recipe.Owner=="DuelChecks.CaptureImpact" && evidence.Recipe.Seat==0 && evidence.Recipe.Tie==false &&
                impact.Inputs.Count(i=>i.Seat==0 && i.Order.Action==Maneuver.Train &&
                i.Order.X==(int)Hull.Heavy)==1 && impact.Inputs.Count(i=>i.Seat==1 &&
                i.Order.Action==Maneuver.March && i.Order.Unit==16)==1,
                "Missing paid Heavy or opposing Guard approach in the issue archive.");
            var end=VerifyPaidImpactEvents(impact,evidence);
            var replay=end.VerifiedGame;
            var expected=evidence.Events!;
            var quiet=impact.Window(0,0,0,0);
            var library=new MatchLibrary(Path.Combine(folder,"issues"));
            static string Serialize(MatchIssue issue) => JsonSerializer.Serialize(issue,
                new JsonSerializerOptions { IncludeFields=true, IgnoreReadOnlyProperties=true });
            static MatchIssue Note(MatchCursor cursor) => new MatchIssue(
                cursor.Observe(0),0,Array.Empty<int>(),0,IssueTest.None,cursor.Applied);
            var opening=quiet.Open(quiet.EndTick,quiet.InputCount);
            string id=library.StageIssue(quiet);
            var wrong=Note(opening);
            wrong.simulation=Duel.SimulationVersion-1;
            Require(wrong.eventSerial==0,"Expected quiet issue control");
            RejectRecording(()=>library.FinishIssue(id,wrong,Serialize),"quiet issue from another simulation");
            Require(wrong.sourceSha256=="" && wrong.finalFingerprint=="","Assigned a mismatched archive");
            library.FinishIssue(id,Note(opening),Serialize);

            // Reuse the paid, unstaged pilot to check the actual private export.
            var note=Note(end);
            string key=library.StageIssue(impact);
            library.FinishIssue(key,note,Serialize);
            string exported=Path.Combine(folder,MatchLibrary.IssueFolder,key);
            using var json=JsonDocument.Parse(File.ReadAllText(Path.Combine(exported,"issue.json")));
            var fields=json.RootElement;
            static IEnumerable<CombatArchiveEvent> Impacts(JsonElement rows,bool issue)
            {
                foreach(var row in rows.EnumerateArray())
                {
                    JsonElement Field(string name)=>row.GetProperty(issue ? char.ToLowerInvariant(name[0])+name[1..] : name);
                    if(Field("Phase").GetString()!=nameof(RidgeEventPhase.Impact)) continue;
                    yield return new CombatArchiveEvent(Field("Tick").GetInt32(),Field("Serial").GetInt64(),
                        Field("Source").GetInt32(),Field("Target").GetInt32(),Field("LaunchSerial").GetInt64(),
                        nameof(RidgeEventPhase.Impact),Field("Outcome").GetString()!,Field("Damage").GetInt32(),
                        Field("Repaired").GetInt32(),Field("Lethal").GetBoolean());
                }
            }
            var hits=expected.Where(e=>e.Phase==nameof(RidgeEventPhase.Impact)).ToArray();
            Require(fields.GetProperty("simulation").GetInt32()==Duel.SimulationVersion &&
                fields.GetProperty("tick").GetInt32()==impact.EndTick && fields.GetProperty("applied").GetInt32()==impact.InputCount &&
                fields.GetProperty("finalFingerprint").GetString()==impact.FinalFingerprint &&
                string.Equals(fields.GetProperty("sourceSha256").GetString(),ScenarioFiles.Hash(
                    ScenarioFiles.Read(Path.Combine(exported,"match.rcm"))),StringComparison.OrdinalIgnoreCase) &&
                Impacts(fields.GetProperty("events"),true).SequenceEqual(hits),"Issue lost the exact zero-hull hits or rules.");
            using var recent=JsonDocument.Parse(ScenarioFiles.Json(ScenarioFiles.Recent(impact,replay)));
            Require(recent.RootElement.GetProperty("simulation").GetInt32()==fields.GetProperty("simulation").GetInt32() &&
                Impacts(recent.RootElement.GetProperty("seats")[0].GetProperty("events"),false).SequenceEqual(hits),
                "Failure diagnostics lost the exact zero-hull hits.");
            var full=replay.AudienceView();
            var rows=full.Events.ToArray();
            var shot=expected.Single(e=>e.Phase==nameof(RidgeEventPhase.Launch) && e.Serial==hits[^1].LaunchSerial);
            var publicLaunch=rows.Single(e=>e.Phase==RidgeEventPhase.Launch && e.Tick==shot.Tick && e.Source==shot.Source);
            int index=Array.FindIndex(rows,e=>e.Tick==hits[^1].Tick && e.Target==hits[^1].Target &&
                e.LaunchSerial==publicLaunch.Serial && e.Outcome==RidgeImpactOutcome.ZeroHull);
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
            var item=new BattleEvent {
                Tick=game.Tick, Serial=(long)uint.MaxValue+2,
                Source=-1, Target=1, X=600, Y=-700, TX=600, TY=-700, Damage=1,
                Outcome=RidgeImpactOutcome.Hull, Phase=RidgeEventPhase.Impact,
                Z=800, TZ=800, LaunchSerial=(long)uint.MaxValue+1
            };
            using var bytes=new MemoryStream();
            using var w=new BinaryWriter(bytes);
            w.Write(1);
            w.Write(item.Serial);
            w.Write(item.Tick); w.Write(item.Source); w.Write(item.Target);
            w.Write(item.X); w.Write(item.Y); w.Write(item.TX); w.Write(item.TY);
            w.Write(item.Damage); w.Write(item.Repaired); w.Write(item.Lethal);
            w.Write((byte)item.Outcome);
            w.Write((byte)item.Phase); w.Write(item.LaunchSerial); w.Write(item.Z); w.Write(item.TZ);
            var expected=bytes.ToArray();
            Require(game.WriteArchiveEvents(item).SequenceEqual(expected) && game.ReadArchiveEvent(expected).Equals(item),
                "Wrong saved event grammar");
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
            const string span="projectile-wide-fence";
            int started=game.Tick;
            using(Scenario.TimedGameplay(game,span))
            {
                Require(game.Apply(0,Ready) && game.Apply(1,Ready),"Wide cursor deployment");
                game.Step();
            }
            ObserveProjectileOpening(game,span,started);
            game.StageArchiveFence(retired);
            game.ServiceNotice(0);
            var ground=game.CheckpointTerrain.DepositGround();
            var tape=record.Freeze().Export(ground);
            var clip=RecordedMatch.Read(tape.Window(game.Tick,game.Tick,ground).Encode(),game.Scale,
                out var decodedGround);
            var restored=Scenario.VerifyHistory(clip,null,decodedGround).VerifiedGame;
            var service=restored.EventsSince(0,retired);
            Require(clip.Staged && clip.Timeline.Knowledge.WindowBytes>0 &&
                restored.SaveState().SequenceEqual(game.SaveState()) && service.Through==retired+1 &&
                service.Revoked==retired && service.Events.Single().Serial==retired+1 &&
                restored.AudienceView().EventSerial==retired+1 && restored.View(1).EventSerial==0,
                "Wide cursor changed through checkpoint, clip or private observation");

            string Script(string otherSerial) =>
                "{\"version\":3,\"tick\":" + clip.EndTick.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                ",\"steps\":[{\"expect\":{\"view.EventSerial\":4294967297}},{\"perspective\":1}," +
                "{\"expect\":{\"view.EventSerial\":" + otherSerial + "}}]}";
            var verified=ScenarioScript.Run(Script("0"),clip);
            Require(verified.FinalFingerprint==clip.FinalFingerprint,
                "Event serial predicates changed the replay cut");

            try
            {
                ScenarioScript.Run(Script("4294967297"),clip);
                throw new Exception("Private event serial leaked into the other seat");
            }
            catch(InvalidOperationException error) when (error.Message.Contains(
                "view.EventSerial expected eq 4294967297, actual 0",StringComparison.Ordinal)) { }

            Require(ScenarioScript.Assertions(Script("9223372036854775807"))==2, "Last event serial refused");
            foreach(string value in new[]{"-1","9223372036854775808","1.0","true"})
            {
                try
                {
                    ScenarioScript.Assertions(Script(value));
                    throw new Exception("Accepted invalid event serial "+value);
                }
                catch(InvalidDataException error) when (error.Message.Contains(
                    "expected a nonnegative 64-bit event serial",StringComparison.Ordinal)) { }
            }
        }

        // Use legal placement and hold orders on a fresh surveyed opening.
        // The minimum launch speed leaves a multi-tick mid-flight cut.
        private const int WestTransitGuard=17, EastTransitGuard=16;
        private const string GuardApproachFixture="combat-archive-live-flight-approach";

        private static RidgeConfig GuardTransitRules()
        {
            var speedSetting=Enumerable.Range(0,RidgeConfig.Count).Select(i=>RidgeConfig.Setting(i))
                .Single(setting=>setting.Key=="speedPercent");
            return CapacityRules(("startAlloy",310),("weatherTicks",0),("speedPercent",speedSetting.Max));
        }

        internal static RecordedMatch LegalGuardTransit(Action<Duel>? observe=null) =>
            CaptureLegalGuardTransit(RidgeMap.Generate(ScenarioRules.DefaultSeed),observe).Contact;

        private static (RecordedMatch Approach,RecordedMatch Contact) CaptureLegalGuardTransit(RidgeMap map,
            Action<Duel>? observe=null)
        {
            var config=GuardTransitRules();
            var (game,stands)=GuardEncounter.Opening(map,config,WestTransitGuard,EastTransitGuard);
            RecordedMatch opening;
            // Preserve every order of the paid approach. Only the short
            // post-contact window needs a checkpoint on every tick.
            using(var approach=Scenario.Record(game,watch:true,seed:ScenarioRules.DefaultSeed))
            {
                GuardEncounter.Approach(game,WestTransitGuard,EastTransitGuard,chosen:stands);
                opening=approach.Capture();
                Require(!opening.Staged && opening.StartTick==0 && opening.EndTick==game.Tick &&
                    opening.InputCount==6 && opening.Inputs.All(i=>i.Origin==InputOrigin.Player && i.Accepted),
                    "Guard approach was staged or not fully accepted");
            }
            return (opening,RecordGuardContact(game,config,map.Code,observe));
        }

        private static RecordedMatch RecordGuardContact(Duel game,RidgeConfig config,string board,Action<Duel>? observe)
        {
            int contact=game.Tick;
            var openingView=FlightArchiveSample(game);
            using var history=Scenario.Record(game,1,1,watch:true,seed:ScenarioRules.DefaultSeed);
            Order(game,0,Maneuver.Attack,WestTransitGuard,EastTransitGuard);
            Order(game,1,Maneuver.Attack,EastTransitGuard,WestTransitGuard);
            // One launch, a level shot's full range and two quiet ticks.
            int speed=game.GuardSpeedMmPerSecond;
            int ticks=1+(game.Config.Range(Hull.Patrol)*Duel.Rate+speed-1)/speed+2;
            for(int i=0;i<ticks;i++)
            {
                game.Step();
                observe?.Invoke(game);
            }
            var tape=history.Capture();
            Require(!tape.Staged && tape.InputCount==2 && tape.StartTick==contact && tape.EndTick==contact+ticks &&
                tape.Inputs.All(i=>i.Origin==InputOrigin.Player && i.Accepted) &&
                game.BoardCode==board && game.Config.Equals(config),
                $"Unexpected Guard contact {game.BoardCode}/{game.Config.Digest}, {tape.InputCount} inputs, tick {game.Tick}");
            // Starting the second journal must retain what each seat learned
            // on the approach, even before the two new orders are applied.
            var reopened=RecordedMatch.Decode(tape.Encode());
            Require(reopened.Timeline.Knowledge.WindowBytes>0 && reopened.InputCount==2,
                "Missing Guard approach knowledge or attack orders");
            CheckFlightArchiveSample(openingView,reopened.Fork(contact,0),"late archive opening");
            return tape;
        }

        private static void CheckGuardContactMarks(RecordedMatch tape,CombatContactSource source)
        {
            CheckCombatArchiveOrders(tape,source.Orders,2);
            Require(tape.StartTick==source.StartTick && tape.EndTick==source.EndTick &&
                tape.Marks.Length==source.Marks.Length && tape.Marks.Zip(source.Marks,(actual,expected)=>
                    actual.HasState && actual.Tick==expected.Tick && actual.Applied==expected.Applied &&
                    string.Equals(RecordedMatch.Hex(actual.Hash),expected.Fingerprint,StringComparison.OrdinalIgnoreCase)).All(same=>same),
                "The exact two-shot contact or a per-tick flight state changed.");
        }

        private static (RecordedMatch Approach,Duel Contact,CombatContactSource Expected) OpenGuardArchive()
        {
            var (approach,source)=CombatArchiveInput(GuardApproachFixture,nameof(LiveFlightArchive),6);
            var expected=source.Contact ?? throw new InvalidDataException("Missing the original Guard contact window.");
            Require(source.Recipe.Owner=="DuelChecks.LegalGuardTransit" && source.Recipe.WestGuard==WestTransitGuard &&
                source.Recipe.EastGuard==EastTransitGuard && expected.OriginalArchive.Length>0,
                "The Guard approach has the wrong recipe or original contact.");
            var bytes=ScenarioFiles.Read(Path.Combine("Tests","Fixtures","Scenarios",GuardApproachFixture,"contact.rcm"));
            Require(string.Equals(ScenarioFiles.Hash(bytes),expected.Sha256,StringComparison.OrdinalIgnoreCase),
                "The Guard contact archive differs from its simulator source.");
            var contact=RecordedMatch.Decode(bytes);
            CheckGuardContactMarks(contact,expected);
            Require(contact.Timeline.Knowledge.WindowBytes>0 && contact.Seed==approach.Seed &&
                contact.StartTick==approach.EndTick && RecordedMatch.Hex(contact.Marks[0].Hash)==approach.FinalFingerprint,
                "The original contact did not preserve terminal approach state and knowledge.");
            var cursor=contact.Open(contact.StartTick,0);
            var game=cursor.VerifiedGame;
            var config=GuardTransitRules();
            Require(cursor.RestoredTick==approach.EndTick && cursor.Tick==approach.EndTick && cursor.Applied==0 &&
                !game.Solo && game.Participants.Paired && game.AllActiveSeatsReady && game.AudienceView().EventSerial==0 &&
                game.GuardSpeedMmPerSecond==Duel.GuardProjectileSpeed.Min && game.Config.Equals(config) &&
                game.CheckpointSurvey.MatchesDraw(ScenarioRules.DefaultSeed,false,config.CoverCount),
                "The Guard approach lost its legal first-contact cursor or launch rules.");
            for(int seat=0;seat<game.SeatCount;seat++)
            {
                int actor=seat==0 ? WestTransitGuard : EastTransitGuard;
                int target=seat==0 ? EastTransitGuard : WestTransitGuard;
                var march=approach.Inputs.Single(i=>i.Seat==seat && i.Order.Action==Maneuver.March);
                var view=cursor.Observe(seat);
                var guard=view.ReportedContact(actor);
                var rival=view.ReportedContact(target);
                Require(march.Order.Unit==actor && guard!=null && guard.Seat==seat && guard.Kind==Hull.Patrol &&
                    guard.Fire==FirePolicy.Hold && At(guard,(march.Order.X,march.Order.Y)) && rival!=null &&
                    rival.Health>0 && view.Layout.FireLine(guard.X,guard.Y,rival.X,rival.Y),
                    "The Guard approach changed the assigned stands, fire policy or mutual contact.");
            }
            return (approach,game,expected);
        }

        // The explicit input verifier proves the full producer history once.
        // Ordinary flight cases restore directly at the independent contact mark.
        internal static void VerifyCombatArchiveApproach()
        {
            var (approach,contact,_)=OpenGuardArchive();
            VerifyCombatArchiveApproach(approach,contact);
        }

        private static void VerifyCombatArchiveApproach(RecordedMatch approach,Duel contact)
        {
            var cursor=new MatchCursor(approach);
            cursor.Advance(approach.EndTick,approach.InputCount);
            Require(cursor.Applied==approach.InputCount && cursor.Tick==approach.EndTick && cursor.RestoredTick==0,
                "Guard approach verification skipped the original accepted commands.");
            var live=cursor.VerifiedGame;
            CheckFlightArchiveSample(FlightArchiveSample(live),contact,"verified approach contact");
            static MatchKnowledge Window(Duel game) => MatchKnowledge.Window(game,MatchRecording.Checkpoint(game,0));
            Require(Window(live).SameWindow(Window(contact)),"Guard contact lost original authorized knowledge.");
        }

        private static (byte[] state,string full,byte[] west,byte[] east) FlightArchiveSample(Duel game)
        {
            var state=game.SaveState();
            Require(state.SequenceEqual(game.PlainCheckpoint()),"Buffered and direct checkpoint fields differ");
            return (state,RidgeWatchWorkload.ObservationHash(game.AudienceView()),
                ObservationBytes(game.View(0)),ObservationBytes(game.View(1)));
        }

        private static void CheckFlightArchiveSample(
            (byte[] state,string full,byte[] west,byte[] east) expected,Duel game,string path)
        {
            static string Difference(byte[] a,byte[] b)
            {
                int count=Math.Min(a.Length,b.Length),i=0;
                while(i<count && a[i]==b[i])i++;
                return $"{i} of {a.Length}/{b.Length} bytes";
            }

            var actual=FlightArchiveSample(game);
            string where=$"Guard {path} at {game.Tick}";
            Require(expected.state.AsSpan().SequenceEqual(actual.state),
                $"{where} changed canonical state at {Difference(expected.state,actual.state)}");
            Require(expected.full==actual.full,$"{where} changed the Full audience");
            Require(expected.west.AsSpan().SequenceEqual(actual.west),
                $"{where} changed the west report at {Difference(expected.west,actual.west)}");
            Require(expected.east.AsSpan().SequenceEqual(actual.east),
                $"{where} changed the east report at {Difference(expected.east,actual.east)}");
        }

        // A clip made after a segment must carry both shots. Starting the
        // clip here prevents a reader silently recreating missing
        // rounds by replaying the commands or loading a later checkpoint.
        private static void LiveFlightArchive(string folder)
        {
            var live=new List<(byte[] state,string full,byte[] west,byte[] east)>();
            int cut=-1;
            var (_,contact,original)=OpenGuardArchive();
            Scenario.StartTimedGameplay(contact);
            var tape=RecordGuardContact(contact,GuardTransitRules(),contact.BoardCode,game=>{
                var full=game.AudienceView();
                if(cut<0 && full.Events.Count(e=>e.Tick==game.Tick && e.Phase==RidgeEventPhase.Segment)==2 &&
                    !full.Events.Any(e=>e.Phase is RidgeEventPhase.Impact or RidgeEventPhase.Expire))
                    cut=game.Tick;
                if(cut>=0) live.Add(FlightArchiveSample(game));
            });
            CheckGuardContactMarks(tape,original);
            Require(cut>0 && cut<tape.EndTick,"Missing simultaneous in-flight cut");
            // The last live round ends with Full and each seat's launch link.
            // A newer segment is within the cursor and still strictly ordered,
            // but it cannot stand in for that launch.
            var intact=live[0].state;
            var inFlight=Duel.RestoreState(intact);
            var relabelled=(byte[])intact.Clone();
            BinaryPrimitives.WriteInt32LittleEndian(relabelled.AsSpan(2*sizeof(int)),Duel.SimulationVersion-1);
            RejectRecording(()=>Duel.RestoreState(relabelled),"flight relabelled with retired combat rules");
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
                    CheckFlightArchiveSample(expected,cursor.VerifiedGame,cursor==reader ? "clip" : "seek");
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
                Require(!bad.ValidPayload(),"Zero launch bearing");
                bad.BoreY=short.MinValue;
                Require(!bad.ValidPayload(),"Unrepresentable launch bearing");
                bad.BoreX=bad.BoreY=short.MaxValue;
                Require(!bad.ValidPayload(),"Oversized launch bearing");
                bad=span;
                bad.BoreX=1;
                Require(!bad.ValidPayload(),"Nonlaunch exposed a bearing");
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
                Require(bad[index].ValidPayload(),"invalid terminal control row");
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
            Console.WriteLine($"PASS legal Guard solo save at {cut}, clip, seek and both seats through {tape.EndTick}, impacts {ends[0].Tick}/{ends[1].Tick}");
        }

        // This tests persistence and audience scope, independently of the
        // physical exposure and repair checks. Start at a played deployment.
        // Stage one field only so a missing condition cannot hide behind
        // a different posture, health, clock or event cursor.
        private static void BracedArchive(RecordedMatch candidate,MatchLibrary library,RidgeMap ground)
        {
            var saved=library.Store("Brace condition",candidate);
            var loaded=new MatchLibrary(library.Folder).Read(saved.Id);
            var game=Scenario.VerifyHistory(loaded,null,ground).VerifiedGame;
            Require(!loaded.Staged && saved.CanResume && loaded.Encode().SequenceEqual(candidate.Encode()) &&
                game.GuardSpeedMmPerSecond==candidate.GuardSpeedMmPerSecond, "Lost saved contact or speed");
            var full=game.AudienceView();
            var note=new MatchIssue(game.View(0),0,Array.Empty<int>(),0,IssueTest.None,loaded.InputCount);
            const int simulation=2*sizeof(int);
            var untouched=game.SaveState();
            string quiet=RidgeWatchWorkload.ObservationHash(full);
            string geometry=RidgeScaleData.GroundedGeometry;
            var stale=(byte[])untouched.Clone();
            ReplaceGeometry(stale);
            RejectRecording(()=>Duel.RestoreState(stale),"foreign contact geometry");
            int last=Array.FindLastIndex(candidate.Marks,m=>m.State!=null && m.Tick>0);
            Require(last>0,"Missing later checkpoint");
            var mark=candidate.Marks[last];
            var bytes=mark.State!.ToArray();
            ReplaceGeometry(bytes);
            candidate.Marks[last]=new MatchMark(mark.Tick,mark.Applied,MatchRecording.Fingerprint(bytes),bytes);
            try
            {
                RejectRecording(()=>RecordedMatch.Decode(candidate.Encode()),"stale geometry in a later mark");
                RejectRecording(()=>library.Store("Stale",candidate),"save with stale geometry");
            }
            finally { candidate.Marks[last]=mark; }

            // A summary can be read without decoding the game. Substitute
            // the other fit in just the private test file's header.
            string file=Directory.GetFiles(library.Folder,saved.Id+".*").Single();
            var initial=File.ReadAllBytes(file);
            var changed=(byte[])initial.Clone();
            int size=BinaryPrimitives.ReadInt32LittleEndian(changed);
            ReplaceGeometry(changed.AsSpan(sizeof(int),size));
            SHA256.HashData(changed.AsSpan(sizeof(int),size),changed.AsSpan(sizeof(int)+size));
            try
            {
                File.WriteAllBytes(file,changed);
                Require(library.List().Single(e=>e.Id==saved.Id).Error.Length>0,"Listed a stale contact profile as playable");
                RejectRecording(()=>library.Read(saved.Id),"stale summary geometry");
            }
            finally { File.WriteAllBytes(file,initial); }

            Require(note.simulation==Duel.SimulationVersion && note.aimRevision==RidgeMountGeometry.AimRevision &&
                note.patrolGeometry==geometry && note.guardSpeedMmPerSecond==game.GuardSpeedMmPerSecond,
                "Issue lost flight identity");
            note.patrolGeometry=LaunchGeometry;
            RejectRecording(()=>note.Bind(loaded,"stale"),"issue with foreign geometry");
            note.patrolGeometry=geometry;
            note.Bind(loaded,"right");
            foreach(var report in new[]{ScenarioFiles.Summary(loaded),ScenarioFiles.Recent(loaded,game)})
            {
                using var details=JsonDocument.Parse(ScenarioFiles.Json(report));
                Require(details.RootElement.GetProperty("patrolGeometry").GetString()==geometry &&
                    details.RootElement.GetProperty("simulation").GetInt32()==Duel.SimulationVersion,"Inspector changed contact profile");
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
            var opened=Duel.RestoreState(damaged,game.Scale,ground);
            Require(opened.SaveState().SequenceEqual(damaged) &&
                opened.View(0).ReportedContact(id)!.Detail.DamagedBraces==GuardBrace.Both,"Packed Patrol lost both brace flags");
            var bad=(byte[])damaged.Clone();
            bad[flag]=4;
            RejectRecording(()=>Duel.RestoreState(bad),"unassigned actor condition bit");
            bad=(byte[])damaged.Clone();
            foreach(int invalid in new[]{Duel.SimulationVersion-1,Duel.SimulationVersion+1,256+Duel.SimulationVersion})
            {
                BinaryPrimitives.WriteInt32LittleEndian(bad.AsSpan(simulation),invalid);
                RejectRecording(()=>Duel.RestoreState(bad),$"brace on retired or unknown simulation {invalid}");
            }
            var wrong=Duel.RestoreState(untouched,game.Scale,ground);
            wrong.StageArchivedBraces(game.View(0).Units.First(u=>u.Seat==0 && u.Kind==Hull.Worker).Id,GuardBrace.Port);
            RejectRecording(()=>wrong.SaveState(),"saving worker brace");

            int damagedAt=record.InputCount;
            game.StageArchivedBraces(id,GuardBrace.None);
            var (staged,cursor)=Scenario.ReplayExport(game,record,ground);
            Require(staged.Staged && staged.InputCount==damagedAt+1,"Missing condition-only staged control");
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
            ReplaceGeometry(fixture);
            RejectRecording(()=>RecordedMatch.Read(staged.Encode()),"same-width fixture changed contact rules");
            Console.WriteLine("PASS condition save, mismatched geometry refusal, staged same-tick condition, Full and hidden seat");
        }

        // A shot aimed beyond its 3D lifetime must never pass as a current launch.
        private const int PreviousAimRevision=FittedAimRevision-1;

        internal sealed record ProjectileFlightArchiveInputs(int Tick);

        internal static (Duel Game,ProjectileFlightArchiveInputs Inputs) AuthorProjectileFlightArchive()
        {
            const int seed=ScenarioRules.DefaultSeed;
            var geometry=Scenario.Situation.Proposals(RidgeMap.Generate(seed));
            var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,solo:true,
                survey:geometry,guardProjectileSpeed:Duel.GuardProjectileSpeed.Min);
            Scenario.Record(game,MatchRecording.DefaultSnapshotEvery,MatchRecording.DefaultFingerprintEvery,
                watch:true,seed:seed);
            Require(game.Apply(0,Ready) && game.Apply(1,Ready),"Flight archive deployment");
            Advance(game,Duel.Rate);
            return (game,new ProjectileFlightArchiveInputs(game.Tick));
        }

        internal static bool AtProjectileFlightArchiveCut(Duel game,ProjectileFlightArchiveInputs inputs)
        {
            const int seed=ScenarioRules.DefaultSeed;
            return inputs.Tick==Duel.Rate && game.Tick==inputs.Tick && game.Map==Arena.Ridge &&
                game.Solo && !game.Paused && game.CanWatch && !game.StagedSource && game.AllActiveSeatsReady &&
                game.Winner==RidgeOutcome.Playing && game.ActiveMask==game.Participants.All &&
                game.Participants.SameAs(RidgeRoster.Pair(Side.Custodians,Side.FarShore,true)) &&
                game.Config.Equals(RidgeConfig.Standard) && game.SourceSeed==seed &&
                game.CheckpointTerrain.MatchesDraw(seed,false,game.Config.CoverCount) &&
                game.GuardSpeedMmPerSecond==Duel.GuardProjectileSpeed.Min && game.GuardRoundsForCheck()==0 &&
                game.View(0).EventSerial==0 && game.AudienceView().EventSerial==0;
        }

        internal static void VerifyProjectileFlightArchiveHistory(Duel game,RecordedMatch cut)
        {
            if(cut.StartTick!=0 || cut.EndTick!=game.Tick || cut.Staged || cut.Seed!=ScenarioRules.DefaultSeed ||
                cut.GuardSpeedMmPerSecond!=Duel.GuardProjectileSpeed.Min ||
                cut.SnapshotEvery!=MatchRecording.DefaultSnapshotEvery ||
                cut.FingerprintEvery!=MatchRecording.DefaultFingerprintEvery ||
                cut.InputCount!=RidgeCapacity.PairedSeats)
                throw new InvalidDataException("Changed projectile archive setup history.");
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                var ready=cut.Input(seat);
                if(ready.Tick!=0 || ready.Seat!=seat || ready.Origin!=InputOrigin.Player ||
                    !ready.Accepted || !ready.Order.Same(Ready))
                    throw new InvalidDataException("Missing original flight archive deployment.");
            }
        }

        private static void ObserveProjectileOpening(Duel game,string span,int started) =>
            Scenario.ObserveOutcome(span,new { Compact=game.CheckpointSurvey.Span!=0,
                Speed=game.GuardSpeedMmPerSecond, Started=started, Ended=game.Tick });

        // Quiet legal orders expose metadata drift even before any Patrol
        // shoots. Keep this with the archive reader when launch fields change.
        private static void ProjectileArchive(string folder)
        {
            var speed=Duel.GuardProjectileSpeed;
            var relief=RidgeMap.Generate(ScenarioRules.DefaultSeed);
            Duel Start(RidgeMap map,int? value=null) =>
                new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,solo:true,survey:map,guardProjectileSpeed:value);
            static void Refuse(Func<Duel> start,string field)
            {
                try { start(); }
                catch(ArgumentException error) when(error.ParamName==field) { return; }
                throw new Exception("Admitted invalid projectile setup");
            }
            // A positive fitted port can still lack a usable arc.
            var collapsed=RidgeScale.Default.With(new RidgeScaleEdit("FS-Patrol",height:3));
            Refuse(()=>Start(relief.WithScale(collapsed)),"survey");
            foreach(int bad in new[]{speed.Min-speed.Step,speed.Min+1,speed.Max+speed.Step})
                Refuse(()=>Start(relief,bad),"guardProjectileSpeed");
            using var json=JsonDocument.Parse(ScenarioRules.Describe(RidgeConfig.Standard,speed.Key,null));
            var fit=RidgeScaleData.GroundedGeometry;
            Require(fit!=LaunchGeometry && fit.Length==LaunchGeometry.Length &&
                fit.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f') &&
                json.RootElement.GetProperty("patrolGeometry").GetString()==fit, "Wrong contact geometry in rules");
            var field=json.RootElement.GetProperty("fields")[0];
            Require(field.GetProperty("initial").GetInt32()==speed.Initial &&
                !field.GetProperty("live").GetBoolean() && field.GetProperty("unit").GetString()?.Trim()=="mm/s" &&
                json.RootElement.GetProperty("aimRevision").GetInt32()==RidgeMountGeometry.AimRevision,
                "Launch rules lost launch scope or geometry");

            RecordedMatch Played(RidgeMap map,string span,int? value=null)
            {
                var game=Start(map,value);
                using var record=game.Record(1,1,watch:true);
                int started=game.Tick;
                using(Scenario.TimedGameplay(game,span))
                {
                    Require(game.Apply(0,Ready) && game.Apply(1,Ready),"Projectile control deployment");
                    game.Step();
                }
                ObserveProjectileOpening(game,span,started);
                return record.Freeze().Export(game.CheckpointTerrain.DepositGround());
            }
            // Reuse the same exact private geology as the minimum-speed
            // witness so the speed-only comparison has one authority.
            var authority=Scenario.Situation.Proposals(relief);
            var usual=Played(authority,"projectile-wide-initial");
            var fast=Played(authority,"projectile-wide-maximum",speed.Max);
            ArchiveEventGrammar(fast.Timeline.Open(fast.Timeline.End,authority).VerifiedGame);
            WideArchiveFence(Start(authority));
            var (flying,_)=Scenario.Situation.Load<ProjectileFlightArchiveInputs>("combat-archive-projectile-flight",
                startGameplay:false);
            Require(flying.CheckpointTerrain.SameSurvey(authority) &&
                flying.CheckpointTerrain.SameDeposits(authority),"Flight archive changed the speed comparison survey.");
            using(var ledger=flying.Recording!)
            {
                flying.CheckArchiveFlights();
                var (flightClip,flightEnd)=Scenario.ReplayExport(flying,ledger,authority);
                Require(flightClip.Staged && flightEnd.VerifiedGame.SaveState().SequenceEqual(flying.SaveState()),
                    "Replaying a staged ledger changed a flight");
            }
            Require(usual.GuardSpeedMmPerSecond==speed.Initial && fast.GuardSpeedMmPerSecond==speed.Max,
                "Record selected the wrong projectile speed");
            var library=new MatchLibrary(Path.Combine(folder,"transit"));
            var saved=library.Store("Fast projectiles",fast);
            var entry=library.List().Single();
            var match=library.Read(saved.Id);
            var end=Scenario.VerifyHistory(match,null,authority).VerifiedGame;
            Require(entry.GuardSpeedMmPerSecond==speed.Max &&
                match.Timeline.Open(match.Timeline.At(0,0),authority).VerifiedGame.GuardSpeedMmPerSecond==speed.Max &&
                end.GuardSpeedMmPerSecond==speed.Max &&
                end.View(0).GuardSpeedMmPerSecond==speed.Max && end.View(1).GuardSpeedMmPerSecond==speed.Max &&
                end.AudienceView().GuardSpeedMmPerSecond==speed.Max &&
                match.Encode().SequenceEqual(fast.Encode()),"Resume or seek changed the launch profile");
            BracedArchive(fast,library,authority);
            var quiet=usual.Timeline.Open(usual.Timeline.At(0,0),authority).VerifiedGame;
            var other=fast.Timeline.Open(fast.Timeline.At(0,0),authority).VerifiedGame;
            var normalized=other.SaveState();
            ChangeSpeed(normalized,speed.Initial);
            Require(normalized.AsSpan().SequenceEqual(quiet.SaveState()),
                "Projectile speed control changed another opening input");
            Require(RidgeWatchWorkload.ObservationHash(quiet.AudienceView())!=
                RidgeWatchWorkload.ObservationHash(other.AudienceView()),"Watch ignored a speed-only change");
            var note=new MatchIssue(quiet.View(0),0,Array.Empty<int>(),0,IssueTest.None,0);
            RejectRecording(()=>note.Bind(fast.Window(0,0,authority,first:0,last:0),"wrong"),"issue bound to a different speed");
            var window=usual.Window(0,0,authority,first:0,last:0);
            int revision=note.aimRevision;
            note.aimRevision=PreviousAimRevision;
            RejectRecording(()=>note.Bind(window,"stale"),"stale aim issue with current recording");
            note.aimRevision=revision;
            // Keep the short code unchanged while altering both halves of
            // the full generated survey stamp by the same amount.
            ulong stamp=quiet.CheckpointSurvey.SurveyStamp;
            note.surveyStamp=(stamp^0x0000000100000001UL).ToString("X16");
            RejectRecording(()=>note.Bind(window,"stale"),"different issue survey with matching short code");
            note.surveyStamp=stamp.ToString("X16");
            note.Bind(window,"right");
            Require(note.boardVersion==RidgeMap.Version && note.aimRevision==RidgeMountGeometry.AimRevision &&
                note.guardSpeedMmPerSecond==speed.Initial && note.patrolGeometry==fit,
                "Lost projectile profile in issue");

            var compact=RidgeMap.Generate(ScenarioRules.DefaultSeed,true);
            var coast=Played(compact,"projectile-compact-maximum",speed.Max);
            var savedCoast=library.Store("Compact",coast);
            var reopened=library.Read(savedCoast.Id,out var compactRead);
            var compactGround=compactRead.VerifiedGame.CheckpointTerrain.DepositGround();
            var headland=Scenario.VerifyHistory(reopened,null,compactGround).VerifiedGame;
            SeatPacket(headland.View(0),out var packet);
            Require(saved.Board==relief.Code && savedCoast.Board==compact.Code && saved.Board!=savedCoast.Board &&
                end.View(0).Layout.SameSurvey(relief) && headland.View(0).Layout.SameSurvey(compact) &&
                packet.Layout.SameSurvey(compact) && reopened.Encode().SequenceEqual(coast.Encode()),
                "Lost exact survey on restore or publication");
            using var summary=JsonDocument.Parse(ScenarioFiles.Json(ScenarioFiles.Summary(reopened)));
            var fields=summary.RootElement;
            Require(fields.GetProperty("BoardVersion").GetInt32()==RidgeMap.Version &&
                fields.GetProperty("BoardCode").GetString()==compact.Code &&
                fields.GetProperty("aimRevision").GetInt32()==RidgeMountGeometry.AimRevision &&
                fields.GetProperty("patrolGeometry").GetString()==fit &&
                fields.GetProperty("guardSpeedMmPerSecond").GetInt32()==speed.Max,
                "Recording summary lost survey or launch profile");

            // Corrupt inner data while regenerating the outer digests. The
            // alternate valid speed must also fail on a skipped mark or edit.
            static void ChangeSpeed(byte[] state,int value) => BinaryPrimitives.WriteInt32LittleEndian(
                state.AsSpan(GeometryOffset(state)+RidgeScaleData.GroundedGeometry.Length),value);
            static void ChangeRevision(byte[] state,int value)
            {
                var field=state.AsSpan(GeometryOffset(state)-sizeof(int));
                Require(BinaryPrimitives.ReadInt32LittleEndian(field)==RidgeMountGeometry.AimRevision,
                    "Missing current projectile aim revision");
                BinaryPrimitives.WriteInt32LittleEndian(field,value);
            }
            var current=end.SaveState();
            Require(Duel.RestoreState(current).SaveState().SequenceEqual(current),"Current projectile checkpoint changed");
            foreach(int invalid in new[]{PreviousAimRevision,RidgeMountGeometry.AimRevision+1})
            {
                var altered=(byte[])current.Clone();
                ChangeRevision(altered,invalid);
                RejectRecording(()=>Duel.RestoreState(altered),$"projectile aim revision {invalid}");
            }
            var badState=end.SaveState();
            ReplaceGeometry(badState);
            RejectRecording(()=>Duel.RestoreState(badState),"stale Patrol fit");
            badState=end.SaveState();
            badState[GeometryOffset(badState)]^=1;
            RejectRecording(()=>Duel.RestoreState(badState),"unknown Patrol mount geometry");
            badState=end.SaveState();
            ChangeSpeed(badState,speed.Min+1);
            RejectRecording(()=>Duel.RestoreState(badState),"off-step Guard speed");
            int last=Array.FindLastIndex(match.Marks,m=>m.State!=null && m.Tick>0);
            Require(last>0,"Missing later projectile checkpoint");
            var old=match.Marks[last];
            var stale=old.State!.ToArray();
            ChangeRevision(stale,PreviousAimRevision);
            match.Marks[last]=new MatchMark(old.Tick,old.Applied,MatchRecording.Fingerprint(stale),stale);
            RejectRecording(()=>RecordedMatch.Decode(match.Encode()),"Obsolete aim checkpoint in current history");
            var alternate=coast.Marks.Single(m=>m.Tick==old.Tick && m.Applied==old.Applied && m.State!=null);
            match.Marks[last]=alternate;
            RejectRecording(()=>RecordedMatch.Decode(match.Encode()),"mixed surveys");
            RejectRecording(()=>library.Store("Cross survey",match),"save with a changed relief survey");
            var mixed=old.State!.ToArray();
            ChangeSpeed(mixed,speed.Initial);
            match.Marks[last]=new MatchMark(old.Tick,old.Applied,MatchRecording.Fingerprint(mixed),mixed);
            RejectRecording(()=>RecordedMatch.Decode(match.Encode()),"mixed projectile speeds");
            RejectRecording(()=>library.Store("Mixed",match),"save with mixed projectile speeds");

            var staged=Start(relief,speed.Min);
            using var edit=staged.Record(1,1,watch:true);
            using(new Scenario.Edit(staged)) { }
            var fixture=RecordedMatch.Read(edit.Capture().Encode());
            Require(fixture.GuardSpeedMmPerSecond==speed.Min,"Lost minimum projectile speed");
            ChangeSpeed(fixture.Inputs.Single(i=>i.Origin==InputOrigin.Fixture).Data!,speed.Max);
            RejectRecording(()=>RecordedMatch.Read(fixture.Encode()),"fixture changed the launch speed");
            Console.WriteLine("PASS projectile replay, save, Watch, issue, mount and speed controls");
        }

        internal static void CombatArchive() => Checks.RunFamilies("COMBAT_ARCHIVE");

        internal static IEnumerable<Checks.Family> CombatArchiveFamilies()
        {
            yield return Checks.Family.Probe(CombatIssuesCase,nameof(CombatIssues));
            yield return Checks.Family.Probe(LiveFlightArchiveCase,nameof(LiveFlightArchive));
            yield return Checks.Family.Probe(ProjectileArchiveCase,nameof(ProjectileArchive));
            yield return Checks.Family.Probe(VerifyCombatArchiveApproach);
        }

        private static void CombatIssuesCase() => InCombatArchiveFolder(CombatIssues);
        private static void LiveFlightArchiveCase() =>
            InCombatArchiveFolder(folder=>LiveFlightArchive(Path.Combine(folder,"travelling")));
        private static void ProjectileArchiveCase() => InCombatArchiveFolder(ProjectileArchive);

        private static void InCombatArchiveFolder(Action<string> test)
        {
            var temporary=Directory.CreateTempSubdirectory("Crossing-CombatSave-");
            try { test(PhysicalFolder(temporary)); }
            finally { temporary.Delete(true); }
        }

        internal static void PendingGestureChecks()
        {
            static Directive March(int id,bool append=false) =>
                new Directive(Maneuver.March,id,-81000,2300,flags:OrderFlags.Direct |
                    (append ? OrderFlags.Append : OrderFlags.None));
            // A 16-bit plan with two orders per mobile needs a final slot
            // for Resume. The independent byte arithmetic protects the
            // checkpoint and wire envelopes even at their legal maxima.
            const long widestRoster=2*32767, widestWireContacts=4L*ushort.MaxValue;
            const long ordinaryCheckpoint=64*1024*1024, archiveFraming=1024*1024;
            long BytesPerActor(int count) => sizeof(int)+26L*count;
            long StateBytes(long walkers,int count) => ordinaryCheckpoint+Math.Max(0,walkers-1000)*BytesPerActor(count);
            long ArchiveBytes(long walkers,int count) => 2*StateBytes(walkers,count)+archiveFraming;
            long ReportBytes(long walkers,long contacts,int count) => archiveFraming+4096*contacts+26L*walkers*count;
            int itinerary=DirectiveCodec.QueueLimit;
            Require(itinerary>=256 && itinerary<=ushort.MaxValue &&
                ArchiveBytes(widestRoster,itinerary)<=int.MaxValue &&
                ArchiveBytes(widestRoster,itinerary+1)>int.MaxValue &&
                ReportBytes(widestRoster,widestWireContacts,itinerary)<=int.MaxValue &&
                Duel.StateLimit==StateBytes(RidgeCapacity.Walkers,itinerary) &&
                RecordedMatch.FileLimit==ArchiveBytes(RidgeCapacity.Walkers,itinerary) &&
                DuelTransport.MaxReport==ReportBytes(RidgeCapacity.Walkers,RidgeCapacity.Wire.Contacts,itinerary),
                "A full owner itinerary cannot be represented at the legal roster boundary");

            var first=new PlanRow {Orders={March(5),March(6)}};
            var next=new PlanRow {Orders={March(6,true)}};
            var rows=new List<PlanRow> {first,next};
            var saved=PlanRow.Encode(rows);
            // One replacement reclaims one order. The other member cannot
            // fit. Neither the earlier route nor the appended leg may change.
            var extra=new PlanRow {Orders={March(5),March(7)}};
            Require(!PlanRow.TryMerge(rows,extra,3,out int removed) && removed==0 &&
                PlanRow.Encode(rows).SequenceEqual(saved), "Rejected formation changed its predecessors");
            Require(!PlanRow.TryMerge(rows,new PlanRow {Orders={March(6,true)}},3,out removed) &&
                removed==0 && PlanRow.Encode(rows).SequenceEqual(saved), "Append reclaimed an earlier route");
            Require(PlanRow.TryMerge(rows,extra,4,out removed) && removed==1 &&
                rows.SequenceEqual(new[]{first,next,extra}) && first.Orders.SequenceEqual(new[]{March(6)}) &&
                next.Orders.Single().Equals(March(6,true)), "Replacement changed a different member");
            var stop=new PlanRow {Orders={new Directive(Maneuver.Stop,6)}};
            Require(PlanRow.TryMerge(rows,stop,3,out removed) && removed==2 &&
                rows.SequenceEqual(new[]{extra,stop}), "Stop did not replace both legs");
            var restored=PlanRow.Read(new BinaryReader(new MemoryStream(PlanRow.Encode(rows))));
            Require(restored.Length==2 && restored[0].Orders.SequenceEqual(new[]{March(5),March(7)}) &&
                restored[1].Orders.Single().Equals(new Directive(Maneuver.Stop,6)), "Plan merge did not survive storage");

            var nine=new List<PlanRow>();
            foreach (int id in Enumerable.Range(1,9))
                Require(PlanRow.TryMerge(nine,new PlanRow { Orders={March(id)} },9,out removed) && removed==0,
                    $"Legal gesture {id} was refused");
            var nineBytes=PlanRow.Encode(nine);
            Require(!PlanRow.TryMerge(nine,new PlanRow { Orders={March(10)} },9,out removed) &&
                removed==0 && nineBytes.SequenceEqual(PlanRow.Encode(nine)),
                "The over-budget gesture changed a committed row");
            using var input=new BinaryReader(new MemoryStream(nineBytes));
            Require(PlanRow.Read(input).Select(row=>row.Orders.Single().Unit).SequenceEqual(Enumerable.Range(1,9)) &&
                input.BaseStream.Position==nineBytes.Length, "Nine gestures changed order or width on restore");
            RejectRecording(()=>PlanRow.Read(new BinaryReader(new MemoryStream(nineBytes,0,nineBytes.Length-1,false))),
                "truncated nine-gesture plan");

            var profile=RidgeCapacity.Resolve(mobile:16,sites:1);
            int last=profile.Mobile*PlanRow.OrdersPerActor;
            Require(last<RidgeCapacity.Command.Orders && PlanRow.OrderBudget(profile.PlanBudget)==last,
                "The reduced profile did not exercise its effective plan budget");
            var full=new PlanRow();
            full.Orders.AddRange(Enumerable.Range(1,last).Select(id=>March(id)));
            var reduced=new List<PlanRow>();
            Require(PlanRow.TryMerge(reduced,full,profile.PlanBudget,out removed) && removed==0,
                "The last order within the reduced profile was refused");
            var fullBytes=PlanRow.Encode(reduced);
            var extraLeg=new PlanRow {Orders={March(1,true)}};
            Require(!PlanRow.TryMerge(reduced,extraLeg,profile.PlanBudget,out removed) && removed==0 &&
                reduced.Count==1 && reduced[0]==full && PlanRow.Encode(reduced).SequenceEqual(fullBytes),
                "The first order beyond the reduced profile changed its committed plan");
            Console.WriteLine("Verified whole pending gestures, replacements, appended legs, refusal and restore");
        }

        private static void ChainedLibrary(string folder)
        {
            var library=new MatchLibrary(folder);
            var game=StorageGame();
            using var initial=library.NewRecordingChain();
            using var recording=game.Record(3,2,watch:true);
            recording.ContinueIn(initial,targetBytes:1_024,targetEntries:2);
            OpenStorageGame(game);
            for(int i=0;i<5;i++) game.Step();
            var before=game.SaveState();
            var saved=library.Store("Chained solo",recording.FreezeChain());
            var file=Directory.GetFiles(folder,"*.crossing-match").Single();
            byte[] original=File.ReadAllBytes(file);

            using var restored=library.OpenPlayback(saved.Id);
            Require(restored.SegmentCount>1 && restored.StartTick==0,
                "Ordinary library lost streamed segments");
            RejectRecording(() => library.Read(saved.Id),"single-match read of multiple segments");
            restored.Seek(restored.EndTick,restored.EndApplied);
            Require(restored.Game.SaveState().SequenceEqual(before),"Ordinary library restored a different final cut");
            using var continuation=library.NewRecordingChain();
            continuation.Import(restored);
            var branch=restored.Game;
            using var continued=branch.Record(3,2,watch:true);
            continued.ContinueIn(continuation,targetBytes:1_024,targetEntries:2);
            for(int i=0;i<4;i++) { game.Step(); branch.Step(); }
            Require(game.SaveState().SequenceEqual(branch.SaveState()),
                "Restored controller, timers or knowledge changed the continued match");
            var sealedMatch=continued.SealForDelivery();
            string spool=continuation.Path!;
            using(var durable=MatchChain.OpenPrefix(spool))
            {
                var proof=MatchChain.Open(durable,game.Scale);
                Require(proof.Complete && proof.EndTick==game.Tick &&
                    proof.Cursor.VerifiedGame.SaveState().SequenceEqual(game.SaveState()),
                    "Completed match was not durably recoverable before library publication");
            }
            using(var pending=sealedMatch.Prepare())
            {
                string failed=Path.Combine(folder,"copy-refused.crossing-match");
                try
                {
                    MatchLibrary.WriteNew(failed,pending.Length,0,pending.Write);
                    throw new InvalidOperationException("Published despite exhausted output storage.");
                }
                catch(MatchLibrary.InsufficientSpace) { }
                Require(!File.Exists(failed) && File.Exists(spool),
                    "A failed publication lost its complete durable spool");
            }
            var later=library.Store("Continued chained solo",sealedMatch);
            using var played=library.OpenPlayback(later.Id);
            played.Seek(saved.EndTick,restored.EndApplied);
            Require(played.Game.SaveState().SequenceEqual(before),
                "Continued slot lost its former final cursor");
            played.Advance(played.EndTick);
            Require(played.Game.SaveState().SequenceEqual(game.SaveState()) &&
                File.ReadAllBytes(file).SequenceEqual(original),
                "Continuation changed live authority or rewrote the original slot");
            continuation.Dispose();
            using(var pending=sealedMatch.Prepare())
            {
                using(var edit=new FileStream(spool,FileMode.Open,FileAccess.ReadWrite,FileShare.ReadWrite))
                {
                    int first=edit.ReadByte();
                    edit.Position=0;
                    edit.WriteByte((byte)(first^1));
                }
                string changed=Path.Combine(folder,"changed-after-proof.crossing-match");
                RejectRecording(()=>MatchLibrary.WriteNew(changed,pending.Length,pending.Length,pending.Write),
                    "same-length spool mutation after preparation");
                Require(!File.Exists(changed) && File.ReadAllBytes(file).SequenceEqual(original),
                    "A changed spool published a slot or modified the prior save");
            }
            library.RetireChain(initial);
            library.RetireChain(continuation);
            Console.WriteLine($"PASS chained library save, replay, resume and independent original, {played.SegmentCount} segments");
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
                ChainedLibrary(Path.Combine(root,"chained"));
                string folder = Path.Combine(root, "private", "matches");
                var library = new MatchLibrary(folder);
                Require(library.Folder == folder && library.List().Length == 0 && !Directory.Exists(folder),
                    "Opening an empty library created files");
                Reject<ArgumentException>(() => new MatchLibrary("local"), "relative folder");
                const int seed = 68231;
                SurveySaves(Path.Combine(root,"survey"),seed);
                var live = new Duel(Arena.Ridge, Side.FarShore, Side.Custodians, solo:true,
                    survey:RidgeMap.Generate(seed), deployments:7);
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
                Scenario.ObserveOutcome("solo-pending-step-and-concede",new {
                    Saved = saved.EndTick, Continued = resumed.Tick, soloEnd.Winner, soloEnd.CanResume, soloEnd.CanWatch
                });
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
                Scenario.ObserveOutcome("paired-finish",new {
                    completed.EndTick, completed.Winner, completed.CanResume, completed.CanWatch, completed.Solo
                });
                var solo = new Duel(Arena.Ridge, Side.Custodians, Side.FarShore, solo:true);
                using var blind = solo.Record();
                Require(solo.Apply(0, Ready) && solo.Apply(1, Ready), "Solo only");
                Advance(solo, 3);
                var plain = library.Store("Solo only", blind.Capture());
                Require(plain.CanResume && plain.CanWatch && !plain.CanWatchAll, "Seat-only report availability");
                Order(solo, 1, Maneuver.Concede, 0);
                var seats = library.Store("Finished seat reports", blind.Capture());
                Require(seats.CanWatch && !seats.CanWatchAll && !seats.CanResume, "Finished seat reports inaccessible");
                Scenario.ObserveOutcome("seat-only-finish",new { seats.EndTick, seats.Winner, seats.CanWatch,
                    seats.CanWatchAll, seats.CanResume });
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
                byte[] hash = bytes[^SHA256.HashSizeInBytes..];
                int digest = bytes.AsSpan(0, 4 + size).IndexOf(hash);
                Require(digest > 4, "Missing payload binding");
                void Sign(byte[] data) => SHA256.HashData(data.AsSpan(4, size), data.AsSpan(4 + size));
                void Replace(RecordedMatch record)
                {
                    using var stream=new MemoryStream();
                    using(var writer=new MatchChainWriter(stream))
                    {
                        writer.Append(record);
                        writer.Complete();
                    }
                    byte[] body=stream.ToArray();
                    byte[] changed = bytes.Take(start).Concat(body).ToArray();
                    BinaryPrimitives.WriteInt64LittleEndian(changed.AsSpan(digest-sizeof(long)),body.Length);
                    body.AsSpan(body.Length-SHA256.HashSizeInBytes).CopyTo(changed.AsSpan(digest));
                    Sign(changed);
                    File.WriteAllBytes(probe, changed);
                }
                var divergent = RecordedMatch.Decode(saved.Encode());
                divergent.Marks[^1].Hash[0] ^= 1;
                var departure = dropped.Capture();
                foreach (var denied in new[]{waiting, unfinished, departure, fixture, inherited.Capture(),
                    foreign, divergent})
                {
                    Reject<InvalidDataException>(() => library.Store("Invalid", denied), "ineligible match");
                    Replace(denied);
                    Reject<InvalidDataException>(() => library.Read(again.Id), "repackaged ineligible match");
                }
                Scenario.ObserveOutcome("early-departure",new {
                    departure.EndTick, departure.InputCount, early.Winner, early.AllActiveSeatsReady
                });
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
                Reject<InvalidDataException>(() => PlanRow.Encode(Enumerable.Repeat(reopenedPlan,RidgeCapacity.Command.Orders+1).ToArray()),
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
                const int actionOffset = sizeof(byte) + 2 * sizeof(int) + 2 * sizeof(ushort);
                Require(encoded[actionOffset]==(byte)Maneuver.Stop,"plan action offset");
                encoded[actionOffset]=(byte)Maneuver.Tune;
                Reject<InvalidDataException>(() => PlanRow.Read(new BinaryReader(new MemoryStream(encoded))),"invalid plan operation");
                reopenedPlan.Orders.Add(new Directive(Maneuver.Stop,4));
                Reject<InvalidDataException>(() => PlanRow.Encode(rows),"command budget");

                // Refuse both unmarked and retired extended layouts. The
                // old extended marker could otherwise admit a plain Stop.
                var retired=PlanRow.Encode(new[]{new PlanRow { Orders={new Directive(Maneuver.Stop,5)} }});
                foreach(byte marker in new byte[]{1,0x21,0x61,0x81,0xc1})
                {
                    retired[0]=marker;
                    RejectRecording(()=>PlanRow.Read(new BinaryReader(new MemoryStream(retired))),"obsolete plan layout");
                }
                // Digest every negative control. A failed listing or read must
                // neither upgrade the file in place nor remove it.
                foreach(var (offset,limit) in new[]{(2*sizeof(int),MatchLibrary.FormatVersion),
                    (4*sizeof(int),MatchChain.Version),(5*sizeof(int),Duel.SimulationVersion),
                    (6*sizeof(int),Duel.StateFormat),(7*sizeof(int),RidgeConfig.Version),(8*sizeof(int),RidgeMap.Version)})
                    for(int version=0;version<limit;++version)
                    {
                        altered=bytes.ToArray();
                        BinaryPrimitives.WriteInt32LittleEndian(altered.AsSpan(offset),version);
                        Sign(altered);
                        File.WriteAllBytes(probe,altered);
                        var unavailable=reopened.List().Single(e=>e.Id==again.Id);
                        Require(!unavailable.CanResume && !unavailable.CanWatch && unavailable.Error.Length>0,
                            $"Offered retired save header {offset}/{version}");
                        RejectRecording(()=>reopened.Read(again.Id),$"retired save header {offset}/{version}");
                        Require(File.ReadAllBytes(probe).SequenceEqual(altered),"Rejected save changed");
                    }
                File.WriteAllBytes(probe,bytes);
                Require(reopened.Read(again.Id).Encode().SequenceEqual(saved.Encode()),
                    "Current save stopped loading after format refusals");
                Console.WriteLine($"PASS library {valid.Length} full replays, seed {seed}, board {first.Board}, " +
                    "resume, finished play, eligibility, integrity, version, path and retention checks");
            }
            finally { temporary.Delete(true); }
        }
    }
}
