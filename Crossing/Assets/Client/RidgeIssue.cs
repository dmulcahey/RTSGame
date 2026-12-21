#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using static Crossing.FieldHud;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
using System.Collections;
using System.IO;
#endif

namespace Crossing
{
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

            internal void Observe(object source,int viewer,DuelView v,int applied,bool paused,MatchIssue.FlightFrame sample)
            {
                if (v.Map!=Arena.Ridge || (applied<0 && (!v.Solo || viewer!=0)) ||
                    !(viewer==RidgeWatch.All ? v.PublicAudience : v.Player(viewer) && !v.PublicAudience && viewer==v.Seat))
                { Reset(); return; }
                var prior=recent[(next+history-1)%history];
                if (owner!=source || prior.viewer!=viewer || v.Tick<prior.tick || applied<prior.applied ||
                    sample.frame<=prior.frame || sample.wall<prior.wall) Reset();
                owner=source;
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
            session==null && player.Tick==v.Tick && player.CanObserve(watchPov) &&
            (player.Playback ? playingEntry?.CanWatch==true :
                playingEntry==null && player.CanCaptureLiveIssue(audienceCapture)) &&
            (watchPov==RidgeWatch.All ? player.CanWatchAll && v.PublicAudience :
                v.Player(watchPov) && !v.PublicAudience && v.Seat==watchPov);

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
            flight.Observe((object?)watch ?? session!,IssueViewer,v,watch?.Applied ?? -1,
                watch?.PlaybackPaused ?? v.Paused,sample);
        }

        // One modal for both desks. Bind the source before any free text is
        // accepted. A replacement session, cursor or seat cannot inherit it.
        internal sealed class IssueDraft
        {
            internal readonly DuelSession? Owner;
            internal readonly RidgeWatch? Player;
            internal readonly int Viewer, Applied, Tick, Revision;
            private readonly DuelView snapshot;
            internal int Subject;
            internal IssueTest Test;
            internal string Text = "";
            internal Task<string>? Writing;

            internal IssueDraft(DuelSession? owner, RidgeWatch? player, int viewer, DuelView v, int id, bool test)
            {
                Owner=owner;
                snapshot=v;
                Player=player;
                Viewer=viewer;
                Applied=player?.Applied ?? -1;
                Tick=v.Tick;
                Revision=v.ConfigRevision;
                Subject=id;
                Test=test ? IssueTest.Position : IssueTest.None;
            }

            internal bool SamePosition(DuelSession? owner, RidgeWatch? player, int viewer, DuelView? v) =>
                Owner==owner && Player==player && Viewer==viewer && Applied==(player?.Applied ?? -1) &&
                v!=null && Tick==v.Tick && Revision==v.ConfigRevision && RidgeSelection.SamePerspective(snapshot,v) &&
                (viewer==RidgeWatch.All ? v.PublicAudience : v.Player(viewer) && !v.PublicAudience && v.Seat==viewer);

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
            int applied=player?.Applied ?? -1;
            void Open(bool test)
            {
                if (!enabled || !CanOpenIssue || view==null || issueDraft!=null || session!=owner || watch!=player ||
                    IssueViewer!=viewer || applied!=(watch?.Applied ?? -1) || view.Tick!=v.Tick ||
                    view.ConfigRevision!=v.ConfigRevision || epoch!=adminEpoch || test && v.PublicAudience) return;
                if (player is { Playback:false } && !player.PauseForIssue(audienceCapture)) return;
                if (test && player!=null && v.Units.Length!=0) actor=v.Units[0].Id;
                issueDraft=new IssueDraft(owner,player,viewer,v,actor,test);
                ui.Blur();
                painted=Sheet.None;
            }
            ui.Button(new Rect(x,y,110,43),"Capture issue",()=>Open(false),enabled:enabled,size:14);
            ui.Button(new Rect(x+116,y,159,43),v.PublicAudience ? "Choose seat for test" : "Create test from here",
                ()=>Open(true),enabled:enabled && !v.PublicAudience,size:14);
        }

