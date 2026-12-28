#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using Object = UnityEngine.Object;
using Local = Crossing.RidgeLocalSettings;

namespace Crossing
{
    // Protect live play against sustained pressure. Batch captures are a
    // fixed reference unless the caller requests a specific workload.
    internal sealed class RidgeWorkload : IDisposable
    {
        internal enum Stage { Normal, Speculation, Spares, Distant, Inactive, Uploads }

        // One synchronous native read per poll. The frame identifies the read,
        // including when its values happen to be unchanged. Negative states
        // and a zero working-set recommendation are unavailable sensors.
        internal readonly struct Pressure
        {
            internal readonly int Frame, Heat, Warning, Power;
            internal readonly ulong Bytes, Advice;
            internal Pressure(int frame,int heat,ulong bytes,ulong advice,int warning,int power)
            {
                Frame=frame; Heat=heat; Bytes=bytes; Advice=advice; Warning=warning; Power=power;
            }
        }

        // Seconds of consecutive evidence. Cap the contribution from a
        // single hitch and never turn missing samples into idle headroom.
        private struct Band
        {
            internal int Level;
            private double held;
            private int priorSignal;
            private double missing,previousMs;
            internal void Configure(int maximum)
            {
                Level=Math.Min(Level,maximum);
                held=0;
                priorSignal=0;
                missing=previousMs=0;
            }
            internal void Timed(Local settings,double elapsed,double ms,bool high,bool low,int maximum)
            {
                // Missing and repeated timestamps carry no vote. Preserve a
                // partial streak for less than one recovery window, but never
                // give one endpoint more than the ordinary sample cap.
                double interval=missing+elapsed;
                if (elapsed<=0 || interval>=settings[Local.Restore]/1000d)
                {
                    Configure(maximum);
                    interval=elapsed;
                }
                if (ms<=0)
                {
                    missing=interval;
                    return;
                }
                // Sparse work longer than the gap cannot establish distinct
                // non-overlapping intervals. Do not bridge such observations.
                if (missing>0 && Math.Max(previousMs,ms)>interval*1000d) Configure(maximum);
                double cap=settings[Local.SampleCap]/1000d;
                Poll(settings,Math.Min(elapsed,cap),Math.Min(interval,cap),high,low,maximum);
                previousMs=ms;
                missing=0;
            }
            internal void Poll(Local settings,double dt,double interval,bool high,bool low,int maximum)
            {
                // Only two agreeing endpoints can cover the time between
                // polls. Never backdate the first high or recovered reading.
                int signal=high ? 1 : low ? -1 : 0;
                Update(settings,signal==priorSignal ? interval : dt,high,low,maximum);
                priorSignal=signal;
            }
            internal void Update(Local settings,double dt,bool high,bool low,int maximum)
            {
                if (high && Level < maximum)
                {
                    held=Math.Max(0,held)+dt;
                    if (held>=settings[Local.Reduce]/1000d) { Level++; held=0; }
                }
                else if (low && Level>0)
                {
                    held=Math.Min(0,held)-dt;
                    if (held<=-settings[Local.Restore]/1000d) { Level--; held=0; }
                }
                else held=0;
            }
        }

        // Watch and the live controller may inspect the same Unity frame.
        // Capture once on the main thread, sharing even a missing result.
        internal struct TimingCache
        {
            private int frame;
            private bool read,available;
            private FrameTiming value;
            internal bool Read(int current,FrameTiming[] result,Func<FrameTiming[],bool> capture)
            {
                if (!read || frame!=current)
                {
                    available=capture(result);
                    value=available ? result[0] : default;
                    frame=current;
                    read=true;
                }
                result[0]=value;
                return available;
            }
        }
        private static TimingCache timings;
        private static readonly Func<FrameTiming[],bool> captureTiming=CaptureTiming;
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetTimings() => timings=default;
        internal static bool ReadTiming(FrameTiming[] destination) =>
            timings.Read(Time.frameCount,destination,captureTiming);
        private static bool CaptureTiming(FrameTiming[] destination)
        {
            FrameTimingManager.CaptureFrameTimings();
            return FrameTimingManager.GetLatestTimings(1,destination)==1;
        }

