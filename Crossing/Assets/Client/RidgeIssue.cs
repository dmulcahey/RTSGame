#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;
using static Crossing.FieldHud;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
using System.Collections;
using System.IO;
using Clock=System.Diagnostics.Stopwatch;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
#endif

namespace Crossing
{
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
    internal sealed partial class RidgeEffects
    {
        internal ReadOnlySpan<Trace> FieldTraces => shots.Live.Slice(0,shots.Allocated);
    }

    internal sealed partial class RidgeCamera
    {
        internal bool FieldSweepFinished => progress>=1 && distance==targetDistance;
    }
#endif

    internal sealed partial class DuelDesk
    {
        private IssueDraft? issueDraft;
        private readonly IssueFlight flight = new IssueFlight();

        // Keep value samples only. The rolling history continues during recovery
        // so a later hitch can replace the previous incident without a blind spot.
        internal sealed class IssueFlight
        {
            private readonly MatchIssue.FlightFrame[] recent=new MatchIssue.FlightFrame[MatchIssue.HistoryFrames];
            private readonly MatchIssue.FlightFrame[] incident=
                new MatchIssue.FlightFrame[MatchIssue.HistoryFrames+MatchIssue.RecoveryFrames];
            private object? owner;
            private (int Tick,long Applied) origin;
            private int next, count, frozen, recovery, hitch;
            private int history=MatchIssue.HistoryFrames, tail=MatchIssue.RecoveryFrames, threshold=MatchIssue.HitchMs;

            internal void Configure(RidgeLocalSettings settings)
            {
                int before=settings[RidgeLocalSettings.History], after=settings[RidgeLocalSettings.Recovery],
                    trigger=settings[RidgeLocalSettings.Hitch];
                if (before==history && after==tail && trigger==threshold) return;
                history=before;
                tail=after;
                threshold=trigger;
                Reset();
            }

            internal void Reset()
            {
                owner=null;
                next=count=frozen=recovery=0;
                hitch=-1;
            }

            private void CopyRecent(MatchIssue.FlightFrame[] target)
            {
                int start=(next+history-count)%history;
                int first=Math.Min(count,history-start);
                Array.Copy(recent,start,target,0,first);
                Array.Copy(recent,0,target,first,count-first);
            }

            internal void Observe(object source,int viewer,DuelView v,int applied,bool paused,MatchIssue.FlightFrame sample,
                (int Tick,long Applied) recordingOrigin = default)
            {
                if (v.Map!=Arena.Ridge || (applied<0 && (!v.Solo || viewer!=0)) ||
                    !(viewer==RidgeWatch.All ? v.IsAllSeatsObserver : v.IsParticipantSeat(viewer) && !v.IsAllSeatsObserver && viewer==v.Seat))
                { Reset(); return; }
                var prior=recent[(next+history-1)%history];
                if (owner!=source || origin!=recordingOrigin || prior.viewer!=viewer || v.Tick<prior.tick || applied<prior.applied ||
                    sample.frame<=prior.frame || sample.wall<prior.wall) Reset();
                owner=source;
                origin=recordingOrigin;
                // A paused menu or text entry must not evict the lead-up. Resume
                // starts a fresh interval even after a prolonged pause.
                if (count!=0 && prior.paused && paused) return;
                sample.gapMs=count==0 || prior.paused ? 0 : (float)((sample.wall-prior.wall)*1000);
                sample.viewer=viewer;
                sample.tick=v.Tick;
                sample.applied=applied;
                sample.paused=paused;
                sample.revision=v.ConfigRevision;
                sample.contacts=v.Units.Length;
                sample.events=v.Events.Length;
                sample.eventSerial=v.EventSerial;
                sample.effectsThrough=v.EffectsThrough;
                recent[next]=sample;
                next=(next+1)%history;
                count=Math.Min(count+1,history);
                if (recovery>0)
                {
                    incident[frozen++]=sample;
                    --recovery;
                }
                else if (sample.gapMs>=threshold)
                {
                    CopyRecent(incident);
                    frozen=count;
                    hitch=sample.frame;
                    recovery=tail;
                }
            }

            internal void Attach(object source,MatchIssue issue)
            {
                if (source!=owner || count==0 || issue.Test!=IssueTest.None) return;
                var last=recent[(next+history-1)%history];
                if (last.viewer!=issue.viewer || last.tick>issue.tick || last.applied>issue.applied ||
                    (last.applied>=0)!=issue.replay) return;
                issue.flight=new MatchIssue.FlightFrame[frozen>0 ? frozen : count];
                if (frozen>0) Array.Copy(incident,issue.flight,frozen);
                else CopyRecent(issue.flight);
                issue.hitchFrame=hitch;
            }
        }

        // Only a played library entry or this desk's own AI recording can
        // supply a Watch cursor. A session never supplies an observer report.
        private bool WatchIssueSource(RidgeWatch player, DuelView v) =>
            session==null && !player.Reviewing && !player.ReviewPending &&
            player.Tick==v.Tick && player.CanObserve(watchPov) &&
            (player.Playback ? player.CanCaptureReplayIssue && playingEntry?.CanWatch==true :
                playingEntry==null && player.CanCaptureLiveIssue(audienceCapture)) &&
            (watchPov==RidgeWatch.All ? player.CanWatchAll && v.IsAllSeatsObserver :
                v.IsParticipantSeat(watchPov) && !v.IsAllSeatsObserver && v.Seat==watchPov);

        private void ObserveIssue()
        {
            var v=view;
            if (library==null || v==null || ridge==null ||
                (watch!=null ? !WatchIssueSource(watch,v) :
                    session?.Link==null || session.Link!=receiptLink || !v.Solo || v.Winner>=0))
            { flight.Reset(); return; }
            var camera=ridge.CameraPath;
            var c=camera.SurveyCentre;
            var angle=ridge.Lens.transform.eulerAngles;
            var sample=new MatchIssue.FlightFrame {
                frame=Time.frameCount, wall=Time.realtimeSinceStartupAsDouble, collections=GC.CollectionCount(0),
                liveWatch=watch is { Playback:false },
                requestedX=(watch?.SpeedTenths ?? 0)/(double)RidgeWatch.Scale,
                achievedX=watch is { PlaybackPaused:false } ? achieved : 0,
                pendingOrders=watch==null ? issued.Count : -1, x=c.x, y=c.y, z=c.z,
                distance=camera.Distance, pitch=angle.x, yaw=angle.y };
            ridge.RecordPressure(ref sample);
            if (watch==null)
            {
                sample.submitted=submitted;
                sample.decided=decided;
                marchIntent.RecordTiming(v,ref sample);
            }
            flight.Configure(localSettings);
            flight.Observe((object?)watch ?? session!,IssueViewer,v,watch?.RecordingApplied ?? -1,
                watch?.PlaybackPaused ?? v.Paused,sample,watch?.RecordingOrigin ?? default);
        }

        // One modal for both desks. Bind the source before any free text is
        // accepted. A replacement session, cursor or seat cannot inherit it.
        internal sealed class IssueDraft
        {
            internal readonly DuelSession? Owner;
            internal readonly RidgeWatch? Player;
            internal readonly int Viewer, Applied, Tick, Revision;
            internal readonly long PositionApplied;
            private readonly DuelView snapshot;
            internal int Subject;
            internal IssueTest Test;
            internal string Text = "";
            internal Task<(bool Saved,string Note)>? Writing;
            internal bool Shown;

            internal IssueDraft(DuelSession? owner, RidgeWatch? player, int viewer, DuelView v, int id, bool test)
            {
                Owner=owner;
                snapshot=v;
                Player=player;
                Viewer=viewer;
                Applied=player?.RecordingApplied ?? -1;
                PositionApplied=player?.Applied ?? -1;
                Tick=v.Tick;
                Revision=v.ConfigRevision;
                Subject=id;
                Test=test ? IssueTest.Position : IssueTest.None;
            }

            internal bool SamePosition(DuelSession? owner, RidgeWatch? player, int viewer, DuelView? v) =>
                Owner==owner && Player==player && Viewer==viewer && PositionApplied==(player?.Applied ?? -1) &&
                v!=null && Tick==v.Tick && Revision==v.ConfigRevision && RidgeSelection.SamePerspective(snapshot,v) &&
                (viewer==RidgeWatch.All ? v.IsAllSeatsObserver : v.IsParticipantSeat(viewer) && !v.IsAllSeatsObserver && v.Seat==viewer);

            internal void Edit(RidgeBindings keys,string input)
            {
                keys.Context=RidgeFocus.Text;
                if (Writing!=null) return;
                foreach (char c in input)
                {
                    if (c=='\b')
                    {
                        if (Text.Length!=0) Text=Text.Substring(0,Text.Length-1);
                    }
                    else if (Text.Length<160 && !char.IsControl(c) && !char.IsSurrogate(c)) Text+=c;
                }
            }
        }

