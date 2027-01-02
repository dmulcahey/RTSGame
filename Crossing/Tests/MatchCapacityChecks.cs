#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Crossing
{
    public sealed partial class RecordedMatch
    {
        // Give a short real archive a valid digest and a false size. A limit
        // rejection or a short stream must precede allocation of that body.
        internal static void DamageBodyLength(byte[] file,int length)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(Header-sizeof(int)),length);
            int end=file.Length-HashLength;
            System.Security.Cryptography.SHA256.HashData(file.AsSpan(0,end),file.AsSpan(end));
        }

        internal static void DamageExpandedLength(byte[] file,long length)
        {
            BinaryPrimitives.WriteInt64LittleEndian(file.AsSpan(Header-sizeof(int)-sizeof(long)),length);
            int end=file.Length-HashLength;
            System.Security.Cryptography.SHA256.HashData(file.AsSpan(0,end),file.AsSpan(end));
        }

        internal static long DeclaredBytes(byte[] file) =>
            BinaryPrimitives.ReadInt64LittleEndian(file.AsSpan(Header-sizeof(int)-sizeof(long)));

    }

    public sealed partial class Duel
    {
        // Exercise the serializer without simulating the separate strip
        // delivery. IDs are issued by the normal allocator. Stripped scrap
        // has no chassis layer, which isolates the ledger in the checkpoint.
        internal (byte[] Empty,byte[] Full) SavedWreckRows(int count)
        {
            var position=layout.Pad(homePads[0]);
            var fixture=new Wreck[count];
            for(int i=0;i<fixture.Length;i++)
                fixture[i]=new Wreck
                {
                    Id=AllocateId(1), Kind=Hull.Patrol, X=position.X, Y=position.Y, Amount=1
                };
            byte[] empty=SaveState();
            wrecks.AddRange(fixture);
            return (empty,SaveState());
        }

        // Measure on a private copy so the first worker slot remains clear
        // for the full formation. A raw sample is never a recording source.
        internal int SampleWorkerBytes()
        {
            var sample=RestoreState(SaveState(),Scale);
            int before=sample.ActorBytes().Length;
            sample.StorageWorkers(0,1);
            return sample.ActorBytes().Length-before;
        }

        // Codec stress only. Use the same pending directive shape on every
        // mobile, without simulating the path or inventing legal deployment.
        internal void StageCapacityQueues(int count)
        {
            foreach (var actor in units)
                if (RidgeStats.Mobile(actor.Kind))
                {
                    var order = new Directive(Maneuver.March, actor.Id, RidgeLayout.OriginX, 0,
                        flags: OrderFlags.Append);
                    // Add the rejected leg to the retained queues. Do not
                    // allocate a second full population for the negative.
                    var orders=actor.Orders ?? new Unit.PendingOrders(actor);
                    for(int i=orders.Count;i<count;i++) orders.Enqueue(order);
                    actor.Orders=orders;
                }
        }
    }

    public static partial class DuelChecks
    {
        // Three participants share the same physical storage. At the
        // smaller limit, the last worker and last site each fit alone.
        // Their sum with a paid ticket does not. Exercise the real reader
        // independently of the writer, which now rejects that combination.
        private static void SavedSeatClaims()
        {
            var roster=new RidgeRoster(MatchFixtures.People(3));
            Duel Setup(int mobile,int capacity)
            {
                var profile=RidgeCapacity.Resolve(mobile,3);
                var rules=profile.Settings(CapacityRules(("capacity",capacity),("siteLimit",3)));
                var ground=RidgeMap.Reference.WithScale(RidgeScale.Default.WithProfile(profile));
                var d=new Duel(new RidgeDeployment(roster,ground,rules));
                CommitRoster(d);
                d.StageSiteRows();
                return d;
            }
            var smaller=Setup(16,9);  // 38 physical contacts / 3 seats = 12
            var source=Setup(17,10);  // 40 physical contacts / 3 seats = 13
            var last=smaller.SaveState();
            var copy=Duel.RestoreState(last,smaller.Scale);
            Require(copy.SaveState().SequenceEqual(last),"Lost the last combined claim");
            int hq=Own(source,0,Hull.Base).Id;
            Require(source.Apply(0,new Directive(Maneuver.Train,hq,(int)Hull.Worker)),
                "Missing paid slot on the larger profile");
            var rows=source.ActorBytes();
            var view=source.View(0);
            Require(RidgeRecruitment.From(view).Occupied==10 && RidgeCapacity.SiteCount(view)==3,
                "Combined actor control changed");
            Require(Duel.RestoreState(source.SaveState(),source.Scale).ActorBytes().SequenceEqual(rows),
                "Lost a paid ticket or site on restore");
            RejectRecording(()=>copy.ReadActorBytes(rows),"combined overflow on an undersized actor reader");
            smaller.StageExcessTicket(Own(smaller,0,Hull.Base).Id);
            RejectRecording(()=>smaller.SaveState(),"combined overflow on a checkpoint write");

            // A header at the physical bound must reach the first payload
            // read without allocating a fabricated population. One more row
            // must be refused before the payload is considered.
            void Header(int count)=>copy.ReadActorBytes(BitConverter.GetBytes(count));
            try
            {
                Header(RidgeCapacity.Save.Contacts);
                throw new InvalidOperationException("Accepted missing actor payload");
            }
            catch(EndOfStreamException) { }
            RejectRecording(()=>Header(RidgeCapacity.Save.Contacts+1),"excess advertised save contacts");
        }

        // Explicit schema control. Count the production FIFO rows in both
        // directions without materializing a roster or a single order payload.
        // CheckActorOrderCodec verifies the actual bytes and detached ownership.
        internal static void CapacityBudgets()
        {
            const int depth=DirectiveCodec.QueueLimit;
            const int live=RidgeCapacity.Walkers;
            const int row=sizeof(int)+depth*DirectiveCodec.Size;
            long pending=(long)live*depth;
            Require((long)live*row<Duel.StateLimit && 2L*Duel.StateLimit==RecordedMatch.MaximumBytes &&
                RecordedMatch.MaximumBytes<RecordedMatch.FileLimit, "Missing full roster archive reserve");
            void Last(Action<long> admit,int limit,string name)
            {
                admit(limit);
                RejectRecording(()=>admit((long)limit+1),name);
            }
            Scenario.Isolated(()=>
            {
                var game=CapacityGame();
                const int count=260;
                var (empty,full)=game.SavedWreckRows(count);
                var restored=Duel.RestoreState(full,game.Scale);
                Require(restored.SaveState().SequenceEqual(full),"Lost the large salvage list");
                // Only the stripped rows changed. Use the actual checkpoint
                // to locate the count and verify that corrupt input is refused.
                int offset=0;
                while(offset<empty.Length && empty[offset]==full[offset]) ++offset;
                Require(BinaryPrimitives.ReadInt32LittleEndian(full.AsSpan(offset))==count,
                    "Wrong salvage list length");
                var badCount=(byte[])full.Clone();
                BinaryPrimitives.WriteInt32LittleEndian(badCount.AsSpan(offset),int.MaxValue);
                RejectRecording(()=>Duel.RestoreState(badCount),"oversized salvage list in checkpoint");
                const int rowBytes=5*sizeof(int)+sizeof(byte);
                int first=offset+sizeof(int), second=first+rowBytes;
                var duplicate=(byte[])full.Clone();
                full.AsSpan(first,sizeof(int)).CopyTo(duplicate.AsSpan(second,sizeof(int)));
                RejectRecording(()=>Duel.RestoreState(duplicate,game.Scale),"duplicate wreck identity in checkpoint");

                int actor=restored.View(0).Units.First(u=>u.Seat==0 && u.Health>0).Id;
                for(int i=0;i<count;i++)
                    Require(BinaryPrimitives.ReadInt32LittleEndian(full.AsSpan(first+i*rowBytes))!=actor,
                        "Live actor already appears in the valid wreck ledger");
                var collision=(byte[])full.Clone();
                BinaryPrimitives.WriteInt32LittleEndian(collision.AsSpan(first),actor);
                RejectRecording(()=>Duel.RestoreState(collision,game.Scale),"live actor and wreck share an identity");
            });
            Last(Duel.CheckStateSize,Duel.StateLimit,"oversized state");
            Last(RecordedMatch.CheckBodySize,RecordedMatch.MaximumBytes,"oversized archive body");
            Last(RecordedMatch.CheckFileSize,RecordedMatch.FileLimit,"oversized archive file");
            void ShortBody(int limit)
            {
                using var record=CapacityGame().Record();
                var file=record.Capture().Encode();
                RecordedMatch.Read(file).Verify();
                void Reject(int claim,string reason)
                {
                    RecordedMatch.DamageBodyLength(file,claim);
                    long before=GC.GetAllocatedBytesForCurrentThread();
                    try { RecordedMatch.Read(file); throw new InvalidOperationException("Accepted a false body length."); }
                    catch(InvalidDataException error) when(error.Message==reason) { }
                    Require(GC.GetAllocatedBytesForCurrentThread()-before<claim,"Allocated an unverified archive body");
                }
                Reject(limit+1,"Invalid match content size.");
                if(limit>2*Duel.BlockLimit) Reject(limit,"Incomplete match file.");
            }
            Scenario.Isolated(()=>ShortBody(RecordedMatch.MaximumBytes));
            RecordedMatch.CheckExpandedSize(RecordedMatch.ExpandedLimit);
            RejectRecording(()=>RecordedMatch.CheckExpandedSize(RecordedMatch.ExpandedLimit+1),"expanded checkpoint budget");
            Scenario.Isolated(SavedSeatClaims);
            Scenario.Isolated(CheckpointBlocksAndCursors);
            Scenario.Isolated(PagedGrantHistory);
            void Counts(MatchStream stream)
            {
                var queue=new Queue<Directive>(Enumerable.Repeat(default(Directive),depth+1));
                void Row() => stream.Pending(queue,static d=>d,depth);
                RejectRecording(Row,"overlong queue");
                queue.Dequeue();
                for(int i=0;i<live;i++) Row();
                Require(queue.Count==depth,"Truncated last actor queue");
                queue.Clear();
                queue.Enqueue(default);
                RejectRecording(Row,"one excess aggregate order");
                int included=checked((int)(pending-(Duel.StateLimit-Duel.BlockLimit)/row*depth));
                stream.Count(MatchStream.CollectionBudget-included,int.MaxValue);
                RejectRecording(()=>stream.Count(1),"spent collection budget");
                stream.ResetRecord();
                stream.Count(MatchStream.CollectionBudget,int.MaxValue);
                RejectRecording(()=>stream.Count(1),"pending credit on an unrelated collection");
                stream.ResetRecord();
                Row();
            }
            using var data=new MemoryStream();
            using(var writer=new BinaryWriter(data,System.Text.Encoding.UTF8,true))
                Counts(new MatchStream(writer));
            data.Position=0;
            using var reader=new BinaryReader(data);
            Counts(new MatchStream(reader));
            Require(data.Position==data.Length,"Unread collection boundary");
            Console.WriteLine($"PASS pending={pending} checkpoint={Duel.StateLimit} body={RecordedMatch.MaximumBytes} " +
                $"file={RecordedMatch.FileLimit} rejected={depth+1} aggregate={pending+1}");
        }

        // Exercise reads from a nonzero library offset. Fail if any caller
        // asks the backing file for the whole archive or assumes full reads.
        private sealed class ShortArchive : MemoryStream
        {
            internal ShortArchive(byte[] data) : base(data,false) { }
            private static int Requested(int count)
            {
                Require(count<=RecordedMatch.ArchiveBuffer.PageSize,"Unbounded recording read");
                return Math.Min(997,count);
            }
            public override int Read(byte[] buffer,int offset,int count) =>
                base.Read(buffer,offset,Requested(count));
            public override int Read(Span<byte> buffer) => base.Read(buffer.Slice(0,Requested(buffer.Length)));
        }

        // Each decoder must reject false lengths before allocating the
        // claimed payload. A packed checkpoint must recover from the exact
        // page independently, with or without a cached observation.
        private static void CheckpointBlocksAndCursors()
        {
            var game=CapacityGame();
            game.StageDecisionSize(RecordedMatch.ArchiveBuffer.PageSize/sizeof(int));
            game.MarkStagedFixture();
            using var journal=game.Record(1,1);
            var opening=game.SaveState();
            var mark=journal.Capture().Marks[0];
            Require(mark.StateBytes==opening.Length && mark.Savings>0 &&
                mark.State!.SequenceEqual(opening) &&
                mark.Hash.SequenceEqual(System.Security.Cryptography.SHA256.HashData(opening)),
                "Checkpoint compression changed simulation bytes");
            var image=CheckedArchive(journal.Capture());
            const int offset=17;
            var slot=new byte[image.Length+offset];
            image.CopyTo(slot,offset);
            using(var stream=new ShortArchive(slot))
            {
                stream.Position=offset;
                // Only unrestricted test fixtures use Read. Ensure Decode
                // rejects a valid staged archive on this streaming path too.
                RejectRecording(()=>RecordedMatch.Decode(stream,game.Scale),"streamed staged match");
            }
            var retired=(byte[])image.Clone();
            BinaryPrimitives.WriteInt32LittleEndian(retired.AsSpan(sizeof(int)),RecordedMatch.FileVersion-1);
            RecordedMatch.DamageExpandedLength(retired,RecordedMatch.DeclaredBytes(image));
            var unchanged=(byte[])retired.Clone();
            RejectRecording(()=>RecordedMatch.Read(retired),"retired archive with valid digest");
            Require(retired.SequenceEqual(unchanged),"Retired recording rewritten");
            var restored=RecordedMatch.Read(image);
            restored.Verify();
            Require(restored.Fork(0).SaveState().SequenceEqual(opening) &&
                RecordedMatch.DeclaredBytes(image)==journal.CapturedBytes+RecordedMatch.BodyBytes(journal.SourceSeed) &&
                journal.CapturedBytes-journal.RetainedBytes==mark.Savings,
                "Independent checkpoint restore or aggregate changed");
            foreach(long invalid in new[]{RecordedMatch.DeclaredBytes(image)-1,RecordedMatch.DeclaredBytes(image)+1,
                (long)int.MaxValue+1,RecordedMatch.ExpandedLimit+1})
            {
                var bad=(byte[])image.Clone();
                RecordedMatch.DamageExpandedLength(bad,invalid);
                RejectRecording(()=>RecordedMatch.Read(bad),"false canonical checkpoint length");
            }
            void Read(int length) => new MatchMark(mark.Tick,mark.Applied,mark.Hash,mark.Block,length).Digest();
            RejectRecording(()=>Read(mark.StateBytes-1),"extra checkpoint bytes");
            RejectRecording(()=>Read(mark.StateBytes+1),"short checkpoint");
            RejectRecording(()=>Read(Duel.StateLimit+1),"oversized checkpoint");
            Console.WriteLine($"PASS indexed checkpoint {mark.StateBytes} canonical, {mark.StoredBytes} retained, false expansion rejected");
        }

        // A single staged, production-encoded state is repeated only to
        // stress lengths and retention. It is not a claim of played time,
        // active population, or the entropy of a particular match.
        internal static void WideCheckpointArchive()
        {
            var game=CapacityGame(CapacityRules(("queueLimit",RidgeCapacity.Queue)),solo:false);
            CapacityStart(game);
            const int sampleWorkers=1024*1024/(DirectiveCodec.QueueLimit*DirectiveCodec.Size);
            game.CapacityFixture(0,Hull.Worker,Math.Min(sampleWorkers,game.Config.Capacity/2));
            game.StageCapacityQueues(DirectiveCodec.QueueLimit);
            game.MarkStagedFixture();
            using var recording=game.Record();
            var opening=recording.Capture();
            var mark=opening.Marks[0];
            long target=checked(50_000L*430*(1+50*60*Duel.Rate/MatchRecording.DefaultSnapshotEvery));
            int count=checked((int)(target/mark.StateBytes+1));
            var marks=Enumerable.Repeat(mark,count).ToArray();
            var wide=new RecordedMatch(default,marks,opening.SnapshotEvery,opening.FingerprintEvery,
                opening.Seed,true,game.Scale);
            long logical=checked((long)count*(RecordedMatch.MarkBytes+mark.StateBytes));
            long physical=checked((long)count*(RecordedMatch.MarkBytes+mark.StoredBytes));
            Require(logical>int.MaxValue && logical>target && physical<RecordedMatch.MaximumBytes,
                $"Invalid wide checkpoint setup {logical}/{physical} in {count} blocks");
            byte[] image=wide.Encode();
            Require(RecordedMatch.DeclaredBytes(image)==logical+RecordedMatch.BodyBytes(opening.Seed),
                "Canonical envelope length wrapped");
            var replay=RecordedMatch.Read(image,game.Scale);
            Require(replay.CheckpointCount==count && replay.Timeline.Checkpoints.Span[^1]==count-1 &&
                replay.Marks[^1].State!.AsSpan().SequenceEqual(game.SaveState()),
                "Wide archive index or final block changed");
            recording.Dispose();
            using var resumed=game.Continue(replay);
            Require(resumed.CapturedBytes==logical && resumed.RetainedBytes==physical &&
                resumed.LastCheckpoint==game.Tick && resumed.Error==null,
                "Resumed wide recording counted compressed and logical bytes together");
            Console.WriteLine($"PASS staged {count} indexed checkpoints, {logical} canonical, {physical} retained, {image.Length} file");
        }

        internal static void PagedGrantHistory()
        {
            var game=MatchFixtures.Create(4,teamSize:2,sight:true,control:true);
            using var journal=game.Record(1,1,watch:true);
            CommitRoster(game);
            var ally=game.View(1).Units.Single(c=>c.Seat==1 && c.Kind==Hull.Lead);
            var march=new Directive(Maneuver.March,ally.Id,ally.X,ally.Y);
            while(journal.InputCount<MatchInputJournal.PageSize-1)
                Require(!game.Apply(2,march),"Enemy directed an undisclosed unit");
            Require(game.Apply(0,march),"Missing shared command before withdrawal");
            int before=journal.InputCount;
            var packet=SeatPacket(game.WatchReport(0));
            var firstCut=journal.Freeze();
            Require(game.Apply(1,new Directive(Maneuver.Concede)) && !game.Apply(0,march),
                "Command permission remained after concession");
            int after=journal.InputCount;
            var withdrawn=SeatPacket(game.WatchReport(0));
            game.Step();
            var state=game.SaveState();
            var packets=Enumerable.Range(0,game.SeatCount).Where(game.InPlay)
                .ToDictionary(seat=>seat,seat=>SeatPacket(game.WatchReport(seat)));
            var image=CheckedArchive(journal.Capture());
            const int offset=17;
            var slot=new byte[image.Length+offset];
            image.CopyTo(slot,offset);
            using var stream=new ShortArchive(slot);
            stream.Position=offset;
            var archive=RecordedMatch.Decode(stream,game.Scale);
            Require(archive.Encode().SequenceEqual(image),"Streamed library slot changed on read");
            slot[^1]^=1;
            stream.Position=offset;
            RejectRecording(()=>RecordedMatch.Decode(stream,game.Scale),"changed streaming slot digest");
            archive.Verify();
            var cursor=archive.Open(1,before);
            Require(cursor.Game.Controls(0,1) && cursor.Game.CanSeeThrough(0,1) &&
                packet.SequenceEqual(SeatPacket(cursor.Observe(0))) &&
                packet.SequenceEqual(SeatPacket(firstCut.Open(firstCut.End).Observe(0))),
                "Published prefix changed grants or private knowledge");
            cursor.Seek(1,after);
            Require(!cursor.Game.Controls(0,1) && !cursor.Game.CanSeeThrough(0,1) &&
                withdrawn.SequenceEqual(SeatPacket(cursor.Observe(0))),"Seek restored a revoked disclosure");
            cursor.Seek(game.Tick);
            Require(state.SequenceEqual(cursor.Game.SaveState()) &&
                packets.All(pair=>pair.Value.SequenceEqual(SeatPacket(cursor.Observe(pair.Key)))),
                "Restored knowledge drifted after a paged withdrawal");
            Require(!game.Apply(0,march),"Refused command became legal");
            var prefix=journal.LastValid();
            Require(prefix.InputCount==after && prefix.InputCount+1==journal.InputCount &&
                prefix.FinalFingerprint==archive.FinalFingerprint && prefix.Encode().SequenceEqual(archive.Encode()),
                "Recovery included an interrupted suffix");
            Console.WriteLine($"PASS grants at {before}/{after}, {packets.Count} private packets, interrupted suffix rejected");
        }

        // Keep transport and the authored storage envelope independently retryable.
        internal static void MatchCapacityChecks() => Scenario.Isolated(CapacityEnvelope);
        internal static void StorageInputs() => Scenario.Isolated(VerifyStorageInputs);
        internal static void CapacityTransportEnvelope() => Scenario.Isolated(VerifyTransportEnvelope);

        // These fixtures use production deployment and physical clearance.
        // Authoring may use the tower's source footprint. The stock cold
        // transport independently requires the installed catalogue.
        private static Duel StorageGame(RidgeConfig config,bool stockGeometry)
        {
            var host=config;
            if(!stockGeometry)
            {
                int coverKey=GridField("coverCount");
                Require(config.TrySet(coverKey,RidgeConfig.Setting(coverKey).Min,out host),"Invalid storage cover");
            }
            Require(RidgeMap.TryRollBoard(ScenarioRules.DefaultSeed,false,host.CoverCount,null,out var survey),
                "Missing playable storage survey");
            if(!stockGeometry)
            {
                var tower=survey.Scale.For(Side.Custodians,Hull.Tower);
                survey=survey.WithScale(survey.Scale.With(new RidgeScaleEdit(tower.Key,tower.SourceWidth,tower.SourceDepth)));
            }
            return CapacityGame(host,solo:false,survey:survey);
        }

        private static RidgeConfig FullStorageRules(RidgeConfig config)
        {
            Require(config.TrySet(GridField("capacity"),RidgeCapacity.Mobile,out var host) &&
                host.TrySet(GridField("siteLimit"),RidgeCapacity.Sites,out host) &&
                host.TrySet(GridField("towerLimit"),RidgeCapacity.Sites,out host) &&
                RidgeCapacity.Admits(RidgeCapacity.PairedSeats,host,RidgeCapacity.Default),
                "Full storage rules did not admit the intended mixed roster");
            return host;
        }

        private static Duel FullStorageGame(RidgeConfig config)=>StorageGame(FullStorageRules(config),stockGeometry:false);

        private static (DuelView Report,long Raw,long Packed) ColdStorageReport(DuelView view)
        {
            using var body = new MemoryStream();
            using var writer = new BinaryWriter(body);
            DuelTransport.WriteReport(writer,1,1,view,view.Events.ToArray(),0,Array.Empty<(long, RidgeOrderResult)>());
            using var packed = new MemoryStream();
            var delivery=DuelTransport.Pack(body,packed);
            delivery.Position=0;
            using var reader = new BinaryReader(delivery);
            using var receiver = new DuelTransport.Receiver();
            var report=reader.ReadByte() switch
            {
                DuelTransport.Gzip => receiver.Unpack(reader,null,out _),
                DuelTransport.Report => receiver.Read(reader,null,out _),
                _ => throw new InvalidDataException("Unexpected recovery frame")
            };
            return (report,body.Length,delivery.Length);
        }

        private static void VerifyStorageInputs()
        {
            const int depth=1, sites=2;
            int mobile=RidgeCapacity.OpeningMobiles(RidgeConfig.Standard)+1;
            int cover=RidgeConfig.Setting(GridField("coverCount")).Min;
            var rules=CapacityRules(("fog",0),("siteLimit",sites),("towerLimit",sites),
                ("capacity",mobile),("coverCount",cover));
            foreach(bool stockGeometry in new[]{true,false})
            {
                var d=StorageGame(rules,stockGeometry);
                CapacityStart(d);
                var opening=d.SaveState();
                bool refused=false;
                try { d.FillStorage(); }
                catch(InvalidOperationException e) when(e.Message.StartsWith("Full storage requires",StringComparison.Ordinal))
                { refused=true; }
                Require(refused && d.SaveState().SequenceEqual(opening),"Full storage accepted an undersized policy or changed its actors");
                d.FillConfiguredStorage();
                d.StageCapacityQueues(depth);
                var state=d.SaveState();
                Require(Duel.RestoreState(state,d.Scale).SaveState().SequenceEqual(state),"Storage fixture restore changed its occupants");
                for(int seat=0;seat<d.SeatCount;++seat)
                {
                    var report=d.View(seat);
                    var decoded=stockGeometry ? ColdStorageReport(report).Report : ShelterPacket(d,seat);
                    Require(decoded.Units.Length==d.SeatCount*(mobile+sites) &&
                        decoded.Layout.Structures.Length==d.SeatCount*sites && RidgeCapacity.SiteCount(decoded)==sites &&
                        RidgeRecruitment.From(decoded).Live==mobile && decoded.Units.All(u=>
                            u.Orders.Length==(u.Seat==seat && RidgeStats.Mobile(u.Kind) ? depth : 0)),
                        $"Storage fixture lost occupied rows or leaked queues for seat {seat}");
                    if(!stockGeometry)
                        RejectRecording(()=>ColdStorageReport(report),"an authored catalogue through stock cold transport");
                }
            }
            Console.WriteLine("PASS bounded storage input, stock cold transport, authored catalogue refusal and private queue restore");
        }

        private static void CapacityEnvelope()
        {
            var game = FullStorageGame(CapacityRules(("fog", 0), ("capacity", RidgeCapacity.Mobile),
                ("queueLimit", RidgeCapacity.Queue)));
            CapacityStart(game);
            int worker = game.SampleWorkerBytes();
            game.FillStorage();
            game.MarkStagedFixture();
            int roster = game.ActorBytes().Length, baseline = game.SaveState().Length;
            int live = RidgeCapacity.Walkers;
            const int queue = DirectiveCodec.QueueLimit;
            const int entry = DirectiveCodec.Size + RecordedMatch.InputBytes;
            long State(int mobile, int depth) => baseline + (long)(mobile - live) * worker +
                (long)mobile * (sizeof(int) + depth * DirectiveCodec.Size);

            // Include one Int32 per pending queue. Check before allocation.
            long expected=State(live,queue);
            long opening=RecordedMatch.BodyBytes(game.SourceSeed)+2L*RecordedMatch.MarkBytes+expected;
            Require(worker>0 && expected<=Duel.StateLimit && opening<=RecordedMatch.MaximumBytes,
                $"Full staged checkpoint needs {expected}/{Duel.StateLimit} bytes and {opening}/{RecordedMatch.MaximumBytes} archive bytes");
            game.StageCapacityQueues(queue);
            byte[] full = game.SaveState();
            Require(full.Length == State(live, queue) && Duel.RestoreState(full,game.Scale).SaveState().SequenceEqual(full),
                "Maximum pending orders lost on checkpoint restore");
            using (var recording = game.Record())
            {
                var archive = RecordedMatch.Read(recording.Capture().Encode(),game.Scale);
                archive.Verify();
                Require(archive.Staged && archive.Fork(game.Tick).SaveState().SequenceEqual(full),
                    "Full roster replay drift");
            }
            Require(game.Recording==null,"Full roster recorder retained a closed session");
            var view=game.View(0);
            game.StageCapacityQueues(queue + 1);
            RejectRecording(() => game.SaveState(), "oversized actor queue");
            Console.WriteLine($"PASS staged {live} mobiles, {view.Units.Length} contacts, worker {worker}, " +
                $"actors {roster}, state {baseline}, full {full.Length}, " +
                $"order {DirectiveCodec.Size}, input {entry}, rejected {queue + 1}");
            // Fixed map, fixed sites, added workers. These are projections,
            // independent of available deployment, terrain and active routes.
            foreach (int n in new[] { 256, 1000, 4000, 10000, 25000, 50000 })
            {
                long depth = (Duel.StateLimit - State(n, 0)) / (DirectiveCodec.Size * (long)n);
                Console.WriteLine($"Projected mobiles {n}, state with empty queues {State(n, 0)}, " +
                    $"full {State(n, queue)}, queue depth by bytes {Math.Min(queue, depth)}, " +
                    $"one order per mobile costs {(long)n * entry} bytes, {n} input entries");
            }
        }

        // The installed transport has its own catalogue gate. Keep the full
        // contact and queue checks on foundations of the installed sizes.
        private static void VerifyTransportEnvelope()
        {
            // Use the existing full-width survey with the most supported
            // sites in the stock Tower check. This is a physical storage
            // control, so use both approved stock footprints and retain
            // a real Tower on each seat.
            const int seed=905595137;
            var rules=FullStorageRules(CapacityRules(("fog",0),("queueLimit",RidgeCapacity.Queue),
                ("depotLimit",RidgeCapacity.Sites)));
            Require(RidgeMap.TryRollBoard(seed,false,rules.CoverCount,null,out var survey) &&
                survey.Code=="01D380F6" && survey.Scale==RidgeScale.Default,
                "Missing the fixed stock storage survey or catalogue.");
            var game=CapacityGame(rules,solo:false,survey:Scenario.Situation.Proposals(survey));
            CapacityStart(game);
            game.FillStorage(mixed:true);
            const int queue=DirectiveCodec.QueueLimit;
            game.StageCapacityQueues(queue);
            var (report,raw,packed)=ColdStorageReport(game.View(0));
            CheckRecoveredQueues(report,queue);
            var structures=report.Layout.Structures;
            Require(report.Layout.Scale==RidgeScale.Default &&
                structures.Length==RidgeCapacity.PairedSeats*RidgeCapacity.Sites &&
                structures.All(site=>
                {
                    var size=RidgeScale.Default.Site(site.Kind);
                    return site.LocalHalfX==size.HalfX && site.LocalHalfY==size.HalfY;
                }) && Enumerable.Range(0,RidgeCapacity.PairedSeats).All(seat=>
                    structures.Count(site=>site.Seat==seat && site.Kind==Hull.Tower)==1 &&
                    structures.Count(site=>site.Seat==seat && site.Kind==Hull.Depot)==RidgeCapacity.Sites-2),
                "The full stock recovery lost a building type, physical footprint or seat.");

            var worker=Own(game,0,Hull.Worker);
            var extra=new Directive(Maneuver.March,worker.Id,worker.X,worker.Y,flags:OrderFlags.Append);
            Require(!game.Apply(0,extra,out var refused) &&
                refused.Stage==RidgeOrderStage.Refused && refused.Reason==RidgeReason.QueueFull &&
                Actor(game,0,worker.Id).Orders.SequenceEqual(worker.Orders),
                "The next legal order exceeded the full queue or changed its saved contents.");
            Console.WriteLine($"PASS stock recovery for {report.Units.Length} contacts, {raw}/{packed} bytes");
        }

        private static void CheckRecoveredQueues(DuelView restored,int queue)
        {
            Require(restored.Units.Length == RidgeCapacity.Contacts &&
                restored.Units.Sum(u => u.Orders.Length) == RidgeCapacity.Mobile * queue &&
                restored.Units.All(u => u.Seat == 0 || u.Orders.Length == 0), "Recovery lost or leaked a queue");
        }

        // Test-only byte splice. An empty block reuses the previous decision
        // for that seat. The input ordinal survives even when no bytes change.
        private static byte[] DecisionChange(byte[] prior, byte[] next)
        {
            if (prior.AsSpan().SequenceEqual(next)) return Array.Empty<byte>();
            int prefix = 0, suffix = 0, shorter = Math.Min(prior.Length, next.Length);
            while (prefix < shorter && prior[prefix] == next[prefix]) ++prefix;
            while (suffix < shorter - prefix && prior[^(suffix + 1)] == next[^(suffix + 1)]) ++suffix;
            using var data = new MemoryStream();
            using var writer = new BinaryWriter(data);
            writer.Write(prefix);
            writer.Write(suffix);
            writer.Write(next, prefix, next.Length - prefix - suffix);
            return data.ToArray();
        }

        private static byte[] ApplyDecisionChange(byte[] prior, byte[] change)
        {
            if (change.Length == 0) return prior;
            using var reader = new BinaryReader(new MemoryStream(change));
            int prefix = reader.ReadInt32(), suffix = reader.ReadInt32();
            var next = new byte[checked(prefix + change.Length - 2 * sizeof(int) + suffix)];
            prior.AsSpan(0, prefix).CopyTo(next);
            change.AsSpan(2 * sizeof(int)).CopyTo(next.AsSpan(prefix));
            prior.AsSpan(prior.Length - suffix).CopyTo(next.AsSpan(next.Length - suffix));
            return next;
        }

        internal static void CapacityDecisions()
        {
            var game = CapacityGame(CapacityRules(("thinkTicks", 60), ("reactionTicks", 15)), solo:false);
            using var recording = Scenario.Record(game, MatchRecording.DefaultSnapshotEvery,
                MatchRecording.DefaultFingerprintEvery);
            long opening = recording.CapturedBytes;
            const int minute = 60 * Duel.Rate;
            using (Scenario.TimedGameplay(game,"capacity-decisions-live"))
                for (int i = 0; i < minute; ++i) game.WatchTick();
            Require(game.Tick == minute, "AI capacity case failed to advance");
            byte[] file = recording.Capture().Encode();
            var match = RecordedMatch.Decode(file);
            var inputs = match.Inputs.ToArray();
            var totals = new (int Count, int Changed, int Bytes, int Delta)[2];
            var previous = new byte[RidgeCapacity.PairedSeats][];
            var issued = new bool[RidgeCapacity.PairedSeats];
            // Decode each segment from its own checkpoint. Preserve orders
            // and marks verbatim so the normal reader can prove byte parity.
            foreach (var mark in match.Marks.Where(m => m.State != null))
            {
                var anchor = Duel.RestoreState(mark.State!);
                for (int seat = 0; seat < previous.Length; ++seat) previous[seat] = anchor.OpponentBytes(seat);
                int end = Math.Min(mark.Tick + match.SnapshotEvery, match.EndTick);
                int stop = match.Position(end, true);
                for (int i = mark.Applied; i < stop; ++i)
                {
                    var item = inputs[i];
                    int seat = item.Seat;
                    if (item.Origin == InputOrigin.Controller && item.Tick != 0) issued[seat] = true;
                    if (item.Origin != InputOrigin.Decision) continue;
                    byte[] next = item.Data!;
                    var delta = DecisionChange(previous[seat], next);
                    ref var sum = ref totals[issued[seat] ? 1 : 0];
                    ++sum.Count;
                    if (delta.Length > 0) ++sum.Changed;
                    sum.Bytes += next.Length;
                    sum.Delta += delta.Length;
                    previous[seat] = ApplyDecisionChange(previous[seat], delta);
                    Require(previous[seat].SequenceEqual(next), $"Decision changed at tick {item.Tick}, seat {seat}");
                    inputs[i] = new MatchInput(item.Tick, seat, item.Order, item.Origin, item.Accepted, previous[seat]);
                    issued[seat] = false;
                }
            }
            Require(totals[0].Count > totals[0].Changed && totals[0].Changed > 0 && totals[1].Count > 0 &&
                totals.Sum(t => t.Count) == inputs.Count(i => i.Origin == InputOrigin.Decision),
                "Missing changed, unchanged or order-issuing decisions");
            var rebuilt = new RecordedMatch(inputs, match.Marks, match.SnapshotEvery, match.FingerprintEvery,
                match.Seed, scale:match.Scale);
            rebuilt.Verify();
            Require(rebuilt.Encode().SequenceEqual(file), "Decision reconstruction changed the original archive");
            int resume = match.SnapshotEvery + 2 * Duel.Rate;
            var cursor = rebuilt.Open(resume);
            Require(cursor.RestoredTick == match.SnapshotEvery, "Skipped midpoint checkpoint");
            using var continuation = cursor.Game.Record();
            using (Scenario.TimedGameplay(cursor.Game,"capacity-decisions-resumed"))
                for (int tick = resume; tick < minute; ++tick) cursor.Game.WatchTick();
            var tail = continuation.Capture();
            Require(cursor.Game.SaveState().SequenceEqual(game.SaveState()) &&
                tail.InputCount == match.InputCount - cursor.Applied, "Resumed controller state or count changed");
            for (int i = 0; i < tail.InputCount; ++i)
            {
                var a = tail.Input(i);
                var b = match.Input(i + cursor.Applied);
                Require(a.Tick == b.Tick && a.Seat == b.Seat && a.Order.Equals(b.Order) && a.Origin == b.Origin &&
                    a.Accepted == b.Accepted && a.Data.AsSpan().SequenceEqual(b.Data), "Resumed AI decision differs");
            }
            Scenario.ObserveOutcome("CapacityDecisions/watch-one-minute-and-resume",new {
                Live = game.Tick, Resumed = cursor.Game.Tick, Offset = resume, cursor.RestoredTick,
                match.InputCount, TailInputs = tail.InputCount, ArchiveBytes = file.Length,
                Quiet = totals[0].Count, Issued = totals[1].Count, match.FinalFingerprint
            });
            Console.WriteLine($"PASS one minute, opening {opening}, growth {recording.CapturedBytes - opening}, " +
                $"file {file.Length}, {match.InputCount} inputs, {match.FingerprintCount} marks, " +
                $"AI decisions (count, changed, full, splice) idle {totals[0]}, issued {totals[1]}, " +
                $"checkpoint {cursor.RestoredTick}, resumed {resume}, matched {tail.InputCount} inputs");
        }
    }
}