        private readonly Local settings;
        private readonly bool live;
        private bool adaptive, memory, disposed;
        private Band cpu,gpu,hot,residency,warning,pulse;
        private Pressure last=new Pressure(-1,-1,0,0,-1,-1);
        private bool current;
        private double age,pollSeconds;
        private double PollInterval => settings[Local.PressurePoll]/1000d;
        private FrameTiming[]? samples;
        private readonly ulong cpuFrequency;
        internal enum GpuEvidence { Missing, Invalid, Unbounded, Consistent, Contradictory }
        internal GpuEvidence GpuTiming { get; private set; }
        internal ulong TimingStamp { get; private set; }
        internal int PressureFrame => last.Frame;
        internal bool CpuValid { get; private set; }
        internal bool GpuValid { get; private set; }
        internal bool ThermalValid => current && last.Heat>=Local.ThermalLow.Min && last.Heat<=Local.ThermalHigh.Max;
        internal bool MemoryValid => current && last.Advice>0;
        internal bool WarningValid => current && last.Warning is 0 or 1;
        internal bool PowerValid => current && last.Power is 0 or 1;
        internal bool LowPower => PowerValid && last.Power==1;
        internal ulong Allocated => MemoryValid ? last.Bytes : 0;
        internal ulong Recommended => MemoryValid ? last.Advice : 0;
        private int frame=-1;
        private double trim,lowMemory;
        private bool listening;
        private int mirrorWidth,mirrorHeight;

        internal int Cpu => cpu.Level;
        internal int Gpu => gpu.Level;
        internal int Thermal => hot.Level;
        // Never let a clear OS warning release a missing Metal reading, or
        // vice versa. A Unity low-memory notification has its own expiry.
        internal Stage Reclaim => (Stage)Math.Max(residency.Level,Math.Max(warning.Level,pulse.Level));
        internal bool Trim { get; private set; }
        internal bool Speculate => Reclaim==Stage.Normal;
        // Preserve unit detail, aperture masks, foreground geometry and
        // combat cues. Only GPU pressure may lower the scene resolution.
        private float Scale(int steps) => Math.Max(settings[Local.QualityFloor]/100f,1-settings[Local.QualityStep]*steps/1000f);
        internal float Resolution => adaptive && settings[Local.DynamicResolution]!=0 ? Scale(Gpu) : 1f;
        internal float Rain => Scale(Math.Max(Cpu,Math.Max(Gpu,Thermal)));
        internal float Foliage => Scale(Math.Max(0,Math.Max(Gpu,Thermal)-settings[Local.FoliageGrace]));
        internal float Reflection => Scale(Math.Max(0,Gpu-settings[Local.MirrorGrace]));

        internal RidgeWorkload(Local settings,bool live=false,ulong cpuFrequency=0)
        {
            this.settings=settings;
            this.live=live;
            this.cpuFrequency=cpuFrequency;
            Configure();
            settings.PresentationChanged+=Configure;
        }