        private int IssueViewer => watch==null ? 0 : watchPov;
        private bool CanOpenIssue => library!=null && ridge!=null && view!=null &&
            (watch!=null ? !seeking && !sliding && (!watch.Playback || watch.PlaybackPaused) &&
                WatchIssueSource(watch,view) :
                adminOpen && !adminClosing && SoloAdmin(view) && view.Paused && CanSaveMatch &&
                receiptLink==session?.Link && submitted==decided);
        private bool IssueAvailable => CanOpenIssue && (watch==null || watch.PlaybackPaused);

        private void IssueButtons(float x,float y,DuelView v)
        {
            bool enabled=CanOpenIssue && issueDraft==null;
            int viewer=IssueViewer, actor=watch==null ? adminId : 0, epoch=adminEpoch;
            var player=watch;
            var owner=session;
            long applied=player?.Applied ?? -1;
            void Open(bool test)
            {
                if (!enabled || !CanOpenIssue || view==null || issueDraft!=null || session!=owner || watch!=player ||
                    IssueViewer!=viewer || applied!=(watch?.Applied ?? -1) || view.Tick!=v.Tick ||
                    view.ConfigRevision!=v.ConfigRevision || epoch!=adminEpoch || test && v.IsAllSeatsObserver) return;
                if (player is { Playback:false } && !player.PauseForIssue(audienceCapture)) return;
                if (test && player!=null && v.Units.Length!=0) actor=v.Units[0].Id;
                issueDraft=new IssueDraft(owner,player,viewer,v,actor,test);
                ui.Blur();
                painted=Sheet.None;
            }
            // A live capture follows the latest frame. Frozen positions
            // additionally bind the exact tick and journal cursor.
            bool live=player is { Playback:false };
            var source=new HudTarget(actor,viewer,live ? 0 : applied,epoch,v.ConfigRevision,live ? 0 : v.Tick);
            ui.Button(new Rect(x,y,110,43),"Capture issue",()=>Open(false),enabled:enabled,size:14,binding:source);
            ui.Button(new Rect(x+116,y,159,43),v.IsAllSeatsObserver ? "Choose seat for test" : "Create test from here",
                ()=>Open(true),enabled:enabled && !v.IsAllSeatsObserver,size:14,binding:source);
        }

        private void ForgetIssue()
        {
            if (issueDraft is { Shown:false } draft) RetireUnseen(draft.Writing);
            issueDraft=null;
        }

        private void CloseIssue()
        {
            if (issueDraft?.Player is { Playback:false } player && player==watch)
            {
                player.ResumeAfterIssue();
                sampledAt=achieved=lastFrame=0;
            }
            ForgetIssue();
            ui.Blur();
            painted=Sheet.None;
        }

        // KeyboardInput returns immediately after this call, before F-keys,
        // shortcuts, camera controls, replay transport or administrative edits.
        private void IssueInput(IssueDraft draft)
        {
            draft.Edit(keys,Input.inputString);
            if (!draft.SamePosition(session,watch,IssueViewer,view) || keys.Down(RidgeKey.Cancel))
            { CloseIssue(); return; }
            if (!SheetReady) return;
            if (Input.GetMouseButtonDown(0)) { ui.Blur(); ui.Hit(Pointer,true); }
            else if (Input.GetKeyDown(KeyCode.Tab)) ui.Traverse(RidgeBindings.Shift ? -1 : 1);
            else if (keys.Down(RidgeKey.Confirm))
            {
                if (ui.Browsing) ui.Activate();
                else if (draft.Writing==null) ExportIssue(draft);
                else if (draft.Writing.IsCompleted) CloseIssue();
            }
        }

        private MatchIssue.Receipt[] IssueReceipts(DuelView v)
        {
            if (watch!=null || receiptLink!=session?.Link) return Array.Empty<MatchIssue.Receipt>();
            var recent=new List<MatchIssue.Receipt>(receiptCount);
            for (int i=receiptCount; i>0; --i)
            {
                var r=receipts[(receiptCursor+receipts.Length-i)%receipts.Length];
                var result=r.Result;
                if (result.Seat!=v.Seat || result.Tick>v.Tick) continue;
                recent.Add(new MatchIssue.Receipt { sequence=r.Sequence, tick=result.Tick, unit=result.Unit,
                    ticket=result.Ticket, action=r.Decision ? r.Order.Action.ToString() : "Update",
                    stage=result.Stage.ToString(), reason=result.Reason.ToString() });
            }
            return recent.ToArray();
        }

        private void ExportIssue(IssueDraft draft)
        {
            var v=view;
            if (draft!=issueDraft || draft.Writing!=null || v==null || !IssueAvailable ||
                !draft.SamePosition(session,watch,IssueViewer,v) ||
                !MatchIssue.Allowed(draft.Test,v,RidgeSelection.Find(v,draft.Subject))) return;
            var local=library!;
            var camera=ridge!.CameraPath;
            var lens=ridge.Lens;
            var c=camera.SurveyCentre;
            var t=lens.transform;
            var issue=new MatchIssue(v,draft.Viewer,watch==null ? selected.ToArray() : Array.Empty<int>(),
                draft.Subject,draft.Test,draft.Applied)
            {
                description=draft.Text.Trim(), receipts=IssueReceipts(v),
                build=Application.version+" / "+Application.buildGUID, engine=Application.unityVersion,
                graphics=SystemInfo.graphicsDeviceType.ToString(), quality=QualitySettings.names[QualitySettings.GetQualityLevel()],
                width=lens.pixelWidth, height=lens.pixelHeight, effects=ridge.EffectsDetail,
                localSettings=localSettings.EffectiveRows(),
                vSync=QualitySettings.vSyncCount, targetFrameRate=Application.targetFrameRate,
                renderScale=RidgeOutput.Scale, lodBias=QualitySettings.lodBias,
                pose=new[]{c.x,c.y,c.z,camera.Distance,t.eulerAngles.x,t.eulerAngles.y}, fov=lens.fieldOfView,
                eye=new[]{t.position.x,t.position.y,t.position.z}
            };
            flight.Attach((object?)watch ?? session!,issue);
            var stage=watch==null ? session!.CaptureIssue(v.Tick,v.ConfigRevision,decided) :
                watch.CaptureIssue(local,draft.Viewer,draft.Tick,draft.PositionApplied);
            // Only immutable data and managed JSON fields cross this boundary.
            // Retire drains the export even if the user closes the panel.
            draft.Writing=Task.Run(async () =>
            {
                try
                {
                    string? id=await stage.ConfigureAwait(false);
                    if (id==null) return (false,"Position changed or recording unavailable. Capture again while paused.");
                    local.FinishIssue(id,issue,item=>JsonUtility.ToJson(item));
                    return (true,$"Saved privately in {MatchLibrary.IssueFolder}/{id}");
                }
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                catch (Exception error) { throw new IOException("Could not save the private capture.",error); }
#else
                catch (Exception) { return (false,"Could not save this capture. Check private storage and try again."); }
#endif
            });
            Retire(draft.Writing);
            painted=Sheet.None;
        }

