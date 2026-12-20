#nullable enable
using System;
using System.IO;
using System.Linq;
using Crossing;

internal static class SaveHostChecks
{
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
    private static DuelView SavedReport(DuelSession session, Func<DuelView,bool> condition, string label)
    {
        try
        {
            Wait(() =>
            {
                session.Poll();
                return session.Link?.Latest is DuelView v && condition(v);
            }, label);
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
        Require(session.SaveStatus == "Saved to your library.", session.SaveStatus);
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
            session.Save("Still paused", new[] { draft });
            draft.Orders.Clear();
            SavedReport(session, v => !session.Saving, "Private plan");
            var slot = library.List().Single(e=>e.Title=="Still paused");
            var pending = slot.Draft.Single().Orders.Single();
            Require(pending.Action==cancel.Action && pending.Unit==cancel.Unit && pending.X==cancel.X &&
                Headquarters(session.Link!.Latest!).Jobs.Single().Id==site.Jobs.Single().Id,
                "Saved plan was submitted or its pending ticket changed");
            var same = library.Read(slot.Id);
            Require(same.FinalFingerprint == held.FinalFingerprint && same.InputCount == held.InputCount,
                "Opening a paused game advanced its clock or duplicated a command");
            Require(link.Send(new Directive(Maneuver.Step)), "Resumed step");
            var step = SavedReport(session, v => v.Tick > held.EndTick, "Resumed step receipt");
            Require(step.Tick == held.EndTick + 1 && step.Paused && Headquarters(step).Jobs.Single().Id == site.Jobs.Single().Id &&
                link.SubmitPlan(new[]{pending}, step.Tick),
                "Resumed paid order or plan");
            var after = SaveNow(session, library, "Released");
            var result = after.Fork(after.EndTick).View(0);
            Require(!result.Paused && Headquarters(result).Queued == 0 && result.Stock == view.Config.StartAlloy &&
                link.Send(new Directive(Maneuver.Concede)), "Cancelled job refund");
            SavedReport(session, v => v.Winner == 1, "Completed solo");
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
        using (var session = new DuelSession(exe, Side.Custodians, Arena.Ridge, false, "127.0.0.1", library:library))
        {
            Wait(() => { session.Poll(); return session.Link?.Status == "Waiting for opponent"; }, "Saved pair lobby");
            using var guest = DuelSession.Join(Side.FarShore, session.Invite);
            var west = SavedReport(session, _ => true, "Saved west");
            SavedReport(guest, _ => true, "Saved guest");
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
            Require(library.List().Length == before && guest.Link!.Send(new Directive(Maneuver.Concede)), "Live pair published");
            SavedReport(session, v => v.Winner == 0, "Saved pair result");
            SavedReport(guest, v => v.Winner == 0, "Saved guest result");
        }
        var pair = library.List().Single(e => !e.Solo);
        var source = library.Read(pair.Id);
        Require(!pair.CanResume && pair.Winner == 0 && source.StartTick == 0, "Paired replay permissions");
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

    internal static void SavedVolley(string exe, MatchLibrary library)
    {
        var trigger = DuelChecks.PendingVolley(library);
        var prior = library.Read(trigger.Id).Fork(trigger.EndTick);
        int cut = prior.View(0).EventSerial;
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
            var game = new Duel(Arena.Ridge, Side.FarShore, Side.Custodians,
                Preset((GridField("fog"), 0)), solo:true, freePlacement:false);
            using var record = Scenario.Record(game, 120, 30, watch:true);
            Require(game.Apply(0, Ready) && game.Apply(1, Ready) && game.BothReady, "Saved volley readiness");
            for (int seat = 0; seat < 2; seat++)
                March(game, seat, Own(game, seat, Hull.Patrol).Id, (RidgeLayout.OriginX, RidgeMap.Reference.MainY));
            Until(game, 3000, () => game.View(0).EventSerial > 0, "Saved volley");
            Require(game.Apply(0, new Directive(Maneuver.Pause, 1)) && game.Apply(0, new Directive(Maneuver.Step)),
                "Save a pending step");
            return library.Store("Pending volley", record.Capture());
        }
    }
}
