#nullable enable
using System;
using System.Threading.Tasks;
using UnityEngine;
using static Crossing.FieldHud;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        private MatchRecording? audienceCapture;
        private bool replayCaptureFailed;
        private Task<(bool Saved,string Note)>? writingReplay;
        private const string ReplaySaveError="Could not save this replay. Check your local match folder.";
        private bool seeking;
        private int previewTick;
        private bool reviewPlaying,continuousReview;
        private long reviewFraction;

        private void PauseReview()
        {
            reviewPlaying=false;
            reviewFraction=0;
        }

        private void ToggleReview()
        {
            if(watch==null || !watch.Reviewing || issueDraft!=null) return;
            if(reviewPlaying) PauseReview();
            else reviewPlaying=true;
        }

        // Use the same rate and fractional clock as recorded playback. The
        // historical reader accepts at most one outstanding advance.
        private void AdvanceReview(RidgeWatch player,long elapsed)
        {
            if(!reviewPlaying || !player.Reviewing) return;
            int next=player.NextReviewTick(elapsed,ref reviewFraction);
            if(player.ReviewPending) return;
            if(player.DisplayTick==player.Tick && player.DisplayApplied==player.Applied)
            {
                BackToLive();
                return;
            }
            if(next>player.DisplayTick || next==player.Tick && player.DisplayApplied<player.Applied)
            {
                player.Rewind(next,continuous:true);
                continuousReview=true;
            }
        }
        private string watchNote="";
        private float watchNoteUntil;

        private void ExitWatch()
        {
            var entry=playingEntry;
            Leave();
            if(entry!=null) OpenLibrary(entry.Id);
        }

        private void WatchNote(string text)
        {
            watchNote=text;
            watchNoteUntil=Time.unscaledTime+6;
        }

        private void FinishAudience()
        {
            var capture=audienceCapture;
            var local=library;
            var player=watch;
            if(capture==null || local==null || player==null || view==null) return;
            audienceCapture=null;
            using(capture)
            {
                try
                {
                    string winner=MatchResult(player.Winner);
                    string title=$"AI match · Ridge {view.Layout.Code} · {winner}";
                    writingReplay=SaveResult(player.StoreReplay(local,title,capture));
                    Retire(writingReplay);
                    WatchNote("Saving replay…");
                }
                catch(Exception)
                {
                    replayCaptureFailed=true;
                    writingReplay=Task.FromResult((false,ReplaySaveError));
                }
            }
        }

        private static async Task<(bool Saved,string Note)> SaveResult(Task write)
        {
            try
            {
                await write.ConfigureAwait(false);
                return (true,"Replay saved in Saves & replays.");
            }
            catch (Exception) { return (false,ReplaySaveError); }
        }

        private void ReplayFault(Exception error)
        {
            ExitWatch();
            libraryNote=MatchError(error);
        }

        private bool AdvanceWatch(long micros)
        {
            if(watch==null) return false;
            long applied=watch.Applied;
            try
            {
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                double before = Time.realtimeSinceStartupAsDouble;
#endif
                bool changed = (watch.Playback ? watch.Advance(micros) : watch.PollLive(micros))>0 || watch.Applied!=applied;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                double advanced = Time.realtimeSinceStartupAsDouble;
                watchStepMs = (advanced-before)*1000;
#endif
                if (!watch.Playback && (watch.ReviewPending || reviewPlaying))
                {
                    bool ready;
                    try
                    {
                        ready=watch.ReviewPending && watch.PollReview();
                        if(ready)
                        {
                            if(continuousReview) ReadWatch();
                            else CutTimeline();
                            continuousReview=false;
                            changed=false;
                        }
                        if(reviewPlaying && watch.Reviewing) AdvanceReview(watch,micros);
                    }
                    catch(Exception)
                    {
                        BackToLive();
                        WatchNote("Could not open that point in the match. Watching live.");
                        return true;
                    }
                }
                if(changed && !watch.Reviewing) ReadWatch();
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                watchReadMs = (Time.realtimeSinceStartupAsDouble-advanced)*1000;
#endif
                if(watch.Playback) return true;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                // A measured live cycle keeps the ordinary issue history. The
                // runner owns the archive and checks it at the pinned tick.
                if (watch.LiveStop != int.MaxValue)
                {
                    if (watch.RecordingError != null) throw new InvalidOperationException(watch.RecordingError);
                    return true;
                }
#endif
            }
            catch(Exception e)
            {
                if(watch.Playback) ReplayFault(e);
                else
                {
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                    if(watch.LiveStop!=int.MaxValue) throw;
#endif
                    ExitWatch();
                    Notice(e.Message);
                }
                return false;
            }
            if(audienceCapture!=null && watch.RecordingError!=null)
            {
                WatchNote("The replay could not be recorded. Live play continues.");
                replayCaptureFailed=true;
                audienceCapture.Dispose();
                audienceCapture=null;
            }
            if(watch.Finished && audienceCapture!=null) FinishAudience();
            return true;
        }

        private void ReplaySeek(int tick,long applied=-1)
        {
            if(watch?.Playback!=true) return;
            try
            {
                watch.PlaybackPaused=true;
                watch.Seek(Mathf.Clamp(tick,watch.StartTick,watch.EndTick),applied);
                CutTimeline();
                sampledAt=achieved=lastFrame=0;
            }
            catch(Exception e) { ReplayFault(e); }
        }

        // Both recorded seeks and the live history reader cross the same
        // presentation boundary. No camera motion or private cue crosses it.
        private void CutTimeline()
        {
            flight.Reset();
            ridge!.Survey.Forget();
            ReadWatch(cut:true);
            ridge.CutView(view!.EventSerial,true);
            selected.Clear();
            painted=Sheet.None;
            seeking=sliding=false;
        }

        private void ReviewAt(int tick)
        {
            var player=watch;
            if(player==null || !player.CanReview || player.ReviewPending || issueDraft!=null) return;
            try
            {
                PauseReview();
                continuousReview=false;
                player.Rewind(Math.Clamp(tick,player.StartTick,player.Tick));
                painted=Sheet.None;
                flight.Reset();
            }
            catch(Exception) { WatchNote("That point in the match is unavailable."); }
        }

        private void BackToLive()
        {
            if(watch==null || watch.Playback) return;
            PauseReview();
            continuousReview=false;
            watch.ReturnLive();
            CutTimeline();
        }

        private void InspectLive(bool back)
        {
            if(watch==null || watch.Playback || issueDraft!=null) return;
            if(back) ReviewAt(watch.DisplayTick-1);
            else if(watch.Reviewing || watch.ReviewPending) BackToLive();
            else ReviewAt(watch.Tick);
        }

        private void PlayPause()
        {
            if(watch?.Playback!=true) return;
            if(watch.Finished)
            {
                ReplaySeek(watch.StartTick);
                if(watch==null) return;
            }
            watch.PlaybackPaused=!watch.PlaybackPaused;
            sampledAt=achieved=lastFrame=0;
        }

        private void StepReplay()
        {
            if(watch?.Playback!=true || watch.Finished) return;
            try
            {
                watch.SingleStep();
                ReadWatch();
                sampledAt=achieved=lastFrame=0;
            }
            catch(Exception e) { ReplayFault(e); }
        }

        private int dragEnd;
        private int TimelineTick(float x)
        {
            var player=watch!;
            float t=Mathf.Clamp01((x-WatchLeft-242)/428);
            return player.StartTick+Mathf.RoundToInt((dragEnd-player.StartTick)*t);
        }

        private bool ReplayInput(Vector2 pointer)
        {
            if(watch==null) return false;
            if(seeking)
            {
                previewTick=TimelineTick(pointer.x/Scale);
                if(!Input.GetMouseButton(0))
                {
                    seeking=false;
                    if(Input.GetMouseButtonUp(0))
                    {
                        if(watch.Playback) ReplaySeek(previewTick);
                        else ReviewAt(previewTick);
                    }
                }
                return true;
            }
            if(!watch.Playback)
            {
                if(issueDraft!=null) return false;
                if(keys.Down(RidgeKey.Play))
                {
                    if(watch.Reviewing) ToggleReview();
                    else InspectLive(false);
                }
                else if(keys.Down(RidgeKey.Back)) InspectLive(true);
                else if(watch.Reviewing && keys.Down(RidgeKey.Step)) ReviewAt(watch.DisplayTick+1);
                else return false;
                return true;
            }
            if(keys.Down(RidgeKey.Play)) PlayPause();
            else if(keys.Down(RidgeKey.Step)) StepReplay();
            else if(keys.Down(RidgeKey.Back)) ReplaySeek(watch.Tick-1);
            else return false;
            return true;
        }

        private void DrawSeekRail(float x,float y,RidgeWatch player,int tick)
        {
            const float width=428;
            int end=seeking ? dragEnd : player.EndTick;
            float filled=width*(tick-player.StartTick)/(float)Math.Max(1,end-player.StartTick);
            ui.Fill(new Rect(x+242,y+46,width,4),Hair);
            ui.Fill(new Rect(x+242,y+46,filled,4),Mint);
            ui.Fill(new Rect(x+236+filled,y+37,12,22),White);
            ui.Block(new Rect(x+230,y+30,width+24,38),()=>
            {
                if(watch!=player || player.ReviewPending || issueDraft!=null) return;
                if(player.Playback) player.PlaybackPaused=true;
                else PauseReview();
                dragEnd=end;
                previewTick=TimelineTick(ui.PressPoint.x);
                seeking=true;
            },binding:new HudTarget(player.StartTick,player.Playback ? 1 : 0,recording:playingEntry?.Id));
        }

        private void DrawReview(float x,float y)
        {
            var player=watch!;
            int tick=seeking ? previewTick : player.DisplayTick;
            ui.Surface(new Rect(x,y,1066,72));
            ui.Button(new Rect(x+10,y+11,101,50),"Back",()=>InspectLive(true),
                enabled:!player.ReviewPending && tick>player.StartTick);
            ui.Button(new Rect(x+119,y+11,104,50),"Step",()=>ReviewAt(tick+1),
                enabled:!player.ReviewPending && tick<player.Tick,binding:new HudTarget(watchPov,1));
            ui.Fit(new Rect(x+242,y+5,428,28),player.ReviewPending && !continuousReview ? "Loading history…" :
                $"Review {ElapsedPlay(tick)}    ·    Tick {tick:N0}",17,White,true);
            DrawSeekRail(x,y,player,tick);
            ui.Button(new Rect(x+689,y+11,87,50),reviewPlaying ? "Pause" : "Play",ToggleReview,
                enabled:player.Reviewing,binding:new HudTarget(watchPov,reviewPlaying ? 1 : 0));
            ui.Fit(new Rect(x+780,y+10,96,50),ElapsedPlay(player.Tick),
                16,Mint,true,TextAnchor.MiddleCenter);
            ui.Button(new Rect(x+880,y+11,176,50),player.Finished ? "Go to end" : "Return to live",BackToLive,true);
        }

        private void DrawTimeline(float x,float y)
        {
            var player=watch!;
            var entry=playingEntry!;
            int tick=seeking ? previewTick : player.Tick;
            ui.Surface(new Rect(x,y,1066,72));
            ui.Button(new Rect(x+10,y+11,110,50),player.Finished ? "Restart" : player.PlaybackPaused ? "Play" : "Pause",PlayPause,true,
                binding:new HudTarget(player.Finished ? 1 : 0,player.PlaybackPaused ? 1 : 0,recording:entry.Id));
            ui.Button(new Rect(x+128,y+11,95,50),"Step",StepReplay,enabled:!player.Finished);
            ui.Fit(new Rect(x+242,y+5,428,28),$"{ElapsedPlay(tick)} / {ElapsedPlay(player.EndTick)}     ·     Tick {tick:N0}",
                17,White,true);
            DrawSeekRail(x,y,player,tick);
            long first=player.FirstAtTick,last=player.LastAtTick;
            // Relative actions follow playback. A paused recording instead
            // exposes a specific position, including the input within a tick.
            HudTarget Position(int delta) => player.PlaybackPaused
                ? new HudTarget(player.Tick,delta,player.Applied,1,recording:entry.Id)
                : new HudTarget(0,delta,recording:entry.Id);
            ui.Button(new Rect(x+692,y+12,41,48),"‹",()=>ReplaySeek(player.Tick,player.Applied-1),enabled:player.Applied>first,size:22,
                binding:Position(-1));
            ui.Fit(new Rect(x+736,y+11,110,22),"Inputs at tick",14,Quiet,align:TextAnchor.MiddleCenter);
            ui.Fit(new Rect(x+736,y+33,110,27),$"{player.Applied-first} / {last-first}",16,White,true,TextAnchor.MiddleCenter);
            ui.Button(new Rect(x+849,y+12,41,48),"›",()=>ReplaySeek(player.Tick,player.Applied+1),enabled:player.Applied<last,size:22,
                binding:Position(1));
            ui.Button(new Rect(x+902,y+11,154,50),"Practice · P1",()=>
            {
                if(watch==player && player.CanPractice) EnterPosition(entry,player.Tick,player.Applied);
            },enabled:player.CanPractice,binding:Position(0));
            if (player.PlaybackPaused && !seeking && view != null)
            {
                IssueButtons(x+791, y-85, view);
                if (issueDraft != null) DrawIssue(issueDraft);
            }
        }
    }
}
