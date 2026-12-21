#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using Mode=Crossing.RidgeLocalSettings.HdrPreference;

namespace Crossing
{
    // One player window. Its physical EDR potential, available Unity swap
    // chain and active mode are separate facts. None proves panel delivery.
    internal sealed class RidgeDisplay : IDisposable
    {
        private static RidgeDisplay? current;
        internal static string Output => current?.Status ?? "HDR detection pending";
        internal static string Detail => Player?.MoveNote ?? current?.Explanation ?? "Waiting for the player window";
        internal static string Summary => current?.Report ?? "";
        internal static string Target => current?.TargetId ?? "none";
        private static PlayerWindow? Player => current?.window as PlayerWindow;
        internal static string ScreenName => Player?.Name ?? "No window";
        internal static bool CanMove => current!=null && !current.batch && !current.dirty && !current.Switching &&
            !current.sample.Pending && !current.requested.HasValue && Player?.Movable==true;
        internal static void MoveNext()
        {
            if (!CanMove) return;
            Player!.Move();
            current!.Invalidate();
        }

        // Nominal display frequency and supported refresh range, never fps.
        internal static uint Generation => current?.Revision ?? 0;
        internal static double RefreshHz => current?.Rate ?? 0;
        internal static double MinRefreshHz => current?.dirty==false ? current.sample.MinHz : 0;
        internal static double MaxRefreshHz => current?.dirty==false ? current.sample.MaxHz : 0;
        internal uint Revision { get; private set; }
        internal double Rate => dirty || disposed || !double.IsFinite(sample.Hz) || sample.Hz<=0 ? 0 : sample.Hz;
        internal static bool Active => current?.CanGrade == true;
        internal static float PaperWhite => Active ? current!.sample.White : 0;
        internal static float MinLuminance => Active ? current!.sample.Min : 0;
        internal static float MaxLuminance => Active ? current!.sample.Max : 0;

        internal struct Sample
        {
            internal uint Id;
            internal double Potential,Headroom,Hz,MinHz,MaxHz;
            internal uint Window;
            internal bool Available,Hdr,Pending,Switchable;
            internal float White,Min,Max;
            internal ColorGamut Gamut;
            internal GraphicsFormat Format;
            internal string? Error;
            internal bool Capable => Potential>1 && double.IsFinite(Potential);
            internal bool Reported => Id!=0 && (Capable || Potential==1);
            internal bool SameTarget(in Sample other) => Id==other.Id && Window==other.Window &&
                Hz.Equals(other.Hz) && MinHz.Equals(other.MinHz) && MaxHz.Equals(other.MaxHz) && Potential.Equals(other.Potential) &&
                Available==other.Available && Switchable==other.Switchable && Error==other.Error;
        }

        internal interface IWindow
        {
            Sample Read(bool refresh,double now);
            void Request(bool hdr);
        }

        private readonly IWindow window;
        private readonly RidgeLocalSettings settings;
        private readonly bool batch,capture;
        private bool dirty=true,disposed,failed;
        private bool? requested;
        private double? waiting;
        private Sample sample;
        private Mode intent;
        private string reason="";
        internal string Report { get; private set; }="";
        internal string Status { get; private set; }="";
        internal string Explanation { get; private set; }="";
        internal string TargetId { get; private set; }="none";
        internal bool CanGrade => !dirty && !disposed && sample.Reported && sample.Capable &&
            sample.Available && sample.Hdr && sample.Error==null;
        internal bool CanCapture => !dirty && !disposed && capture && sample.Reported && sample.Error==null &&
            (sample.Available || !sample.Capable) && !sample.Pending && !sample.Hdr && !requested.HasValue;
        internal bool Switching => reason=="pending" || reason=="probing";

        internal static bool SdrCapture(string[] args) => Array.IndexOf(args,"-capture-sdr")>=0 ||
            Array.IndexOf(args,"-order-proof")>=0 || Array.IndexOf(args,"-crossing-review")>=0 ||
            Array.IndexOf(args,"-crossing-water")>=0;

        internal static RidgeDisplay Open(RidgeLocalSettings settings,string[] args)
        {
            current?.Dispose();
            var display=new RidgeDisplay(settings,new PlayerWindow(),Application.isBatchMode,SdrCapture(args));
            current=display;
            if (!display.batch)
            {
                Display.onDisplaysUpdated+=display.Invalidate;
                Application.focusChanged+=display.Focus;
            }
            display.Update();
            return display;
        }

