#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using Button=Crossing.RidgeInputAcquisition.Button;
using Chord=Crossing.RidgeInputAcquisition.Chord;

namespace Crossing.Editor
{
    public static class RidgeInputAcquisitionTests
    {
        private static void Require(bool ok,string what)
        {
            if (!ok) throw new InvalidOperationException("Ridge input failed at "+what);
        }

        private sealed class Orders : FieldHud.IOrders
        {
            internal int Count;
            internal Directive Last;
            public void Issue(Directive order) { Count++; Last=order; }
        }

        // Repaint the same slot between event creation and delivery. This
        // exercises real HUD hit ordering with no GUI or render dependency.
        private static void RepaintedOrders()
        {
            var hud=new FieldHud();
            var saved=new List<FieldHud.HitKey>();
            var orders=new Orders();
            var slot=new Rect(30,336,258,28);
            const int width=720,height=405,host=17,a=3,b=4;
            var mouse=slot.center*FieldHud.LayoutScale(width,height);
            void Begin() => hud.BeginLayout(width,height,mouse);
            void Remember()
            {
                saved.Clear();
                hud.SaveHits(saved);
            }
            void Show(Directive order)
            {
                Begin();
                hud.OrderHit(slot,orders,order);
            }
            bool Deliver() => hud.SameHit(saved,mouse) && hud.Hit(mouse,true);

            Action Release(int id) => ()=>orders.Issue(new Directive(Maneuver.Evacuate,host,id));
            var first=Release(a);
            var next=Release(b);
            Require(first.Method==next.Method && !ReferenceEquals(first.Target,next.Target),"closure control");
            Begin();
            hud.Block(slot,first);
            Remember();
            Require(hud.Traverse(1),"unproved callback focus");
            Begin();
            hud.Block(slot,next);
            Require(!Deliver() && !hud.Activate() && orders.Count==0,"unproved callback rebound");

            var release=new Directive(Maneuver.Evacuate,host,a);
            Show(release);
            Remember();
            Require(hud.Traverse(1),"resident focus");
            Show(new Directive(Maneuver.Evacuate,host,b));
            Require(!Deliver() && !hud.Activate(),"resident replaced in focused or delayed slot");
            Show(new Directive(Maneuver.Evacuate,host+1,a));
            Require(!Deliver(),"resident moved to another host");
            Show(release);
            Require(Deliver() && orders.Count==1 && orders.Last.Action==Maneuver.Evacuate &&
                orders.Last.Unit==host && orders.Last.X==a,"stable resident release");
            hud.Block(slot);
            Require(!Deliver(),"covered resident control");
            var board=new Directive(Maneuver.Shelter,a,host);
            Show(board);
            Remember();
            Show(new Directive(Maneuver.Shelter,b,host));
            Require(!Deliver(),"different boarding crew");
            Show(new Directive(Maneuver.Shelter,a,host+1));
            Require(!Deliver(),"different boarding site");
            Show(board);
            Require(Deliver() && orders.Count==2,"stable boarding order");
            var hold=new Directive(Maneuver.HoldPost,host,1);
            Show(hold);
            Remember();
            Show(new Directive(Maneuver.HoldPost,host,0));
            Require(!Deliver(),"inverted hold order");
            Show(new Directive(Maneuver.HoldPost,host+1,1));
            Require(!Deliver(),"different hold site");
            Show(hold);
            Require(Deliver() && orders.Count==3,"stable hold order");
        }