        private void DrawIssue(IssueDraft draft)
        {
            var v=view!;
            float x=(ui.W-608)*.5f, y=(ui.H-358)*.5f;
            ui.Block(new Rect(0,0,ui.W,ui.H));
            ui.Card(new Rect(x-22,y-16,652,390));
            bool test=draft.Test!=IssueTest.None;
            ui.Text(new Rect(x,y,608,36),test ? "Create test from here" : "Capture issue",24,White,true);
            ui.Fit(new Rect(x,y+42,608,27),$"Tick {draft.Tick:N0}   ·   Private recording includes both sides. Nothing is shared.",16,Quiet);
            if (draft.Writing!=null)
            {
                bool done=draft.Writing.IsCompleted;
                var result=done ? draft.Writing.Result : (Saved:true,Note:"Saving the recording and checking the position…");
                ui.Fit(new Rect(x,y+131,608,39),result.Note,17,result.Saved ? Mint : Amber);
                draft.Shown=done;
                ui.Button(new Rect(x,y+301,608,44),"Close",CloseIssue,true);
                return;
            }
            ui.Label(x,y+78,"SHORT DESCRIPTION   /   OPTIONAL",Mint,512);
            ui.Fill(new Rect(x,y+105,608,42),Blue);
            string tail=draft.Text;
            while (tail.Length>0 && ui.LabelWidth(tail+"│",17,false,false)>578) tail=tail.Substring(1);
            ui.Text(new Rect(x+10,y+105,586,42),tail+"│",17,White);
            var subject=RidgeSelection.Find(v,draft.Subject);
            if (test)
            {
                void Next()
                {
                    int i=v.Units.FindIndex(u=>u.Id==draft.Subject);
                    draft.Subject=v.Units[(i+1)%v.Units.Length].Id;
                    draft.Test=IssueTest.Actor;
                }
                ui.Button(new Rect(x,y+159,192,36),"Next visible subject",Next,enabled:v.Units.Length>0,
                    binding:new HudTarget(draft.Subject,draft.Viewer,draft.Tick,draft.Applied,draft.Revision));
                ui.Fit(new Rect(x+208,y+159,400,36),subject==null ? "No subject" :
                    $"{Relation(v,subject.Seat)} {subject.Kind} #{subject.Id}",17,White);
                void Option(float offset,float width,string text,IssueTest choice)
                {
                    ui.Button(new Rect(x+offset,y+203,width,39),text,()=>draft.Test=choice,
                        enabled:MatchIssue.Allowed(choice,v,subject),active:draft.Test==choice,size:15,
                        binding:new HudTarget(draft.Subject,(int)choice,draft.Tick,draft.Applied,draft.Revision,draft.Viewer));
                }
                Option(0,108,"Position",IssueTest.Position);
                Option(114,112,"HP and place",IssueTest.Actor);
                Option(232,111,"Arrive",IssueTest.Arrive);
                Option(349,131,"Clear queue",IssueTest.FinishQueue);
                Option(486,122,"Lose sight",IssueTest.LoseSight);
                ui.Fit(new Rect(x,y+253,608,30),draft.Test is IssueTest.Actor or IssueTest.Position ?
                    "Check tick, revision and resources. HP and place adds the subject’s health and position." :
                    "Wait up to 60 seconds in a separate simulation branch with no new AI orders.",15,Quiet);
            }
            else ui.Fit(new Rect(x,y+167,608,70),draft.Player is { Playback:false } ?
                "Watch is paused. Save this view and its recent frames, then close to resume." :
                "Includes this camera, visible contacts and your order history.",16,Quiet);
            ui.Button(new Rect(x,y+301,166,44),"Cancel",CloseIssue);
            ui.Button(new Rect(x+174,y+301,434,44),test ? "Save private test" : "Save private issue",
                ()=>ExportIssue(draft),true,IssueAvailable && MatchIssue.Allowed(draft.Test,v,subject),
                binding:new HudTarget(draft.Subject,(int)draft.Test,draft.Tick,draft.Applied,draft.Revision,draft.Viewer));
        }

#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
        // Exercise the painted controls on an ordinary recorded AI opening.
        // This runs outside the measured cycles, in a disposable Watch profile.
        private IEnumerable VerifyLiveIssues(string folder, RidgeMap board, int starts, int speed, Action render)
        {
            string home=Path.Combine(folder,"live-issues");
            if (!Application.isBatchMode || library?.Folder!=Path.Combine(folder,"home","RidgeMatches") ||
                Scale<=0 || Directory.Exists(home) || session!=null || watch!=null || issueDraft!=null ||
                playingEntry!=null || audienceCapture!=null)
                throw new InvalidOperationException("Live issue check requires a fresh offscreen profile.");
            var original=library;
            var context=keys.Context;
            const long step=(1000000L+Duel.Rate-1)/Duel.Rate;
            void Paint()
            {
                ui.Begin(Vector2.zero);
                painted=Sheet.Watch;
                paintedRevision=view!.ConfigRevision;
                DrawLiveIssue(view);
            }
            Vector2 OpenPoint(bool test) => new Vector2(FieldMargin+(test ? 195 : 55),HeaderY+HeaderHeight+29)*Scale;
            void Footer(bool cancel=false)
            {
                Paint();
                var point=new Vector2((ui.W-608)*.5f+(cancel ? 83 : 391),(ui.H-358)*.5f+323);
                if (!ui.Hit(point*Scale,true)) throw new InvalidDataException("Missing live issue footer.");
            }
            try
            {
                ui.LayoutOnly=true;
                library=new MatchLibrary(Path.Combine(home,"RidgeMatches"));
                var player=watch=RidgeWatch.LiveControl(side,board,starts);
                var recorder=audienceCapture=player.StartRecording();
                player.VerifyDisplay=true;
                player.Advance(step);
                SwitchReport(RidgeWatch.All);
                SetWatchSpeed(speed);
                if (player.SpeedTenths!=speed) throw new InvalidDataException("Live control speed changed.");
                // Complete the first heavy rendering/setup frame before timing interactive Watch progress.
                render();
                yield return null;
                lastFrame=0;
                sampledAt=achieved=0;
                Paint();
                WatchUpdate(OpenPoint(true));
                if (issueDraft!=null || player.PlaybackPaused)
                    throw new InvalidDataException("Audience gained test authority.");
                foreach (var (viewer,test) in new[]{(RidgeWatch.All,false),(0,false),(1,false),(1,true)})
                {
                    SwitchReport(viewer);
                    // Include a real rate sample from the desk, then exercise
                    // pause and resume while the requested rate is in effect.
                    if (viewer==RidgeWatch.All)
                    {
                        int startTick=player.Tick, frames=0;
                        double start=Time.realtimeSinceStartupAsDouble, limit=start+10;
                        while (achieved<=0)
                        {
                            render();
                            yield return null;
                            frames++;
                            if (Time.realtimeSinceStartupAsDouble>limit)
                                throw new TimeoutException(
                                    $"Watch reported no live rate after {Time.realtimeSinceStartupAsDouble-start:F2}s "+
                                    $"(frames={frames}, tick={startTick}->{player.Tick}, applied={player.Applied}, "+
                                    $"speed={player.SpeedTenths}, paused={player.PlaybackPaused}, finished={player.Finished}, "+
                                    $"achieved={achieved:R}).");
                            WatchUpdate();
                            if (watch!=player || player.PlaybackPaused || player.Finished)
                                throw new InvalidDataException(
                                    $"Live Watch stopped while measuring rate (frames={frames}, tick={startTick}->{player.Tick}, "+
                                    $"applied={player.Applied}, speed={player.SpeedTenths}, paused={player.PlaybackPaused}, "+
                                    $"finished={player.Finished}, attached={watch==player}).");
                        }
                    }
                    render();
                    yield return null;
                    if (!AdvanceWatch(step)) throw new InvalidDataException("Live Watch stopped.");
                    render();
                    yield return null;
                    var report=view!;
                    int tick=player.Tick;
                    long applied=player.Applied;
                    Paint();
                    // At least one tick is due. Hold the cursor before charging it.
                    lastFrame=(long)(Time.realtimeSinceStartupAsDouble*1000000)-step;
                    WatchUpdate(OpenPoint(test));
                    var draft=issueDraft;
                    if (draft==null || draft.Test!=(test ? IssueTest.Position : IssueTest.None) ||
                        !draft.SamePosition(null,player,viewer,report) || !IssueAvailable ||
                        !player.PlaybackPaused || player.Tick!=tick || player.Applied!=applied)
                        throw new InvalidDataException($"Live control missed viewer {viewer} at {tick}/{applied}.");
                    draft.Edit(keys,"Live Watch check");
                    render();
                    yield return null;
                    Footer();
                    var writing=draft.Writing ?? throw new InvalidDataException("Live export did not start.");
                    double deadline=Time.realtimeSinceStartupAsDouble+30;
                    while (!writing.IsCompleted)
                    {
                        if (Time.realtimeSinceStartupAsDouble>deadline)
                            throw new TimeoutException($"Live export stalled on viewer {viewer} at {player.Tick}/{player.Applied}.");
                        yield return null;
                    }
                    string result=writing.GetAwaiter().GetResult().Note;
                    const string prefix="Saved privately in "+MatchLibrary.IssueFolder+"/";
                    if (!result.StartsWith(prefix,StringComparison.Ordinal) ||
                        !Guid.TryParseExact(result.Substring(prefix.Length),"N",out var id))
                        throw new InvalidDataException(result);
                    string path=Path.Combine(home,MatchLibrary.IssueFolder,id.ToString("N"));
                    var note=JsonUtility.FromJson<MatchIssue>(File.ReadAllText(Path.Combine(path,"issue.json")));
                    byte[] bytes=File.ReadAllBytes(Path.Combine(path,"match.rcm"));
                    var archive=RecordedMatch.Decode(bytes);
                    archive.Verify();
                    if (note.tick!=tick || note.applied!=applied || note.viewer!=viewer || !note.replay || note.paused ||
                        note.description!=draft.Text || note.sourceSha256!=WatchDigest(bytes) ||
                        archive.EndTick!=tick || archive.InputCount!=applied || archive.FinalFingerprint!=player.DisplayFingerprint ||
                        !note.contacts.Select(c=>c.id).SequenceEqual(report.Units.Select(c=>c.Id)) ||
                        File.Exists(Path.Combine(path,"steps.json"))!=test || (note.flight.Length==0)!=test ||
                        note.flight.Length>localSettings[RidgeLocalSettings.History]+localSettings[RidgeLocalSettings.Recovery] ||
                        note.flight.Any(f=>f.viewer!=viewer || f.tick>tick || f.applied>applied || f.applied<0 ||
                            !f.liveWatch || f.requestedX!=speed/(double)RidgeWatch.Scale) ||
                        viewer==RidgeWatch.All && !note.flight.Any(f=>f.achievedX>0))
                        throw new InvalidDataException($"Wrong live issue report or archive at {path}.");
                    Footer();
                    if (issueDraft!=null || player.PlaybackPaused || player.SpeedTenths!=speed ||
                        lastFrame!=0 || audienceCapture!=recorder)
                        throw new InvalidDataException("Live issue retained the clock or detached its recorder.");
                    WatchUpdate();
                    if (player.Tick!=tick || player.Applied!=applied || view!=report || Directory.Exists(library.Folder))
                        throw new InvalidDataException("Closing a live issue applied elapsed time or saved a match.");
                    Debug.Log($"Live issue panel verified tick={tick} applied={applied} viewer={viewer} "+
                        $"test={test} frames={note.flight.Length} id={id:N}");
                }
                // Drive the actual history buttons, including the cut back to
                // live. This runs outside timing and never edits a user save.
                int frozen=player.Tick;
                long inputs=player.Applied;
                if(!player.CanReview || frozen<=player.StartTick) throw new InvalidDataException("Missing live prefix.");
                Paint();
                if(!ui.Hit(new Vector2(FieldMargin+65,HeaderY+HeaderHeight+78)*Scale,true))
                    throw new InvalidDataException("Missing Watch history control.");
                if(CanOpenIssue || !player.ReviewPending)
                    throw new InvalidDataException("Pending review let a live issue through.");
                double until=Time.realtimeSinceStartupAsDouble+20;
                while(player.ReviewPending || player.Tick<=frozen)
                {
                    if(Time.realtimeSinceStartupAsDouble>until || !AdvanceWatch(step))
                        throw new TimeoutException($"History did not advance live at {player.Tick}/{player.Applied}.");
                    render();
                    yield return null;
                }
                if(!player.Reviewing || view!.Tick!=frozen || player.DisplayApplied!=inputs ||
                    CanOpenIssue || player.PlaybackPaused || player.Tick<=frozen)
                    throw new InvalidDataException("Display did not hold the chosen live generation.");
                void HitReview(int x)
                {
                    ui.Begin(Vector2.zero);
                    DrawReview(WatchLeft,ui.H-176);
                    if(!ui.Hit(new Vector2(WatchLeft+x,ui.H-144)*Scale,true))
                        throw new InvalidDataException("Missing review action.");
                }
                HitReview(47);
                while(player.ReviewPending)
                {
                    if(Time.realtimeSinceStartupAsDouble>until || !AdvanceWatch(step))
                        throw new TimeoutException($"Historical rewind stalled at {player.Tick}/{player.Applied}.");
                    render();
                    yield return null;
                }
                SwitchReport(0);
                if(view!.Tick!=frozen-1 || view.Seat!=0 || view.IsAllSeatsObserver || CanOpenIssue)
                    throw new InvalidDataException("Historical cut retained a live or foreign report.");
                render();
                yield return null;
                if(actorOwner.Review==null || actorOwner.Review.Created==0)
                    throw new InvalidDataException("Historical playback bypassed native storage.");
                int reviewed=view.Tick,returned=player.Tick;
                HitReview(961);
                if(player.ReviewPending || player.Reviewing || view!.Tick!=returned || view.Seat!=0 ||
                    view.IsAllSeatsObserver || !CanOpenIssue || player.DisplayApplied!=player.Applied ||
                    player.SpeedTenths!=speed || !ReferenceEquals(recorder,audienceCapture))
                    throw new InvalidDataException("Return to live lost the writer or display cursor.");
                Debug.Log($"Live history verified held={frozen} rewind={reviewed} live={returned} viewer={view.Seat}");
                Paint();
                WatchUpdate(OpenPoint(false));
                if (issueDraft==null) throw new InvalidDataException("No live draft to cancel.");
                Footer(true);
                Paint();
                player.DrainLive();
                recorder.Dispose();
                WatchUpdate(OpenPoint(false));
                if (CanOpenIssue || issueDraft!=null || player.PlaybackPaused)
                    throw new InvalidDataException("Lost recording retained live capture access.");
                // The native player and the managed host use the same archive
                // format. Exercise the menu writer independently of a capture.
                // Field pressure replaces the menu solo with a host-equivalent
                // control on the verified recording's own opening. Verify that
                // one source and its control before the library changes.
                bool staged=Environment.GetEnvironmentVariable("CROSSING_WATCH_FIELD_PRESSURE_STAGED")=="1";
                RecordedMatch? pressure=null;
                string digest="";
                if (Setting("VERIFY_FIELD_ORDERS")=="1" &&
                    Environment.GetEnvironmentVariable("CROSSING_WATCH_FIELD_PRESSURE") is string pressurePath)
                {
                    var bytes=File.ReadAllBytes(pressurePath);
                    digest=WatchDigest(bytes);
                    if (digest!=Setting("FIELD_PRESSURE_SHA256")) throw new InvalidDataException("Changed pressure recording.");
                    pressure=RecordedMatch.ReadPressure(bytes,staged);
                }
                RecordedMatch saved;
                if (pressure!=null)
                    saved=pressure.PressureControl(board,side,RidgeConfig.Standard,starts,staged);
                else
                {
                    var solo=new Duel(Arena.Ridge,side,player.Observe(0).FactionOf(1),RidgeConfig.Standard,
                        solo:true,survey:board,deployments:starts);
                    using var history=solo.Record(watch:true);
                    var ready=new Directive(Maneuver.Commit,1);
                    if(!solo.Apply(0,ready) || !solo.Apply(1,ready)) throw new InvalidDataException("Solo deployment failed.");
                    solo.Step();
                    saved=history.Capture();
                }
                var entry=library.Store("Ridge · private save",saved);
                var loaded=library.Read(entry.Id);
                loaded.Verify();
                var row=library.List().Single();
                if(!row.CanResume || row.Id!=entry.Id || row.Title!=entry.Title ||
                    loaded.FinalFingerprint!=saved.FinalFingerprint)
                    throw new InvalidDataException("Private library round trip changed the solo position.");
                if (pressure!=null && !loaded.Encode().AsSpan().SequenceEqual(saved.Encode()))
                    throw new InvalidDataException("Private library round trip changed the pressure control.");
                Debug.Log($"Private solo save verified id={entry.Id} tick={loaded.EndTick}");
                Leave();
                foreach (var frame in VerifyFieldOrder(entry,loaded,render,pressure,digest)) yield return frame;
            }
            finally
            {
                Leave();
                library=original;
                keys.Context=context;
                ui.LayoutOnly=false;
            }
        }