        internal RidgeDisplay(RidgeLocalSettings local,IWindow surface,bool offscreen,bool sdr)
        {
            settings=local;
            window=surface;
            batch=offscreen;
            capture=sdr;
            settings.HdrChanged+=Invalidate;
        }

        internal void Invalidate()
        {
            if (!batch || settings.HdrMode!=intent) dirty=true;
        }
        private void Focus(bool focused) { if (focused) Invalidate(); }
        public void Dispose()
        {
            if (disposed) return;
            disposed=true;
            settings.HdrChanged-=Invalidate;
            if (current!=this) return;
            if (!batch)
            {
                Display.onDisplaysUpdated-=Invalidate;
                Application.focusChanged-=Focus;
            }
            current=null;
        }

        internal void Update()
        {
            if (disposed || batch && !dirty) return;
            if (Reconcile(Time.realtimeSinceStartupAsDouble)) Debug.Log(Report);
        }

        // A timeout diagnoses a stalled request. Never overlap it with
        // another. A late completion, a wake or a changed target can recover.
        internal const double SwitchTimeoutSeconds=5;
        internal bool Reconcile(double now)
        {
            if (disposed) return false;
            var next=new Sample { Error="batch" };
            if (!batch)
            {
                try { next=window.Read(dirty,now); }
                catch (Exception error) when (MissingPlugin(error)) { next=new Sample { Error="missing-probe" }; }
                catch (Exception error) when (ProbeFailure(error)) { next=new Sample { Error="probe-failed" }; }
            }

            bool reset=dirty || !next.SameTarget(sample) || intent!=settings.HdrMode;
            if (reset) { requested=null; failed=false; waiting=null; }
            dirty=false;
            intent=settings.HdrMode;
            string nextReason=Resolve(next,now);
            bool changed=reset || nextReason!=reason || sample.Hdr!=next.Hdr || sample.Pending!=next.Pending ||
                sample.Gamut!=next.Gamut || sample.Format!=next.Format || !sample.White.Equals(next.White) ||
                !sample.Min.Equals(next.Min) || !sample.Max.Equals(next.Max) ||
                (sample.Headroom>1)!=(next.Headroom>1);
            sample=next;
            reason=nextReason;
            if (!changed) return false;
            Revision++;
            string last=Report;
            Describe();
            return Report!=last;
        }

        private uint locked;
        internal bool Lock()
        {
            if (dirty || disposed || Switching || (!batch && (!sample.Reported || sample.Error!=null ||
                !sample.Available && sample.Capable || capture && !CanCapture)) ||
                reason is "switch-timeout" or "switch-failed") return false;
            if (locked!=0) return Locked;
            locked=Revision;
            Debug.Log("Crossing HDR locked");
            return true;
        }
        internal bool Locked => locked!=0 && !dirty && !disposed && locked==Revision;

        private static bool MissingPlugin(Exception error) =>
            error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException;

        private static bool ProbeFailure(Exception error) => error is UnityException or InvalidOperationException or
            ArgumentException or IndexOutOfRangeException or NotSupportedException;

        private string Resolve(in Sample next,double now)
        {
            if (next.Error!=null) return next.Error;
            if (!next.Reported) return "unavailable";
            if (!next.Available) return next.Capable ? "unavailable" : "incompatible";
            bool desired=next.Capable && intent!=Mode.Off && !capture;
            if (next.Pending)
            {
                waiting??=now;
                return now-waiting.Value>=SwitchTimeoutSeconds ? "switch-timeout" : "pending";
            }
            waiting=null;
            if (desired==next.Hdr)
            {
                requested=null;
                failed=false;
                if (capture) return "capture";
                if (!next.Capable) return "incompatible";
                if (intent==Mode.Off) return "disabled";
                return next.Headroom==1 ? "headroom" : "ready";
            }
            if (!next.Switchable) return "restart";
            // Unity sets HDRModeChangeRequested synchronously and clears it
            // on completion. A completed request in the wrong mode failed.
            if (failed || requested==desired) { failed=true; requested=null; return "switch-failed"; }
            try
            {
                window.Request(desired);
                requested=desired;
                waiting=now;
                return "pending";
            }
            catch (Exception error) when (ProbeFailure(error)) { failed=true; return "switch-failed"; }
        }