        internal static RidgeWorkload Open(Local settings)
        {
            var control=new RidgeWorkload(settings,true,FrameTimingManager.GetCpuTimerFrequency());
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            Application.quitting+=control.FlushSamples;
            Debug.Log($"Ridge workload adaptive={control.adaptive} memory={control.memory}");
#endif
            return control;
        }

#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
        // Count accepted readings, never frames reusing a poll. Keep the
        // request line separate so a zero count cannot imply incompatibility.
        private int frames,polls,cpuCount,gpuCount,heatCount,memoryCount,warningCount,powerCount,lowPowerCount,trims;
        private int maxCpu,maxGpu,maxThermal,maxReclaim;
        private int missingStamp,repeatedStamp,oldStamp,freshStamp,mainRead,renderRead,waitRead,waitExceedsMain,gpuRead,overrun;
        private int gpuUnbounded,gpuConsistent,gpuContradictory,gpuInvalid;
        private void CountTiming(in FrameTiming t)
        {
            if (t.frameStartTimestamp==0) { missingStamp++; return; }
            if (t.frameStartTimestamp==TimingStamp) { repeatedStamp++; return; }
            if (t.frameStartTimestamp<TimingStamp) { oldStamp++; return; }
            freshStamp++;
            if (Work(t.cpuMainThreadFrameTime)>0) mainRead++;
            if (Work(t.cpuRenderThreadFrameTime)>0) renderRead++;
            if (Work(t.cpuMainThreadPresentWaitTime)>0) waitRead++;
            if (Work(t.cpuMainThreadPresentWaitTime)>t.cpuMainThreadFrameTime) waitExceedsMain++;
            if (Work(t.gpuFrameTime)>0) gpuRead++;
            if (Work(t.gpuFrameTime)>settings[Local.Reduce]) overrun++;
        }
        internal string TimingLog() =>
            $"Ridge timing fresh={freshStamp} missing={missingStamp} repeated={repeatedStamp} older={oldStamp} "+
            $"main={mainRead} render={renderRead} wait={waitRead} waitExceedsMain={waitExceedsMain} "+
            $"gpu={gpuRead} gpuLongerThanReduction={overrun} gpuUnbounded={gpuUnbounded} "+
            $"gpuConsistent={gpuConsistent} gpuContradictory={gpuContradictory} gpuInvalid={gpuInvalid}";

        private void CountSamples(bool polled)
        {
            frames++;
            if (CpuValid) cpuCount++;
            if (GpuValid) gpuCount++;
            if (polled)
            {
                polls++;
                if (ThermalValid) heatCount++;
                if (MemoryValid) memoryCount++;
                if (WarningValid) warningCount++;
                if (PowerValid) powerCount++;
                if (LowPower) lowPowerCount++;
            }
            if (Trim) trims++;
            maxCpu=Math.Max(maxCpu,Cpu);
            maxGpu=Math.Max(maxGpu,Gpu);
            maxThermal=Math.Max(maxThermal,Thermal);
            maxReclaim=Math.Max(maxReclaim,(int)Reclaim);
        }

        internal string SampleLog() =>
            $"Ridge workloadSamples frames={frames} polls={polls} cpu={cpuCount} gpu={gpuCount} "+
            $"thermal={heatCount} memory={memoryCount} warning={warningCount} power={powerCount} "+
            $"lowPower={lowPowerCount} trims={trims} maxCpu={maxCpu} maxGpu={maxGpu} "+
            $"maxThermal={maxThermal} maxReclaim={maxReclaim}";
#endif
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
        private bool flushed;
        private void FlushSamples()
        {
            if (flushed || !live) return;
            flushed=true;
            Application.quitting-=FlushSamples;
            Debug.Log(SampleLog());
            Debug.Log(TimingLog());
        }
#endif

        private void Configure()
        {
            int mode=settings[Local.Workload];
            adaptive=(mode&1)!=0;
            memory=(mode&2)!=0;
            cpu.Configure(adaptive ? settings[Local.CpuSteps] : 0);
            gpu.Configure(adaptive ? settings[Local.GpuSteps] : 0);
            hot.Configure(adaptive ? settings[Local.ThermalSteps] : 0);
            int stages=memory ? (int)Stage.Uploads : 0;
            residency.Configure(stages);
            warning.Configure(stages);
            pulse.Configure(stages);
            CpuValid=GpuValid=current=false;
            GpuTiming=GpuEvidence.Missing;
            age=pollSeconds=0;
            Trim=false;
            if (!memory) lowMemory=trim=0;
            if (!adaptive) samples=null;
            if (!live) return;
            if (adaptive && samples==null && FrameTimingManager.IsFeatureEnabled()) samples=new FrameTiming[1];
            if (memory!=listening)
            {
                if (memory) Application.lowMemory+=LowMemory;
                else Application.lowMemory-=LowMemory;
                listening=memory;
            }
#if UNITY_STANDALONE_OSX && !UNITY_EDITOR
            if (!adaptive && !memory) StopMonitor();
            else if (monitor==IntPtr.Zero && SystemInfo.graphicsDeviceType==UnityEngine.Rendering.GraphicsDeviceType.Metal)
                monitor=CrossingPressureStart();
#endif
        }

#if UNITY_STANDALONE_OSX && !UNITY_EDITOR
        private IntPtr monitor;
        private void StopMonitor()
        {
            if (monitor!=IntPtr.Zero) { CrossingPressureStop(monitor); monitor=IntPtr.Zero; }
        }
        [DllImport("CrossingWindow")] private static extern IntPtr CrossingPressureStart();
        [DllImport("CrossingWindow")] private static extern void CrossingPressureStop(IntPtr handle);
        [DllImport("CrossingWindow")] private static extern void CrossingPressureRead(IntPtr handle,
            out ulong bytes,out ulong recommended,out int heat,out int osWarning,out int powerSaving);
#endif