        // The host resumes the IL2CPP save over the normal private pipe. Only
        // the mouse is virtual. The player has to read the resulting host save.
        private IEnumerable VerifyFieldOrder(MatchEntry opening,RecordedMatch prior,Action render,
            RecordedMatch? archive,string digest)
        {
            var project=new FileInfo(Environment.GetCommandLineArgs()[0]).Directory!.Parent!.Parent!.Parent!.Parent!;
            var helper=Path.Combine(project.FullName,archive?.Staged==true ? "PressureHost" : "Host","CrossingServer");
            string binary=WatchDigest(File.ReadAllBytes(helper));
            foreach (var frame in VerifyDrill(helper)) yield return frame;
            bool measure=Setting("VERIFY_FIELD_ORDERS")=="1";
            foreach (var frame in FieldTrial(library!,opening,prior,render,helper,binary,measure,false)) yield return frame;
            if (measure)
                foreach (var frame in FieldTrial(library!,opening,prior,render,helper,binary,true,true)) yield return frame;
            if (measure && archive!=null)
            {
                var local=archive.Staged
                    ? MatchLibrary.FieldPreparation(Path.Combine(Path.GetDirectoryName(library!.Folder)!,"PressureFixture"))
                    : library!;
                var pressure=local.Store("Field pressure",archive);
                if (!pressure.CanResume || pressure.Board!=opening.Board || pressure.West!=opening.West ||
                    pressure.EndTick<=opening.EndTick || pressure.SeatCount!=opening.SeatCount)
                    throw new InvalidDataException("Expected a later, resumable solo position on the same board and seat.");
                foreach (var frame in FieldTrial(local,pressure,archive,render,helper,binary,true,true,digest)) yield return frame;
            }
        }