        private void Describe()
        {
            static string N(double n) => n>0 && double.IsFinite(n) ? n.ToString("R",CultureInfo.InvariantCulture) : "unknown";
            TargetId=sample.Id!=0 ? "CG-"+sample.Id.ToString(CultureInfo.InvariantCulture) : "none";
            string capability=!sample.Reported ? "unknown" : sample.Capable ? "supported" : "unsupported";
            string environment=sample.Available ? "available" : "unavailable";
            string active=!sample.Available ? "unknown" : sample.Hdr ? "HDR" : "SDR";
            string change=!sample.Available ? "unknown" : sample.Switchable ? "runtime" : "restart";
            string format=sample.Hdr ? sample.Format.ToString() : "unknown";
            string gamut=sample.Hdr ? sample.Gamut.ToString() : "unknown";
            string min=sample.Hdr && float.IsFinite(sample.Min) && sample.Min>=0 ?
                sample.Min.ToString("R",CultureInfo.InvariantCulture) : "unknown";
            Report=$"Crossing HDR target={TargetId} capability={capability} environment={environment} requested={intent} "+
                $"active={active} reason={reason} scope={(batch ? "offscreen" : "window")} capture={(capture ? "SDR" : "none")} "+
                $"switch={change} gamut={gamut} format={format} paperWhite={N(sample.White)} minNits={min} maxNits={N(sample.Max)} "+
                $"potential={N(sample.Potential)} headroom={N(sample.Headroom)} "+
                $"refreshHz={N(Rate)} refreshSource={(Rate>0 ? "window" : "unknown")} generation={Revision}";
            Status=$"HDR {intent}   /   {capability}   /   output {active}";
            Explanation=reason switch
            {
                "batch"=>"Offscreen session. No display available.",
                "probing"=>"Checking the current window display.",
                "missing-probe"=>"Display plug-in missing. Restart after repair.",
                "probe-failed"=>"Display check failed. Waiting for a new reading.",
                "incompatible"=>"This screen supports SDR only.",
                "unavailable" when sample.Capable=>"HDR unavailable now. Keeping your preference.",
                "unavailable"=>"Waiting for an available display.",
                "restart"=>"Runtime switching unavailable. Restart required.",
                "pending"=>"Waiting for the display to switch modes.",
                "switch-timeout"=>"Display switch stalled. Waiting for completion.",
                "switch-failed"=>"Switch failed. Change the setting to retry.",
                "capture"=>"SDR capture for this session only.",
                "disabled"=>"HDR is off by choice.",
                "headroom"=>"HDR enabled. Display brightness currently limited.",
                _=>"HDR output active."
            };
        }

        // DisplayInfo.Equals includes the OS display handle. Do not match a
        // window by resolution, name or array position on a multi-display Mac.
        internal static int FindDisplay(List<DisplayInfo> layout,in DisplayInfo current)
        {
            int found=-1;
            for (int i=0;i<layout.Count;i++)
            {
                if (!layout[i].Equals(current)) continue;
                if (found>=0) return -1;
                found=i;
            }
            return found;
        }

        private sealed class PlayerWindow : IWindow
        {
            internal string Name { get; private set; }="No window";
            internal string? MoveNote { get; private set; }
            internal bool Movable { get; private set; }
#if UNITY_STANDALONE_OSX && !UNITY_EDITOR
            // The Unity monitor identity includes its OS handle. The public
            // API has no mapping to HDROutputSettings.displays. URP renders
            // to .main, so check that swap chain AND the player's own
            // NSWindow.screen. A move invalidates the physical sample first.
            private readonly List<DisplayInfo> layout=new();
            private DisplayInfo display,destination;
            private AsyncOperation? move;
            private double started;
            private uint revision;
            private FullScreenMode mode;
            private int width,height;
            private static ulong serial;
            private ulong ticket;
            private double last;
            private Sample physical;
            private bool missing;
            [DllImport("CrossingWindow")] private static extern int CrossingWindowDisplay(ulong ticket,
                out uint id,out double potential,out double headroom,out double minHz,out double maxHz);

