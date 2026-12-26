#nullable enable
using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        internal static bool StageRequested(string[] args) =>
#if ENABLE_IL2CPP && UNITY_STANDALONE_OSX && !UNITY_EDITOR && !CROSSING_DIAGNOSTICS
            Application.isBatchMode && Array.IndexOf(args,"-crossing-stage-smoke")>=0;
#else
            false;
#endif

#if ENABLE_IL2CPP && UNITY_STANDALONE_OSX && !UNITY_EDITOR && !CROSSING_DIAGNOSTICS
        private static void RequireStage(bool valid,string step)
        {
            if (!valid) throw new InvalidOperationException("Stage smoke failed at "+step);
        }

        // No supplied profile, match file, commands or opponent information.
        // The launcher owns a one-use empty home in the private temporary tree.
        partial void PrepareStage(string[] args,ref string? isolated)
        {
            if (!StageRequested(args)) return;
            try
            {
                string home=Environment.GetEnvironmentVariable("HOME") ?? "";
                string root=Path.GetDirectoryName(home) ?? "";
                RequireStage(Path.GetDirectoryName(root)=="/private/tmp" &&
                    Path.GetFileName(root).StartsWith("crossing-stage-",StringComparison.Ordinal) &&
                    Path.GetFileName(home)=="home" && Path.GetFullPath(home)==home &&
                    home==Environment.GetEnvironmentVariable("CFFIXED_USER_HOME") &&
                    home==Environment.GetEnvironmentVariable("DOTNET_CLI_HOME") &&
                    (File.GetAttributes(root)&FileAttributes.ReparsePoint)==0 &&
                    (File.GetAttributes(home)&FileAttributes.ReparsePoint)==0,"isolated home");
                isolated=Path.Combine(home,"Stage");
                RequireStage(!Directory.EnumerateFileSystemEntries(home).Contains(isolated,StringComparer.OrdinalIgnoreCase),"fresh profile");
                Directory.CreateDirectory(isolated);
                RequireStage(SystemInfo.graphicsDeviceType==GraphicsDeviceType.Metal,"Metal");
                StartCoroutine(CheckStage());
            }
            catch (Exception error) { Debug.LogException(error); Application.Quit(2); throw; }
        }

        private int stageDamage, retiredHosts;

        private IEnumerator CheckStage()
        {
            yield return null; // Let Open initialize the ordinary desk first.
            var run=StageMatch();
            double deadline=Time.realtimeSinceStartupAsDouble+120;
            while (true)
            {
                bool more;
                try
                {
                    if (Time.realtimeSinceStartupAsDouble>deadline)
                        throw new TimeoutException($"Stage tick={view?.Tick} orders={decided}/{submitted} "+
                            $"damage={stageDamage} status={session?.Link?.Status} save={session?.SaveStatus} retired={retiredHosts} "+
                            $"sheet={CurrentSheet()} busy={LibraryBusy} pending={pendingWarning!=null} draining={retiring!=null}");
                    if (session!=null && view!=null)
                        foreach (var hit in view.Events) stageDamage=Math.Max(stageDamage,hit.Damage);
                    more=run.MoveNext();
                }
                catch (Exception error)
                {
                    Debug.LogException(error);
                    Application.Quit(2);
                    yield break;
                }
                if (!more) break;
                yield return null;
            }
            Application.Quit(0);
        }

        private IEnumerable StageOrder(Directive order,RidgeOrderStage expected=RidgeOrderStage.Accepted)
        {
            RequireStage(Send(order),"submit "+order.Action);
            long sequence=submitted;
            while (decided<sequence)
            {
                RequireStage(session!=null,"await "+order.Action+" "+message);
                yield return null;
            }
            var receipt=receipts.Single(r=>r.Sequence==sequence);
            RequireStage(receipt.Order.Action==order.Action && receipt.Result.Stage==expected,
                order.Action+" "+receipt.Result.Stage+" "+receipt.Result.Reason);
        }

        private IEnumerable StageReturn(string? id=null)
        {
            Leave();
            var stop=retiring ?? throw new InvalidOperationException("No retiring stage session");
            // Hold the writer fence even if this host has already finished.
            // Never yield with the gate held. Quit joins retiring on this thread.
            var gate=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                Retire(gate.Task);
                OpenLibrary(id);
                PollLibrary();
                RequireStage(readRetired.IsCompleted && retiring is {IsCompleted:false} &&
                    libraryOpen && listRequested && listing==null && opening==null && matches.Length==0,
                    "library started before host retirement");
            }
            finally { gate.TrySetResult(true); }
            while (!stop.IsCompleted) yield return null;
            stop.GetAwaiter().GetResult();
            retiredHosts++;
            while (LibraryBusy) yield return null;
            RequireStage(retiring==null && matches.Length==1 && Highlighted?.CanResume==true &&
                (id==null || Highlighted.Id==id),"save list "+libraryNote);
        }

        // Stage only the handoff after a real private read. A late completion
        // must never publish a replay, an error or a selection into a new menu.
        private static async Task<T> HoldRead<T>(Task<T> source,Task release)
        {
            var value=await source.ConfigureAwait(false);
            await release.ConfigureAwait(false);
            return value;
        }

        private IEnumerable StageLibraryPressure(string id)
        {
            foreach(var outcome in new[]{TaskStatus.RanToCompletion,TaskStatus.Faulted,TaskStatus.Canceled})
            {
                var release=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                Task source,held;
                if(outcome==TaskStatus.Canceled)
                {
                    OpenLibrary(id);
                    PollLibrary();
                    var list=listing ?? throw new InvalidOperationException("Missing refresh");
                    source=list;
                    held=listing=HoldRead(list,release.Task);
                }
                else
                {
                    ReviewMatch(Highlighted!);
                    var read=opening ?? throw new InvalidOperationException("Missing replay read");
                    source=read;
                    held=opening=HoldRead(read,release.Task);
                }
                CloseLibrary();
                var drain=readRetired;
                RequireStage(!libraryOpen && !LibraryBusy && !drain.IsCompleted,"immediate read revocation");
                while(!source.IsCompleted) yield return null;
                source.GetAwaiter().GetResult();
                // Closing while waiting must not queue another read or a
                // chain of waiters. Keep only the final requested selection.
                for(int i=0;i<3;i++)
                {
                    OpenLibrary();
                    PollLibrary();
                    RequireStage(LibraryBusy && listing==null && opening==null && readRetired==drain &&
                        !drain.IsCompleted && watch==null,"single held reader");
                    CloseLibrary();
                }
                OpenLibrary();
                OpenLibrary(id);
                if(outcome==TaskStatus.Canceled) release.SetCanceled();
                else if(outcome==TaskStatus.Faulted) release.SetException(new InvalidDataException("Staged late read"));
                else release.SetResult(true);
                while(LibraryBusy) yield return null;
                RequireStage(held.Status==outcome && drain.Status==TaskStatus.RanToCompletion &&
                    libraryOpen && watch==null && actorOwner.Storage==null && libraryNote.Length==0 &&
                    preferredMatch==id && Highlighted?.Id==id,"read recovery "+outcome);
            }
        }

        private IEnumerator StageMatch()
        {
            RequireStage(localSettings.OrdinarySession && library!=null && library.List().Length==0,"clean defaults");
            const int seed=68231;
            RequireStage(RidgeMap.TryRollBoard(seed,false,adminNext.CoverCount,null,out var survey),"board");
            UseBoard(survey,"");
            Begin(true);
            while (view==null)
            {
                RequireStage(session!=null,"handshake "+message);
                yield return null;
            }
            var start=view;
            RequireStage(session?.Link!=null && start is {Solo:true,Seat:0,Tick:0,Plan:0} &&
                start.Config.Digest==RidgeConfig.Standard.Digest && start.Layout.Code==survey.Code,"ordinary AI match");
            var hq=RidgeHomestead.FoundingHQ(start,0) ?? throw new InvalidDataException("Missing HQ");
            var lead=start.Units.Single(c=>c.Kind==Hull.Lead);
            RequireStage(RidgeHomestead.Survey(start,hq.X,hq.Y,hq.Heading).Allowed &&
                start.Units.Where(c=>RidgeStats.Mobile(c.Kind)).All(c=>RidgeHomestead.CanPlaceCrew(start,c.Id,c.X,c.Y)),
                "initial deployment");
            // The helper must reject overlap before it advances the clock.
            var invalid=new Directive(Maneuver.FoundHome,lead.Id,hq.X,hq.Y,flags:OrderFlags.Exact);
            foreach (var step in StageOrder(invalid,RidgeOrderStage.Refused)) yield return step;
            RequireStage(view is {Tick:0,Plan:0} && view.Units.Any(c=>c.Id==lead.Id && c.X==lead.X && c.Y==lead.Y),
                "invalid deployment advanced");
            // Post one ordinary guard at each public starting seam. The AI's actual draw stays private.
            var guards=start.Units.Where(c=>c.Kind==Hull.Patrol).ToArray();
            for (int i=0;i<RidgeMap.StartsPerBank;i++)
            {
                int node=RidgeLayout.HomeNode(RidgeLayout.Candidate(1,i));
                var p=start.Layout.PickupAt(node,RidgeLayout.SlotCount/2);
                int x=p.X+start.Config.Reach(Hull.Patrol)/2;
                RequireStage(RidgeHomestead.CanPlaceCrew(view!,guards[i].Id,x,p.Y),"guard site");
                var order=new Directive(Maneuver.FoundHome,guards[i].Id,x,p.Y,flags:OrderFlags.Exact);
                foreach (var step in StageOrder(order)) yield return step;
            }
            foreach (var step in StageOrder(new Directive(Maneuver.Commit,1))) yield return step;
            while (view is {Tick:0,DeploymentConflict:false}) yield return null;
            RequireStage(view is {Tick:>0,Plan:1},"deployment conflict");
            const int reserve=RidgeStanding.ReserveStep;
            foreach (var step in StageOrder(new Directive(Maneuver.Reserve,0,reserve))) yield return step;
            while (stageDamage==0 || view!.Tick<=start.Config.ThinkTicks)
            {
                if (view==null || view.Winner>=0) throw new InvalidDataException("Match ended before combat");
                yield return null;
            }
            foreach (var step in StageOrder(new Directive(Maneuver.Pause,1))) yield return step;
            while (view is {Paused:false}) yield return null;
            RequireStage(CanSaveMatch && view?.KeepAlloy==reserve,"accepted command");
            int tick=view!.Tick;
            // No yield or poll between Save and Leave. The retiring
            // session, not a frame wait, owns the pending request.
            SaveMatch();
            foreach (var step in StageReturn()) yield return step;
            RequireStage(!ShowingWriteWarning && pendingWarning==null && LibraryAlert.Length==0,
                "confirmed save reported a warning");
            var entry=Highlighted!;
            var archive=library!.Read(entry.Id);
            archive.Verify();
            RequireStage(!archive.Staged && archive.StartTick==0 && archive.EndTick==tick &&
                Enumerable.Range(0,archive.InputCount).Select(archive.Input).Any(input=>
                    input.Seat==1 && input.Tick>0 && input.Origin==InputOrigin.Decision && input.Accepted),"AI progression");
            EnterPosition(entry);
            while (view==null)
            {
                RequireStage(session!=null,"reload "+message);
                yield return null;
            }
            RequireStage(view.Paused && view.Tick==tick && view.KeepAlloy==reserve && view.Layout.Code==survey.Code,
                "saved position");
            // Deliberately invalid. The helper must reject the title.
            // Its response can arrive after the last poll of this session.
            RequireStage(CanSaveMatch,"restored save access");
            matchName="<bad title>";
            SaveMatch();
            foreach (var step in StageReturn(entry.Id)) yield return step;
            // Batch mode has no guaranteed IMGUI repaint. Exercise the
            // ordinary pre-paint handoff after input, without claiming display.
            if (pendingWarning!=null)
            {
                libraryNote="Staged library error";
                ShowWriteWarning();
                RequireStage(pendingWarning!=null && LibraryAlert==libraryNote,"write hid library error");
                libraryNote="";
                ShowWriteWarning();
            }
            RequireStage(ShowingWriteWarning && pendingWarning==null && libraryNote.Length==0 &&
                LibraryAlert=="A save or recording could not be written.","missed write refusal");
            foreach (var step in StageLibraryPressure(entry.Id)) yield return step;
            ReviewMatch(Highlighted!);
            while (LibraryBusy) yield return null;
            RequireStage(watch is {Playback:true,Tick:0},"replay opening "+libraryNote);
            SwitchReport(0);
            ReplaySeek(tick);
            RequireStage(watch?.Finished==true && watch.Applied==archive.InputCount &&
                view?.Tick==tick && view.KeepAlloy==reserve,"replay endpoint");
            // Staged outcomes on real close paths. A failure finishing after
            // its panel closes must not expose details to another reader.
            issueDraft=new IssueDraft(null,watch,0,view!,0,false) { Writing=Task.FromResult((true,"private detail")) };
            CloseIssue();
            while (retiring!=null) yield return null;
            RequireStage(pendingWarning==null,"successful capture reported a warning");
            var late=new TaskCompletionSource<(bool Saved,string Note)>(TaskCreationOptions.RunContinuationsAsynchronously);
            issueDraft=new IssueDraft(null,watch,0,view!,0,false) { Writing=late.Task };
            Retire(late.Task);
            CloseIssue();
            late.SetResult((false,"private detail"));
            while (retiring!=null) yield return null;
            ShowWriteWarning();
            RequireStage(pendingWarning=="A replay or private capture could not be saved." && watch!=null,
                "late issue outcome in replacement view");
            writingReplay=Task.FromResult((false,"private replay detail"));
            Leave();
            while (retiring!=null) yield return null;
            ShowWriteWarning();
            RequireStage(session==null && watch==null && !LibraryBusy && ShowingWriteWarning &&
                pendingWarning==null && message==SeveralWrites,"closed replay and capture coalescing");
            Debug.Log($"Stage smoke IL2CPP {SystemInfo.graphicsDeviceType} {SystemInfo.renderingThreadingMode} "+
                $"seed={seed} board={survey.Code} invalid=refused tick={tick} damage={stageDamage} "+
                $"inputs={archive.InputCount} replay={archive.FinalFingerprint} retired={retiredHosts} "+
                "save=confirmed refusal=reported reads=revoked closed=combined");
        }
#endif
    }
}
