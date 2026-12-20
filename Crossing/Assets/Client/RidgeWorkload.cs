#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using Object = UnityEngine.Object;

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
            internal void Update(double dt,bool high,bool low,int maximum)
            {
                if (high && Level < maximum)
                {
                    held=Math.Max(0,held)+dt;
                    if (held>=.5) { Level++; held=0; }
                }
                else if (low && Level>0)
                {
                    held=Math.Min(0,held)-dt;
                    if (held<=-3) { Level--; held=0; }
                }
                else held=0;
            }
        }

        private readonly bool adaptive, memory;
        private readonly float floor;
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
        private float Scale(int steps) => Math.Max(floor,1-.125f*steps);
        internal float Rain => Scale(Math.Max(Cpu,Math.Max(Gpu,Thermal)));
        internal float Foliage => Scale(Math.Max(0,Math.Max(Gpu,Thermal)-1));
        internal float Reflection => Scale(Math.Max(0,Gpu-1));

        internal RidgeWorkload(string[] args)
        {
            const string option="-ridge-workload";
            int index=Array.IndexOf(args,option);
            string mode=index<0 ? (Array.IndexOf(args,"-batchmode")<0 ? "both" : "fixed")
                : index+1<args.Length && index==Array.LastIndexOf(args,option) ? args[index+1] : "fixed";
            adaptive=mode is "adaptive" or "both";
            memory=mode is "memory" or "both";
            int i=Array.IndexOf(args,"-ridge-quality-floor");
            floor=i<0 ? .75f : i+1<args.Length && i==Array.LastIndexOf(args,"-ridge-quality-floor") &&
                int.TryParse(args[i+1],out int n) && n>=50 && n<=100
                ? n/100f : 1; // Ambiguous minimums keep reference quality.
        }

        internal static RidgeWorkload Open()
        {
            var control=new RidgeWorkload(Environment.GetCommandLineArgs());
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            Debug.Log($"Ridge workload adaptive={control.adaptive} memory={control.memory}");
#endif
            if (!control.adaptive && !control.memory) return control;
            if (control.adaptive && FrameTimingManager.IsFeatureEnabled()) control.samples=new FrameTiming[1];
            if (control.memory)
            {
                Application.lowMemory+=control.LowMemory;
                control.listening=true;
            }
#if UNITY_STANDALONE_OSX && !UNITY_EDITOR
            if (SystemInfo.graphicsDeviceType==UnityEngine.Rendering.GraphicsDeviceType.Metal)
                control.monitor=CrossingPressureStart();
#endif
            return control;
        }

#if UNITY_STANDALONE_OSX && !UNITY_EDITOR
        private IntPtr monitor;
        private double poll;
        private int thermal,warning;
        private ulong allocated,advice;
        [DllImport("CrossingWindow")] private static extern IntPtr CrossingPressureStart();
        [DllImport("CrossingWindow")] private static extern void CrossingPressureStop(IntPtr handle);
        [DllImport("CrossingWindow")] private static extern void CrossingPressureRead(IntPtr handle,
            out ulong bytes,out ulong recommended,out int heat,out int osWarning);
#endif

        internal void LowMemory() => lowMemory=4;

        // Ordinary and injected samples enter through the same controller.
        // Metal's recommendation is advisory and can be absent or zero.
        internal void Observe(double elapsed,double cpuMs,double gpuMs,int fps,int heat,
                              ulong bytes,ulong recommended,bool osWarning)
        {
            double dt=elapsed>0 && double.IsFinite(elapsed) ? Math.Min(.125,elapsed) : 0;
            if (adaptive)
            {
                double budget=fps>0 ? 1000d/fps : 0;
                bool valid=budget>0 && cpuMs>0 && gpuMs>0 && double.IsFinite(cpuMs) && double.IsFinite(gpuMs);
                bool cpuLimited=valid && cpuMs>1.08*budget && cpuMs>gpuMs;
                bool gpuLimited=valid && gpuMs>1.08*budget && gpuMs>=cpuMs;
                cpu.Update(dt,cpuLimited,valid && cpuMs<.85*budget,2);
                gpu.Update(dt,gpuLimited,valid && gpuMs<.85*budget,3);
                hot.Update(dt,heat>=2,heat==0,3);
            }
            if (!memory) return;
            double ratio=recommended>0 ? (double)bytes/recommended : 0;
            bool high=osWarning || lowMemory>0 || ratio>=.9;
            lowMemory=Math.Max(0,lowMemory-dt);
            pressure.Update(dt,high,!high && ratio<.7,(int)Stage.Uploads);
            trim=Math.Max(0,trim-dt);
            Trim=high && trim<=0;
            if (Trim) trim=.25; // Bound destruction and upload work during a long warning.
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
            if ((!adaptive && !memory) || frame==Time.frameCount) return;
            frame=Time.frameCount;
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
                CrossingPressureRead(monitor,out allocated,out advice,out thermal,out warning);
                poll=.25;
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
        private void ResizeMirror(Camera camera)
        {
            var target=camera.targetTexture;
            if (!target || target==RenderTexture.active || Camera.current!=null) return;
            if (mirrorWidth==0) { mirrorWidth=target.width; mirrorHeight=target.height; }
            int width=Mathf.CeilToInt(mirrorWidth*Reflection);
            int height=Mathf.CeilToInt(mirrorHeight*Reflection);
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
            if (listening) { Application.lowMemory-=LowMemory; listening=false; }
#if UNITY_STANDALONE_OSX && !UNITY_EDITOR
            if (monitor!=IntPtr.Zero) { CrossingPressureStop(monitor); monitor=IntPtr.Zero; }
#endif
        }
    }
}