            private int Discover(in DisplayInfo info)
            {
                layout.Clear();
                Screen.GetDisplayLayout(layout);
                int index=FindDisplay(layout,info);
                Movable=index>=0 && layout.Count>1 && move==null;
                string name=index<0 ? "Current window" : $"{index+1}/{layout.Count}  {info.name}";
                Name=name.Length<=32 ? name : name.Substring(0,31)+"…";
                return index;
            }
#endif
            internal void Move()
            {
#if UNITY_STANDALONE_OSX && !UNITY_EDITOR
                if (!Movable || Application.isBatchMode) return;
                try
                {
                    int index=Discover(Screen.mainWindowDisplayInfo);
                    if (!Movable) { MoveNote="Display layout changed. Check the current screen."; return; }
                    destination=layout[(index+1)%layout.Count];
                    move=Screen.MoveMainWindowTo(destination,destination.workArea.position);
                    Movable=false;
                    started=Time.realtimeSinceStartupAsDouble;
                    MoveNote=move==null ? "Window move unavailable." : "Moving the game window…";
                }
                catch (Exception error) when (ProbeFailure(error)) { MoveNote="Window move failed."; }
#endif
            }

            public Sample Read(bool refresh,double now)
            {
#if UNITY_STANDALONE_OSX && !UNITY_EDITOR
                var info=Screen.mainWindowDisplayInfo;
                if (move!=null)
                {
                    if (!move.isDone)
                    {
                        if (now-started>=SwitchTimeoutSeconds) MoveNote="Window move stalled. Waiting for completion.";
                        return new Sample { Error="probing" };
                    }
                    MoveNote=info.Equals(destination) ? null : "Move unconfirmed. Showing the current screen.";
                    move=null;
                    refresh=true;
                }
                if (refresh || !info.Equals(display) || Screen.fullScreenMode!=mode ||
                    width!=Screen.width || height!=Screen.height)
                {
                    Discover(info);
                    revision++;
                    display=info;
                    mode=Screen.fullScreenMode;
                    width=Screen.width;
                    height=Screen.height;
                    physical=default;
                    ticket=0;
                }
                if (width<=0 || height<=0 || display.width<=0 || display.height<=0)
                    return new Sample { Error="unavailable" };
                // A missing AppKit plug-in does not invalidate the independent
                // Unity refresh reading. It does block physical HDR claims.
                double hz=info.refreshRate.denominator==0 ? 0 : info.refreshRate.value;
                if (missing) return new Sample { Error="missing-probe", Hz=hz, Window=revision };
                // Recheck changing EDR headroom independently of move, wake
                // and screen events. Never wait synchronously on AppKit.
                const double sampleSeconds=.5;
                if (ticket!=0 || physical.Id==0 || now-last>=sampleSeconds)
                {
                    if (ticket==0) ticket=++serial;
                    try
                    {
                        if (CrossingWindowDisplay(ticket,out uint id,out double potential,out double headroom,
                            out double minHz,out double maxHz)!=0)
                        {
                            physical=new Sample { Id=id, Potential=potential, Headroom=headroom, Window=revision,
                                Hz=hz,
                                MinHz=minHz, MaxHz=maxHz };
                            ticket=0;
                            last=now;
                        }
                        else if (physical.Id==0 || now-last>=2*sampleSeconds)
                            return new Sample { Error="probing" };
                    }
                    catch (Exception error) when (MissingPlugin(error))
                    {
                        missing=true;
                        return new Sample { Error="missing-probe", Hz=hz, Window=revision };
                    }
                }
                var result=physical;
                if (!result.Reported) return new Sample { Error="unavailable", Hz=hz, Window=revision };
                var output=HDROutputSettings.main;
                if (output==null || !output.available) return result;
                result.Available=true;
                result.Switchable=(SystemInfo.hdrDisplaySupportFlags & HDRDisplaySupportFlags.RuntimeSwitchable)!=0;
                result.Pending=output.HDRModeChangeRequested;
                result.Hdr=output.active;
                if (result.Hdr)
                {
                    result.Gamut=output.displayColorGamut;
                    result.Format=output.graphicsFormat;
                    result.White=output.paperWhiteNits;
                    result.Min=output.minToneMapLuminance;
                    result.Max=output.maxToneMapLuminance;
                }
                return result;
#else
                return new Sample { Error="unavailable" };
#endif
            }

            public void Request(bool hdr)
            {
                var output=HDROutputSettings.main;
                if (output==null || !output.available || output.HDRModeChangeRequested ||
                    (SystemInfo.hdrDisplaySupportFlags & HDRDisplaySupportFlags.RuntimeSwitchable)==0 ||
                    hdr && (SystemInfo.hdrDisplaySupportFlags & HDRDisplaySupportFlags.Supported)==0)
                    throw new InvalidOperationException("Display changed before switching.");
                output.RequestHDRModeChange(hdr);
            }
        }
    }
}
