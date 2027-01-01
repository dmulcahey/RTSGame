#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Crossing;

internal static class SaveHostChecks
{
    // Checks-only child. Use the real host, private parent pipe and loopback
    // orders. Inject pressure at the ordinary free-space check before append.
    // No player executable, peer frame or host setting can enable this gate.
    internal static int HeldHost(string[] args)
    {
        if (args[0]!="--bot" || args[1]!="127.0.0.1" || args[2]!="0" ||
            Environment.GetEnvironmentVariable(DuelSession.LibraryPipe)!="1") return 2;
        string? captureRoot=Environment.GetEnvironmentVariable(DuelSession.DeveloperRecordingDirectory);
        int slot=0;
        long? Space(string folder)
        {
            // The first spool space check can precede its directory's creation.
            string gate=captureRoot ?? folder;
            int index=Interlocked.Increment(ref slot);
            using (new FileStream(Path.Combine(gate,"entered-"+index),FileMode.CreateNew)) { }
            if (File.Exists(Path.Combine(gate,"exit"))) Environment.Exit(3);
            if (File.Exists(Path.Combine(gate,"full"))) return 0;
            string release=Path.Combine(gate,"release-"+index);
            var clock=System.Diagnostics.Stopwatch.StartNew();
            while (!File.Exists(release) && !File.Exists(Path.Combine(gate,"release-all")))
            {
                if (clock.ElapsedMilliseconds>DuelSession.StorageTimeoutMs)
                    throw new IOException("Test gate not released");
                Thread.Sleep(25);
            }
            return File.Exists(Path.Combine(gate,"refuse")) ? 0 : long.MaxValue;
        }
        return DuelHost.Run(args,Space);
    }

    internal static void Run(string executable)
    {
        // macOS's temporary directory can begin with the /var symlink. A real
        // player library requires a physical local path, including its parents.
        static string Physical(DirectoryInfo dir) => dir.LinkTarget != null ? dir.ResolveLinkTarget(true)!.FullName :
            dir.Parent == null ? dir.FullName : Path.Combine(Physical(dir.Parent), dir.Name);
        var temp = Directory.CreateTempSubdirectory("crossing-solo-");
        string root = Physical(temp);
        string? old = Environment.GetEnvironmentVariable("CROSSING_RECORD_DIR");
        try
        {
            string developer = Path.Combine(root, "developer");
            Environment.SetEnvironmentVariable("CROSSING_RECORD_DIR", developer);
            var library = new MatchLibrary(Path.Combine(root, "Private matches é"));
            NetworkChecks.SavedSolo(executable, library, developer);
            Environment.SetEnvironmentVariable("CROSSING_RECORD_DIR", null);
            NetworkChecks.SavedPractice(executable, library);
            NetworkChecks.SavedVolley(executable, library);
            NetworkChecks.StorageRetirement(root);
            foreach (var entry in library.List()) library.Read(entry.Id).Verify();
            Console.WriteLine($"PASS reopened and verified {library.List().Length} private library entries");
        }
        catch
        {
            Scenario.AttachHostEvidence(Path.Combine(root, "developer"));
            Console.Error.WriteLine("Preserved failed save test at " + root);
            throw;
        }
        finally { Environment.SetEnvironmentVariable("CROSSING_RECORD_DIR", old); }
        if (Environment.GetEnvironmentVariable("CROSSING_KEEP_RECORDED_PAIR") == "1")
            Console.WriteLine("Retained solo evidence in " + root);
        else temp.Delete(true);
    }
}

