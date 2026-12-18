#nullable enable
using System;
using UnityEngine;
using static Crossing.FieldHud;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        private RidgeWatch? watch;
        private DuelView? secondReport;
        private int watchPov = RidgeWatch.All;
        private bool sliding;
        private long lastFrame;
        private double sampledAt, achieved;
        private int sampledTick;
        private static string SeatName(int bank) => bank==0 ? "AI A" : "AI B";

        private void BeginWatch()
        {
            if (watch!=null || session!=null || ridge==null) return;
            try
            {
                var rules=HostOptions();
                var survey=BoardOptions();
                var occupancy=new System.Random(Guid.NewGuid().GetHashCode());
                int Draw(int bank) => survey.StartBasin(bank,occupancy.Next(survey.Slots(bank)),occupancy.Next(RidgeMap.StartsPerBank*2));
                watch=new RidgeWatch(side,rules,survey,Draw(0)+RidgeMap.StartsPerBank*Draw(1));
                boardOpen=solo=false;
                lastFrame=0;
                watch.Advance((1000000L+Duel.Rate-1)/Duel.Rate);
                SwitchReport(RidgeWatch.All);
            }
            catch(Exception e) { Leave(); Notice(e.Message); }
        }

        private void EndWatch()
        {
            if (watch==null) return;
            watch=null;
            secondReport=null;
            sliding=false;
            achieved=sampledAt=0;
            ridge!.CutView(0);
        }

        private void ReadWatch()
        {
            var a=watch!.Observe(0);
            var b=watch.Observe(1);
            view=watchPov==0 ? a : watchPov==1 ? b : watch.Observe(RidgeWatch.All);
            secondReport=watchPov==RidgeWatch.All ? b : null;
            ridge!.SurveySeat(a);
            ridge.SurveySeat(b);
        }

        private void SwitchReport(int bank)
        {
            if (watch==null) return;
            bool opening=view==null;
            watchPov=bank;
            ReadWatch();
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

        private const float RailWidth=414;
        private float WatchLeft => (ui.W-1252)*.5f;
        private float RailLeft => WatchLeft+572;
        private void DragWatch(float x)
        {
            float fraction=Mathf.Clamp01((x-RailLeft)/RailWidth);
            SetWatchSpeed(RidgeWatch.Minimum+Mathf.RoundToInt(fraction*(RidgeWatch.Maximum-RidgeWatch.Minimum)));
        }

        private void WatchUpdate()
        {
            if(watch==null) return;
            if(Input.GetKeyDown(KeyCode.Escape)) { Leave(); return; }
            double time=Time.realtimeSinceStartupAsDouble;
            long stamp=(long)(time*1000000);
            // Bound catch-up after suspension. Neither the game tick nor
            // Unity's timeScale changes when the observer moves the slider.
            long micros=lastFrame==0 ? 0 : Math.Min(250000,Math.Max(0,stamp-lastFrame));
            lastFrame=stamp;
            if(sampledAt==0) { sampledAt=time; sampledTick=watch.Tick; }
            if (watch.Advance(micros)>0) ReadWatch();
            if(time-sampledAt>=1)
            {
                achieved=(watch.Tick-sampledTick)/((time-sampledAt)*Duel.Rate);
                sampledAt=time;
                sampledTick=watch.Tick;
            }
            var pointer=Pointer;
            if (sliding)
            {
                if (Input.GetMouseButton(0) || Input.GetMouseButtonUp(0)) DragWatch(pointer.x/Scale);
                sliding=Input.GetMouseButton(0);
            }
            if (painted==Sheet.Watch && Input.GetMouseButtonDown(0) && ui.Hit(pointer,true)) return;
            if (Input.GetKeyDown(KeyCode.Alpha1)) SwitchReport(RidgeWatch.All);
            if (Input.GetKeyDown(KeyCode.Alpha2)) SwitchReport(0);
            if (Input.GetKeyDown(KeyCode.Alpha3)) SwitchReport(1);
            ridge!.Navigate(sliding || ui.Hit(pointer,false));
        }

        private void DrawWatch(DuelView v)
        {
            if(watch==null) return;
            RidgeMarkers(v,false,default);
            DrawInset(v);
            void Report(DuelView r,float x)
            {
                int army=0,workers=0,seen=0;
                foreach (var u in r.Units)
                    if(u.Seat!=r.Seat) seen++;
                    else if(u.Kind==Hull.Worker) workers++;
                    else if(RidgeStats.Mobile(u.Kind)) army++;
                Color accent=r.Seat==v.Seat ? Mint : Copper;
                ui.Card(new Rect(x,16,405,82));
                ui.Fill(new Rect(x,16,4,82),accent);
                ui.Text(new Rect(x+17,21,235,32),SeatName(r.Seat)+"    /    "+NameOf(r.Own),19,accent,true);
                ui.Text(new Rect(x+246,21,141,32),secondReport==null ? seen+" contacts" : r.Seat==0 ? "West bank" : "East bank",16,Quiet,false,TextAnchor.MiddleRight);
                ui.Text(new Rect(x+17,55,384,28),$"{r.Stock} alloy    {r.Rare} rare    ·    {workers} workers    {army} deployed",16,White);
            }
            Report(v,16);
            if (secondReport!=null) Report(secondReport,435);
            float left=WatchLeft, bottom=ui.H-113;
            ui.Card(new Rect(left,bottom,1252,97));
            string result=v.Winner<0 ? "LIVE    /    AI vs AI" : v.Winner==2 ? "DRAW" : SeatName(v.Winner)+"   WINS";
            ui.Label(left+18,bottom+7,result,Mint,254);
            ui.Text(new Rect(left+268,bottom+5,834,28),
                (watchPov<0 ? "Observer sees both banks" : SeatName(watchPov)+" sight only")+
                "   ·   Both AIs scout   ·   WASD · Shift faster    ↑↓ tilt    Tab follow    Home overview",15,Quiet);
            void Lens(int pov,int dx,int w,string name) =>
                ui.Button(new Rect(left+dx,bottom+40,w,41),name,()=>SwitchReport(pov),active:watchPov==pov);
            Lens(-1,18,138,"1    Full map");
            Lens(0,164,102,"2    AI A");
            Lens(1,274,102,"3    AI B");
            int speed=watch.SpeedTenths;
            ui.Text(new Rect(left+404,bottom+37,102,44),(speed/(float)RidgeWatch.Scale).ToString("0.0")+"×",26,Mint,true);
            ui.Button(new Rect(left+504,bottom+40,43,41),"−",()=>SetWatchSpeed(speed-1),enabled:speed>RidgeWatch.Minimum,size:23);
            float y=bottom+61;
            float fill=RailWidth*(speed-RidgeWatch.Minimum)/(RidgeWatch.Maximum-RidgeWatch.Minimum);
            ui.Fill(new Rect(RailLeft,y-3,RailWidth,6),Hair);
            ui.Fill(new Rect(RailLeft,y-3,fill,6),Mint);
            for(int t=RidgeWatch.Minimum;t<=RidgeWatch.Maximum;t+=RidgeWatch.Scale)
                ui.Fill(new Rect(RailLeft+RailWidth*(t-RidgeWatch.Minimum)/(RidgeWatch.Maximum-RidgeWatch.Minimum)-1,y-7,2,14),t<=speed ? Mint : Quiet);
            ui.Fill(new Rect(RailLeft+fill-7,y-15,14,30),White);
            ui.Block(new Rect(RailLeft-17,y-23,RailWidth+34,46),()=>{sliding=true; DragWatch(ui.PressPoint.x);});
            ui.Button(new Rect(left+1011,bottom+40,43,41),"+",()=>SetWatchSpeed(speed+1),enabled:speed<RidgeWatch.Maximum,size:23);
            ui.Button(new Rect(left+1084,bottom+40,151,41),"Esc    Leave",Leave);
            ui.Text(new Rect(left+1056,bottom+5,179,28),v.Winner>=0 ? "Finished" : achieved==0 ? "Adjust speed" : $"Actual {achieved:0.0}×",15,Quiet,false,TextAnchor.MiddleRight);
        }
    }
}
