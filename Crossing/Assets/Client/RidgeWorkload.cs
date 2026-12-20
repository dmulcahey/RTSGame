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

        // Seconds of consecutive evidence. Cap the contribution from a
        // single hitch and never turn missing samples into idle headroom.
        private struct Band
        {
            internal int Level;
            private double held;
            internal void Configure(int maximum)
            {
                Level=Math.Min(Level,maximum);
                held=0;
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

        private readonly Local settings;
        private readonly bool live;
        private bool adaptive, memory, disposed;
        private Band cpu,gpu,hot,pressure;
        private FrameTiming[]? samples;
        private ulong previous;
        private int frame=-1;
        private double trim,lowMemory;
        private bool listening;
        private int mirrorWidth,mirrorHeight;

        internal int Cpu => cpu.Level;
        internal int Gpu => gpu.Level;
        internal int Thermal => hot.Level;
        internal Stage Reclaim => (Stage)pressure.Level;
        internal bool Trim { get; private set; }
        internal bool Speculate => Reclaim==Stage.Normal;
        // No reduction of unit detail, aperture masks, foreground geometry,
        // the command camera's resolution or the configured combat cues.
        private float Scale(int steps) => Math.Max(settings[Local.QualityFloor]/100f,1-settings[Local.QualityStep]*steps/1000f);
        internal float Rain => Scale(Math.Max(Cpu,Math.Max(Gpu,Thermal)));
        internal float Foliage => Scale(Math.Max(0,Math.Max(Gpu,Thermal)-settings[Local.FoliageGrace]));
        internal float Reflection => Scale(Math.Max(0,Gpu-settings[Local.MirrorGrace]));

        internal RidgeWorkload(Local settings,bool live=false)
        {
            this.settings=settings;
            this.live=live;
            Configure();
            settings.PresentationChanged+=Configure;
        }

        internal static RidgeWorkload Open(Local settings)
        {
            var control=new RidgeWorkload(settings,true);
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            Debug.Log($"Ridge workload adaptive={control.adaptive} memory={control.memory}");
#endif
            return control;
        }

        private void Configure()
        {
            int mode=settings[Local.Workload];
            adaptive=(mode&1)!=0;
            memory=(mode&2)!=0;
            cpu.Configure(adaptive ? settings[Local.CpuSteps] : 0);
            gpu.Configure(adaptive ? settings[Local.GpuSteps] : 0);
            hot.Configure(adaptive ? settings[Local.ThermalSteps] : 0);
            pressure.Configure(memory ? (int)Stage.Uploads : 0);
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
            poll=0;
            if (!adaptive && !memory) StopMonitor();
            else if (monitor==IntPtr.Zero && SystemInfo.graphicsDeviceType==UnityEngine.Rendering.GraphicsDeviceType.Metal)
                monitor=CrossingPressureStart();
#endif
        }

#if UNITY_STANDALONE_OSX && !UNITY_EDITOR
        private IntPtr monitor;
        private double poll;
        private int thermal,warning,lowPower,pressureFrame=-1;
        private ulong allocated,advice;
        private void StopMonitor()
        {
            if (monitor!=IntPtr.Zero) { CrossingPressureStop(monitor); monitor=IntPtr.Zero; }
            thermal=warning=lowPower=0;
            pressureFrame=-1;
            allocated=advice=0;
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
#if UNITY_STANDALONE_OSX && !UNITY_EDITOR
            if (pressureFrame<0 || pressureFrame>sample.frame) return;
            sample.pressureSampled=true;
            sample.pressureFrame=pressureFrame;
            sample.thermalState=thermal;
            sample.lowPower=lowPower!=0;
            sample.memoryWarning=warning!=0;
            sample.metalAllocated=allocated;
            sample.metalRecommended=advice;
#endif
        }

        internal void LowMemory()
        {
            if (memory && !disposed) lowMemory=settings[Local.MemoryHold]/1000d;
        }

        // Ordinary and injected samples enter through the same controller.
        // Metal's recommendation is advisory and can be absent or zero.
        internal void Observe(double elapsed,double cpuMs,double gpuMs,int fps,int heat,
                              ulong bytes,ulong recommended,bool osWarning)
        {
            if (disposed) return;
            double dt=elapsed>0 && double.IsFinite(elapsed) ? Math.Min(settings[Local.SampleCap]/1000d,elapsed) : 0;
            if (adaptive)
            {
                double budget=fps>0 ? 1000d/fps : 0;
                bool valid=budget>0 && cpuMs>0 && gpuMs>0 && double.IsFinite(cpuMs) && double.IsFinite(gpuMs);
                double highMs=settings[Local.OverBudget]/100d*budget, lowMs=settings[Local.UnderBudget]/100d*budget;
                bool cpuLimited=valid && cpuMs>highMs && cpuMs>gpuMs;
                bool gpuLimited=valid && gpuMs>highMs && gpuMs>=cpuMs;
                cpu.Update(settings,dt,cpuLimited,valid && cpuMs<lowMs,settings[Local.CpuSteps]);
                gpu.Update(settings,dt,gpuLimited,valid && gpuMs<lowMs,settings[Local.GpuSteps]);
                hot.Update(settings,dt,heat>=settings[Local.ThermalHigh],heat<=settings[Local.ThermalLow],settings[Local.ThermalSteps]);
            }
            if (!memory) return;
            double ratio=recommended>0 ? (double)bytes/recommended : 0;
            bool high=osWarning || lowMemory>0 || ratio>=settings[Local.MemoryHigh]/100d;
            lowMemory=Math.Max(0,lowMemory-dt);
            pressure.Update(settings,dt,high,!high && ratio<settings[Local.MemoryLow]/100d,(int)Stage.Uploads);
            trim=Math.Max(0,trim-dt);
            Trim=high && trim<=0;
            if (Trim) trim=settings[Local.TrimInterval]/1000d; // Bound destruction and upload work during a long warning.
        }

        internal bool Timing(in FrameTiming t,out double main,out double render)
        {
            main=render=0;
            if (t.frameStartTimestamp==0 || t.frameStartTimestamp<=previous) return false;
            previous=t.frameStartTimestamp;
            // cpuFrameTime includes pacing. Use active thread times only.
            main=Math.Max(t.cpuMainThreadFrameTime-t.cpuMainThreadPresentWaitTime,t.cpuRenderThreadFrameTime);
            render=t.gpuFrameTime;
            return true;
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
            double cpuMs=0,gpuMs=0;
            if (samples!=null)
            {
                FrameTimingManager.CaptureFrameTimings();
                if (FrameTimingManager.GetLatestTimings(1,samples)==1) Timing(samples[0],out cpuMs,out gpuMs);
            }
#if UNITY_STANDALONE_OSX && !UNITY_EDITOR
            poll-=dt;
            if (monitor!=IntPtr.Zero && poll<=0)
            {
                CrossingPressureRead(monitor,out allocated,out advice,out thermal,out warning,out lowPower);
                pressureFrame=frame;
                poll=settings[Local.PressurePoll]/1000d;
            }
            Observe(dt,cpuMs,gpuMs,Application.targetFrameRate,thermal,allocated,advice,warning!=0);
#else
            Observe(dt,cpuMs,gpuMs,Application.targetFrameRate,0,0,0,false);
#endif
            if (adaptive) ResizeMirror(rig.DeckMirror);
            if (Trim && Reclaim>=Stage.Inactive && !rig.Close.isActiveAndEnabled &&
                rig.Tactical.targetTexture!=rig.Inset && rig.Inset.IsCreated() && RenderTexture.active!=rig.Inset)
                rig.Inset.Release(); // Ridge has no inset viewer. No speculative recreation on recovery.
        }

        // RiverMirror.Prepare rebinds and renders this very frame. Never
        // reuse a previous eye, skip a reflection or modify the screen target.
        internal void ResizeMirror(Camera camera)
        {
            var target=camera.targetTexture;
            if (!target || target==RenderTexture.active || Camera.current!=null) return;
            if (mirrorWidth==0) { mirrorWidth=target.width; mirrorHeight=target.height; }
            int width=Mathf.CeilToInt(mirrorWidth*Reflection);
            int height=Mathf.CeilToInt(mirrorHeight*Reflection);
            if (!adaptive) mirrorWidth=mirrorHeight=0;
            if (width==target.width && height==target.height) return;
            camera.enabled=false;
            camera.targetTexture=null;
            target.Release();
            target.width=width;
            target.height=height;
            camera.targetTexture=target;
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
            settings.PresentationChanged-=Configure;
            if (listening) { Application.lowMemory-=LowMemory; listening=false; }
#if UNITY_STANDALONE_OSX && !UNITY_EDITOR
            StopMonitor();
#endif
        }
    }
}
