#nullable enable
using System;
using System.Threading.Tasks;
using UnityEngine;
using static Crossing.FieldHud;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        private readonly RidgeWatchActors actorOwner=new();
        private RidgeWatch? watch
        {
            get => actorOwner.Current;
            set
            {
                if(value!=actorOwner.Current) ui.Blur();
                try { actorOwner.Replace(value); }
                catch
                {
                    // The staged opening can already own a recorder when its
                    // assignment fails. No live owner can retire it later.
                    if(value!=null && actorOwner.Current==null)
                    {
                        audienceCapture?.Dispose();
                        audienceCapture=null;
                    }
                    throw;
                }
            }
        }
        private RidgeWatchLedger activeLedger;
        private RidgeWatchLedger? secondLedger;
        private int watchPov = RidgeWatch.All;
        private bool sliding;
        private long lastFrame;
        private double sampledAt, achieved;
        private int sampledTick;
        private string SeatName(int seat) => watch is { SeatCount:RidgeCapacity.PairedSeats, Playback:false } ?
            seat==0 ? "AI A" : "AI B" : $"P{seat+1}";

        private void BeginWatch()
        {
            if (watch!=null || session!=null || ridge==null) return;
            try
            {
                var rules=HostOptions();
                var survey=BoardOptions();
                // Draw exactly once from the survey's full set of legal pairs.
                // The match assigns the pads and publishes each viewer's reports.
                int draw=new System.Random(FreshDraw()).Next(survey.PairedDrawCount);
                watch=new RidgeWatch(side,rules,survey,draw);
                if(library!=null)
                {
                    try { audienceCapture=watch.StartRecording(library); }
                    catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException
                        or System.Security.SecurityException)
                    {
                        WatchNote("The replay could not be recorded. Live play continues.");
                    }
                }
                boardOpen=solo=false;
                lastFrame=0;
                watch.Advance((1000000L+Duel.Rate-1)/Duel.Rate);
                SwitchReport(RidgeWatch.All);
                // Start live observation at the first player’s yard, with both
                // reports still available. Home fits the complete map.
                WatchBase(0,opening:true);
            }
            catch(Exception e) { Leave(); Notice(e.Message); }
        }

        private void EndWatch()
        {
            if (watch==null) return;
            // The owner joins even a faulted producer before retiring its
            // columns. Disposing a recorder only unlinks the sealed journal.
            var source=watch;
            bool preserve=replayCaptureFailed || source.RecordingError!=null;
            var writing=writingReplay;
            try
            {
                try { if(!source.Playback) source.ReturnLive(); }
                finally { watch=null; }
            }
            catch(Exception e) { preserve=true; Notice(e.Message); }
            finally
            {
                audienceCapture?.Dispose();
                audienceCapture=null;
            }
            replayCaptureFailed=false;
            if (source.HasOwnedRecording) Retire(Task.Run(async () =>
            {
                bool keep=preserve;
                try
                {
                    if (writing!=null) keep|=!(await writing.ConfigureAwait(false)).Saved;
                }
                catch { keep=true; }
                source.RetireRecording(keep);
            }));
            RetireUnseen(writingReplay);
            writingReplay=null;
            seeking=continuousReview=false;
            PauseReview();
            watchNote="";
            activeLedger=default;
            secondLedger=null;
            sliding=false;
            achieved=sampledAt=0;
            ridge!.CutView(0);
        }

        private void ReadWatch(bool cut=false)
        {
            var next=watch!.Display(watchPov,out activeLedger,out secondLedger);
            ResetTotals();
            insetMarks.Transition(view,next,cut);
            view=next;
        }

        private void SwitchReport(int seat)
        {
            if (watch==null || !watch.CanObserve(seat)) return;
            bool opening=view==null;
            if (!opening && watchPov==seat) return;
            flight.Reset();
            watchPov=seat;
            ReadWatch(cut:true);
            // Retire even the audience → A transition, where both snapshots
            // have seat 0. Do not replay any old events on a newly opened view.
            ridge!.CutView(view!.EventSerial,!opening);
            selected.Clear();
            painted=Sheet.None;
            sliding=false;
        }

        private void SetWatchSpeed(int tenths)
        {
            if (watch==null) return;
            int prior=watch.SpeedTenths;
            watch.SpeedTenths=tenths;
            if (watch.SpeedTenths!=prior) sampledAt=achieved=0;
        }

        // Changing perspective deliberately leaves the camera in place.
        // Resolve a jump against the currently authorized reports only, even
        // if an old header click arrives after a change of perspective.
        private void WatchBase(int seat,bool opening=false)
        {
            if (watch==null || ridge==null || view==null) return;
            if (!view.IsParticipantSeat(seat) || watchPov!=RidgeWatch.All && seat!=watchPov) return;
            var candidate=seat==view.Seat ? activeLedger : secondLedger;
            if (!(candidate is RidgeWatchLedger report) || report.Seat!=seat || report.HomePad<0) return;
            int x=report.HomeX,y=report.HomeY;
            if(!report.HasHome)
            {
                if(!RidgeIndustry.TryAssay(view,RidgeLayout.HomeNode(report.HomePad),out var ore)) return;
                x=ore.X; y=ore.Y;
            }
            if(opening) ridge.OpenAt(x,y);
            else if(report.HasHome) ridge.CameraPath.SurveyHome(seat,x,y);
            else ridge.CameraPath.SurveyFocus(x,y);
        }

        private const float RailWidth=414;
        private float WatchLeft => (ui.W-1252)*.5f;
        private float RailLeft => WatchLeft+572;
        private void DragWatch(float x)
        {
            float fraction=Mathf.Clamp01((x-RailLeft)/RailWidth);
            SetWatchSpeed(RidgeWatch.Minimum+Mathf.RoundToInt(fraction*(RidgeWatch.Maximum-RidgeWatch.Minimum)));
        }

        private void WatchUpdate() => WatchUpdate(Input.GetMouseButtonDown(0) ? Pointer : null);

        private void WatchUpdate(Vector2? press)
        {
            if(watch==null) return;

            // A live issue must hold the cursor the user saw. Process the
            // painted button (including keyboard activation) before charging
            // the next interval. Other live actions still advance normally.
            bool Click() => press.HasValue && painted==Sheet.Watch && ui.Hit(press.Value,true);
            bool handled=!watch.Playback && (KeyboardInput() || Click());
            if(watch==null) return;
            double time=Time.realtimeSinceStartupAsDouble;
            long stamp=(long)(time*1000000);
            // Bound catch-up after suspension. Neither the game tick nor
            // Unity's timeScale changes when the observer moves the slider.
            long micros=lastFrame==0 ? 0 : Math.Min(RidgeWatch.MaxGap,Math.Max(0,stamp-lastFrame));
            lastFrame=stamp;
            if(sampledAt==0) { sampledAt=time; sampledTick=watch.Tick; }
            if(!AdvanceWatch(micros)) return;
            if(time-sampledAt>=1)
            {
                achieved=(watch.Tick-sampledTick)/((time-sampledAt)*Duel.Rate);
                sampledAt=time;
                sampledTick=watch.Tick;
            }
            if(handled || watch.Playback && KeyboardInput()) return;
            if(keys.Down(RidgeKey.Cancel)) { ExitWatch(); return; }
            var pointer=Pointer;
            if (ReplayInput(pointer)) return;
            if (sliding)
            {
                if (Input.GetMouseButton(0) || Input.GetMouseButtonUp(0)) DragWatch(pointer.x/Scale);
                sliding=Input.GetMouseButton(0);
            }
            if (watch.Playback && Click()) return;
            if (keys.Down(RidgeKey.FullMap)) SwitchReport(RidgeWatch.All);
            if (keys.Down(RidgeKey.WestView)) SwitchReport(0);
            if (keys.Down(RidgeKey.EastView)) SwitchReport(1);
            if (keys.Down(RidgeKey.WestBase)) WatchBase(0);
            if (keys.Down(RidgeKey.EastBase)) WatchBase(1);
            ridge!.Navigate(sliding || ui.Hit(pointer,false),keys);
        }

        private void WatchReport(RidgeWatchLedger report,float x,Color accent)
        {
            int seen=report.Seen;
            // In a seat's view there is no second ledger. Reserve enough room
            // for its visible contact count even at the minimum font size.
            string caption=SeatName(report.Seat);
            if(secondLedger==null && watchPov!=RidgeWatch.All) caption+=" · "+seen+(seen==1 ? " contact" : " contacts");
            // Keep the home button still as the contact count changes.
            float extra=secondLedger==null ? 108 : 0;
            var area=new Rect(x,HeaderY,474+extra,HeaderHeight);
            ui.Surface(area);
            FactionMark(new Vector2(x+22,area.center.y),report.Own);
            ui.Fit(new Rect(x+43,area.y+3,112,24),NameOf(report.Own),17,White,true);
            ui.Fit(new Rect(x+43,area.y+27,112+extra,21),caption,14,accent,true);
            void Stat(int offset,int width,string label,string value)
            {
                var cell=new Rect(x+extra+offset,area.y,width,area.height);
                Divider(cell);
                ui.Fit(new Rect(cell.x+2,area.y+3,width-4,18),label,14,Quiet,false,TextAnchor.MiddleCenter);
                ui.Fit(new Rect(cell.x+2,area.y+20,width-4,29),value,20,White,true,TextAnchor.MiddleCenter);
            }
            Stat(158,59,"Alloy",StockAmount(report.Stock,report.AlloyFraction));
            Stat(217,51,"Rare",StockAmount(report.Rare,report.RareFraction));
            Stat(268,72,"Workers",report.Workers.ToString());
            Stat(340,82,"Deployed",report.Deployed.ToString());
            int owner=report.Seat;
            var home=new Rect(area.xMax-52,area.y,52,area.height);
            Divider(home);
            Color baseInk=ui.Cell(home,()=>WatchBase(owner),
                binding:new HudTarget(owner,report.HomePad,report.HasHome ? 1 : 0));
            string subject=!report.HasHome ? "Alloy" : "Base";
            ui.Fit(new Rect(home.x,area.y+4,home.width,22),subject,15,baseInk,true,TextAnchor.MiddleCenter);
            ui.Fit(new Rect(home.x,area.y+26,home.width,22),owner switch { 0=>Shortcut(RidgeKey.WestBase), 1=>Shortcut(RidgeKey.EastBase), _=>"" },14,accent,true,TextAnchor.MiddleCenter);
        }

        private void DrawWatch(DuelView v)
        {
            if(watch==null) return;
            RidgeMarkers(v,false,default);
            string? survey=DrawInset(v);

            // A seat gets only its own filtered ledger. The comparison and its
            // second ledger disappear atomically when leaving the audience view.
            var identity=new Rect(FieldMargin,HeaderY,194,HeaderHeight);
            ui.Surface(identity);
            string result=v.Winner<0 ? (watch.Playback ? "Replay " : watch.Reviewing ? "Review " : "Live ")+ElapsedPlay(v.Tick) : v.Outcome.Finish==RidgeFinish.Draw ? "Draw" : SeatName(v.Outcome.Seat)+" wins";
            ui.Fit(new Rect(21,16,121,25),result,17,Mint,true);
            ui.Fit(new Rect(21,40,121,21),v.Winner>=0 ? ElapsedPlay(v.Tick) :
                watchPov<0 ? "Full vision" : SeatName(watchPov)+" sight only",14,White);
            var leave=new Rect(144,HeaderY,66,HeaderHeight);
            Divider(leave);
            var ink=ui.Cell(leave,ExitWatch);
            ui.Text(new Rect(leave.x,16,leave.width,25),watch.Playback ? "Back" : "Leave",16,ink,true,TextAnchor.MiddleCenter);
            ui.Text(new Rect(leave.x,40,leave.width,21),"Esc",14,Quiet,false,TextAnchor.MiddleCenter,true);
            WatchReport(activeLedger,220,Mint);
            if (secondLedger is RidgeWatchLedger second) WatchReport(second,704,Copper);

            float left=WatchLeft,y=ui.H-52;
            var pov=new Rect(left,y-46,384,82);
            var playback=new Rect(left+396,y-46,670,82);
            ui.Surface(pov);
            ui.Surface(playback);
            ui.Fit(new Rect(left+12,pov.y+2,360,24),$"{PanKeys} pan · Shift faster · {Shortcut(RidgeKey.Rise)}{Shortcut(RidgeKey.Lower)} tilt · {Shortcut(RidgeKey.Lead)} follow",
                15,Quiet,align:TextAnchor.MiddleCenter);
            void Lens(int seat,int dx,int width,string key,string name)
            {
                var cell=new Rect(left+dx,y-18,width,45);
                if(dx>8) Divider(cell);
                CommandKey(cell,name,key,()=>SwitchReport(seat),enabled:watch.CanObserve(seat),active:watchPov==seat,
                    binding:new HudTarget(seat));
            }
            if(watch.SeatCount==RidgeCapacity.PairedSeats)
            {
                Lens(RidgeWatch.All,8,148,Shortcut(RidgeKey.FullMap),"Full map");
                Lens(0,156,110,Shortcut(RidgeKey.WestView),SeatName(0));
                Lens(1,266,110,Shortcut(RidgeKey.EastView),SeatName(1));
            }
            else
            {
                Lens(RidgeWatch.All,8,80,Shortcut(RidgeKey.FullMap),"All");
                float width=(pov.width-96)/watch.SeatCount;
                for(int i=0;i<watch.SeatCount;++i)
                {
                    int seat=i;
                    ui.Button(new Rect(left+88+i*width,y-18,width-1,45),SeatName(seat),()=>SwitchReport(seat),
                        enabled:watch.CanObserve(seat),active:watchPov==seat,size:14,binding:new HudTarget(seat));
                }
            }

            int speed=watch.SpeedTenths;
            ui.Text(new Rect(playback.x+12,playback.y+2,96,24),"Requested",15,Quiet);
            ui.Fit(new Rect(playback.x+107,playback.y+2,388,24),$"{OrbitKeys} orbit   ·   Wheel zoom   ·   {Shortcut(RidgeKey.Overview)} overview",
                15,Quiet,align:TextAnchor.MiddleCenter);
            ui.Fit(new Rect(playback.xMax-163,playback.y+2,150,24),watch.Finished ? "Finished" : watch.PlaybackPaused ? "Paused" :
                achieved==0 ? "Measuring…" : $"Actual {achieved:0.0}×",15,White,align:TextAnchor.MiddleRight);
            ui.Text(new Rect(playback.x+12,y-18,89,43),
                (speed/(float)RidgeWatch.Scale).ToString("0.0")+"×",25,Mint,true);
            void StepSpeed(int dx,int step,string glyph,bool enabled)
            {
                var cell=new Rect(left+dx,y-19,43,43);
                ui.Fill(cell,Blue);
                var tint=ui.Cell(cell,()=>SetWatchSpeed(speed+step),enabled,binding:new HudTarget(speed,step));
                ui.Text(cell,glyph,23,tint,true,TextAnchor.MiddleCenter);
            }
            StepSpeed(504,-1,"−",speed>RidgeWatch.Minimum);
            float fill=RailWidth*(speed-RidgeWatch.Minimum)/(RidgeWatch.Maximum-RidgeWatch.Minimum);
            ui.Fill(new Rect(RailLeft,y-2,RailWidth,4),Hair);
            if(fill>0) ui.Fill(new Rect(RailLeft,y-2,fill,4),Mint);
            for(int t=RidgeWatch.Minimum;t<=RidgeWatch.Maximum;t+=RidgeWatch.Scale)
                ui.Fill(new Rect(RailLeft+RailWidth*(t-RidgeWatch.Minimum)/(RidgeWatch.Maximum-RidgeWatch.Minimum)-1,
                    y-6,2,12),t<=speed ? Mint : Quiet);
            ui.Fill(new Rect(RailLeft+fill-6,y-13,12,26),White);
            ui.Block(new Rect(RailLeft-17,y-23,RailWidth+34,46),()=>{sliding=true; DragWatch(ui.PressPoint.x);});
            StepSpeed(1011,1,"+",speed<RidgeWatch.Maximum);
            bool review=watch.Reviewing || watch.ReviewPending;
            if(watch.Playback) DrawTimeline(left,ui.H-176);
            else if(review) DrawReview(left,ui.H-176);
            if(writingReplay?.IsCompleted==true)
            {
                var saved=writingReplay.Result;
                replayCaptureFailed|=!saved.Saved;
                WatchNote(saved.Note);
                writingReplay=null;
            }
            if(watchNote.Length!=0 && Time.unscaledTime<watchNoteUntil) survey=watchNote;
            if(survey!=null)
            {
                var tip=new Rect(left,ui.H-(watch.Playback || review ? 214 : 135),1066,32);
                ui.Surface(tip);
                ui.Fit(tip,survey,16,White,align:TextAnchor.MiddleCenter);
            }
            if(!watch.Playback && !review) DrawLiveIssue(v);
        }

        private void DrawLiveIssue(DuelView v)
        {
            // Below the left header, clear of the inset and both speed rails.
            if (library!=null && !watch!.Finished) IssueButtons(FieldMargin,HeaderY+HeaderHeight+8,v);
            if (issueDraft!=null) DrawIssue(issueDraft);
            else if(watch!.CanReview)
                ui.Button(new Rect(FieldMargin,HeaderY+HeaderHeight+58,134,41),"Review match",()=>InspectLive(false),size:14);
        }
    }
}
