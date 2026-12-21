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
        private Task<bool>? writingReplay;
        private bool seeking;
        private int previewTick;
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
            if(capture==null || local==null || view==null) return;
            audienceCapture=null;
            using(capture)
            {
                try
                {
                    var history=watch!.CaptureAfterBatch(capture);
                    string winner=MatchResult(view.Winner,view.SeatCount==RidgeCapacity.PairedSeats);
                    string title=$"AI match · Ridge {view.Layout.Code} · {winner}";
                    writingReplay=Task.Run(()=>
                    {
                        try { local.Store(title,history); return true; }
                        catch(Exception) { return false; }
                    });
                    Retire(writingReplay);
                    WatchNote("Saving replay…");
                }
                catch(Exception) { WatchNote("Could not save this replay. Check your local match folder."); }
            }
        }

        private void ReplayFault(Exception error)
        {
            ExitWatch();
            libraryNote=MatchError(error);
        }

        private bool AdvanceWatch(long micros)
        {
            if(watch==null) return false;
            int applied=watch.Applied;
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
                if(changed) ReadWatch();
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
                audienceCapture.Dispose();
                audienceCapture=null;
            }
            if(watch.Finished && audienceCapture!=null) FinishAudience();
            if(writingReplay?.IsCompleted==true)
            {
                WatchNote(writingReplay.Result ? "Replay saved in Saves & replays." : "Could not save this replay. Check your local match folder.");
                writingReplay=null;
            }
            return true;
        }

        private void ReplaySeek(int tick,int applied=-1)
        {
            if(watch?.Playback!=true) return;
            try
            {
                watch.PlaybackPaused=true;
                watch.Seek(Mathf.Clamp(tick,watch.StartTick,watch.EndTick),applied);
                flight.Reset();
                // Never carry future sightings, cached motions, or cues from
                // the old position into a different point in the match.
                ridge!.Survey.Forget();
                ReadWatch();
                ridge.CutView(view!.EventSerial,true);
                sampledAt=achieved=lastFrame=0;
                painted=Sheet.None;
            }
            catch(Exception e) { ReplayFault(e); }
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

        private int TimelineTick(float x)
        {
            var player=watch!;
            float t=Mathf.Clamp01((x-WatchLeft-242)/428);
            return player.StartTick+Mathf.RoundToInt((player.EndTick-player.StartTick)*t);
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
                    if(Input.GetMouseButtonUp(0)) ReplaySeek(previewTick);
                }
                return true;
            }
            if(keys.Down(RidgeKey.Play)) PlayPause();
            else if(keys.Down(RidgeKey.Step)) StepReplay();
            else if(keys.Down(RidgeKey.Back)) ReplaySeek(watch.Tick-1);
            else return false;
            return true;
        }

        private void DrawTimeline(float x,float y)
        {
            var player=watch!;
            var entry=playingEntry!;
            int tick=seeking ? previewTick : player.Tick;
            ui.Surface(new Rect(x,y,1066,72));
            ui.Button(new Rect(x+10,y+11,110,50),player.Finished ? "Restart" : player.PlaybackPaused ? "Play" : "Pause",PlayPause,true);
            ui.Button(new Rect(x+128,y+11,95,50),"Step",StepReplay,enabled:!player.Finished);
            ui.Fit(new Rect(x+242,y+5,428,28),$"{ElapsedPlay(tick)} / {ElapsedPlay(player.EndTick)}     ·     Tick {tick:N0}",
                17,White,true);
            const float width=428;
            float filled=width*(tick-player.StartTick)/(float)Math.Max(1,player.EndTick-player.StartTick);
            ui.Fill(new Rect(x+242,y+46,width,4),Hair);
            ui.Fill(new Rect(x+242,y+46,filled,4),Mint);
            ui.Fill(new Rect(x+236+filled,y+37,12,22),White);
            ui.Block(new Rect(x+230,y+30,width+24,38),()=>
            {
                if(watch!=player) return;
                player.PlaybackPaused=true;
                previewTick=TimelineTick(ui.PressPoint.x);
                seeking=true;
            });
            int first=player.FirstAtTick,last=player.LastAtTick;
            ui.Button(new Rect(x+692,y+12,41,48),"‹",()=>ReplaySeek(player.Tick,player.Applied-1),enabled:player.Applied>first,size:22);
            ui.Fit(new Rect(x+736,y+11,110,22),"Inputs at tick",14,Quiet,align:TextAnchor.MiddleCenter);
            ui.Fit(new Rect(x+736,y+33,110,27),$"{player.Applied-first} / {last-first}",16,White,true,TextAnchor.MiddleCenter);
            ui.Button(new Rect(x+849,y+12,41,48),"›",()=>ReplaySeek(player.Tick,player.Applied+1),enabled:player.Applied<last,size:22);
            ui.Button(new Rect(x+902,y+11,154,50),"Practice · West",()=>
            {
                if(watch==player && player.CanPractice) EnterPosition(entry,player.Tick,player.Applied);
            },enabled:player.CanPractice);
            if (player.PlaybackPaused && !seeking && view != null)
            {
                IssueButtons(x+791, y-85, view);
                if (issueDraft != null) DrawIssue(issueDraft);
            }
        }
    }
}