        [Serializable]
        private sealed class FieldOrderSample
        {
            public int unit,x,y,acceptedTick,startX,startY,heading;
            public long sequence,inputAt,previewAt,receivedAt;
            public double pointerQueueMs;
        }

        [Serializable]
        private class FieldCut
        {
            public int tick,frame;
            public long submission,lensAt;
            public Vector3 eye;
            public Quaternion rotation;
            public float distance,fov,grade;
        }

        [Serializable]
        private sealed class FieldFrame : FieldCut
        {
            public long beginAt,readAt;
            public string pixels="";
        }

        [Serializable]
        private sealed class FieldTrace
        {
            public string opening="",id="",fingerprint="";
            public int crew,inputTick,endTick,resumedTick,targetX,targetY;
            public long frequency=Clock.Frequency,drainAt,firstSequence,motionAt;
            public string pressureSha256="";
            public bool pressureStaged;
            public int openingTick,cutTick,traceTick,visibleTraces,selectedBefore,selectedUnit,width,height;
            public int screenWidth,screenHeight,hudWidth,hudHeight;
            public int clickTraces,clickTraceTick,responseTraces,responseTraceTick;
            public float clickTolerance;
            public Vector2 select,dragFrom,dragTo,press,capturedPress,hudPress;
            public long queuedAt,capturedAt,ackAt,observedAt;
            public FieldOrderSample[] orders=Array.Empty<FieldOrderSample>();
            public FieldCut click=new(),down=new(),up=new(),target=new(),delayed=new();
            public FieldCut yard=new(),sweeping=new(),survey=new();
            public FieldFrame motion=new FieldFrame(),overview=new FieldFrame(),home=new FieldFrame();
        }

        private FieldTrace? activeField;
        partial void OrderDisplayed(OrderReceipt receipt,long paintedAt)
        {
            if (activeField is { ackAt: 0 } trace && receipt.Decision && receipt.Sequence==trace.orders.Length &&
                receipt.Order.Action==Maneuver.March && receipt.Result.Stage==RidgeOrderStage.Accepted)
                trace.ackAt=paintedAt;
        }

        private sealed class FireWait
        {
            internal int reports,damage,active,stale,redacted,covered,offLens,outsideHud,blocked,unmatched;
            public override string ToString() =>
                $"reports={reports} damage={damage} active={active} stale={stale} redacted={redacted} covered={covered} offLens={offLens} outsideHud={outsideHud} blocked={blocked} unmatched={unmatched}";
        }

        // Match a fresh seat-authorized damage event to a live rendered trace.
        // Never export actor IDs or positions from combat, even in the private receipt.
        private int FieldPressure(RidgeField field,DuelView shown,int cut,out int tick,FireWait? wait=null)
        {
            tick=0;
            int count=0;
            if (wait!=null)
            {
                wait.reports++;
                foreach (var hit in shown.Events)
                    if (hit.Tick>cut && hit.Tick<=shown.Tick && hit.Damage>0 && hit.Serial>shown.EffectsThrough)
                        wait.damage++;
            }
            bool Visible(Vector3 world)
            {
                var lens=field.Lens;
                var pixel=lens.WorldToScreenPoint(world);
                if (pixel.z<lens.nearClipPlane || pixel.z>lens.farClipPlane || !lens.pixelRect.Contains(pixel))
                { if (wait!=null) wait.offLens++; return false; }
                if (!ui.Project(lens,world,out var p)) { if (wait!=null) wait.outsideHud++; return false; }
                if (ui.Hit(p*Scale,false)) { if (wait!=null) wait.blocked++; return false; }
                return true;
            }
            foreach (ref readonly var line in field.FieldTraces)
            {
                var shot=line.Sample;
                if (line.Until<=0 || shot.Duration<=0) continue;
                if (wait!=null) wait.active++;
                if (shot.Tick<=cut || shot.Tick>shown.Tick || line.Serial<=shown.EffectsThrough)
                { if (wait!=null) wait.stale++; continue; }
                if (line.Source<=0 || line.Target<=0 || RidgeSelection.Find(shown,line.Source)==null ||
                    RidgeSelection.Find(shown,line.Target)==null)
                { if (wait!=null) wait.redacted++; continue; }
                if (field.CameraPath.Covered(shown,line.Source) || field.CameraPath.Covered(shown,line.Target))
                { if (wait!=null) wait.covered++; continue; }
                if (!Visible(shot.Start) || !Visible(shot.End)) continue;
                bool matched=false;
                foreach (var hit in shown.Events)
                    if (hit.Serial==line.Serial && hit.Tick==shot.Tick && hit.Source==line.Source &&
                        hit.Target==line.Target && hit.Damage>0)
                    {
                        tick=Math.Max(tick,shot.Tick);
                        count++;
                        matched=true;
                        break;
                    }
                if (!matched && wait!=null) wait.unmatched++;
            }
            return count;
        }

