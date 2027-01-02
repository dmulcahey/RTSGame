#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace Crossing
{
    public sealed partial class MatchRecording
    {
        // Exercise the production byte counter and the next real checkpoint
        // without manufacturing a multi-gigabyte journal. The accounted
        // pressure is test input and is not part of the replayable history.
        internal void StageArchiveBytePressure()
        {
            int bytes=checked((int)(RemainingBytes-RecordedMatch.MarkBytes+1));
            if(chain!=null || bytes<=0 || !Reserve(bytes))
                throw new InvalidOperationException("Could not stage standalone archive byte pressure.");
        }
    }

    public static partial class DuelChecks
    {
        // Same private request frame as DuelSession. Exercise the production
        // reader, freeze, writer, owner replies and teardown without a socket
        // or changing another test's console or filesystem settings.
        private static BinaryReader SaveRequest(string root, string? title, long through = 0, int tick = 1, int revision = 0,
            params string[] following)
        {
            using var bytes = new MemoryStream();
            using var writer = new BinaryWriter(bytes);
            writer.Write(DuelSession.LibraryPipeVersion);
            writer.Write(true);
            writer.Write(root);
            writer.Write((byte)Side.Custodians);
            writer.Write("");
            writer.Write(-1);
            writer.Write(-1L);
            writer.Write(title == null ? DuelSession.IssueRequest : DuelSession.SaveRequest);
            writer.Write(through);
            if (title == null) { writer.Write(tick); writer.Write(revision); }
            else { writer.Write(title); writer.Write(PlanRow.Encode(null)); }
            foreach(string name in following)
            {
                writer.Write(DuelSession.SaveRequest);
                // A worker may free its channel slot before it reaches
                // disk. Only the order fence controls the next admission.
                writer.Write(checked(++through));
                writer.Write(name);
                writer.Write(PlanRow.Encode(null));
            }
            return new BinaryReader(new MemoryStream(bytes.ToArray(), false));
        }

        private sealed class SaveReply : StringWriter
        {
            internal volatile bool Received;
            private int replies;
            internal int Count => Volatile.Read(ref replies);
            public override void WriteLine(string? value)
            {
                base.WriteLine(value);
                Received = true;
                Interlocked.Increment(ref replies);
            }
        }

        private static Duel StorageGame() => new Duel(Arena.Ridge, Side.Custodians, Side.FarShore,
            RidgeConfig.Standard, true, RidgeMap.Generate(68231), 7);

        private static void OpenStorageGame(Duel game)
        {
            Require(game.Apply(0,Ready) && game.Apply(1,Ready), "Unable to start recorded solo game");
            game.Step();
        }

        private const string ArchiveAsyncSuite = "ARCHIVE_ASYNC";

        // Isolated detaches the suite scope while the group runs. Collect its
        // raw facts and publish them to the whole ARCHIVE_ASYNC suite only
        // after every original assertion has passed. Other callers publish nothing.
        internal static void ArchiveAsyncChecks()
        {
            var facts=new List<(string Name,object Facts)>();
            Scenario.Isolated(()=>ArchiveAsyncGroup(facts));
            foreach(var (name,row) in facts) Scenario.ObserveDirectOutcome(ArchiveAsyncSuite,name,row);
        }

        private static void ArchiveAsyncGroup(List<(string Name,object Facts)> facts)
        {
            // Cancellation can win the race before either session's
            // background writer is scheduled. Both owners handle pipe EOF.
            var closedPipe=new MemoryStream();
            closedPipe.Dispose();
            bool cancelled=false;
            try { using var writer=ServerProcess.RequestWriter(closedPipe); }
            catch (IOException) { cancelled=true; }
            Require(cancelled,"Late writer faulted outside the pipe shutdown path");

            // Status-only owners must not consume a path or admit a save.
            // Reject stale and malformed frames before either private mode.
            // Each frame records the bytes the owner consumed and the type of
            // its refusal, which RejectRecording still receives.
            var frames=new List<object>();
            static void Header(int version,byte library,List<object> seen)
            {
                using var stream=new MemoryStream();
                using var output=new BinaryWriter(stream);
                output.Write(version);
                output.Write(library);
                output.Write("unread");
                stream.Position=0;
                using var input=new BinaryReader(stream);
                try
                {
                    using var owner=HostLibrary.Connect(true,input,TextWriter.Null,TextWriter.Null);
                    long consumed=stream.Position;
                    Require(owner==null && input.ReadString()=="unread","Status pipe consumed a library path");
                    seen.Add(new { Version=version, Mode=(int)library, Consumed=consumed, Length=stream.Length,
                        Error=(string?)null });
                }
                catch(InvalidDataException error)
                {
                    seen.Add(new { Version=version, Mode=(int)library, Consumed=stream.CanSeek ? stream.Position : -1,
                        Length=stream.CanSeek ? stream.Length : -1, Error=error.GetType().FullName });
                    throw;
                }
            }
            Header(DuelSession.LibraryPipeVersion,0,frames);
            RejectRecording(()=>Header(DuelSession.LibraryPipeVersion-1,0,frames),"stale private pipe version");
            RejectRecording(()=>Header(DuelSession.LibraryPipeVersion,2,frames),"invalid private pipe mode");
            facts.Add(("status-pipe",new { Frames=frames.ToArray() }));
            DecisionStorageChecks();
            ReviewPressure();
            ChainedPlayerReplay();
            var bytes=new byte[2*RecordedMatch.ArchiveBuffer.PageSize+3];
            for(int i=0;i<bytes.Length;i++) bytes[i]=(byte)(i*17);
            using(var pages=new RecordedMatch.ArchiveBuffer())
            using(var sink=new MemoryStream())
            using(var writer=new BinaryWriter(sink))
            {
                int split=RecordedMatch.ArchiveBuffer.PageSize-1;
                pages.Write(bytes,0,split);
                pages.Write(bytes,split,bytes.Length-split);
                pages.Drain(writer);
                Require(pages.Length==bytes.Length && pages.Digest().SequenceEqual(MatchRecording.Fingerprint(bytes)) &&
                    bytes.SequenceEqual(sink.ToArray()) && bytes.SequenceEqual(pages.Own()),
                    "Pooled archive crossed a page or drained stale bytes");
                pages.Dispose();
                bool closed=false;
                try { pages.Drain(writer); }
                catch(ObjectDisposedException) { closed=true; }
                Require(closed,"Reused returned archive buffers");
            }

            var temp=Directory.CreateTempSubdirectory("crossing-handoff-");
            try
            {
                string folder=PhysicalFolder(temp);
                var game=StorageGame();
                using var journal=game.Record(2,1,watch:true);
                OpenStorageGame(game);
                using var request=SaveRequest(folder,"Low",following:new[]{"Second","Third"});
                using var reply=new SaveReply();
                using var entered=new ManualResetEventSlim();
                using var resume=new ManualResetEventSlim();
                var timeout=TimeSpan.FromSeconds(15);
                int calls=0,simulation=Environment.CurrentManagedThreadId;
                long? Hold(string _)
                {
                    if(simulation==Environment.CurrentManagedThreadId) throw new InvalidOperationException("Archive ran on the clock");
                    int write=Interlocked.Increment(ref calls);
                    entered.Set();
                    if(!resume.Wait(timeout)) throw new TimeoutException("Held archive");
                    return write==1 ? 0 : long.MaxValue;
                }
                var owner=HostLibrary.Connect(true,request,reply,new StringWriter(),Hold)!;
                byte[] second;
                int fenceWaiting, queuedWaiting, pinnedTick, heldCalls, heldReplies, heldWaiting, heldTick;
                string pinnedArchive;
                try
                {
                    owner.Observe(journal);
                    bool Until(long received,Func<bool> done)=>
                        SpinWait.SpinUntil(()=>{ owner.Poll(game,received); return done(); },timeout);
                    Require(Until(0,()=>entered.IsSet),"First archive never entered");
                    fenceWaiting=owner.WaitingWrites;
                    Require(fenceWaiting==0,"A save crossed the next order fence");
                    game.Step();
                    Require(Until(1,()=>owner.WaitingWrites==1),"No queued archive behind a stalled disk");
                    queuedWaiting=owner.WaitingWrites;
                    pinnedTick=game.Tick;
                    var pinned=journal.Capture();
                    second=pinned.BufferedArchive(out _);
                    byte[] encoded=pinned.Encode();
                    pinnedArchive=RecordedMatch.Hex(MatchRecording.Fingerprint(encoded));
                    Require(encoded.SequenceEqual(second),"Queued save disagrees with the archive byte oracle");
                    game.Step();
                    for(int i=0;i<64;i++) owner.Poll(game,2);
                    heldCalls=calls;
                    heldReplies=reply.Count;
                    heldWaiting=owner.WaitingWrites;
                    heldTick=game.Tick;
                    Require(heldCalls==1 && heldReplies==0 && heldWaiting==1 && heldTick==3,
                        "Archive pressure overcommitted, blocked or produced an out-of-order reply");
                    resume.Set();
                    Require(Until(2,()=>reply.Count==3),"Lost a pending save on recovery");
                }
                finally { resume.Set(); owner.Dispose(); }
                var library=owner.Library;
                var entries=library.List();
                var replies=reply.ToString().Split(Environment.NewLine,StringSplitOptions.RemoveEmptyEntries);
                Require(replies.SequenceEqual(new[]{"SPACE","SAVED","SAVED"}),
                    $"Unexpected save replies [{string.Join(",",replies)}] after {calls} writes");
                Require(entries.Length==2 && entries.Any(e=>e.Title=="Second") && entries.Any(e=>e.Title=="Third"),
                    $"Unexpected saved slots [{string.Join(",",entries.Select(e=>e.Title))}]");
                var queued=library.Read(entries.Single(e=>e.Title=="Second").Id);
                var later=library.Read(entries.Single(e=>e.Title=="Third").Id);
                Require(queued.EndTick==2 && later.EndTick==game.Tick,
                    $"Wrong save cuts. Queued tick {queued.EndTick}, later tick {later.EndTick}, live tick {game.Tick}");
                Require(queued.Encode().SequenceEqual(second),
                    $"Queued archive changed at tick {queued.EndTick}, operation {queued.InputCount}");
                int recoveredWrites=Volatile.Read(ref calls);
                facts.Add(("held-writes",new
                {
                    FenceWaiting=fenceWaiting, QueuedWaiting=queuedWaiting, PinnedTick=pinnedTick,
                    PinnedArchive=pinnedArchive, QueuedArchive=RecordedMatch.Hex(MatchRecording.Fingerprint(second)),
                    HeldCalls=heldCalls, HeldReplies=heldReplies, HeldWaiting=heldWaiting, HeldTick=heldTick,
                    Replies=replies, Writes=recoveredWrites, LiveTick=game.Tick,
                    Titles=entries.Select(e=>e.Title).OrderBy(t=>t,StringComparer.Ordinal).ToArray(),
                    Queued=new { queued.EndTick, queued.InputCount,
                        Archive=RecordedMatch.Hex(MatchRecording.Fingerprint(queued.Encode())) },
                    Later=new { later.EndTick, later.InputCount }
                }));

                var completed=StorageGame();
                entered.Reset();
                resume.Reset();
                string root=Path.Combine(folder,"developer");
                var statuses = new List<string>();
                // Machine codes for the production capture statuses. An
                // unknown status reads as -1.
                string[] captureCodes = { DuelSession.CapturePending, DuelSession.CaptureSaved, DuelSession.CaptureUnavailable };
                int[] Codes() => statuses.Select(status => Array.IndexOf(captureCodes, status)).ToArray();
                byte[] completedState;
                int completedTick;
                int sealCalls, sealWinner;
                bool sealDetached;
                int[] sealStatuses;
                using(var capture=new HostRecordings(root,completed,null,Hold,statuses.Add))
                {
                    try
                    {
                        OpenStorageGame(completed);
                        Order(completed,0,Maneuver.Concede,0);
                        completedState = completed.SaveState();
                        completedTick = completed.Tick;
                        capture.Seal();
                        capture.Seal();
                        Require(entered.Wait(timeout) && completed.Recording==null &&
                            completed.View(0).Winner==1 && calls==4 &&
                            statuses.SequenceEqual(new[] { DuelSession.CapturePending }),
                            "Terminal result waited on disk or committed two jobs");
                        // The writer is still held, so these are the asserted values.
                        sealCalls = Volatile.Read(ref calls);
                        sealDetached = completed.Recording == null;
                        sealWinner = completed.View(0).Winner;
                        sealStatuses = Codes();
                    }
                    finally { resume.Set(); }
                }
                var completedFiles = Directory.GetFiles(Path.Combine(root,"completed"),"*.rcm");
                var final=RecordedMatch.Decode(File.ReadAllBytes(completedFiles.Single()));
                var cursor = new MatchCursor(final);
                cursor.Advance(final.EndTick, final.InputCount);
                var terminalReplay = CheckTerminal(final, cursor.VerifiedGame, completedTick, completedState);
                Require(statuses.SequenceEqual(new[] { DuelSession.CapturePending, DuelSession.CaptureSaved }) &&
                    Directory.GetFiles(Path.Combine(root,"chains")).Length == 0,
                    "Successful publication changed its status or retained its spool");
                facts.Add(("terminal-seal", new
                {
                    Writes = sealCalls, Detached = sealDetached, Winner = sealWinner, SealStatuses = sealStatuses,
                    Statuses = Codes(), Published = completedFiles.Length,
                    Spool = Directory.GetFiles(Path.Combine(root,"chains")).Length, Replay = terminalReplay
                }));

                var refused = StorageGame();
                string refusedRoot = Path.Combine(folder, "refused");
                string destination = Path.Combine(refusedRoot, "completed");
                int refusedWrites = 0;
                long? RefusePublish(string path)
                {
                    if (path != destination) return long.MaxValue;
                    Interlocked.Increment(ref refusedWrites);
                    return 0;
                }
                statuses.Clear();
                byte[] refusedState;
                int refusedTick;
                using (var capture = new HostRecordings(refusedRoot, refused, null, RefusePublish, statuses.Add))
                {
                    OpenStorageGame(refused);
                    Order(refused, 0, Maneuver.Concede, 0);
                    refusedState = refused.SaveState();
                    refusedTick = refused.Tick;
                    capture.Seal();
                }
                Require(refusedWrites == 1 && Directory.GetFiles(destination).Length == 0 &&
                    statuses.SequenceEqual(new[] { DuelSession.CapturePending, DuelSession.CaptureUnavailable }),
                    "Refused publication exposed a file or reported a successful capture");
                var spools = Directory.GetFiles(Path.Combine(refusedRoot, "chains"), ".live-*.rcmc");
                string spool = spools.Single();
                using var preserved = MatchChain.OpenPrefix(spool);
                var proof = MatchChain.Open(preserved, refused.Scale);
                Require(proof.Complete && proof.Segments == 1 && proof.EndTick == refusedTick &&
                    proof.EndApplied == 3 && proof.Applied == 3,
                    $"Refused publication preserved the wrong spool cut: complete={proof.Complete}, " +
                    $"segments={proof.Segments}, tick={proof.EndTick}/{refusedTick}, inputs={proof.EndApplied}/{proof.Applied}");
                var refusedReplay = CheckTerminal(proof.LastSegment, proof.Cursor.VerifiedGame, refusedTick, refusedState);
                facts.Add(("publication-loss", new
                {
                    Writes = Volatile.Read(ref refusedWrites), Published = Directory.GetFiles(destination).Length,
                    Statuses = Codes(), Spools = spools.Length,
                    Recovered = new { proof.Complete, proof.Segments, proof.EndTick, proof.EndApplied, proof.Applied },
                    Replay = refusedReplay
                }));

                // Raw replay facts behind the assertions below, taken after they pass.
                static object CheckTerminal(RecordedMatch match, Duel replay, int expectedTick, byte[] expectedState)
                {
                    Require(match.EndTick == expectedTick && match.InputCount == 3,
                        $"Wrong terminal recording position: tick={match.EndTick}/{expectedTick}, inputs={match.InputCount}/3");
                    for (int index = 0; index < 3; index++)
                    {
                        var input = match.Input(index);
                        var order = index < 2 ? Ready : new Directive(Maneuver.Concede);
                        Require(input.Origin == InputOrigin.Player && input.Seat == (index == 1 ? 1 : 0) &&
                            input.Order.Equals(order) && input.Accepted, $"Wrong terminal recording input {index}");
                    }
                    Require(replay.Winner == 1, $"Terminal replay changed the winner to {replay.Winner}");
                    byte[] replayed = replay.SaveState();
                    Require(replayed.AsSpan().SequenceEqual(expectedState),
                        "Terminal replay differs from its retiring host state");
                    // Every encoded Directive field, as Directive.Same compares them.
                    static object Fields(Directive order) => new { Action = order.Action.ToString(), order.Unit,
                        order.X, order.Y, order.Heading, Flags = (int)order.Flags, order.X2, order.Y2 };
                    return new
                    {
                        match.EndTick, match.InputCount, ExpectedTick = expectedTick, Ready = Fields(Ready),
                        Inputs = Enumerable.Range(0, match.InputCount).Select(index =>
                        {
                            var input = match.Input(index);
                            return new { Origin = input.Origin.ToString(), input.Seat,
                                Order = Fields(input.Order), input.Accepted };
                        }).ToArray(),
                        replay.Winner,
                        State = RecordedMatch.Hex(MatchRecording.Fingerprint(replayed)),
                        Expected = RecordedMatch.Hex(MatchRecording.Fingerprint(expectedState))
                    };
                }
            }
            finally { temp.Delete(true); }
            Console.WriteLine("PASS held writes, bounded save pressure, pooled bytes, independent review, lease and publication recovery");
        }

        // Exercise the owner pipe and the exact same private files that the
        // desk exports. Assert on the reopened bytes, never just the draft.
        private static void IssueChecks(MatchLibrary library)
        {
            var game = StorageGame();
            using var recording = game.Record(1, 1, watch:true);
            OpenStorageGame(game);
            var worker = Own(game,0,Hull.Worker);
            int site = Own(game,0,Hull.Base).Id, rival = Own(game,1,Hull.Worker).Id;
            int hp = GridField("Worker.hp"), health = game.Config[hp];
            Order(game,0,Maneuver.Pause,1);
            Order(game,0,Maneuver.TuneActor,worker.Id,RidgeScope.Pack(hp,health+5),0);
            Order(game,0,Maneuver.TuneFuture,hp,health+10,1);
            Order(game,0,Maneuver.Tune,hp,health,2);
            Order(game,0,Maneuver.Train,site,(int)Hull.Worker);
            int beforeRefusal = recording.InputCount;
            Require(!game.Apply(0,new Directive(Maneuver.TuneFuture,hp,health+10,0)), "Stale edit accepted");
            var shown = game.View(0);
            var state = game.SaveState();
            var source = recording.Capture();
            string Request(int tick, int revision, long received, long space = long.MaxValue)
            {
                using var pipe = SaveRequest(library.Folder,null,6,tick,revision);
                var reply = new SaveReply();
                using var owner = HostLibrary.Connect(true,pipe,reply,new StringWriter(),_=>space)!;
                Require(SpinWait.SpinUntil(()=>{ owner.Poll(game,received); return reply.Received; },5000),
                    "Missing private capture reply");
                return reply.ToString().Trim();
            }
            Require(Request(2,3,6)=="ERROR" && Request(1,2,6)=="ERROR" && Request(1,3,7)=="ERROR" &&
                Request(1,3,6,0)=="SPACE", "Stale cursor, lost fence or insufficient storage admitted");
            var root = Path.Combine(Path.GetDirectoryName(library.Folder)!, MatchLibrary.IssueFolder);
            string Serialize(MatchIssue capture) => JsonSerializer.Serialize(capture,
                new JsonSerializerOptions { IncludeFields=true, IgnoreReadOnlyProperties=true });
            RecordedMatch Check(string id, MatchIssue capture, int expected, int assertions)
            {
                library.FinishIssue(id,capture,Serialize);
                string path = Path.Combine(root,id);
                byte[] bytes = File.ReadAllBytes(Path.Combine(path,"match.rcm"));
                var restored = RecordedMatch.Decode(bytes);
                restored.Verify();
                using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(path,"issue.json")));
                var meta = document.RootElement;
                Require(meta.GetProperty("applied").GetInt32()==expected && restored.InputCount==expected &&
                    meta.GetProperty("inputs").GetInt32()==expected-source.Position(1,true) &&
                    meta.GetProperty("sourceSha256").GetString()==RecordedMatch.Hex(MatchRecording.Fingerprint(bytes)).ToLowerInvariant() &&
                    meta.GetProperty("description").GetString()==capture.description &&
                    capture.checkpoint==restored.Open(1,expected).RestoredTick, "Issue cursor, source or private note drift");
                string script = Path.Combine(path,"steps.json");
                if (assertions==0) Require(!File.Exists(script), "Capture invented an expectation");
                else
                {
                    string json = File.ReadAllText(script);
                    Require(ScenarioScript.Assertions(json)==assertions, "Unexpected exported predicates");
                    var branch = ScenarioScript.Run(json,restored);
                    branch.Verify();
                }
                return restored;
            }
            var note = new MatchIssue(shown,0,new[]{worker.Id,rival,-1},rival,IssueTest.None)
                { description="Private \"obstruction\" / é" };
            var retained = Check(Request(1,3,6),note,source.InputCount,0);
            Require(retained.Fork(1).SaveState().SequenceEqual(state) && note.selected.SequenceEqual(new[]{worker.Id}) &&
                note.inspected==0 && !note.contacts.Any(c=>c.id==rival) &&
                note.admin.Select(i=>i.scope).SequenceEqual(new[]{"Clock","Actor","Future","Type","Future"}) &&
                note.admin[1].field==hp && note.admin[1].value==health+5 && note.admin[1].revision==0 &&
                note.admin[2].field==hp && note.admin[2].value==health+10 && note.admin[2].revision==1 &&
                !note.admin.Last().accepted && note.admin.Last().applied==beforeRefusal+1 &&
                !retained.Input(beforeRefusal).Accepted, "Wrong refusal, scope or private contact");
            Check(Request(1,3,6),new MatchIssue(shown,0,Array.Empty<int>(),site,IssueTest.FinishQueue),source.InputCount,5);
            var replay = new RidgeWatch(source);
            replay.Seek(1,beforeRefusal);
            string? Replay(int viewer, int at) => replay.CaptureIssue(library,viewer,1,at).GetAwaiter().GetResult();
            Require(Replay(2,beforeRefusal)==null && Replay(0,beforeRefusal+1)==null,
                "Replay admitted an unknown viewer or stale step");
            var seat = new MatchIssue(replay.Display(0),0,new[]{worker.Id},worker.Id,IssueTest.Actor,beforeRefusal);
            Check(Replay(0,beforeRefusal)!,seat,beforeRefusal,7);
            Require(seat.admin.All(item=>item.accepted) && replay.Applied==beforeRefusal,
                "Replay changed the cursor or included a future refusal");
            var east = new MatchIssue(replay.Display(1),1,new[]{worker.Id},0,IssueTest.Position,beforeRefusal);
            Check(Replay(1,beforeRefusal)!,east,beforeRefusal,4);
            Require(east.admin.Length==0 && east.selected.Length==0 &&
                !east.contacts.Any(c=>c.id==worker.Id), "Private edit or hidden selection crossed views");
            RejectRecording(()=>new MatchIssue(shown,1,Array.Empty<int>(),0,IssueTest.Position), "foreign live seat");
            RejectRecording(()=>new MatchIssue(replay.Display(-1),0,Array.Empty<int>(),0,IssueTest.Position,beforeRefusal),
                "audience substituted for seat");
            RejectRecording(()=>library.FinishIssue("../outside",note,Serialize), "capture path traversal");
            string stale = Request(1,3,6);
            RejectRecording(()=>library.FinishIssue(stale,east,Serialize), "mismatched replay cursor");
            Require(!Directory.Exists(Path.Combine(root,stale)) && state.SequenceEqual(game.SaveState()) &&
                recording.InputCount==source.InputCount, "Failed export was published or changed the authority");
            // A replay may stop between the accepted Step and the clock update.
            // The only legal next operation at that point is the step itself.
            Order(game,0,Maneuver.Step,0);
            Require(Request(1,3,6)=="ERROR","Live capture admitted a pending step");
            var pending = new RidgeWatch(recording.Capture());
            pending.Seek(1);
            int recordingApplied=pending.RecordingApplied;
            var wait = new MatchIssue(pending.Display(0),0,Array.Empty<int>(),site,IssueTest.FinishQueue,recordingApplied);
            Check(pending.CaptureIssue(library,0,1,pending.Applied).GetAwaiter().GetResult()!,wait,recordingApplied,5);
            Require(game.StepPending && game.Tick==1,"Export applied an administrative action to the live game");
            Console.WriteLine("PASS private solo + paused replay exports, same-tick refusal, scoped edits, selection and seat privacy, scenario rerun and storage failure");
        }

        private static void ChainedPlayerReplay()
        {
            var temp=Directory.CreateTempSubdirectory("crossing-chain-playback-");
            try
            {
                var library=new MatchLibrary(Path.Combine(PhysicalFolder(temp),"library"));
                using var spool=library.NewRecordingChain();
                var game=StorageGame();
                using var record=game.Record(watch:true);
                // Force real rollover at ordinary top-level operations without
                // requiring a large recording or a test-only replay path.
                record.ContinueIn(spool,targetEntries:2);
                OpenStorageGame(game);
                int tick=game.Tick;
                long atStart=record.AbsoluteInputCount;
                Order(game,0,Maneuver.Pause,1);
                long held=record.AbsoluteInputCount;
                var paused=game.SaveState();
                var seat=SeatPacket(game.View(0));
                Order(game,0,Maneuver.Pause,0);
                long released=record.AbsoluteInputCount;
                Order(game,0,Maneuver.Concede,0);
                var final=game.SaveState();
                // The two opening commits, pause, resume and concession are
                // all recorded once even when they share a tick or cross a seam.
                Require(record.HasRolled && atStart==2 && held==3 && released==4 && record.AbsoluteInputCount==5,
                    "Wrong operation count at a same-tick recording seam.");
                var row=library.Store("Chained playback",record.FreezeChain());
                library.RetireChain(spool);

                var player=library.OpenWatch(row.Id);
                try
                {
                    using var lease=player.OwnActorColumns(new Duel.GridAllocator());
                    player.Seek(tick,held);
                    Require(player.Tick==tick && player.Applied==held && player.FirstAtTick==atStart &&
                        player.LastAtTick==record.AbsoluteInputCount && player.CanPractice && !player.Finished &&
                        player.Observe(0).Paused && seat.SequenceEqual(SeatPacket(player.Observe(0))) &&
                        paused.SequenceEqual(player.WatchFixture.SaveState()),
                        "Library playback lost the exact paused input or its authorized report.");
                    player.SingleStep();
                    Require(player.Tick==tick && player.Applied==5 && player.Finished && !player.CanPractice &&
                        final.SequenceEqual(player.WatchFixture.SaveState()),
                        "Playback lost same-tick operations after a segment seam.");
                    player.Seek(tick,released);
                    Require(!player.Observe(0).Paused && !player.Finished && lease.Worlds>1,
                        "Rewind reused the terminal game or lost actor column ownership.");
                    bool refused=false;
                    try { player.Seek(tick,checked(held+(1L<<32))); }
                    catch (ArgumentOutOfRangeException) { refused=true; }
                    Require(refused && player.Applied==released,
                        "A wide, out-of-range cursor aliased a valid position.");
                }
                finally { player.ClosePlayback(); }

                HostLibrary Connect(long applied)
                {
                    using var bytes=new MemoryStream();
                    using var writer=new BinaryWriter(bytes);
                    writer.Write(DuelSession.LibraryPipeVersion);
                    writer.Write(true);
                    writer.Write(library.Folder);
                    writer.Write((byte)row.West);
                    writer.Write(row.Id);
                    writer.Write(tick);
                    writer.Write(applied);
                    var reader=new BinaryReader(new MemoryStream(bytes.ToArray(),false));
                    try { return HostLibrary.Connect(true,reader,TextWriter.Null,TextWriter.Null)!; }
                    catch { reader.Dispose(); throw; }
                }

                using (var owner=Connect(held))
                    Require(owner.Restored is { Paused:true } saved && paused.SequenceEqual(saved.SaveState()),
                        "The private helper resumed a different operation at the same tick.");
                bool rejected=false;
                try { using var wrong=Connect(checked(held+(1L<<32))); }
                catch (Exception error) when (error is InvalidDataException or ArgumentOutOfRangeException) { rejected=true; }
                Require(rejected,"The private helper truncated the wide replay cursor.");
                ChainedLiveReview(library);
                Console.WriteLine("PASS player chain replay, same-tick seek, live review, native world replacement and private wide-cursor refusal");
            }
            finally { temp.Delete(true); }
        }

        private static void ChainedLiveReview(MatchLibrary library)
        {
            const int west=17,east=16;
            var map=RidgeMap.Generate(ScenarioRules.DefaultSeed);
            var speed=Enumerable.Range(0,RidgeConfig.Count).Select(i=>RidgeConfig.Setting(i))
                .Single(setting=>setting.Key=="speedPercent").Max;
            var rules=CapacityRules(("startAlloy",310),("weatherTicks",0),("speedPercent",speed));
            var (game,stands)=GuardEncounter.Opening(map,rules,west,east);
            GuardEncounter.Approach(game,west,east,chosen:stands);
            var live=new RidgeWatch(game);
            using var spool=library.NewRecordingChain();
            using var record=game.Record(1,1,watch:true);
            record.ContinueIn(spool,targetEntries:4);
            int opening=game.Tick;
            long atOpening=record.AbsoluteInputCount;
            var openingSeat=game.WatchReport(1);
            Order(game,0,Maneuver.Attack,west,east);
            Order(game,1,Maneuver.Attack,east,west);

            int launched=-1;
            long atLaunch=-1;
            DuelView? launchSeat=null;
            int ticks=1+(game.Config.Range(Hull.Patrol)*Duel.Rate+game.GuardSpeedMmPerSecond-1)/
                game.GuardSpeedMmPerSecond+2;
            for(int i=0;i<ticks;i++)
            {
                game.Step();
                var observer=game.WatchReport(1);
                if(launched>=0 || !observer.Events.Any(e=>e.Tick==game.Tick && e.Phase==RidgeEventPhase.Launch))
                    continue;
                launched=game.Tick;
                atLaunch=record.AbsoluteInputCount;
                launchSeat=observer;
            }
            Require(launched>opening && launchSeat!=null && record.HasRolled && record.SegmentStartTick>launched,
                "Live review requires a real launch and multiple recording segments after the opening.");
            int beforeGrowth=live.Tick;
            long appliedBeforeGrowth=live.Applied;

            var columns=new Duel.GridAllocator();
            using var entered=new ManualResetEventSlim();
            using var resume=new ManualResetEventSlim();
            var timeout=TimeSpan.FromSeconds(20);
            int allocations=0,hold=0;
            live.ConfigureReview(() =>
            {
                Interlocked.Increment(ref allocations);
                if(Volatile.Read(ref hold)!=0)
                {
                    entered.Set();
                    if(!resume.Wait(timeout)) throw new TimeoutException("Held chain review");
                }
                return columns;
            });
            void Poll()
            {
                Require(SpinWait.SpinUntil(live.PollReview,timeout) && live.Reviewing && !live.ReviewPending,
                    "Chain review did not publish its verified result.");
            }
            try
            {
                live.Rewind(opening,atOpening);
                Poll();
                var past=live.Display(1);
                Require(live.DisplayTick==opening && live.DisplayApplied==atOpening &&
                    past.Seat==1 && !past.IsAllSeatsObserver && past.Events.SequenceEqual(openingSeat.Events),
                    "The chain changed the earlier authorized report.");
                live.Rewind(launched,atLaunch,continuous:true);
                Poll();
                var shot=live.Display(1);
                Require(live.DisplayTick==launched && live.DisplayApplied==atLaunch &&
                    allocations==1 && columns.Live>0 && shot.Events.SequenceEqual(launchSeat!.Events) &&
                    shot.EffectsThrough==past.EventSerial && shot.EventSerial>shot.EffectsThrough,
                    "Continuous chain review replaced its reader or suppressed a new seat cue.");
                live.Rewind(beforeGrowth,appliedBeforeGrowth,continuous:true);
                Poll();
                Require(allocations==1,"Continuous review replaced its reader at the end of the sealed cut.");

                // Grow the publication and cross to the new cut from the
                // earlier displayed position. The live producer is separate.
                game.Step();
                int current=game.Tick;
                long atCurrent=record.AbsoluteInputCount;
                var currentSeat=game.WatchReport(1);
                live.Rewind(current,atCurrent,continuous:true);
                Poll();
                var advanced=live.Display(1);
                Require(live.DisplayTick==current && live.DisplayApplied==atCurrent &&
                    advanced.Events.SequenceEqual(currentSeat.Events) &&
                    advanced.EffectsThrough==past.EventSerial && advanced.EventSerial>shot.EventSerial,
                    "Opening the newer cut dropped or replayed a seat's cues.");
                var other=live.Display(0);
                Require(other.Seat==0 && !other.IsAllSeatsObserver && other.EffectsThrough==other.EventSerial &&
                    other.Events.SequenceEqual(game.WatchReport(0).Events),
                    "Changing seats leaked another reporting lens.");
                live.DrainReview();
                Require(columns.Live==0 && live.DisplayTick==current && live.DisplayApplied==atCurrent,
                    "Returning from the earlier segment changed live authority or retained columns.");

                Volatile.Write(ref hold,1);
                live.Rewind(opening,atOpening);
                Require(entered.Wait(timeout),"Cancellation did not reach the held chain reader.");
                live.ReturnLive();
                Require(!live.ReviewPending && !live.Reviewing && live.DisplayTick==current,
                    "Returning paused the live desk or exposed a pending chain read.");
                resume.Set();
                live.DrainReview();
                Require(columns.Live==0 && !live.PollReview() && live.DisplayApplied==atCurrent,
                    "A cancelled read published later or retained columns.");
            }
            finally
            {
                resume.Set();
                live.DrainReview();
            }
            library.RetireChain(spool);
        }

        internal static void MatchStorageChecks()
        {
            var temp = Directory.CreateTempSubdirectory("crossing-write-");
            try
            {
                string root = PhysicalFolder(temp), folder = Path.Combine(root,"library");
                var game = StorageGame();
                using var record = game.Record(30,10,true);
                OpenStorageGame(game);
                Order(game,0,Maneuver.Pause,1);
                var library = new MatchLibrary(folder);
                var first = library.Store("Original",record.Capture());
                string original = Directory.GetFiles(folder).Single();
                byte[] prior = File.ReadAllBytes(original);

                void Preserved()
                {
                    Require(prior.SequenceEqual(File.ReadAllBytes(original)) &&
                        library.List().Single().Id == first.Id, "Changed the last valid slot");
                    library.Read(first.Id).Verify();
                }

                IssueChecks(library);
                Preserved();

                string path = Path.Combine(folder,Guid.NewGuid().ToString("N")+".crossing-match");
                foreach (bool crash in new[]{true,false})
                {
                    try
                    {
                        MatchLibrary.WriteNew(path, prior.Length, prior.Length, writer => {
                            writer.Write(prior,0,64);
                            if (crash) throw new IOException("Interrupted write");
                        });
                        throw new InvalidOperationException("Published a short write");
                    }
                    catch (IOException) { }
                    Require(!File.Exists(path) && !File.Exists(path+".partial"), "Incomplete match exposed");
                    Preserved();
                }
                var failed = Directory.GetFiles(folder,"*.failed-*");
                Require(failed.Length == 2 && failed.All(f=>File.ReadAllBytes(f).SequenceEqual(prior.Take(64))),
                    "Lost failed attempts");
                File.WriteAllBytes(path+".partial",prior[..32]);
                try { HostRecordings.WriteNew(path,prior); throw new InvalidOperationException("Overwrote interrupted attempt"); }
                catch (IOException) { }
                Require(File.ReadAllBytes(path+".partial").SequenceEqual(prior.Take(32)), "Changed prior partial");
                Preserved();

                var responses = new SaveReply();
                var notices = new StringWriter();
                using (var source = SaveRequest(folder,"No room"))
                using (var owner = HostLibrary.Connect(true,source,responses,notices,_=>0)!)
                {
                    owner.Observe(record);
                    Require(SpinWait.SpinUntil(() => {
                        owner.Poll(game,0);
                        return responses.Received;
                    },5000), "No owner reply after storage failure");
                }
                Require(responses.ToString().Trim() == "SPACE" && notices.ToString().Length == 0,
                    "Missing private low-storage reply");
                Preserved();

                // An unavailable player library must not suppress a completed
                // developer capture or prevent the ordinary terminal result.
                var completed = StorageGame();
                string developer = Path.Combine(root,"developer");
                bool attempted = false;
                using (var source = SaveRequest(folder,"Unused",long.MaxValue))
                using (var owner = HostLibrary.Connect(true,source,new StringWriter(),notices,_=>{attempted=true;return 0;})!)
                {
                    using (new HostRecordings(developer,completed,owner))
                    {
                        OpenStorageGame(completed);
                        Order(completed,0,Maneuver.Concede,0);
                    }
                    Require(!attempted && completed.View(0).Winner == 1, "Player write preceded terminal report");
                }
                string file = Directory.GetFiles(Path.Combine(developer,"completed"),"*.rcm").Single();
                var outcome = RecordedMatch.Decode(File.ReadAllBytes(file));
                outcome.Verify();
                Require(attempted && completed.Winner == 1 && outcome.Fork(outcome.EndTick).Winner == completed.Winner &&
                    notices.ToString().Split(Environment.NewLine,StringSplitOptions.RemoveEmptyEntries)
                        .SequenceEqual(new[]{DuelSession.ReplayPending,DuelSession.ReplayUnavailable}),
                    "Failed write blocked completion or reported success");
                Preserved();

                // Hold an admitted write after the synchronous freeze. The
                // task must use the captured clock and private draft even
                // though the simulation can continue before it drains.
                using var writing = new ManualResetEventSlim();
                using var release = new ManualResetEventSlim();
                using var request = SaveRequest(folder,"After recovery",3);
                var reply = new SaveReply();
                var writerOwner = HostLibrary.Connect(true,request,reply,notices,_ => {
                    writing.Set();
                    if (!release.Wait(10000)) throw new IOException("Delayed write timeout");
                    return long.MaxValue;
                })!;
                try
                {
                    writerOwner.Observe(record);
                    long frozen = record.CapturedBytes;
                    for (int i=0;i<2*3600*Duel.Rate;i++) writerOwner.Poll(game,2);
                    Require(game.Paused && game.Tick==1 && record.CapturedBytes==frozen && !writing.IsSet,
                        "Long pause grew the recording or crossed the pending order");
                    Require(SpinWait.SpinUntil(()=>{writerOwner.Poll(game,3);return writing.IsSet;},5000),
                        "Writer did not start");
                    Preserved();
                    Order(game,0,Maneuver.Pause,0);
                    game.Step();
                    Require(game.Tick==2 && !game.Paused && reply.ToString()=="", "Writer blocked simulation");
                }
                finally
                {
                    release.Set();
                    writerOwner.Dispose();
                }
                var slot = library.List().Single(row=>row.Id!=first.Id);
                var saved = library.Read(slot.Id);
                Require(reply.ToString().Trim()=="SAVED" && saved.EndTick==1 && saved.Fork(1).Paused &&
                    prior.SequenceEqual(File.ReadAllBytes(original)), "Pending write lost or used a later clock");
                Scenario.ObserveOutcome("unavailable-library-terminal-retention",new {
                    Attempted = attempted, completed.Winner, TerminalTick = outcome.EndTick,
                    RecoveredSaveTick = saved.EndTick, LiveTick = game.Tick, FailedWrites = failed.Length
                });
                Console.WriteLine("PASS storage refusal, interrupted and short writes, preserved prior and failed attempts, " +
                    "216000 held polls, failed library with independent completion, delayed save and teardown");
            }
            finally { temp.Delete(true); }
        }

        internal static void MatchStorageLimits()
        {
            var temp = Directory.CreateTempSubdirectory("crossing-size-");
            try
            {
                var game = StorageGame();
                using var record = game.Record(1,1,true);
                Require(record.ProjectedTicks == null, "Predicted unknown recording growth");
                OpenStorageGame(game);
                string folder = PhysicalFolder(temp);
                using var request = SaveRequest(folder,"Position after full",1);
                var reply = new SaveReply();
                var notices = new StringWriter();
                using var owner = HostLibrary.Connect(true,request,reply,notices)!;
                owner.Observe(record);
                owner.Poll(game,0);
                Require(notices.ToString().Length==0 && !record.NearLimit,"Ordinary opening warned of archive exhaustion.");
                record.StageArchiveBytePressure();
                Require(game.Recording==record && record.Error==null && record.NearLimit &&
                    record.RemainingBytes==RecordedMatch.MarkBytes-1,
                    "Expected a live standalone recorder one byte short of the minimum checkpoint reserve.");
                owner.Poll(game,0);
                owner.Poll(game,0);
                Require(notices.ToString().Trim()==DuelSession.RecordingLow && record.ProjectedTicks <= 3 &&
                    record.RemainingEntries > 500000, "Byte pressure misattributed to entry growth");
                byte[] nearLimit=game.SaveState();
                var save = HostLibrary.Freeze(game).Export();
                var original = owner.Library.Store("Near limit",save);
                var old = owner.Library.Read(original.Id);
                Require(old.FinalFingerprint == save.FinalFingerprint &&
                    old.Fork(old.EndTick).SaveState().SequenceEqual(nearLimit), "Pressure save drift");
                string stored = Directory.GetFiles(folder).Single();
                byte[] pin = MatchRecording.Fingerprint(File.ReadAllBytes(stored));
                game.Step();
                owner.Poll(game,0);
                owner.Poll(game,0);
                Require(record.Error?.Contains("byte limit")==true && game.Recording==null &&
                    record.LastSealedTick==game.Tick-1 && record.LastCheckpoint==record.LastSealedTick &&
                    record.RemainingBytes < nearLimit.Length + RecordedMatch.MarkBytes &&
                    record.RemainingEntries>500000 && record.ProjectedTicks==0 &&
                    notices.ToString().Split(Environment.NewLine,StringSplitOptions.RemoveEmptyEntries)
                        .SequenceEqual(new[]{DuelSession.RecordingLow,DuelSession.RecordingStopped}),
                    "Wrong exhaustion cause, prefix or owner warning sequence");
                var prefix = record.LastValid();
                prefix.Verify();
                Require(prefix.EndTick==record.LastSealedTick && prefix.InputCount==record.LastSealedInput &&
                    prefix.Fork(prefix.EndTick).SaveState().SequenceEqual(nearLimit),
                    "Unsealed operations survived exhaustion");
                int after = game.Tick;
                game.Step();
                Require(game.Tick==after+1, "Byte limit stopped play");
                Require(SpinWait.SpinUntil(()=>{owner.Poll(game,1);return reply.Received;},10000),
                    "Position save did not finish");
                owner.Dispose();
                var slot = owner.Library.List().Single(row=>row.Id!=original.Id);
                var current = owner.Library.Read(slot.Id);
                current.Verify();
                Require(reply.ToString().Trim()=="POSITION" && current.StartTick==game.Tick &&
                    current.EndTick==game.Tick && current.InputCount==0 && current.Fork(game.Tick).SaveState().SequenceEqual(game.SaveState()) &&
                    pin.SequenceEqual(MatchRecording.Fingerprint(File.ReadAllBytes(stored))), "Invented history or changed prior");
                Console.WriteLine($"PASS {RecordedMatch.MaximumBytes} byte limit, {record.CapturedBytes} captured bytes, " +
                    $"{record.RemainingBytes} spare after terminal reserve, sealed {prefix.EndTick}/{prefix.InputCount}, " +
                    $"current {current.StartTick}/0, pressure save and recovered position");
                StorageLimitContinuation(Path.Combine(folder,"continuation"));
                Scenario.ObserveOutcome("play-continues-after-detach",new {
                    Limit="byte",SealedInput=prefix.InputCount,SealedTick=prefix.EndTick,
                    BeforeTick=after,EndTick=game.Tick,SavedTick=current.EndTick,SavedInputs=current.InputCount,
                    Detached=game.Recording==null }, "SCENARIO_LIMITS.DuelChecks.MatchStorageLimits");
            }
            finally { temp.Delete(true); }
        }

        private static void StorageLimitContinuation(string folder)
        {
            var game=StorageGame();
            using var request=SaveRequest(folder,"After rollover",1,1,0,"After refusal");
            using var reply=new SaveReply();
            using var notices=new StringWriter();
            long available=long.MaxValue;
            using var owner=HostLibrary.Connect(true,request,reply,notices,_=>Volatile.Read(ref available))!;
            // Two entries force real segment changes at completed operation
            // boundaries. The decoder still enforces the production limits.
            using var record=owner.OpenRecording(game,1,1,segmentEntries:2);
            owner.Observe(record);
            OpenStorageGame(game);
            int openingTick=game.Tick;
            long openingInput=record.AbsoluteInputCount;
            byte[] opening=game.SaveState();
            game.Step();
            int savedTick=game.Tick;
            long savedInput=record.AbsoluteInputCount;
            byte[] saved=game.SaveState();
            Require(record.HasRolled && record.SegmentStartTick==openingTick &&
                savedTick==openingTick+1 && savedInput==openingInput && openingInput==2 &&
                game.Recording==record && record.Error==null,
                "A bounded rollover lost its clock, input cursor or live recorder.");
            Require(SpinWait.SpinUntil(()=>{owner.Poll(game,1);return reply.Count==1;},10000),
                "Chained save did not finish after rollover.");
            var row=owner.Library.List().Single();
            using(var playback=owner.Library.OpenPlayback(row.Id,atEnd:true))
            {
                Require(reply.ToString().Trim()=="SAVED" && notices.ToString().Length==0 &&
                    playback.Complete && playback.SegmentCount>1 && playback.EndApplied==savedInput &&
                    playback.Tick==savedTick && playback.Game.SaveState().SequenceEqual(saved),
                    "Ordinary rollover stopped recording, warned, or changed the saved cut.");
                playback.Seek(openingTick,openingInput);
                Require(playback.Game.SaveState().SequenceEqual(opening),
                    "The earlier cut no longer resolved across a sealed segment.");
            }
            string path=Directory.GetFiles(folder,"*.crossing-match").Single();
            byte[] pinned=File.ReadAllBytes(path);

            Volatile.Write(ref available,0);
            game.Step();
            owner.Poll(game,1);
            owner.Poll(game,1);
            Require(game.Tick==savedTick+1 && game.Recording==null &&
                record.Error?.Contains("Not enough space to save this match.")==true &&
                notices.ToString().Trim()==DuelSession.RecordingStopped,
                "A real spool refusal was hidden, repeated or blocked live play.");
            var recovered=record.RecoverChain();
            using var bytes=new MemoryStream();
            using(var prepared=recovered.Prepare(complete:false))
            using(var output=new BinaryWriter(bytes,System.Text.Encoding.UTF8,leaveOpen:true))
                prepared.Write(output);
            bytes.Position=0;
            var cut=MatchChain.Open(bytes,game.Scale,recover:true,openingTerrain:game.CheckpointTerrain);
            Require(!cut.Complete && cut.Segments>1 && cut.EndTick==savedTick && cut.EndApplied==savedInput &&
                cut.Cursor.VerifiedGame.SaveState().SequenceEqual(saved),
                "Recovery dropped a completed cut or included the unrecorded next tick.");
            bytes.Position=0;
            RejectRecording(()=>MatchChain.Open(bytes,game.Scale,openingTerrain:game.CheckpointTerrain),
                "The recovered prefix was accepted as a completed replay.");

            Volatile.Write(ref available,long.MaxValue);
            game.Step();
            Require(game.Tick==savedTick+2,"Live play stalled after the spool refusal.");
            Require(SpinWait.SpinUntil(()=>{owner.Poll(game,2);return reply.Count==2;},10000),
                "Position save did not finish after the spool refusal.");
            var latest=owner.Library.Read(owner.Library.List().Single(entry=>entry.Id!=row.Id).Id);
            latest.Verify();
            Require(reply.ToString().Split(Environment.NewLine,StringSplitOptions.RemoveEmptyEntries)
                    .SequenceEqual(new[]{"SAVED","POSITION"}) &&
                latest.StartTick==game.Tick && latest.EndTick==game.Tick && latest.InputCount==0 &&
                latest.Fork(game.Tick).SaveState().SequenceEqual(game.SaveState()) &&
                pinned.SequenceEqual(File.ReadAllBytes(path)),
                "The recovery save invented history or changed the earlier chained save.");
            Console.WriteLine($"PASS bounded host rollover, spool refusal, exact prefix {savedTick}/{savedInput} and isolated position save");
        }
    }
}