        // Reuse the last poll. Preserve its source frame so repeated samples
        // do not get counted as independent readings during a long stall.
        internal void Record(ref MatchIssue.FlightFrame sample)
        {
            sample.cpuLevel=Cpu;
            sample.gpuLevel=Gpu;
            sample.thermalLevel=Thermal;
            sample.reclaimLevel=(int)Reclaim;
            // The flight format represents a complete native poll. Never
            // turn a missing warning or power reading into false.
            sample.pressureSampled=ThermalValid && PowerValid && WarningValid && MemoryValid && last.Frame<=sample.frame;
            if (!sample.pressureSampled) return;
            sample.pressureFrame=last.Frame;
            sample.thermalState=last.Heat;
            sample.lowPower=LowPower;
            sample.memoryWarning=last.Warning==1;
            sample.metalAllocated=Allocated;
            sample.metalRecommended=Recommended;
        }

        internal void LowMemory()
        {
            if (memory && !disposed) lowMemory=settings[Local.MemoryHold]/1000d;
        }

        // Ordinary and injected samples enter through the same controller.
        internal void Observe(double elapsed,in FrameTiming timing,int fps,Pressure? read)
        {
            Trim=false;
            if (disposed || (!adaptive && !memory)) return;
            if (!double.IsFinite(elapsed) || elapsed<=0) elapsed=0;
            double dt=Math.Min(settings[Local.SampleCap]/1000d,elapsed);
            if (adaptive)
            {
                Timing(timing,out double cpuMs,out double gpuMs);
                CpuValid=dt>0 && cpuMs>0;
                GpuValid=dt>0 && gpuMs>0;
                double budget=fps>0 ? 1000d/fps : 0;
                double highMs=settings[Local.OverBudget]/100d*budget, lowMs=settings[Local.UnderBudget]/100d*budget;
                // A GPU duration lacking a completion clock can inform its
                // own trend but must not hide independently measured CPU load.
                bool cpuLimited=CpuValid && budget>0 && cpuMs>highMs &&
                    (GpuTiming!=GpuEvidence.Consistent || cpuMs>gpuMs);
                bool gpuLimited=GpuValid && budget>0 && gpuMs>highMs && (!CpuValid || gpuMs>=cpuMs);
                double window=budget>0 ? elapsed : 0;
                cpu.Timed(settings,window,cpuMs,cpuLimited,CpuValid && cpuMs<lowMs,settings[Local.CpuSteps]);
                gpu.Timed(settings,window,gpuMs,gpuLimited,GpuValid && gpuMs<lowMs,settings[Local.GpuSteps]);
            }

            // Poll states last until the next scheduled read. Credit bounded
            // frame time only once, at the next distinct poll. A dropped or
            // stale read breaks the streak without erasing a completed level.
            age+=elapsed;
            pollSeconds+=dt;
            bool urgent=false;
            if (read.HasValue || age>=PollInterval || dt==0)
            {
                current=dt>0 && read.HasValue && read.Value.Frame>last.Frame;
                if (current) last=read.GetValueOrDefault();
                if (adaptive)
                    hot.Poll(settings,dt,pollSeconds,ThermalValid && last.Heat>=settings[Local.ThermalHigh],
                        ThermalValid && last.Heat<=settings[Local.ThermalLow],settings[Local.ThermalSteps]);
                if (memory)
                {
                    double ratio=MemoryValid ? (double)last.Bytes/last.Advice : 0;
                    bool crowded=MemoryValid && ratio>=settings[Local.MemoryHigh]/100d;
                    bool warned=WarningValid && last.Warning==1;
                    residency.Poll(settings,dt,pollSeconds,crowded,MemoryValid && ratio<settings[Local.MemoryLow]/100d,(int)Stage.Uploads);
                    warning.Poll(settings,dt,pollSeconds,warned,WarningValid && !warned,(int)Stage.Uploads);
                    urgent=crowded || warned;
                }
                age=pollSeconds=0;
            }
            if (memory)
            {
                bool low=lowMemory>0;
                pulse.Update(settings,dt,low && dt>0,!low && dt>0,(int)Stage.Uploads);
                lowMemory=Math.Max(0,lowMemory-elapsed);
                trim=Math.Max(0,trim-elapsed);
                Trim=dt>0 && (urgent || low) && trim<=0;
                if (Trim) trim=settings[Local.TrimInterval]/1000d;
            }
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            CountSamples(read.HasValue && current);
#endif
        }