        private IEnumerable FieldTrial(MatchLibrary local,MatchEntry opening,RecordedMatch prior,Action render,string helper,string binary,bool measure,bool group,
            string pressure="")
        {
            var fieldView=ridge!;
            var lens=fieldView.Lens;
            var priorSolo=solo;
            var existing=new HashSet<string>(local.List().Select(entry=>entry.Id));
            var trace=new FieldTrace{opening=opening.Id,openingTick=opening.EndTick,pressureSha256=pressure,pressureStaged=prior.Staged};
            var wait=new FireWait();
            var texture=lens.targetTexture;
            int completions=0,completedFrame=0;
            long lensAt=0;
            void Completed(ScriptableRenderContext _,Camera camera)
            {
                if (camera!=lens || camera.targetTexture!=texture) return;
                completions++;
                completedFrame=Time.frameCount;
                lensAt=Clock.GetTimestamp();
            }
            void Stamp(FieldCut cut,DuelView shown)
            {
                if (!texture || !texture.IsCreated() || lens.targetTexture!=texture || completions!=1 ||
                    view!=shown || fieldView.InputReport(shown)!=shown)
                    throw new InvalidDataException($"Missing submitted field sample at {shown.Tick}.");
                cut.tick=shown.Tick;
                cut.frame=completedFrame;
                cut.submission=checked((long)fieldView.SubmittedSequence);
                cut.lensAt=lensAt;
                cut.eye=lens.transform.position;
                cut.rotation=lens.transform.rotation;
                cut.fov=lens.fieldOfView;
                cut.distance=fieldView.CameraPath.Distance;
                cut.grade=fieldView.CameraPath.SweepGrade;
            }
            // Only a completed request for this exact lens and report can
            // supply pixels. WatchImage synchronizes, converts and encodes.
            void Capture(FieldFrame sample,DuelView shown,int unit)
            {
                var contact=RidgeSelection.Find(shown,unit);
                Stamp(sample,shown);
                if (lensAt<sample.beginAt || contact==null || !fieldView.PresentedPose(shown,contact))
                    throw new InvalidDataException($"Stale field frame unit={unit} tick={shown.Tick} completions={completions}.");
                WatchImage(texture,out sample.pixels);
                sample.readAt=Clock.GetTimestamp();
            }
            var mouse=InputSystem.AddDevice<Mouse>();
            void Captured(InputEventPtr edge,InputDevice device)
            {
                if (device==mouse && trace.capturedAt==0 && edge.IsA<StateEvent>() &&
                    mouse.rightButton.ReadValueFromEvent(edge,out var down) && down>.5f &&
                    mouse.position.ReadValueFromEvent(edge,out trace.capturedPress))
                    trace.capturedAt=Clock.GetTimestamp();
            }
            if (measure) RenderPipelineManager.endCameraRendering+=Completed;
            try
            {
                if (mouse.native || !Application.isBatchMode) throw new InvalidOperationException("Virtual mouse required.");
                using var source=new RidgeInputSystem(keys,true);
                var events=source.Events;
                var host=session=new DuelSession(helper,opening.West,Arena.Ridge,true,"127.0.0.1",
                    library:local,resumeId:opening.Id,reports:localSettings.Reports);
                solo=true;
                double until=Time.realtimeSinceStartupAsDouble+60;
                void Poll()
                {
                    if (!PollSession(host) || Time.realtimeSinceStartupAsDouble>until)
                        throw new InvalidDataException($"Field timeout or lost host tick={view?.Tick} submitted={submitted} decided={decided} lens={trace.width}x{trace.height} screen={trace.screenWidth}x{trace.screenHeight} survey={trace.survey.tick} clickFire={trace.clickTraceTick} targetFire={trace.traceTick} {wait} {message}");
                }
                while (view==null)
                {
                    Poll();
                    if (view==null) yield return null;
                }
                var start=view;
                var openedSurvey=start.Layout.Survey;
                if (openedSurvey.Code!=opening.Board || !start.Solo || start.Seat!=0 || start.Tick<opening.EndTick || start.Paused || !CanCommand)
                    throw new InvalidDataException("The restored input seat cannot issue orders.");
                void BeginField()
                {
                    if (!ui.LayoutOnly || !texture || lens.targetTexture!=texture ||
                        lens.pixelWidth!=trace.width || lens.pixelHeight!=trace.height ||
                        texture.width!=trace.width || texture.height!=trace.height)
                        throw new InvalidDataException("Changed offscreen field input surface.");
                    ui.BeginLayout(lens.pixelWidth,lens.pixelHeight,Vector2.zero);
                    trace.hudWidth=Mathf.RoundToInt(ui.W*Scale);
                    trace.hudHeight=Mathf.RoundToInt(ui.H*Scale);
                    if (trace.hudWidth!=trace.width || trace.hudHeight!=trace.height)
                        throw new InvalidDataException("Field HUD and camera use different input surfaces.");
                }
                void Layout()
                {
                    BeginField();
                    DrawRidge();
                    if (measure && painted!=Sheet.Command) throw new InvalidDataException("Missing field HUD.");
                }
                clean=!measure;
                trace.width=lens.pixelWidth;
                trace.height=lens.pixelHeight;
                trace.screenWidth=Screen.width;
                trace.screenHeight=Screen.height;
                trace.clickTolerance=RidgeSelection.ClickTolerance(lens);
                render();
                yield return null;
                events.Submitted=fieldView.Submitted;
                Layout();
                if (measure)
                {
                    // Check an unobstructed point in the right half of the
                    // lens and a blocked point in the real selection card.
                    var pixel=new Vector3(trace.width*.75f,trace.height*.5f,fieldView.CameraPath.Distance);
                    var card=SelectionArea.center*Scale;
                    if (!ui.Project(lens,lens.ScreenToWorldPoint(pixel),out var point) ||
                        Vector2.Distance(point*Scale,new Vector2(pixel.x,trace.height-pixel.y))>=1 ||
                        ui.Hit(point*Scale,false) || !ui.Hit(ui.HudPixel(new Vector2(card.x,trace.height-card.y)),false))
                        throw new InvalidDataException("Field projection or HUD hit controls failed.");
                    // Live and retained rays on the same submitted camera must
                    // match bit-for-bit, while a shifted pose must diverge.
                    var sample=new Vector2(pixel.x,pixel.y);
                    var liveRay=fieldView.InputRay(sample);
                    var savedRay=new RidgeSelection.RayFrame(lens).ScreenRay(sample);
                    var cameraRay=lens.ScreenPointToRay(sample);
                    var shiftedRay=new RidgeSelection.RayFrame(
                        Matrix4x4.Translate(Vector3.right)*lens.cameraToWorldMatrix,
                        lens.projectionMatrix,lens.pixelRect).ScreenRay(sample);
                    if (!liveRay.origin.Equals(savedRay.origin) || !liveRay.direction.Equals(savedRay.direction) ||
                        Vector3.Distance(liveRay.direction,cameraRay.direction)>=.0001f ||
                        Vector3.Distance(liveRay.origin,cameraRay.origin)>=.001f ||
                        Vector3.Distance(shiftedRay.origin,liveRay.origin)<=.5f)
                        throw new InvalidDataException("Field input ray parity or shifted-camera control failed.");
                }
                // RidgeSnapshot selects the living crew on the opening report.
                // A cancelled gesture must preserve that exact selection.
                var crew=start.Units.Where(u=>u.Seat==start.Seat && u.Kind==Hull.Worker && u.Health>0)
                    .Select(u=>u.Id).ToArray();
                void CheckOpening(string phase)
                {
                    if (dragging || !selected.SetEquals(crew) || submitted!=0 || marchIntent.Count!=0)
                        throw new InvalidDataException($"Unexpected input on {phase}: selected={selected.Count}/{crew.Length} orders={submitted}.");
                }
                CheckOpening("opening");
                var expected=new List<Directive>();
                var (actor,select,press,target)=PickMarch(fieldView,start,group ? crew : null,expected);
                int display=lens.targetDisplay;
                void MouseAt(Vector2 point,int screen,MouseButton? button=null)
                {
                    var state=new MouseState{position=point,displayIndex=checked((ushort)screen),clickCount=1};
                    if (button.HasValue) state=state.WithButton(button.Value);
                    InputSystem.QueueStateEvent(mouse,state);
                }
                void Drain(int edges)
                {
                    if (events.Count!=edges || events.Overflow)
                        throw new InvalidDataException($"Expected {edges} virtual edges, got {events.Count}.");
                    if (events.Interrupted) CancelPointer();
                    DrainFieldPointer(start,fieldView,events);
                    if (events.Count!=0) throw new InvalidDataException("Undelivered field edges.");
                    events.EndFrame();
                }
                MouseAt(press,display,MouseButton.Right);
                MouseAt(press,display);
                yield return null;
                if (events.Count!=2) throw new InvalidDataException("Missing loss-of-focus control.");
                source.Focus(false);
                source.Focus(true);
                Drain(0);
                CheckOpening("focus loss");
                MouseAt(press,display+1,MouseButton.Right);
                MouseAt(press,display+1);
                yield return null;
                Drain(2);
                CheckOpening("other display");

                // A press and its release belong to the surface actually
                // submitted at that edge. Advance the real host and present
                // between steps, without manufacturing ticks or held shots.
                IEnumerable NextReport(FieldCut cut,bool requireFire=false)
                {
                    int after=start.Tick;
                    while (true)
                    {
                        Poll();
                        if (view!.Tick<=start.Tick) { yield return null; continue; }
                        start=view!;
                        if (!start.Solo || start.Seat!=0 || start.Paused || !CanCommand)
                            throw new InvalidDataException("Lost live seat during field input.");
                        completions=0;
                        render();
                        events.Submitted=fieldView.Submitted;
                        Layout();
                        Stamp(cut,start);
                        if (!requireFire || FieldPressure(fieldView,start,after,out _,wait)>0) yield break;
                        yield return null;
                    }
                }
                bool combat=pressure.Length!=0;
                if (group)
                {
                    // Use the real inset flight. Aim only from our own opening
                    // units, so aiming cannot depend on a rival or its fire.
                    Stamp(trace.yard,start);
                    var lead=start.Units.First(u=>u.Seat==start.Seat && u.Kind==Hull.Lead && u.Health>0);
                    fieldView.CameraPath.SurveyFocus(lead.X,(lead.Y+actor.Y)/2);
                    do
                    {
                        foreach (var frame in NextReport(trace.survey)) yield return frame;
                        if (!fieldView.CameraPath.FieldSweepFinished && trace.sweeping.frame==0 &&
                            !trace.survey.eye.Equals(trace.yard.eye)) Stamp(trace.sweeping,start);
                        yield return null;
                    } while (!fieldView.CameraPath.FieldSweepFinished);
                    if (trace.sweeping.frame==0) throw new InvalidDataException("Missing in-flight field camera sample.");
                    trace.cutTick=start.Tick;
                    foreach (var frame in NextReport(trace.click,combat)) yield return frame;
                    CheckOpening("live click");
                    trace.clickTraces=FieldPressure(fieldView,start,trace.cutTick,out trace.clickTraceTick);
                    (actor,select,press,target)=PickMarch(fieldView,start,crew,expected);
                }
                else if (measure) Stamp(trace.target,start);
                trace.select=select;
                trace.selectedUnit=actor.Id;
                MouseAt(select,display,MouseButton.Left);
                MouseAt(select,display);
                if (group)
                {
                    if (crew.Length<2 || crew.Length!=start.Config.StartingWorkers)
                        throw new InvalidDataException("Incomplete opening crew.");
                    yield return null;
                    Drain(2);
                    if (selected.Count!=1 || !selected.Contains(actor.Id))
                        throw new InvalidDataException("Worker click did not narrow the selection.");
                    trace.selectedBefore=selected.Count;
                    foreach (var frame in NextReport(trace.down)) yield return frame;
                    // Drag projected centres through the same two HUD hit tests
                    // and selection code as a real player. Include one pixel of
                    // margin since Rect excludes its upper edges.
                    Vector2 lo=select,hi=select;
                    for (int i=0;i<start.Units.Length;i++)
                    {
                        if (!crew.Contains(start.Units[i].Id)) continue;
                        Vector2 p=RidgeSelection.Pixel(fieldView,start,i);
                        lo=Vector2.Min(lo,p);
                        hi=Vector2.Max(hi,p);
                    }
                    trace.dragFrom=lo-Vector2.one;
                    trace.dragTo=hi+Vector2.one;
                    if (RidgeSelection.Click(lens,trace.dragFrom,trace.dragTo))
                        throw new InvalidDataException("Crew drag would be a click.");
                    MouseAt(trace.dragFrom,display,MouseButton.Left);
                    yield return null;
                    Drain(1);
                    if (!dragging || !this.start.Equals(trace.dragFrom) || !events.LeftHeld)
                        throw new InvalidDataException("Missing field drag press.");
                    foreach (var frame in NextReport(trace.up)) yield return frame;
                    if (!dragging || !events.LeftHeld)
                        throw new InvalidDataException("Field drag interrupted before release.");
                    MouseAt(trace.dragTo,display);
                    yield return null;
                    Drain(1);
                    CheckOpening("crew drag");
                    foreach (var frame in NextReport(trace.target,combat)) yield return frame;
                    CheckOpening("live target");
                    var current=PickMarch(fieldView,start,crew,expected);
                    if (current.Item1.Id!=actor.Id || !current.Item2.Equals(select) || !current.Item3.Equals(press) ||
                        current.Item4.X!=target.X || current.Item4.Y!=target.Y)
                        throw new InvalidDataException("Crew pick or destination changed during selection.");
                }
                trace.visibleTraces=FieldPressure(fieldView,start,trace.up.tick,out trace.traceTick);
                if (measure && ((trace.visibleTraces>0)!=combat || (trace.clickTraces>0)!=combat ||
                    fieldView.InputReport(start)!=start))
                    throw new InvalidDataException("Field pressure did not match the submitted gesture.");
                trace.press=press;
                trace.hudPress=ui.HudPixel(press);
                if (measure) InputSystem.onEvent+=Captured;
                double queued=Time.realtimeSinceStartupAsDouble;
                trace.queuedAt=Clock.GetTimestamp();
                MouseAt(press,display,MouseButton.Right);
                MouseAt(select,display);
                yield return null;
                // Drain after a second frame. The pointer is back on the actor.
                double heldUntil=Time.realtimeSinceStartupAsDouble;
                if (group)
                {
                    // A pending right press now belongs to the previous
                    // submission. Exercise production retention and hit checks.
                    foreach (var frame in NextReport(trace.delayed)) yield return frame;
                    if (trace.delayed.submission!=trace.target.submission+1 || events.Count!=2)
                        throw new InvalidDataException("Lost pending press or previous field submission.");
                }
                yield return null;
                double stalledMs=(Time.realtimeSinceStartupAsDouble-heldUntil)*1000;
                if (measure && (trace.capturedAt<trace.queuedAt || !trace.capturedPress.Equals(press)))
                    throw new InvalidDataException("Missing field capture or changed press coordinates.");
                trace.drainAt=Clock.GetTimestamp();
                trace.targetX=target.X;
                trace.targetY=target.Y;
                Drain(group ? 2 : 4);
                int count=group ? crew.Length : 1;
                if (selected.Count!=count || !selected.Contains(actor.Id) || submitted!=count ||
                    marchIntent.Count!=count || group && !selected.SetEquals(crew))
                    throw new InvalidDataException($"Input dispatch mismatch selected={selected.Count} sent={submitted} {message}");
                // All orders belong to this fresh link. Resolve by sequence,
                // never assume the latest preview describes a whole gesture.
                if (measure)
                {
                    Layout(); // Includes March previews before draining host replies.
                }
                var slots=Enumerable.Range(0,RidgeIntent.Limit).Where(i=>marchIntent[i].Sequence!=0)
                    .OrderBy(i=>marchIntent[i].Sequence).ToArray();
                trace.inputTick=start.Tick;
                trace.crew=crew.Length;
                trace.orders=new FieldOrderSample[count];
                for (int i=0;i<count;i++)
                {
                    var s=marchIntent[slots[i]];
                    double elapsedMs=(Time.realtimeSinceStartupAsDouble-queued)*1000;
                    if (s.Sequence!=i+1 || !selected.Contains(s.Start.Id) || s.InputTick!=start.Tick ||
                        s.PointerQueueMs<=0 || s.PointerQueueMs>elapsedMs || s.PointerQueueMs<stalledMs ||
                        measure && (s.PreviewAt<s.InputAt || s.Start.Id!=expected[i].Unit ||
                        s.RequestedX!=expected[i].X || s.RequestedY!=expected[i].Y))
                        throw new InvalidDataException(
                            $"Missing field preview or invalid queue seq={s.Sequence} unit={s.Start.Id} " +
                            $"(expectedSeq={i+1}, selected={selected.Contains(s.Start.Id)}, tick={s.InputTick}/{start.Tick}, " +
                            $"queueMs={s.PointerQueueMs:F3} in [{stalledMs:F3},{elapsedMs:F3}], " +
                            $"previewAt={s.PreviewAt} inputAt={s.InputAt} stage={s.Stage}, measure={measure}, " +
                            $"expectedUnit={(measure ? expected[i].Unit : -1)}, " +
                            $"requested=({s.RequestedX},{s.RequestedY}) expected=({(measure ? expected[i].X : 0)},{(measure ? expected[i].Y : 0)}), " +
                            $"submissions={trace.target.submission}/{trace.delayed.submission}).");
                    trace.orders[i]=new FieldOrderSample { sequence=s.Sequence,unit=s.Start.Id,
                        startX=s.Start.X,startY=s.Start.Y,heading=s.Start.Heading,
                        x=s.RequestedX,y=s.RequestedY,inputAt=s.InputAt,previewAt=s.PreviewAt,pointerQueueMs=s.PointerQueueMs };
                }
                if (measure) activeField=trace;
                MatchIssue.FlightFrame timing=default;
                DuelView? moved=null;
                do
                {
                    Poll();
                    long observed=Clock.GetTimestamp();
                    var shown=view!;
                    completions=0;
                    if (moved==null) trace.motion.beginAt=Clock.GetTimestamp();
                    render();
                    if (measure) Layout();
                    else
                    {
                        BeginField();
                        DrawMarchIntent(shown);
                    }
                    for (int i=0;i<count;i++)
                    {
                        var s=marchIntent[slots[i]];
                        var o=trace.orders[i];
                        if (s.Sequence!=o.sequence || s.Start.Id!=o.unit || s.InputAt!=o.inputAt ||
                            s.DecisionAt!=0 && s.AcceptedAt==0 || shown.Paused)
                            throw new InvalidDataException($"Lost or refused March seq={o.sequence} unit={o.unit} tick={shown.Tick} {message}");
                        o.acceptedTick=s.DecisionTick;
                        o.receivedAt=s.AcceptedAt;
                        if (moved!=null || s.MovementAt==0) continue;
                        if (s.AcceptedAt<s.InputAt || s.MovementAt<s.AcceptedAt || shown.Tick<=s.DecisionTick)
                            throw new InvalidDataException("Invalid decision or movement clock.");
                        moved=shown;
                        trace.observedAt=observed;
                        trace.firstSequence=s.Sequence;
                        trace.motionAt=s.MovementAt;
                        if (measure)
                        {
                            Capture(trace.motion,shown,o.unit);
                            trace.responseTraces=FieldPressure(fieldView,shown,start.Tick,out trace.responseTraceTick);
                        }
                    }
                    if (!group && (!marchIntent.RecordTiming(shown,ref timing) || timing.march!=submitted))
                        throw new InvalidDataException($"Unconfirmed March tick={shown.Tick} actor={actor.Id} {message}");
                    yield return null;
                } while (moved==null || decided!=count);
                if (measure && trace.ackAt==0) throw new InvalidDataException("Missing accepted March HUD acknowledgment.");
                if (group)
                {
                    TogglePlanning();
                    if (submitted!=count+1) throw new InvalidDataException("Pause request missing.");
                    while (!view!.Paused || decided!=submitted) { Poll(); yield return null; }
                    int held=view.Tick;
                    foreach (var jump in new[]{trace.overview,trace.home})
                    {
                        Poll();
                        var paused=view!;
                        if (!paused.Paused || paused.Tick!=held || !planning || plans.Count!=0)
                            throw new InvalidDataException("Camera control lost the paused cut.");
                        completions=0;
                        jump.beginAt=Clock.GetTimestamp();
                        fieldView.CameraPath.Start(paused,jump==trace.overview);
                        render();
                        Capture(jump,paused,actor.Id);
                        yield return null;
                    }
                    TogglePlanning();
                    if (submitted!=count+2) throw new InvalidDataException("Resume request missing.");
                    while (view!.Paused || view.Tick<=held || decided!=submitted) { Poll(); yield return null; }
                    trace.resumedTick=view.Tick;
                }
                host.Save("Virtual field order");
                while (host.Saving) { Poll(); yield return null; }
                var saved=local.List().SingleOrDefault(e=>!existing.Contains(e.Id));
                if (saved==null || !saved.CanResume || saved.EndTick<Math.Max(moved.Tick,trace.resumedTick))
                    throw new InvalidDataException("Host input save failed. "+host.SaveStatus);
                var result=local.Read(saved.Id);
                result.Verify();
                if (group)
                {
                    expected.Add(new Directive(Maneuver.Pause,1));
                    expected.Add(new Directive(Maneuver.Pause,0));
                }
                if (expected.Count!=submitted) throw new InvalidDataException("Field input count disagrees with submission.");
                var inputs=result.VerifiedPlayerSuffix(prior,start.Seat,expected);
                var replay=result.Fork(moved.Tick).View(start.Seat);
                if (!replay.Layout.SameSurvey(openedSurvey))
                    throw new InvalidDataException("Field order replay changed the opening survey.");
                for (int i=0;i<count;i++)
                {
                    var o=trace.orders[i];
                    var input=inputs[i];
                    var observed=RidgeSelection.Find(moved,o.unit);
                    var end=RidgeSelection.Find(replay,o.unit);
                    if (!input.Accepted || input.Tick!=o.acceptedTick || input.Order.Action!=Maneuver.March ||
                        input.Order.Unit!=o.unit || input.Order.X!=o.x || input.Order.Y!=o.y ||
                        observed==null || end==null || end.X!=observed.X || end.Y!=observed.Y)
                        throw new InvalidDataException($"Replay disagrees with March seq={o.sequence} unit={o.unit}.");
                }
                if (group)
                {
                    for (int i=count;i<inputs.Length;i++)
                        if (!inputs[i].Accepted || inputs[i].Order.Action!=Maneuver.Pause ||
                            inputs[i].Order.Unit!=(i==count ? 1 : 0) || inputs[i].Tick!=trace.overview.tick)
                            throw new InvalidDataException("Replay disagrees with pause or resume.");
                }
                else
                {
                    var input=inputs[0];
                    if (input.Order.X!=target.X || input.Order.Y!=target.Y)
                        throw new InvalidDataException("Replay disagrees with the virtual press.");
                    Debug.Log(FormattableString.Invariant($"Watch input verified host={binary} id={saved.Id} board={openedSurvey.Code} stamp={openedSurvey.SurveyStamp:X16} unit={actor.Id} x={target.X} y={target.Y} accepted={input.Tick} moved={moved.Tick} end={saved.EndTick} queueMs={timing.pointerQueueMs:R} acceptedMs={timing.acceptanceMs:R} movedMs={timing.movementMs:R} fingerprint={result.FinalFingerprint}"));
                }
                if (measure)
                {
                    trace.id=saved.Id;
                    trace.endTick=saved.EndTick;
                    trace.fingerprint=result.FinalFingerprint;
                    Debug.Log("Watch field verified "+JsonUtility.ToJson(trace));
                }
            }
            finally
            {
                activeField=null;
                if (measure)
                {
                    RenderPipelineManager.endCameraRendering-=Completed;
                    InputSystem.onEvent-=Captured;
                }
                InputSystem.RemoveDevice(mouse);
                Leave();
                FinishRetiring();
                solo=priorSolo;
            }
        }

