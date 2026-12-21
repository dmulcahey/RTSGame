#nullable enable
using System;
using System.Collections;
using System.IO;
using System.Linq;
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
                            $"damage={stageDamage} status={session?.Link?.Status} save={session?.SaveStatus} retired={retiredHosts}");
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
            while (!stop.IsCompleted) yield return null;
            stop.GetAwaiter().GetResult();
            FinishRetiring();
            retiredHosts++;
            OpenLibrary(id);
            while (LibraryBusy) yield return null;
            RequireStage(matches.Length==1 && Highlighted?.CanResume==true &&
                (id==null || Highlighted.Id==id),"save list "+libraryNote);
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
            SaveMatch();
            while (session!.Saving) yield return null;
            foreach (var step in StageReturn()) yield return step;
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
            foreach (var step in StageReturn(entry.Id)) yield return step;
            ReviewMatch(Highlighted!);
            while (LibraryBusy) yield return null;
            RequireStage(watch is {Playback:true,Tick:0},"replay opening "+libraryNote);
            SwitchReport(0);
            ReplaySeek(tick);
            RequireStage(watch?.Finished==true && watch.Applied==archive.InputCount &&
                view?.Tick==tick && view.KeepAlloy==reserve,"replay endpoint");
            Leave();
            yield return null;
            RequireStage(session==null && retiring==null && watch==null && !LibraryBusy,"retirement");
            Debug.Log($"Stage smoke IL2CPP {SystemInfo.graphicsDeviceType} {SystemInfo.renderingThreadingMode} "+
                $"seed={seed} board={survey.Code} invalid=refused tick={tick} damage={stageDamage} "+
                $"inputs={archive.InputCount} replay={archive.FinalFingerprint} retired={retiredHosts}");
        }
#endif
    }
}