internal static partial class NetworkChecks
{
    // This exercises extra real teardown time only in SAVE_HOST. Revisit the
    // holds when the original 5 s request + 2 s process failure is covered by
    // a cheaper cross-process control. Never extend measured gameplay waits.
    internal static void StorageRetirement(string root)
    {
        string helper=Path.Combine(root,"held-host");
        static string Quoted(string value) => "'"+value.Replace("'","'\\''")+"'";
        string runtime=Environment.ProcessPath!;
        string command=Quoted(runtime);
        if (Path.GetFileName(runtime)=="dotnet")
            command+=" "+Quoted(typeof(SaveHostChecks).Assembly.Location);
        File.WriteAllText(helper,$"#!/bin/sh\nexec {command} --storage-pressure \"$@\"\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(helper,UnixFileMode.UserRead|UnixFileMode.UserExecute);
        foreach (string mode in new[]{"recover","timeout","replay","full","exit","refuse","developer"})
        {
            bool developer=mode=="developer";
            bool manual=mode!="replay" && !developer;
            string target=HostRecordings.PrivateDirectory(Path.Combine(root,"pressure-"+mode)).FullName;
            string folder=developer ? Path.Combine(target,"completed") : target;
            var library=new MatchLibrary(folder);
            void Signal(string name) => File.WriteAllText(Path.Combine(target,name),"");
            void Entered(int slot) => Wait(()=>File.Exists(Path.Combine(target,"entered-"+slot)),
                "Storage worker did not reach "+mode+" slot "+slot);
            if (mode is "full" or "exit" or "refuse") Signal(mode);
            DuelSession Start()
            {
                string? prior=Environment.GetEnvironmentVariable(DuelSession.DeveloperRecordingDirectory);
                try
                {
                    if (developer) Environment.SetEnvironmentVariable(DuelSession.DeveloperRecordingDirectory,target);
                    return new DuelSession(helper,Side.Custodians,Arena.Ridge,true,"127.0.0.1",library:developer ? null : library);
                }
                finally { Environment.SetEnvironmentVariable(DuelSession.DeveloperRecordingDirectory,prior); }
            }
            using var session=Start();
            void ObserveRetirement() => Scenario.ObserveOutcome("Storage/" + mode, new
            {
                Exit = session.HostExit.ToString(), Request = session.RequestState.ToString(),
                Replay = session.ReplayState.ToString(), Capture = session.CaptureState.ToString(),
                Warning = session.RetirementWarning.Length > 0,
                Entries = developer ? Directory.GetFiles(folder, "*.rcm").Length : library.List().Length
            });
            void WaitForExtension(Task stop)
            {
                Wait(()=>session.HostGraceMs>DuelSession.RecordingGraceMs || stop.IsCompleted,"No private drain extension");
                Require(!stop.IsCompleted,"Stopped before the held recording could drain");
            }
            try
            {
                if (mode=="recover")
                {
                    foreach (int invalid in new[]{-1,DuelSession.StorageTimeoutMs+1})
                    {
                        try { session.Retire(invalid); throw new InvalidOperationException("Invalid retirement budget admitted"); }
                        catch (ArgumentOutOfRangeException) { }
                    }
                }
                SavedReport(session,v=>v.Tick==0,"Pressure deployment");
                var link=session.Link!;
                Require(link.Send(new Directive(Maneuver.Commit,1)),"Pressure commit");
                SavedReport(session,v=>v.Tick>0,"Pressure start");
                Require(link.Send(new Directive(Maneuver.Pause,1)),"Pressure pause");
                int tick=SavedReport(session,v=>v.Paused,"Pressure paused").Tick;
                if (manual)
                {
                    Require(session.CanSave,"Pressure save unavailable");
                    if (mode=="exit")
                    {
                        session.Save("<bad title>");
                        Wait(()=>!session.Saving,"First refusal before EOF");
                        Require(session.RequestState==DuelSession.WriteState.Failed,"Expected rejected title before EOF");
                    }
                    session.Save("Held copy");
                    Entered(1);
                }
                if (mode=="refuse")
                {
                    // The disk denial arrives after the last desk poll but
                    // before the retiring worker starts. Never read SaveStatus.
                    Require(session.Saving,"Storage denial was not held");
                    Signal("release-1");
                    Wait(()=>!session.Saving,"Missing manual refusal");
                    session.Dispose();
                    Require(session.HostExit==ServerProcess.Exit.Exited &&
                        session.RequestState==DuelSession.WriteState.Failed &&
                        session.ReplayState==DuelSession.WriteState.None && session.RetirementWarning.Length>0 &&
                        library.List().Length==0,"Silenced a manual refusal between poll and retirement");
                    ObserveRetirement();
                    continue;
                }
                if (mode!="exit")
                {
                    Require(link.Send(new Directive(Maneuver.Concede)),"Pressure concede");
                    SavedReport(session,v=>v.Winner==1,"Terminal report blocked by storage");
                    if (mode!="full")
                        Wait(()=>(developer ? session.CaptureState : session.ReplayState)==DuelSession.WriteState.Pending,
                            "Missing pending recording");
                    if (!manual) Entered(1);
                }
                if (developer)
                {
                    var stop=Task.Run(session.Dispose);
                    try
                    {
                        WaitForExtension(stop);
                        // Append the final segment, close the chain, then
                        // publish the ordinary developer recording.
                        Signal("release-1");
                        Entered(2);
                        Signal("release-2");
                        Entered(3);
                        Require(session.CaptureState==DuelSession.WriteState.Pending && !stop.IsCompleted,
                            "Developer recording confirmed before publication");
                    }
                    finally { Signal("release-all"); stop.GetAwaiter().GetResult(); }
                    var completed=RecordedMatch.Decode(File.ReadAllBytes(Directory.GetFiles(folder,"*.rcm").Single()));
                    completed.Verify();
                    Require(completed.EndTick==tick && completed.Fork(tick).Winner==1 &&
                        session.CaptureState==DuelSession.WriteState.Confirmed && session.ReplayState==DuelSession.WriteState.None &&
                        session.HostExit==ServerProcess.Exit.Exited && session.HostGraceMs>DuelSession.RecordingGraceMs &&
                        session.RetirementWarning=="","Failed to drain a developer-only capture");
                    ObserveRetirement();
                    continue;
                }
                if (mode=="recover")
                {
                    Require(session.RequestState==DuelSession.WriteState.Pending && library.List().Length==0,
                        "Premature storage acknowledgement");
                    using var started=new ManualResetEventSlim();
                    var stop=Task.Run(()=>{started.Set();session.Dispose();});
                    const int formerSaveMs=5000;
                    try
                    {
                        Require(started.Wait(formerSaveMs) &&
                            !stop.Wait(formerSaveMs+DuelSession.RecordingGraceMs+250),
                            "Retired during the held manual write");
                        Signal("release-1");
                        Entered(2);
                        Wait(()=>!session.Saving,"No manual acknowledgement");
                        Require(session.RequestState==DuelSession.WriteState.Confirmed &&
                            session.ReplayState==DuelSession.WriteState.Pending,"Missing manual reply or pending replay");
                        WaitForExtension(stop);
                        // The recovered terminal match takes independent
                        // space checks for its segment, seal and destination.
                        Signal("release-2");
                        Entered(3);
                        Require(session.ReplayState==DuelSession.WriteState.Pending && !stop.IsCompleted,
                            "Confirmed a replay before its terminal seal");
                        Signal("release-3");
                        Entered(4);
                        Require(session.ReplayState==DuelSession.WriteState.Pending && !stop.IsCompleted &&
                            library.List().Length==1,"Confirmed or exposed a replay before private publication");
                    }
                    finally
                    {
                        Signal("release-all");
                        stop.GetAwaiter().GetResult();
                    }
                    Require(session.HostExit==ServerProcess.Exit.Exited && session.RetirementWarning=="" &&
                        session.ReplayState==DuelSession.WriteState.Confirmed &&
                        session.HostGraceMs>DuelSession.RecordingGraceMs &&
                        session.HostGraceMs<=DuelSession.StorageTimeoutMs-formerSaveMs &&
                        session.SaveStatus=="Saved to your library.",
                        $"Recovery retirement: exit {session.HostExit}, replay {session.ReplayState}, " +
                        $"grace {session.HostGraceMs} ms, save '{session.SaveStatus}', warning '{session.RetirementWarning}'");
                    var slots=library.List();
                    var live=library.Read(slots.Single(row=>row.CanResume).Id);
                    var final=library.Read(slots.Single(row=>!row.CanResume).Id);
                    live.Verify();
                    final.Verify();
                    var paused=live.Fork(live.EndTick);
                    Require(paused.Paused && paused.Winner==RidgeOutcome.Playing && live.EndTick==tick &&
                        final.EndTick==tick && final.Fork(final.EndTick).Winner==1 &&
                        final.Fork(tick,live.InputCount).SaveState().SequenceEqual(paused.SaveState()),
                        "Reopened private files drifted from the admitted owner cuts");
                }
                else
                {
                    if (mode is "timeout" or "replay")
                    {
                        // A short injected budget exercises the same deadline
                        // without spending a full minute per stopped helper.
                        const int shortBudgetMs=250;
                        var stop=Task.Run(()=>session.Retire(shortBudgetMs));
                        try { Require(stop.Wait(TimeSpan.FromSeconds(5)),"Private shutdown exceeded its bounded grace"); }
                        finally
                        {
                            Signal("release-all");
                            stop.GetAwaiter().GetResult();
                        }
                        Require(mode=="timeout" ? session.HostGraceMs==0 : session.HostGraceMs<=shortBudgetMs,
                            "Restarted the process deadline after exhausting the private request budget");
                    }
                    else session.Dispose();
                    bool expired=mode is "timeout" or "replay";
                    var outcome=mode=="full" ? DuelSession.WriteState.Failed : DuelSession.WriteState.Unconfirmed;
                    Require(session.HostExit==(expired ? ServerProcess.Exit.Escalated : ServerProcess.Exit.Exited) &&
                        session.RequestState==(manual ? outcome : DuelSession.WriteState.None) &&
                        session.ReplayState==(mode=="exit" ? DuelSession.WriteState.None : outcome) &&
                        session.RetirementWarning.Length>0 && !session.RetirementWarning.Contains(folder) &&
                        (mode!="exit" || session.RetirementWarning=="A recording failed and another could not be confirmed.") &&
                        library.List().Length==0,$"Incorrect {mode} retirement {session.HostExit} " +
                        $"{session.RequestState} / {session.ReplayState} / {session.RetirementWarning}");
                }
                ObserveRetirement();
            }
            finally
            {
                Signal("release-all");
            }
        }
        Console.WriteLine("PASS held private save, terminal replay and developer capture, exact readbacks, shared deadline, late refusal, full disk and EOF");
    }

    private static DuelView SavedReport(DuelSession session, Func<DuelView,bool> condition, string label)
    {
        try
        {
            WaitForHost(session, link => link.Latest is DuelView v && condition(v), label);
        }
        catch (TimeoutException)
        {
            var v = session.Link?.Latest;
            Console.Error.WriteLine($"{label}, link {session.Link?.Status}, tick {v?.Tick}, plan {v?.Plan}, paused {v?.Paused}, " +
                $"stock {v?.Stock}, revision {v?.ConfigRevision}, winner {v?.Winner}, save {session.SaveStatus}");
            throw;
        }
        return session.Link!.Latest!;
    }

    private static RecordedMatch SaveNow(DuelSession session, MatchLibrary library, string title)
    {
        Require(session.CanSave, "Save unavailable for " + title);
        session.Save(title);
        SavedReport(session, _ => !session.Saving, "Save " + title);
        Require(session.SaveStatus == "Saved to your library." &&
            session.RequestState == DuelSession.WriteState.Confirmed, session.SaveStatus);
        var entry = library.List().Single(e => e.Title == title);
        Require(entry.CanResume && entry.CanWatchAll && entry.West == session.Link!.Latest!.Own, "Saved permissions");
        var match = library.Read(entry.Id);
        match.Verify();
        return match;
    }

    private static void RefuseLoad(string exe, MatchLibrary library, MatchEntry entry, Side side, int tick = -1)
    {
        using var bad = new DuelSession(exe, side, Arena.Ridge, true, "127.0.0.1", library:library,
            resumeId:entry.Id, practiceTick:tick);
        try { SavedReport(bad, _ => true, "Refuse saved position"); }
        catch (IOException) { Require(bad.Link == null, "Invalid position admitted"); return; }
        throw new InvalidOperationException("Invalid position opened");
    }

    internal static void SavedChain(string exe, MatchLibrary library)
    {
        const Side west=Side.Custodians;
        const string nextTitle="After a paid order";
        var game=new Duel(Arena.Ridge,west,Side.FarShore,RidgeConfig.Standard,true,RidgeMap.Generate(68231),7);
        MatchEntry source;
        using (var writer=library.NewRecordingChain())
        {
            using var record=game.Record(watch:true);
            // Author a small real chain, then open it using the ordinary
            // helper executable and the same owner protocol as any save.
            record.ContinueIn(writer,targetEntries:2);
            var ready=new Directive(Maneuver.Commit,1);
            Require(game.Apply(0,ready) && game.Apply(1,ready),"Start the chained Solo control");
            game.Step();
            Require(game.Apply(0,new Directive(Maneuver.Pause,1)) && game.Paused && record.HasRolled,
                "Pause after a real chain rollover");
            source=library.Store("Before resume",record.SealForDelivery());
            library.RetireChain(writer);
        }
        string original=Directory.GetFiles(library.Folder).Single();
        byte[] originalBytes=File.ReadAllBytes(original), originalState=game.SaveState();
        int segments;
        long sourceApplied;
        using (var playback=library.OpenPlayback(source.Id,atEnd:true))
        {
            segments=playback.SegmentCount;
            sourceApplied=playback.EndApplied;
            Require(playback.IsSealedFile && segments>1 && playback.Game.SaveState().SequenceEqual(originalState),
                "Initial chained save did not preserve the authored cut");
        }
        var reserved=new Directive(Maneuver.Reserve,0,5);
        using (var session=new DuelSession(exe,west,Arena.Ridge,true,"127.0.0.1",library:library,resumeId:source.Id))
        {
            var before=SavedReport(session,v=>v.Paused,"Chained Solo resume");
            Require(before.Tick==source.EndTick && RecordedPacket(before).SequenceEqual(RecordedPacket(game.View(0))),
                "Native helper opened a different source cut");
            var link=session.Link!;
            Require(link.Send(new Directive(Maneuver.Train,Headquarters(before).Id,(int)Hull.Patrol)),
                "Send a paid order after chained resume");
            var paid=SavedReport(session,v=>Headquarters(v).Queued==1,"Paid order after chained resume");
            Require(paid.Paused && paid.Stock==before.Stock-before.Config.Price(Hull.Patrol) &&
                link.Send(new Directive(Maneuver.Step)),"Native chained resume did not apply the paid order");
            SavedReport(session,v=>v.Tick==before.Tick+1 && v.Paused,"Single step after chained resume");
            session.Save(nextTitle,new[]{new PlanRow { Revision=paid.ConfigRevision, Orders={reserved} }});
            SavedReport(session,_=>!session.Saving,"Save after chained resume");
            Require(session.RequestState==DuelSession.WriteState.Confirmed,session.SaveStatus);
        }
        var entry=library.List().Single(e=>e.Title==nextTitle);
        using var continued=library.OpenPlayback(entry.Id,atEnd:true);
        var report=continued.Game.View(0);
        Require(continued.IsSealedFile && continued.SegmentCount>segments && continued.EndApplied>sourceApplied &&
            continued.StartTick==source.StartTick && continued.EndTick==source.EndTick+1 &&
            report.Paused && Headquarters(report).Jobs.Single().Kind==Hull.Patrol &&
            entry.Draft.Single().Orders.SequenceEqual(new[]{reserved}) && report.KeepAlloy==game.View(0).KeepAlloy,
            "Follow-up save lost the history, paid job or unapplied private draft");
        byte[] extendedState=continued.Game.SaveState();
        continued.Seek(source.EndTick,sourceApplied);
        Require(continued.Game.SaveState().SequenceEqual(originalState) &&
            File.ReadAllBytes(original).SequenceEqual(originalBytes),"Continued save changed its original cut or source file");
        using var reopened=new DuelSession(exe,west,Arena.Ridge,true,"127.0.0.1",library:library,resumeId:entry.Id);
        var resumed=SavedReport(reopened,v=>v.Paused,"Reopen extended chain");
        Require(RecordedPacket(resumed).SequenceEqual(RecordedPacket(report)),
            "Native helper reopened a different extended cut");
        Require(reopened.Link!.Send(new Directive(Maneuver.Concede)), "Concede from extended Solo");
        SavedReport(reopened,v=>v.Winner==1,"Terminal report from extended Solo");
        reopened.Dispose();
        Require(reopened.HostExit==ServerProcess.Exit.Exited && reopened.RetirementWarning=="" &&
            reopened.ReplayState==DuelSession.WriteState.Confirmed &&
            reopened.CaptureState==DuelSession.WriteState.None, "Missing automatic chained Solo replay");
        var replay=library.List().Single(e=>!e.CanResume);
        using var completed=library.OpenPlayback(replay.Id,atEnd:true);
        Require(completed.IsSealedFile && completed.SegmentCount>continued.SegmentCount &&
            completed.EndTick==continued.EndTick && completed.EndApplied==continued.EndApplied+1 &&
            completed.Game.Winner==1 && replay.Draft.Count==0,
            "Terminal publication lost the same-tick concession or released a private draft");
        completed.Seek(continued.EndTick,continued.EndApplied);
        Require(completed.Game.SaveState().SequenceEqual(extendedState) &&
            File.ReadAllBytes(original).SequenceEqual(originalBytes),
            "Terminal publication altered the resumed cut or its source");
        Console.WriteLine($"PASS native helper resumed, extended and published chained Solo ({segments} to {continued.SegmentCount} to {completed.SegmentCount} segments)");
    }

    internal static void SavedSolo(string exe, MatchLibrary library, string developer)
    {
        const string running = "Open water", paused = "Côte / reserve";
        const Side west = Side.FarShore;
        RecordedMatch held, live;
        using (var session = new DuelSession(exe, west, Arena.Ridge, true, "127.0.0.1", library:library))
        {
            var opening = SavedReport(session, v => v.Tick == 0, "Fresh solo deployment");
            var link = session.Link!;
            Require(!session.CanSave && session.SaveStatus == "" && !session.Saving &&
                session.Invite == "" && link.Send(new Directive(Maneuver.Commit, 1)), "Opening privileges");
            SavedReport(session, v => v.Tick > 2, "Fresh AI start");
            session.Save("<bad title>");
            SavedReport(session, _ => !session.Saving, "Rejected title");
            Require(library.List().Length == 0 && session.SaveStatus.Contains("title"), "Invalid title stored");
            live = SaveNow(session, library, running);
            Require(!live.Fork(live.EndTick).Paused && live.Inputs.Any(i => i.Origin == InputOrigin.Decision),
                "Lost running AI state");
            Require(link.Send(new Directive(Maneuver.Pause, 1)) &&
                link.Send(new Directive(Maneuver.Tune, 8, 150, 0)) &&
                link.Send(new Directive(Maneuver.Train, Headquarters(opening).Id, (int)Hull.Patrol)), "Solo plan");
            // Do not wait for the private report. The save must include all
            // three commands even if the request overtakes the TCP writer.
            held = SaveNow(session, library, paused);
            var game = held.Fork(held.EndTick);
            var view = game.View(0);
            Require(game.Paused && game.ConfigRevision == 1 && view.Config.HealthPercent == 150 &&
                Headquarters(view).Jobs.Single().Kind == Hull.Patrol && view.Stock == opening.Stock - view.Config.Price(Hull.Patrol),
                "A save overtook the pause, price or paid job");
            // A private helper request is fenced by the decision the desk
            // has consumed. Preserve a real rejection at the same paused tick.
            SavedReport(session,v=>v.Paused && v.ConfigRevision==1 && Headquarters(v).Queued==1,"Paused capture");
            Require(link.Send(new Directive(Maneuver.Tune,8,160,0)),"Stale tune frame");
            long sequence=link.SubmittedOrders;
            Wait(()=>
            {
                while (link.TryReadReceipt(out var receipt))
                    if (receipt.Sequence==sequence) return receipt.Result.Stage==RidgeOrderStage.Refused;
                return false;
            },"Stale tune refusal");
            var current=link.Latest!;
            Require(session.CaptureIssue(current.Tick,current.ConfigRevision,sequence-1).Result==null,
                "Admitted a capture without the latest decision");
            var pending=session.CaptureIssue(current.Tick,current.ConfigRevision,sequence);
            SavedReport(session,_=>pending.IsCompleted,"Local issue request");
            string id=pending.Result ?? throw new InvalidOperationException("Host did not stage the issue");
            var issue=new MatchIssue(current,0,new[]{Headquarters(current).Id},Headquarters(current).Id,IssueTest.Actor);
            library.FinishIssue(id,issue,item=>System.Text.Json.JsonSerializer.Serialize(item,
                new System.Text.Json.JsonSerializerOptions { IncludeFields=true, IgnoreReadOnlyProperties=true }));
            string folder=Path.Combine(Path.GetDirectoryName(library.Folder)!,MatchLibrary.IssueFolder,id);
            var exported=RecordedMatch.Decode(File.ReadAllBytes(Path.Combine(folder,"match.rcm")));
            exported.Verify();
            ScenarioScript.Run(File.ReadAllText(Path.Combine(folder,"steps.json")),exported).Verify();
            Require(!issue.admin.Last().accepted && issue.admin.Last().action=="Tune" && issue.tick==held.EndTick &&
                issue.applied==held.InputCount+1 && link.Latest!.Paused && link.Latest.ConfigRevision==1 &&
                library.List().Length==2 && library.Read(library.List().Single(e=>e.Title==paused).Id).FinalFingerprint==held.FinalFingerprint,
                "Capture lost the refusal, changed the live game or published a new slot");
            session.Dispose();
            Require(session.RetirementWarning=="" && session.HostExit==ServerProcess.Exit.Exited,
                "A successful retry did not clear the earlier title refusal");
            Console.WriteLine("PASS private owner pipe, exact refused edit, reopened scenario and untouched player library");
        }
        var entries = library.List();
        Require(entries.Length == 2 && entries.All(e => e.CanResume), "Quitting solo published a concession");
        var resumed = entries.Single(e => e.Title == running);
        var frozen = entries.Single(e => e.Title == paused);
        RefuseLoad(exe, library, frozen, Side.Custodians);
        using (var session = new DuelSession(exe, west, Arena.Ridge, true, "127.0.0.1", library:library, resumeId:resumed.Id))
        {
            var continued = SavedReport(session, v => v.Tick > live.EndTick + v.Config.ThinkTicks, "Running resume and next AI plan");
            Require(!continued.Paused && continued.Plan == 1 && session.Link!.Send(new Directive(Maneuver.Pause, 1)),
                "Running save reopened deployment");
            var next = SaveNow(session, library, "Next plan");
            var expected = live.Fork(live.EndTick);
            while (expected.Tick < next.EndTick) { expected.Think(1); expected.Step(); }
            Require(expected.Apply(0, new Directive(Maneuver.Pause, 1)) &&
                next.Inputs.Skip(live.InputCount).Any(i => i.Origin == InputOrigin.Decision) &&
                expected.SaveState().SequenceEqual(next.Fork(next.EndTick).SaveState()),
                "Resumed AI does not match uninterrupted play");
        }
        using (var session = new DuelSession(exe, west, Arena.Ridge, true, "127.0.0.1", library:library, resumeId:frozen.Id))
        {
            var view = SavedReport(session, v => v.Paused, "Paused resume");
            var link = session.Link!;
            Require(view.Tick == held.EndTick && RecordedPacket(view).SequenceEqual(RecordedPacket(held.Fork(held.EndTick).View(0))),
                "Changed first paused seat packet");
            var site = Headquarters(view);
            var cancel = new Directive(Maneuver.CancelJob, site.Id, site.Jobs.Single().Id);
            var draft = new PlanRow { Revision = view.ConfigRevision };
            draft.Orders.Add(cancel);
            var nine=Enumerable.Range(1,8).Select(alloy=>new PlanRow { Revision=view.ConfigRevision,
                Orders={new Directive(Maneuver.Reserve,0,alloy)} }).Append(draft).ToArray();
            session.Save("Still paused",nine);
            draft.Orders.Clear();
            SavedReport(session, v => !session.Saving, "Private plan");
            var slot = library.List().Single(e=>e.Title=="Still paused");
            var pending = slot.Draft.SelectMany(row=>row.Orders).ToArray();
            var expected = Enumerable.Range(1,8).Select(alloy=>new Directive(Maneuver.Reserve,0,alloy)).Append(cancel);
            Require(slot.Draft.Count==9 && pending.SequenceEqual(expected) &&
                Headquarters(session.Link!.Latest!).Jobs.Single().Id==site.Jobs.Single().Id,
                "Saved plan was submitted or its pending ticket changed");
            var same = library.Read(slot.Id);
            Require(same.FinalFingerprint == held.FinalFingerprint && same.InputCount == held.InputCount,
                "Opening a paused game advanced its clock or duplicated a command");
            Require(link.Send(new Directive(Maneuver.Step)), "Resumed step");
            var step = SavedReport(session, v => v.Tick > held.EndTick, "Resumed step receipt");
            Require(step.Tick == held.EndTick + 1 && step.Paused && Headquarters(step).Jobs.Single().Id == site.Jobs.Single().Id &&
                link.SubmitPlan(pending, step.Tick),
                "Resumed paid order or plan");
            var after = SaveNow(session, library, "Released");
            var result = after.Fork(after.EndTick).View(0);
            var applied=Enumerable.Range(same.InputCount,after.InputCount-same.InputCount).Select(after.Input)
                .Where(input=>input.Origin==InputOrigin.Player && input.Accepted &&
                    (input.Order.Action is Maneuver.Reserve or Maneuver.CancelJob)).Select(input=>input.Order);
            Require(applied.SequenceEqual(pending) && !result.Paused && result.KeepAlloy==8 &&
                Headquarters(result).Queued == 0 && result.Stock == view.Config.StartAlloy &&
                link.Send(new Directive(Maneuver.Concede)), "Cancelled job refund");
            SavedReport(session, v => v.Winner == 1, "Completed solo");
            session.Dispose();
            Require(session.HostExit==ServerProcess.Exit.Exited && session.RetirementWarning=="" &&
                session.ReplayState==DuelSession.WriteState.Confirmed && session.CaptureState==DuelSession.WriteState.Confirmed,
                "Missing private replay or developer receipt");
        }
        var replay = library.List().Single(e => !e.CanResume);
        var completed = library.Read(replay.Id);
        Require(replay.Solo && replay.Winner == 1 && replay.CanWatchAll && replay.StartTick == 0 &&
            completed.Fork(held.EndTick, held.InputCount).SaveState().SequenceEqual(held.Fork(held.EndTick).SaveState()) &&
            library.Read(frozen.Id).FinalFingerprint == held.FinalFingerprint &&
            Directory.GetFiles(Path.Combine(developer, "completed"), "*.rcm")
                .Any(file => RecordedMatch.Decode(File.ReadAllBytes(file)).FinalFingerprint == completed.FinalFingerprint),
            "Lost original history or conflicting development capture");
        RefuseLoad(exe, library, replay, west);
        Console.WriteLine($"PASS solo {replay.Board} seed={completed.Seed} draw={completed.Fork(0).StartDraw} " +
            $"running={live.EndTick} held={held.EndTick} final={completed.EndTick} hash={completed.FinalFingerprint}");
    }

    internal static void SavedPractice(string exe, MatchLibrary library)
    {
        int before = library.List().Length;
        var opening = System.Diagnostics.Stopwatch.StartNew();
        using (var session = new DuelSession(exe, Side.Custodians, Arena.Ridge, false, "127.0.0.1", library:library))
        {
            WaitForLobby(session, "Saved pair lobby");
            long ready = opening.ElapsedMilliseconds;
            using var guest = DuelSession.Join(Side.FarShore, session.Invite);
            DuelView west, east;
            try
            {
                WaitForOpenings("saved pair opening",session.Link!,guest.Link!);
                west = SavedReport(session, _ => true, "Saved west");
                east = SavedReport(guest, _ => true, "Saved guest");
            }
            finally
            {
                Console.WriteLine($"Saved pair lobby={ready}ms total={opening.ElapsedMilliseconds}ms " +
                    $"west={session.Link?.Status} guest={guest.Link?.Status}");
            }
            RidgePair(west, east);
            Require(west.Tick == 0 && west.Layout.SameSurvey(east.Layout), "Saved pair opening diverged");
            Require(session.Link!.Send(new Directive(Maneuver.Commit, 1)) && guest.Link!.Send(new Directive(Maneuver.Commit, 1)),
                "Saved pair deploy");
            SavedReport(session, v => v.Tick > 0, "Saved pair start");
            SavedReport(guest, v => v.Tick > 0, "Saved guest start");
            session.Save("Host cannot save");
            guest.Save("Guest cannot save");
            Require(session.CaptureIssue(1,0,1).Result==null && guest.CaptureIssue(1,0,1).Result==null,
                "Private capture exposed to a live pair");
            Require(!session.CanSave && !guest.CanSave && !session.Saving && !guest.Saving &&
                session.Link.Send(new Directive(Maneuver.Train, Headquarters(west).Id, (int)Hull.Patrol)), "Paired save exposed");
            SavedReport(session, v => Headquarters(v).Queued == 1, "Saved pair payment");
            string guestStatus=guest.SaveStatus;
            Require(library.List().Length == before && guest.Link!.Send(new Directive(Maneuver.Concede)), "Live pair published");
            SavedReport(session, v => v.Winner == 0, "Saved pair result");
            SavedReport(guest, v => v.Winner == 0, "Saved guest result");
            session.Dispose();
            Require(session.ReplayState==DuelSession.WriteState.Confirmed && session.RetirementWarning=="" &&
                guest.ReplayState==DuelSession.WriteState.None && guest.SaveStatus==guestStatus,
                "Private replay status missing or disclosed to guest");
        }
        var pair = library.List().Single(e => !e.Solo);
        var source = library.Read(pair.Id, out var verified);
        Require(!pair.CanResume && pair.Winner == 0 && source.StartTick == 0, "Paired replay permissions");
        CheckedPractice(source, verified);
        RefuseLoad(exe, library, pair, pair.West);
        RefuseLoad(exe, library, pair, pair.West, source.EndTick);
        using (var practice = new DuelSession(exe, pair.West, Arena.Ridge, true, "127.0.0.1", library:library,
            resumeId:pair.Id, practiceTick:source.EndTick, practiceApplied:source.InputCount - 1))
        {
            var v = SavedReport(practice, x => x.Tick >= source.EndTick, "Open same-tick branch");
            var hq = Headquarters(v);
            Require(v.Solo && v.Winner == -1 && practice.CanSave && practice.Link!.Send(
                new Directive(Maneuver.CancelJob, hq.Id, hq.Jobs.Single().Id)), "Practice handover");
            SavedReport(practice, x => x.Tick > source.EndTick + x.Config.ThinkTicks, "New practice controller plan");
            var branch = SaveNow(practice, library, "Different decision");
            Require(branch.StartTick == source.EndTick &&
                branch.Inputs.All(i => i.Order.Action != Maneuver.Commit || i.Origin == InputOrigin.Decision) &&
                branch.Inputs.Any(i => i.Origin == InputOrigin.Decision && i.Seat == 1) &&
                branch.Fork(branch.StartTick, 0).View(0).Stock == v.Stock &&
                branch.Fork(branch.EndTick).View(0).Stock == v.Config.StartAlloy &&
                library.Read(pair.Id).FinalFingerprint == source.FinalFingerprint, "Practice altered the previous game");
        }
        Require(library.List().Length == before + 2, "Practice quit added an unwanted replay");
        Console.WriteLine($"PASS paired {pair.Board} seed={source.Seed} branch={source.EndTick} " +
            $"operation={source.InputCount - 1} original={source.FinalFingerprint}");
    }

    // Reuse is confined to a verified cursor. Compare with a separately
    // decoded real opening, then damage only that private copy in memory.
    private static void CheckedPractice(RecordedMatch source, MatchCursor verified)
    {
        var end = verified.VerifiedGame;
        var copy = RecordedMatch.Decode(source.Encode());
        try
        {
            copy.Practice(copy.EndTick, copy.InputCount - 1, verified);
            throw new InvalidOperationException("Practice accepted another history's cursor");
        }
        catch (ArgumentException error) when (error.ParamName == "point") { }
        Require(ReferenceEquals(verified.VerifiedGame, end), "Foreign seek disturbed the verified match");

        var separate = copy.Open(copy.StartTick, 0);
        var original = separate.VerifiedGame;
        verified.Seek(source.StartTick, 0);
        var first = verified.VerifiedGame;
        Require(ReferenceEquals(first.CheckpointSurvey, end.CheckpointSurvey) &&
            !ReferenceEquals(first.CheckpointSurvey, original.CheckpointSurvey) &&
            first.SaveState().SequenceEqual(original.SaveState()), "Survey reuse crossed histories or retained a later layer");
        RidgePair(first.View(0), first.View(1));
        var practice = source.Practice(source.EndTick, source.InputCount - 1, verified);
        Require(!end.Solo && end.Winner == 0 && practice.Solo && practice.Winner < 0 &&
            Headquarters(practice.View(0)).Queued == 1, "Practice changed the original or lost the paid ticket");

        var mark=copy.Marks[0];
        var opening=(byte[])mark.State!.Clone();
        using var fields = new MemoryStream();
        using var writer = new BinaryWriter(fields);
        for (int i = 0; i < RidgeMap.Fields; i++) writer.Write(original.CheckpointSurvey[i]);
        int at = opening.AsSpan().IndexOf(fields.ToArray());
        Require(at > 0, "Missing checkpoint survey for invalid control");
        int stamp=at+RidgeMap.Fields*sizeof(int);
        Require(System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(opening.AsSpan(stamp))==
            original.CheckpointSurvey.SurveyStamp,"Missing generated survey stamp");
        void RefuseSeek(int offset,string reason)
        {
            separate.Seek(copy.EndTick);
            opening[offset]^=1;
            // A packed opening expands into temporary bytes. Install the
            // actual changed block in this private cursor's verification index.
            copy.Marks[0]=new MatchMark(mark.Tick,mark.Applied,mark.Hash,opening);
            try
            {
                separate.Seek(copy.StartTick,0);
                throw new InvalidOperationException("Reused changed checkpoint terrain");
            }
            catch (InvalidDataException error) when (error.Message==reason) { }
            finally { copy.Marks[0]=mark; opening[offset]^=1; }
        }
        RefuseSeek(stamp,"Generated survey changed during replay.");
        RefuseSeek(stamp-sizeof(int),"Deployment survey changed during replay.");
    }

    internal static void SavedVolley(string exe, MatchLibrary library)
    {
        var trigger = DuelChecks.PendingVolley(library);
        var prior = library.Read(trigger.Id).Fork(trigger.EndTick);
        long cut = prior.View(0).EventSerial;
        using var session = new DuelSession(exe, trigger.West, Arena.Ridge, true, "127.0.0.1", library:library, resumeId:trigger.Id);
        var first = SavedReport(session, v => v.Tick > trigger.EndTick, "Pending single step");
        Require(first.Paused && first.Tick == trigger.EndTick + 1 && cut > 0 && first.Events.All(e => e.Serial > cut) &&
            session.Link!.Send(new Directive(Maneuver.Pause, 0)), "Restored step or old event repeated");
        SavedReport(session, v => v.EventSerial > cut, "First fresh volley");
        var batch = session.Link!.Consume()!.Events;
        Require(batch.Length > 0 && batch[0].Serial == cut + 1 && batch.All(e => e.Serial > cut), "Historical event escaped");
        Console.WriteLine($"PASS pending step at {trigger.EndTick}, historical serial {cut}, new serial {batch[0].Serial}");
    }
}

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static MatchEntry PendingVolley(MatchLibrary library)
        {
            var (played,launch,_)=RecordedGuardVolley();
            var game=played.Practice(launch);
            Require(game.Solo && game.View(0).Events.Any(e=>e.Tick==launch && e.Phase==RidgeEventPhase.Launch),
                "Saved volley missing from the player view");
            using var record = Scenario.Record(game, 120, 30, watch:true, seed:played.Seed);
            Require(game.Apply(0, new Directive(Maneuver.Pause, 1)) && game.Apply(0, new Directive(Maneuver.Step)),
                "Save a pending step");
            return library.Store("Pending volley", record.Capture());
        }
    }
}