        private static double Work(double ms) => ms>0 && double.IsFinite(ms) ? ms : 0;

        internal static GpuEvidence InspectGpu(in FrameTiming t,ulong cpuFrequency)
        {
            if (t.gpuFrameTime==0) return GpuEvidence.Missing;
            if (Work(t.gpuFrameTime)==0) return GpuEvidence.Invalid;
            // Metal can span CPU frames and polling can be late. Use only
            // the same record's CPU clock envelope, never a frame budget,
            // expected delivery delay or a separate clock's epoch.
            // A nonzero submit carried over from an earlier frame cannot
            // describe this one, even when completion was never reported.
            if (t.firstSubmitTimestamp!=0 && t.firstSubmitTimestamp<t.frameStartTimestamp)
                return GpuEvidence.Contradictory;
            ulong complete=t.cpuTimeFrameComplete;
            if (complete==0) return GpuEvidence.Unbounded;
            if (complete<t.frameStartTimestamp || complete<t.firstSubmitTimestamp)
                return GpuEvidence.Contradictory;
            if (cpuFrequency==0) return GpuEvidence.Unbounded;
            // Allow one tick for timestamp quantization. Unity can synthesize
            // completion, so agreement alone does not prove GPU coverage.
            double envelopeMs=(complete-t.frameStartTimestamp+1d)*1000d/cpuFrequency;
            return t.gpuFrameTime<=envelopeMs ? GpuEvidence.Consistent : GpuEvidence.Contradictory;
        }

        internal bool Timing(in FrameTiming t,out double cpuMs,out double gpuMs)
        {
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            CountTiming(t);
#endif
            cpuMs=gpuMs=0;
            GpuTiming=GpuEvidence.Missing;
            if (t.frameStartTimestamp<=TimingStamp) return false;
            TimingStamp=t.frameStartTimestamp;
            // Unity 6000.7 Frame timing API counter reference: both thread
            // counters already exclude presentation waits. Total frame time
            // includes pacing. Never subtract the separate wait a second time.
            cpuMs=Math.Max(Work(t.cpuMainThreadFrameTime),Work(t.cpuRenderThreadFrameTime));
            GpuTiming=InspectGpu(t,cpuFrequency);
            if (GpuTiming is GpuEvidence.Consistent or GpuEvidence.Unbounded) gpuMs=t.gpuFrameTime;
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            switch (GpuTiming)
            {
                case GpuEvidence.Unbounded: gpuUnbounded++; break;
                case GpuEvidence.Consistent: gpuConsistent++; break;
                case GpuEvidence.Contradictory: gpuContradictory++; break;
                case GpuEvidence.Invalid: gpuInvalid++; break;
            }
#endif
            return cpuMs>0 || gpuMs>0;
        }

