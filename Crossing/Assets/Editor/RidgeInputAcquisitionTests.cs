#nullable enable
using System;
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

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void Run()
        {
            var input=new RidgeInputAcquisition();
            var edge=new RidgeInputAcquisition.Edge(1,4,default,0,1,Button.None,Button.Right,Chord.None);
            Require(edge.DelayMs(6.5)==2500 && edge.DelayMs(3)==-1 && edge.DelayMs(double.NaN)==-1 &&
                edge.DelayMs(double.PositiveInfinity)==-1,"queue time independent of dispatch lifetime");
            void Send(int ms,int x,Button buttons,Chord keys=Chord.None,int device=1) =>
                input.Capture(device,ms*.001,new Vector2(x,x+1),1,2,buttons,keys);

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