        private static void RepaintedChoices()
        {
            var hud=new FieldHud { LayoutOnly=true };
            var saved=new List<FieldHud.HitKey>();
            var slot=new Rect(29,212,542,48);
            var mouse=slot.center*FieldHud.LayoutScale(720,405);
            const int lab=7,project=2,other=8;
            int issued=0;
            void Paint(FieldHud.HudTarget binding,int actor)
            {
                hud.BeginLayout(720,405,mouse);
                hud.Block(slot,()=>issued=actor,binding);
            }
            void Check(FieldHud.HudTarget shown,FieldHud.HudTarget current,bool valid)
            {
                issued=0;
                Paint(shown,lab);
                saved.Clear();
                hud.SaveHits(saved);
                Require(hud.Traverse(1),"choice focus");
                Paint(current,valid ? lab : other);
                hud.DrawFocus();
                Require(hud.Browsing==valid,"repaint retained wrong choice");
                Require(hud.SameHit(saved,mouse)==valid && hud.Activate()==valid &&
                    issued==(valid ? lab : 0),"keyboard and delayed target identity");
            }
            var research=new FieldHud.HudTarget(lab,project,revision:4,sighting:9);
            Check(research,new FieldHud.HudTarget(lab,project,revision:4,sighting:9),true);
            Check(research,new FieldHud.HudTarget(other,project,revision:4,sighting:9),false);
            Check(research,new FieldHud.HudTarget(lab,project+1,revision:4,sighting:9),false);
            Check(research,new FieldHud.HudTarget(lab,project,revision:4,sighting:10),false);
            var production=new FieldHud.HudTarget(lab,(int)Hull.Worker,other,(int)Maneuver.Train,4);
            Check(production,production,true);
            Check(production,new FieldHud.HudTarget(lab,(int)Hull.Worker,other+1,(int)Maneuver.Train,4),false);
            Check(production,new FieldHud.HudTarget(lab,(int)Hull.Worker,other,(int)Maneuver.Build,4),false);
            var inset=new FieldHud.HudTarget(0,0,123,1,4);
            Check(inset,inset,true);
            Check(inset,new FieldHud.HudTarget(0,0,124,1,4),false);
            Check(inset,new FieldHud.HudTarget(0,0,123,1,5),false);
            var row=new FieldHud.HudTarget(0,recording:"match-a");
            Check(row,new FieldHud.HudTarget(0,recording:"match-a"),true);
            Check(row,new FieldHud.HudTarget(0,recording:"match-b"),false);
            var seat=new FieldHud.HudTarget(1);
            Check(seat,seat,true);
            Check(seat,new FieldHud.HudTarget(0),false);
            var faster=new FieldHud.HudTarget(RidgeWatch.Scale,1);
            Check(faster,faster,true);
            Check(faster,new FieldHud.HudTarget(RidgeWatch.Scale,-1),false);
            Check(faster,new FieldHud.HudTarget(RidgeWatch.Scale+1,1),false);
        }