        internal void Present(ViewRig rig)
        {
            Trim=false; // More than one presentation can share a frame.
            if (disposed || frame==Time.frameCount) return;
            frame=Time.frameCount;
            // After disabling adaptation, restore the original target at the
            // next safe render point, even when both controllers are now off.
            if (!adaptive && mirrorWidth!=0) ResizeMirror(rig.DeckMirror);
            if (!adaptive && !memory) return;
            float dt=Time.unscaledDeltaTime;
            FrameTiming timing=default;
            if (samples!=null && ReadTiming(samples)) timing=samples[0];
            Pressure? read=null;
#if UNITY_STANDALONE_OSX && !UNITY_EDITOR
            if (monitor!=IntPtr.Zero && (!current || age+dt>=PollInterval))
            {
                CrossingPressureRead(monitor,out ulong bytes,out ulong advice,out int heat,out int warn,out int saving);
                read=new Pressure(frame,heat,bytes,advice,warn,saving);
            }
#endif
            Observe(dt,timing,Application.targetFrameRate,read);
            if (adaptive) ResizeMirror(rig.DeckMirror);
            if (Trim && Reclaim>=Stage.Inactive && !rig.Close.isActiveAndEnabled &&
                rig.Tactical.targetTexture!=rig.Inset && rig.Inset.IsCreated() && RenderTexture.active!=rig.Inset)
                rig.Inset.Release(); // Ridge has no inset viewer. No speculative recreation on recovery.
        }

#if UNITY_EDITOR || CROSSING_DIAGNOSTICS
        // The isolated Watch surface is fixed at admission. An older direct
        // frame can still sample it even after the reflected frame completes.
        internal static void RequireFixedMirror(int width,int height,int nextWidth,int nextHeight)
        {
            if(width<=0 || height<=0 || width!=nextWidth || height!=nextHeight)
                throw new InvalidOperationException("Watch cannot resize a reserved reflection surface.");
        }
#endif

        // RiverMirror.Prepare rebinds and renders this very frame. Never
        // reuse a previous eye, skip a reflection or modify the screen target.
        internal void ResizeMirror(Camera camera)
        {
            var target=camera.targetTexture;
            if (!target || target==RenderTexture.active || Camera.current!=null)
            {
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                throw new InvalidOperationException("Unresolved Watch reflection target.");
#else
                return;
#endif
            }
            if (mirrorWidth==0) { mirrorWidth=target.width; mirrorHeight=target.height; }
            int width=Mathf.CeilToInt(mirrorWidth*Reflection);
            int height=Mathf.CeilToInt(mirrorHeight*Reflection);
            if (!adaptive) mirrorWidth=mirrorHeight=0;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            RequireFixedMirror(target.width,target.height,width,height);
#else
            if (width==target.width && height==target.height) return;
            camera.enabled=false;
            camera.targetTexture=null;
            target.Release();
            target.width=width;
            target.height=height;
            camera.targetTexture=target;
#endif
        }

        // Only the redundant CPU copy of a completed public map upload is
        // disposable. Keep all GPU mips bound. The next changed survey uses
        // the original owner and generator to repopulate a writable texture.
        internal bool DropUpload(Texture2D? texture)
        {
            if (!Trim || Reclaim<Stage.Uploads || texture==null || !texture.isReadable) return false;
            texture.Apply(false,true);
            return true;
        }

        internal static void PrepareWrite(ref Texture2D? texture,List<Object> owner)
        {
            if (texture==null || texture.isReadable) return;
            if (!owner.Remove(texture)) throw new InvalidOperationException("Unowned public survey texture.");
            if (Application.isPlaying) Object.Destroy(texture);
            else Object.DestroyImmediate(texture);
            texture=null;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed=true;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            FlushSamples();
#endif
            CpuValid=GpuValid=current=Trim=false;
            GpuTiming=GpuEvidence.Missing;
            settings.PresentationChanged-=Configure;
            if (listening) { Application.lowMemory-=LowMemory; listening=false; }
#if UNITY_STANDALONE_OSX && !UNITY_EDITOR
            StopMonitor();
#endif
        }
    }
}