        private static IEnumerable VerifyDrill(string helper)
        {
            var rules=JsonUtility.FromJson<Rules>(File.ReadAllText(
                Path.Combine(Application.streamingAssetsPath,"field-rules.json")));
            var drill=new Drill(rules);
            using (var missing=new LocalLink(Path.Combine(Setting("OUTPUT"),"missing","CrossingServer"),drill))
                if (missing.Error==null || missing.ServerPid!=0)
                    throw new InvalidDataException("Missing local server counted as running.");
            var link=new LocalLink(helper,drill);
            using (link)
            {
                double deadline=Time.realtimeSinceStartupAsDouble+10;
                bool sent=false;
                while (!drill.Paused || link.LastVerifiedTick!=drill.Tick)
                {
                    link.Pump(drill);
                    if (link.Error!=null || Time.realtimeSinceStartupAsDouble>deadline)
                        throw new IOException($"Native drill failed tick={drill.Tick} verified={link.Verified} {link.Error}");
                    if (!sent && link.Ready && drill.Tick>0)
                        sent=link.Submit(new Order(Command.Pause));
                    yield return null;
                }
                if (!sent || link.Accepted!=1 || link.Rejected!=0 || link.Verified<2)
                    throw new InvalidDataException("Native drill pause was not acknowledged exactly once.");
            }
            if (link.Error!=null) throw new IOException(link.Error);
            Debug.Log($"Watch drill verified tick={drill.Tick} checkpoints={link.Verified}");
        }

#endif
#if !UNITY_EDITOR && (CROSSING_DIAGNOSTICS || (ENABLE_IL2CPP && UNITY_STANDALONE_OSX))
        private (Contact,Vector2,Vector2,RidgeSelection.Target) PickMarch(RidgeField field,DuelView report,
            int[]? crew,List<Directive> expected,int selectedWorker=0)
        {
            // Pick from the real mounted geometry, then find nearby permitted
            // ground. Never inject an actor id or a model-space destination.
            bool Blocked(Vector2 pixel) => !field.Lens.pixelRect.Contains(pixel) ||
                ui.Hit(ui.HudPixel(pixel),false);
            // Screen-space offsets alone can fall on a building or ore
            // for every worker. Project nearby surface points scaled to
            // the actual hull. Ray picks and command planning still decide.
            IEnumerable<Vector2> Destinations(Contact worker,Vector2 from)
            {
                foreach(var direction in new[]{Vector2.right,Vector2.left,Vector2.up,Vector2.down})
                    yield return from+direction*(field.Lens.pixelHeight/12f);
                var radius=RidgeField.Radius(report,worker);
                foreach(int multiple in new[]{5,8,12})
                for(int i=0;i<12;i++)
                {
                    float a=i*(Mathf.PI/6);
                    int x=worker.X+Mathf.RoundToInt(radius*multiple*1000*Mathf.Cos(a));
                    int y=worker.Y+Mathf.RoundToInt(radius*multiple*1000*Mathf.Sin(a));
                    var point=field.Lens.WorldToScreenPoint(field.Ground(x,y));
                    if(point.z>0 && !Blocked(point)) yield return point;
                }
            }
            int workers=0,covered=0,selectable=0,ground=0;
            for (int i=0;i<report.Units.Length;i++)
            {
                var u=report.Units[i];
                if (selectedWorker!=0 && u.Id!=selectedWorker) continue;
                if (u.Kind!=Hull.Worker || u.Seat!=report.Seat || !RidgeSelection.CanSelect(report,u)) continue;
                var p=RidgeSelection.Pixel(field,report,i);
                var pick=RidgeTarget(report,p);
                workers++;
                if (field.CameraPath.Covered(report,u.Id)) { covered++; continue; }
                if (p.z<=0 || pick.What!=RidgeSelection.Subject.Unit || pick.Id!=u.Id || Blocked(p)) continue;
                selectable++;
                var ids=crew ?? new[]{u.Id};
                foreach (var pixel in Destinations(u,p))
                {
                    // Use the same label and mesh ownership as a real context press.
                    var t=RidgeTarget(report,pixel);
                    if (t.What!=RidgeSelection.Subject.Ground || Blocked(pixel)) continue;
                    ground++;
                    var order=RidgeOrders.Resolve(report,ids,t);
                    if (!order.Allowed || order.Action!=Maneuver.March) continue;
                    // Match the unmodified context press used by this trial,
                    // including the desk's travel intent.
                    order=order.WithIntent(HumanFlags(order.Action,FieldGesture.Context,Travel,autoRally,
                        exactGroup,append:false));
                    // Select a reachable press with a complete, projected
                    // formation. This planner pass has no live sender.
                    expected.Clear();
                    int sent=RidgeOrders.Issue(report,ids,order,d=>{ expected.Add(d); return true; },
                        _=>{},order.Eligible>1 ? rows=>{ expected.AddRange(rows); return rows.Count; } : null,
                        localSettings);
                    if (sent!=ids.Length || expected.Exists(d=>d.Action!=Maneuver.March ||
                        crew==null && (d.X!=t.X || d.Y!=t.Y) ||
                        !ui.Project(field.Lens,field.Ground(d.X,d.Y),out var end) || ui.Hit(end*Scale,false))) continue;
                    return (u,p,pixel,t);
                }
            }
            throw new System.IO.InvalidDataException($"No visible worker with a legal ground pick on {report.Layout.Code} at tick {report.Tick}: workers={workers}, covered={covered}, selectable={selectable}, ground={ground}.");
        }
#endif
    }
}