        // F4/Tab runs during Update. The next repaint reconstructs the
        // guarded Admin / Device callbacks before Enter can run.
        private static void RepaintedSettings()
        {
            var hud=new FieldHud { LayoutOnly=true };
            var saved=new List<FieldHud.HitKey>();
            var slot=new Rect(24,72,200,40);
            var mouse=slot.center*FieldHud.LayoutScale(720,405);
            int epoch=1,owner=1,issued=0;
            Action Select(int id) => ()=>issued=id;
            Action Reset(int id) => ()=>issued=-id;
            void Paint(Action action,int control=2,int value=3,bool enabled=true)
            {
                int painted=epoch,source=owner;
                hud.BeginLayout(720,405,mouse);
                hud.Button(slot,"Setting",()=>
                {
                    if(painted==epoch && source==owner) action();
                },enabled:enabled,binding:new FieldHud.HudTarget(1,control,value,painted,guarded:action));
                hud.DrawFocus();
            }
            void Focus()
            {
                issued=0;
                Paint(Select(2));
                saved.Clear();
                hud.SaveHits(saved);
                Require(hud.Traverse(1),"settings focus");
            }
            void Rejected()
            {
                Require(!hud.Browsing && !hud.SameHit(saved,mouse) && !hud.Activate() && issued==0,
                    "replaced or unavailable setting activated");
            }
            Focus();
            Paint(Select(2));
            Paint(Select(2));
            Require(hud.Browsing && hud.SameHit(saved,mouse) && hud.Activate() && issued==2,"settings Enter after repaint");
            issued=0;
            Require(hud.Hit(mouse,true) && issued==2,"settings pointer");
            Focus(); Paint(Select(3),control:3); Rejected();
            Focus(); Paint(Select(2),value:4); Rejected();
            Focus(); Paint(Reset(2)); Rejected();
            Focus(); Paint(Select(2),enabled:false); Rejected();
            Focus(); epoch++; Paint(Select(2)); Rejected();
            Focus(); Paint(Select(2)); owner++;
            Require(hud.Activate() && issued==0,"owner changed before Enter");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void Run()
        {
            RepaintedOrders();
            RepaintedChoices();
            RepaintedSettings();
            var input=new RidgeInputAcquisition();
            var edge=new RidgeInputAcquisition.Edge(1,4,default,0,1,Button.None,Button.Right,Chord.None,0);
            Require(edge.DelayMs(6.5)==2500 && edge.DelayMs(3)==-1 && edge.DelayMs(double.NaN)==-1 &&
                edge.DelayMs(double.PositiveInfinity)==-1,"queue time independent of dispatch lifetime");
            void Send(int ms,int x,Button buttons,Chord keys=Chord.None,int device=1) =>
                input.Capture(device,ms*.001,new Vector2(x,x+1),1,2,buttons,keys);

            input.Submitted=new RidgeInputAcquisition.Submission(1,.001);
            Send(1,100,Button.Right);
            input.Submitted=new RidgeInputAcquisition.Submission(2,.002);
            Send(2,100,Button.None);
            Require(input.TryTake(out var press) && press.Submission==1 &&
                input.TryTake(out var release) && release.Submission==2,"capture frame retained through delayed drain");
            input.EndFrame();

            // Native delivery can be delayed beyond a later camera render.
            // A rejected edge still releases its physical button normally.
            Send(1,100,Button.Right);
            Send(3,100,Button.None);
            Require(input.TryTake(out press) && press.Submission==0 &&
                input.TryTake(out release) && release.Submission==2,"pre-submission event bound to a newer render");
            var third=new RidgeInputAcquisition.Submission(3,.004,input.Submitted);
            input.Submitted=third;
            Send(2,100,Button.Left);
            Send(3,100,Button.None);
            Require(input.TryTake(out press) && press.Submission==2 &&
                input.TryTake(out release) && release.Submission==2 &&
                third.For(.001)==0 && third.For(.004)==3,"between-poll click or half-open boundary");
            var fourth=new RidgeInputAcquisition.Submission(4,.005,third);
            Require(fourth.For(.003)==0 && fourth.For(.004)==3 &&
                new RidgeInputAcquisition.Submission(5,.005,third).For(.004)==0,"expired or skipped submission");
            foreach(double missing in new[]{-1d,0d,double.NaN,double.PositiveInfinity})
                Require(input.Submitted.For(missing)==0 &&
                    new RidgeInputAcquisition.Submission(1,missing).For(1)==0,"unknown input or render clock");
            input.EndFrame();

            Send(1,100,Button.Left);
            Send(5,151,Button.Left);
            Send(7,175,Button.Left);
            Send(10,208,Button.None);
            Send(10,227,Button.Right,Chord.Shift);
            Send(11,228,Button.None);
            Send(12,230,Button.Right,Chord.Alt|Chord.Attack);
            Send(13,235,Button.None);
            Send(46,880,Button.None);
            Require(input.Pressed && input.Count==6,"held samples never repeat a press");
            void Expect(int ms,int x,Button down,Button up,Chord keys=Chord.None)
            {
                Require(input.TryTake(out var e) && e.Time==ms*.001 && e.Device==1 && e.Display==1 && e.Clicks==2 &&
                    e.Pixel.Equals(new Vector2(x,x+1)) && e.Down==down && e.Up==up && e.Keys==keys,
                    "edge "+x);
            }
            Expect(1,100,Button.Left,Button.None);
            Expect(10,208,Button.None,Button.Left);
            Expect(10,227,Button.Right,Button.None,Chord.Shift);
            Expect(11,228,Button.None,Button.Right);
            Expect(12,230,Button.Right,Button.None,Chord.Alt|Chord.Attack);
            Expect(13,235,Button.None,Button.Right);
            Require(!input.TryTake(out _),"single delivery");
            input.EndFrame();

            Send(1,100,Button.Left);
            input.EndFrame();
            Send(2,101,Button.None,device:2);
            Require(input.LeftHeld && input.Count==0,"another mouse cannot finish the drag");
            input.Focus(false);
            Send(3,102,Button.Right);
            input.Focus(true);
            Send(4,103,Button.Left);
            Send(5,104,Button.None);
            Require(input.Interrupted && !input.LeftHeld && !input.Pressed && !input.TryTake(out _),"focus cancellation");
            input.EndFrame();
            Send(6,105,Button.Left);
            Require(input.LeftHeld && input.Pressed,"rearmed after release");
            input.ResetDevice(1);
            Require(input.Interrupted && input.Count==0 && !input.LeftHeld,"device reset without up");
            Send(7,106,Button.Right,device:2);
            Require(input.Pressed,"new device after removal");
            Send(8,107,Button.None,device:2);
            input.EndFrame();

            // Every event is an edge. Preserve the exact last slot, then reject
            // the first excess edge and its tail instead of replaying a prefix.
            const int burst=RidgeInputAcquisition.MaxPending;
            for(int i=0;i<burst;i++) Send(i,i,(i&1)==0 ? Button.Right : Button.None);
            Require(input.Count==burst && !input.Overflow,"stalled burst");
            for(int i=0;i<burst;i++)
                Expect(i,i,(i&1)==0 ? Button.Right : Button.None,(i&1)!=0 ? Button.Right : Button.None);
            input.EndFrame();
            for(int i=0;i<=burst;i++) Send(i,i,(i&1)==0 ? Button.Right : Button.None);
            Send(burst+1,0,Button.None);
            Require(input.Interrupted && input.Overflow && !input.Pressed && !input.TryTake(out _),"overflow");
            input.EndFrame();
            Send(0,100,Button.None);
            Send(1,101,Button.Right);
            Expect(1,101,Button.Right,Button.None);
            Require(!input.Overflow,"overflow recovery");
            input=new RidgeInputAcquisition(1);
            Send(1,100,Button.Left);
            Send(2,101,Button.None);
            Require(input.Overflow && input.Count==0,"undersized consumer");
            bool rejected=false;
            try { _=new RidgeInputAcquisition(0); }
            catch(ArgumentOutOfRangeException) { rejected=true; }
            Require(rejected,"invalid capacity");
        }
    }
}