        private void CloseIssue()
        {
            if (issueDraft?.Player is { Playback:false } player && player==watch)
            {
                player.ResumeAfterIssue();
                sampledAt=achieved=lastFrame=0;
            }
            issueDraft=null;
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
            var pipeline=GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            var issue=new MatchIssue(v,draft.Viewer,watch==null ? selected.ToArray() : Array.Empty<int>(),
                draft.Subject,draft.Test,draft.Applied)
            {
                description=draft.Text.Trim(), receipts=IssueReceipts(v),
                build=Application.version+" / "+Application.buildGUID, engine=Application.unityVersion,
                graphics=SystemInfo.graphicsDeviceType.ToString(), quality=QualitySettings.names[QualitySettings.GetQualityLevel()],
                width=lens.pixelWidth, height=lens.pixelHeight, effects=ridge.EffectsDetail,
                localSettings=localSettings.EffectiveRows(),
                vSync=QualitySettings.vSyncCount, targetFrameRate=Application.targetFrameRate,
                renderScale=pipeline!=null ? pipeline.renderScale : 1, lodBias=QualitySettings.lodBias,
                pose=new[]{c.x,c.y,c.z,camera.Distance,t.eulerAngles.x,t.eulerAngles.y}, fov=lens.fieldOfView,
                eye=new[]{t.position.x,t.position.y,t.position.z}
            };
            flight.Attach((object?)watch ?? session!,issue);
            var stage=watch==null ? session!.CaptureIssue(v.Tick,v.ConfigRevision,decided) :
                watch.CaptureIssue(local,draft.Viewer,draft.Tick,draft.Applied);
            // Only immutable data and managed JSON fields cross this boundary.
            // Retire drains the export even if the user closes the panel.
            draft.Writing=Task.Run(async () =>
            {
                try
                {
                    string? id=await stage.ConfigureAwait(false);
                    if (id==null) return "Position changed or recording unavailable. Capture again while paused.";
                    local.FinishIssue(id,issue,item=>JsonUtility.ToJson(item));
                    return $"Saved privately in {MatchLibrary.IssueFolder}/{id}";
                }
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                catch (Exception error) { throw new IOException("Could not save the private capture.",error); }
#else
                catch (Exception) { return "Could not save this capture. Check private storage and try again."; }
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
                ui.Fit(new Rect(x,y+131,608,39),draft.Writing.IsCompleted ? draft.Writing.Result :
                    "Saving the recording and checking the position…",17,Mint);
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
                    int i=Array.FindIndex(v.Units,u=>u.Id==draft.Subject);
                    draft.Subject=v.Units[(i+1)%v.Units.Length].Id;
                    draft.Test=IssueTest.Actor;
                }
                ui.Button(new Rect(x,y+159,192,36),"Next visible subject",Next,enabled:v.Units.Length>0);
                ui.Fit(new Rect(x+208,y+159,400,36),subject==null ? "No subject" :
                    $"{Relation(v,subject.Seat)} {subject.Kind} #{subject.Id}",17,White);
                void Option(float offset,float width,string text,IssueTest choice)
                {
                    ui.Button(new Rect(x+offset,y+203,width,39),text,()=>draft.Test=choice,
                        enabled:MatchIssue.Allowed(choice,v,subject),active:draft.Test==choice,size:15);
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
                ()=>ExportIssue(draft),true,IssueAvailable && MatchIssue.Allowed(draft.Test,v,subject));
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
                        double limit=Time.realtimeSinceStartupAsDouble+10;
                        while (achieved<=0)
                        {
                            if (Time.realtimeSinceStartupAsDouble>limit)
                                throw new TimeoutException("Watch reported no live rate.");
                            WatchUpdate();
                            render();
                            yield return null;
                        }
                    }
                    render();
                    yield return null;
                    if (!AdvanceWatch(step)) throw new InvalidDataException("Live Watch stopped.");
                    render();
                    yield return null;
                    var report=view!;
                    int tick=player.Tick, applied=player.Applied;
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
                    string result=writing.GetAwaiter().GetResult();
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
                var solo=new Duel(Arena.Ridge,side,player.Observe(0).FactionOf(1),RidgeConfig.Standard,
                    solo:true,survey:board,deployments:starts);
                using var history=solo.Record(watch:true);
                var ready=new Directive(Maneuver.Commit,1);
                if(!solo.Apply(0,ready) || !solo.Apply(1,ready)) throw new InvalidDataException("Solo deployment failed.");
                solo.Step();
                var saved=history.Capture();
                var entry=library.Store("Ridge · private save",saved);
                var loaded=library.Read(entry.Id);
                loaded.Verify();
                var row=library.List().Single();
                if(!row.CanResume || row.Id!=entry.Id || row.Title!=entry.Title ||
                    loaded.FinalFingerprint!=saved.FinalFingerprint)
                    throw new InvalidDataException("Private library round trip changed the solo position.");
                Debug.Log($"Private solo save verified id={entry.Id} tick={loaded.EndTick}");
            }
            finally
            {
                Leave();
                library=original;
                keys.Context=context;
                ui.LayoutOnly=false;
            }
        }
#endif
    }
}
