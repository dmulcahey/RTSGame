#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using Mode=Crossing.RidgeLocalSettings.HdrPreference;
using Sample=Crossing.RidgeDisplay.Sample;

namespace Crossing.Editor
{
    // Controlled monitor and asynchronous swap-chain receipts. These tests
    // never query AppKit, request a physical mode or verify panel delivery.
    public static class RidgeDisplayTests
    {
        private sealed class Window : RidgeDisplay.IWindow
        {
            internal Sample State;
            internal readonly List<bool> Requests=new();
            internal int Reads,Refreshes;
            internal Exception? Error;
            internal bool Refuse;

            public Sample Read(bool refresh,double now)
            {
                Reads++;
                if (refresh) Refreshes++;
                if (Error!=null) throw Error;
                return State;
            }

            public void Request(bool hdr)
            {
                Check(State.Available && State.Switchable && !State.Pending && (!hdr || State.Capable),
                    "request on unavailable, busy or incompatible surface");
                Requests.Add(hdr);
                if (Refuse) throw new InvalidOperationException("Display removed");
                State.Pending=true;
            }

            internal void Complete(bool hdr)
            {
                State.Pending=false;
                State.Hdr=hdr;
                State.White=hdr ? 203 : 0;
                State.Min=0;
                State.Max=hdr ? 1000 : 0;
                State.Gamut=ColorGamut.Rec709;
                State.Format=GraphicsFormat.R16G16B16A16_SFloat;
            }
        }

        private static void Check(bool ok,string message)
        {
            if (!ok) throw new InvalidOperationException("Ridge display control failed at "+message);
        }

