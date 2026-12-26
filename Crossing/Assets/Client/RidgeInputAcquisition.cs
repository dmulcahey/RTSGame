#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Crossing
{
    // One source Update owns this FIFO. No polling during repaint, interpolation or presentation.
    // Mouse state is sampled before device state changes. Keep event pixels in display space.
    internal sealed class RidgeInputAcquisition
    {
        [Flags] internal enum Button : byte { None=0, Left=1, Right=2 }
        [Flags] internal enum Chord : byte { None=0, Shift=1, Alt=2, Attack=4 }
        // InputEvent.time is generation time in realtimeSinceStartup seconds.
        // A source can deliver an older event after the next render. Retain
        // its button transition but never bind it to a newer camera.
        internal readonly struct Submission
        {
            internal readonly ulong Sequence;
            private readonly ulong previous;
            private readonly double at,prior;
            internal Submission(ulong sequence,double seconds,Submission retired=default)
            {
                Sequence=seconds>0 && seconds<double.PositiveInfinity ? sequence : 0;
                at=seconds;
                previous=Sequence!=0 && retired.Sequence+1==Sequence && retired.at<seconds ? retired.Sequence : 0;
                prior=retired.at;
            }
            // Native events generated after Update may arrive only after the
            // next submission. Each generation owns [its start, next start).
            internal ulong For(double eventTime) => eventTime>=at && eventTime<double.PositiveInfinity ?
                Sequence : eventTime>=prior && eventTime<at ? previous : 0;
        }

        internal readonly struct Edge
        {
            internal readonly int Device, Display, Clicks;
            internal readonly ulong Submission;
            internal readonly double Time;
            internal readonly Vector2 Pixel;
            internal readonly Button Down, Up;
            internal readonly Chord Keys;
            internal double DelayMs(double now) =>
                Time>=0 && Time<=now && now<double.PositiveInfinity ? (now-Time)*1000 : -1;
            internal Edge(int device,double time,Vector2 pixel,int display,int clicks,Button before,Button after,Chord keys,
                ulong submission)
            {
                Submission=submission;
                Device=device; Time=time; Pixel=pixel; Display=display; Clicks=clicks;
                Down=after&~before; Up=before&~after; Keys=keys;
            }
        }

        // M16's full 2.5 s stalled burst. This is a local safety bound on outstanding
        // transitions, not a limit on motion samples, input rate or match commands.
        internal const int MaxPending=2048;
        private readonly Queue<Edge> pending=new Queue<Edge>();
        private readonly int limit;
        private Button held;
        private int owner;
        private bool focused=true, waitForRelease;
        internal bool Interrupted { get; private set; }
        internal bool Overflow { get; private set; }
        internal bool Pressed { get; private set; }
        internal bool LeftHeld=>(held&Button.Left)!=0;
        internal int Count=>pending.Count;
        internal Submission Submitted { get; set; }

        internal RidgeInputAcquisition(int capacity=MaxPending)
        {
            if (capacity<=0) throw new ArgumentOutOfRangeException(nameof(capacity));
            limit=capacity;
        }

        // A reset need not generate mouse-up events. A button still held at the
        // boundary may resume tracking only after release. Never synthesize a click.
        internal void Cancel()
        {
            pending.Clear();
            Pressed=false;
            Interrupted=true;
            waitForRelease|=held!=Button.None;
            held=Button.None;
        }

        internal void ResetDevice(int device)
        {
            if (device!=owner) return;
            Cancel();
            // Removed or reset devices may never send another neutral sample.
            waitForRelease=false;
            owner=0;
        }

        internal void Focus(bool value)
        {
            if (focused==value) return;
            focused=value;
            if (!focused) Cancel();
        }

        internal void Capture(int device,double time,Vector2 pixel,int display,int clicks,Button buttons,Chord keys)
        {
            if (!focused || Overflow) return;
            if ((held!=Button.None || waitForRelease) && device!=owner) return;
            if (waitForRelease)
            {
                waitForRelease=buttons!=Button.None;
                return;
            }
            if (held==buttons) return;
            var edge=new Edge(device,time,pixel,display,clicks,held,buttons,keys,Submitted.For(time));
            owner=device;
            held=buttons;
            if (pending.Count==limit)
            {
                // A partial gesture is unsafe. Reject the entire burst including its tail.
                Cancel();
                Overflow=true;
                return;
            }
            pending.Enqueue(edge);
            Pressed|=edge.Down!=Button.None;
        }

        public Queue<Edge>.Enumerator GetEnumerator()=>pending.GetEnumerator();
        internal bool TryTake(out Edge edge)=>pending.TryDequeue(out edge);

        // A modal or rejected frame owns its unused events too. They must never
        // leak into the next frame, newly opened sheet, match or perspective.
        internal void EndFrame()
        {
            pending.Clear();
            Pressed=Overflow=Interrupted=false;
        }
    }
}