        private static void Expect(RidgeDisplay display,string reason,params string[] fields)
        {
            var report=display.Report+" ";
            Check(report.Contains(" reason="+reason+" ") && !report.Contains("verified"),report);
            foreach (string field in fields) Check(report.Contains(" "+field+" "),field+" in "+report);
            Check(display.Status.Length<=60 && display.Explanation.Length<=60,"Device rows");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void Run()
        {
            var local=new RidgeLocalSettings(Array.Empty<string>());
            var source=new Window();
            var supported=new Sample { Id=41, Potential=5, Headroom=1, Available=true, Switchable=true,
                Hz=119.88, MinHz=48, MaxHz=120, Window=1 };
            var sdr=new Sample { Id=42, Potential=1, Headroom=1 };
            source.State=supported;
            using var display=new RidgeDisplay(local,source,false,false);
            void Set(Mode intent) => Check(local.TrySet(RidgeLocalSettings.Hdr.Key,(int)intent),"preference");
            double now=0;
            void Step() => display.Reconcile(++now);
            Step();
            Expect(display,"pending","target=CG-41","capability=supported","requested=Auto","active=SDR");
            Step();
            Check(!display.Reconcile(now) && source.Requests.Count==1 && source.Requests[0],"duplicate request/log");
            source.Complete(true);
            Step();
            Expect(display,"headroom","active=HDR","headroom=1","paperWhite=203","maxNits=1000");
            source.State.Headroom=3;
            Step();
            Expect(display,"ready","active=HDR");
            Check(display.CanGrade,"active metadata");
            Check(display.Rate==supported.Hz && display.Report.Contains("refreshHz=119.88 refreshSource=window"),
                "current rate separated from refresh capability");
            uint generation=display.Revision;
            source.State.Hz=60;
            Step();
            Check(display.Rate==60 && display.Revision!=generation,"refresh change without a window move");
            generation=display.Revision;
            source.State.Window++;
            Step();
            Check(display.Revision!=generation,"fullscreen switch on same physical screen");
            var monitors=new List<DisplayInfo> {
                new() { name="Built-in", width=1920, height=1080, refreshRate=new RefreshRate { numerator=60, denominator=1 } },
                new() { name="Second", width=1920, height=1080, refreshRate=new RefreshRate { numerator=60, denominator=1 } }
            };
            var moved=monitors[1];
            Check(RidgeDisplay.FindDisplay(monitors,moved)==1,"second display shares resolution");
            monitors.Reverse();
            Check(RidgeDisplay.FindDisplay(monitors,moved)==0,"reordered layout");
            monitors.Add(moved);
            Check(RidgeDisplay.FindDisplay(monitors,moved)<0,"ambiguous target");
            monitors.RemoveAll(d=>d.Equals(moved));
            Check(RidgeDisplay.FindDisplay(monitors,moved)<0,"detached target");
            Set(Mode.On);
            Step();
            // Same window geometry, different physical display and potential.
            source.State=sdr;
            Step();
            Expect(display,"incompatible","target=CG-42","capability=unsupported","requested=On","active=unknown");
            Check(!display.CanGrade && source.Requests.Count==1,"old monitor state survived move");
            source.State.Available=true;
            source.State.Switchable=true;
            source.Complete(true);
            Step();
            Check(source.Requests.Count==2 && !source.Requests[1],"turn off stale HDR before presenting on SDR");
            source.Complete(false);
            Step();
            Expect(display,"incompatible","active=SDR","requested=On");

            source.State=supported;
            source.State.Available=false;
            Step();
            Expect(display,"unavailable","capability=supported","environment=unavailable","requested=On","active=unknown");
            source.State.Available=true;
            Step();
            Check(source.Requests.Count==3 && source.Requests[2],"restore when available");
            Set(Mode.Off);
            Step();
            Expect(display,"pending","requested=Off");
            Check(source.Requests.Count==3,"overlapping reversal");
            source.Complete(true);
            Step();
            Check(source.Requests.Count==4 && !source.Requests[3],"reconcile late completion");
            source.Complete(false);
            Step();
            Expect(display,"disabled","active=SDR","capability=supported","requested=Off");
            source.State.Switchable=false;
            local.Reset();
            Step();
            Expect(display,"restart","switch=restart","requested=Auto");
            Check(source.Requests.Count==4,"ignored runtime switch restriction");
            source.State.Switchable=true;
            source.Refuse=true;
            Step();
            Expect(display,"switch-failed","active=SDR");
            Step();
            Check(source.Requests.Count==5,"repeated failed request");
            source.Refuse=false;
            int refreshes=source.Refreshes;
            display.Invalidate(); // wake without a geometry or ID change
            Step();
            Check(source.Refreshes==refreshes+1 && source.Requests.Count==6,"wake refresh");
            now+=RidgeDisplay.SwitchTimeoutSeconds;
            Step();
            Expect(display,"switch-timeout");
            source.Complete(true);
            Step();
            Expect(display,"headroom","active=HDR");
            Check(source.Requests.Count==6 && display.CanGrade,"late recovery");
            display.Invalidate();
            Check(!display.CanGrade,"stale metadata during display change");
            source.Error=new EntryPointNotFoundException();
            Step();
            Expect(display,"missing-probe","capability=unknown","target=none","active=unknown");
            source.Error=new InvalidOperationException();
            Step();
            Expect(display,"probe-failed","capability=unknown","active=unknown");
            source.Error=null;
            source.State=default;
            Step();
            Expect(display,"unavailable","capability=unknown","active=unknown");
            source.State=supported;
            Step();
            source.Complete(false);
            Step();
            Expect(display,"switch-failed","active=SDR");
            Check(source.Requests.Count==7,"rejected asynchronous transition");
            source.State=default;
            Step();
            source.State=supported;
            Step();
            source.Complete(true);
            Step();
            Check(display.CanGrade && source.Requests.Count==8,"recover on reattachment");

            Set(Mode.On);
            source.State.Headroom=2;
            using (var export=new RidgeDisplay(local,source,false,true))
            {
                export.Reconcile(++now);
                Check(!export.CanCapture && !source.Requests[^1],"SDR export requested");
                source.Complete(false);
                export.Reconcile(++now);
                Expect(export,"capture","active=SDR","requested=On","capture=SDR");
                Check(export.CanCapture,"settled SDR export");
                source.State.Available=false;
                export.Reconcile(++now);
                Check(!export.CanCapture && !export.Lock(),"unknown mode on a capable window");
                source.State=sdr;
                export.Reconcile(++now);
                Check(export.CanCapture,"confirmed SDR-only screen");
                source.State=supported;
                source.State.Pending=true;
                export.Reconcile(++now);
                Check(!export.CanCapture,"capture after a mode change");
                source.State.Pending=false;
            }
            Step();
            Check(source.Requests[^1] && local.HdrMode==Mode.On,"capture did not overwrite intent");
            string[] captures={ "-capture-sdr","-crossing-review","-crossing-water","-order-proof" };
            foreach (string flag in captures) Check(RidgeDisplay.SdrCapture(new[]{flag}),flag);
            Check(!RidgeDisplay.SdrCapture(new[]{"-crossing-river-profile"}),"timing path forced capture");
            // tools17/dev: no display exists in batch, including legacy -capture-sdr.
            source.Error=new InvalidOperationException("Missing display");
            int reads=source.Reads;
            foreach (bool capture in new[]{false,true})
            {
                using var batch=new RidgeDisplay(local,source,true,capture);
                batch.Reconcile(++now);
                Expect(batch,"batch","scope=offscreen","target=none","capability=unknown","active=unknown",
                    "environment=unavailable","requested=On",capture ? "capture=SDR" : "capture=none");
                batch.Invalidate();
                Check(!batch.Reconcile(++now),"wake changed an offscreen receipt");
                Check(!batch.CanCapture && !batch.CanGrade && batch.Rate==0 && source.Reads==reads,
                    "offscreen probe");
                Check(batch.Report.EndsWith("refreshHz=unknown refreshSource=unknown generation=1"),"batch rate");
            }
            source.Error=null;
            source.State=supported;
            source.Complete(true);
            using var measurement=new RidgeDisplay(local,source,false,false);
            measurement.Reconcile(++now);
            Check(measurement.Lock() && measurement.Locked,"lock after acquisition");
            source.State.Hz=double.NaN;
            measurement.Reconcile(++now);
            Check(!measurement.Locked && !measurement.Lock() && measurement.Rate==0,"invalid refresh during measurement");
            Debug.Log("Ridge display controls passed. Window transitions simulated. Panel delivery unverified.");
        }
    }
}
