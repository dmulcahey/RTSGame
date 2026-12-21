#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
#nullable enable
using System;
using System.Collections;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;

namespace Crossing
{
    // Tags observe whichever Unity command buffer is current at each edge.
    // Multiple cameras or polls can share one. These are neither per-pass
    // timings nor proof of whole-frame coverage or on-screen presentation.
    internal sealed class GpuClock : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Reply
        {
            internal ulong serial, buffer, registry, thread;
            internal double eventHost, start, end, complete;
            internal int result, status, error, unityQueue, mainThread, encoder;
            internal ulong cpuNs;
            internal uint load, threads, gpuRounds, cpuRounds, first, last, cpuHash, reserved;
        }
        [DllImport("CrossingWindow")] private static extern IntPtr CrossingGpuEvent(out int token, int size, out int capacity);
        [DllImport("CrossingWindow")] private static extern int CrossingGpuReserve(ulong serial, out double host);
        [DllImport("CrossingWindow")] private static extern int CrossingGpuRead(ulong serial, out Reply reply);

        [Serializable] private sealed class Info
        {
            public string build=Application.buildGUID, unity=Application.unityVersion,
                api=SystemInfo.graphicsDeviceType.ToString(), device=SystemInfo.graphicsDeviceName,
                driver=SystemInfo.graphicsDeviceVersion, mode=SystemInfo.renderingThreadingMode.ToString(),
                plugin="unavailable", target="Watch RenderTexture", format="",
                presentation="unobserved", coverage="camera request boundaries only";
            public bool requested=true, sealedTrace=false, triplet=false;
            public int ring, renderWidth, renderHeight, pending;
            public long events, polls, mirrors, failed;
        }

        private struct Tag
        {
            internal ulong serial;
            internal int frame, cycle, poll, width, height;
            internal bool primary, after;
            internal double issued;
            internal Reply row;
        }

        private readonly Camera lens, mirror;
        private readonly string folder;
        private readonly Info info;
        private readonly CommandBuffer command;
        private readonly IntPtr callback;
        private readonly int token;
        private readonly Tag[] pending;
        private readonly BlockingCollection<Tag> completed;
        private readonly Task writer;
        private int head, count, cycle, poll;

        internal static GpuClock? Open(string folder, Camera lens, Camera mirror)
        {
            string? control=Environment.GetEnvironmentVariable("CROSSING_GPU_CONTROL");
            bool requested=Environment.GetEnvironmentVariable("CROSSING_GPU_TAGS")=="1";
            if (control!=null && (!requested || control!="triplet" || !Application.isBatchMode))
                throw new InvalidOperationException("Use the triplet control only with tagged offscreen Watch.");
            if (!requested) return null;
            var target=lens.targetTexture;
            var info=new Info { triplet=control!=null, renderWidth=target.width, renderHeight=target.height, format=target.graphicsFormat.ToString() };
            try
            {
                var callback=CrossingGpuEvent(out int token, Marshal.SizeOf<Reply>(), out info.ring);
                if (callback==IntPtr.Zero || info.ring<=0)
                    throw new InvalidOperationException("Metal command buffer diagnostics unavailable in this player.");
                info.plugin="IUnityGraphicsMetalV2";
                return new GpuClock(folder,lens,mirror,info,callback,token);
            }
            catch
            {
                File.WriteAllText(Path.Combine(folder,"gpu-info.json"),JsonUtility.ToJson(info));
                throw;
            }
        }

        private GpuClock(string folder, Camera lens, Camera mirror, Info info, IntPtr callback, int token)
        {
            this.folder=folder;
            this.lens=lens;
            this.mirror=mirror;
            this.info=info;
            this.callback=callback;
            this.token=token;
            // One outstanding tag per native slot. The CSV worker owns only
            // completed values, with bounded backlog independent of run length.
            pending=new Tag[info.ring];
            completed=new BlockingCollection<Tag>(info.ring);
            command=new CommandBuffer { name="Watch GPU tag" };
            writer=Task.Run(Write);
        }

        internal void Begin(int cycle, int poll)
        {
            Drain();
            this.cycle=cycle;
            this.poll=poll;
            info.polls++;
        }

        internal void Mark(Camera camera, bool after)
        {
            if (camera!=lens && camera!=mirror) throw new InvalidDataException("Unidentified Watch camera.");
            if (count==pending.Length) throw new InvalidDataException("Metal clock completion ring full.");
            ref var t=ref pending[(head+count)%pending.Length];
            var target=camera.targetTexture;
            t=new Tag { serial=(ulong)info.events+1, frame=Time.frameCount, cycle=cycle, poll=poll,
                primary=camera==lens, after=after, width=target.width, height=target.height };
            if (CrossingGpuReserve(t.serial,out t.issued)!=1)
                throw new InvalidDataException("Metal clock serial still in use.");
            count++;
            info.events++;
            if (!t.primary && !after) info.mirrors++;
            command.Clear();
            // In the explicit sensitivity test only, record one known workload
            // at the primary after edge. Every ordering occurs once per rotation.
            const string rotation="123231312132321213"; // 1 reference, 2 GPU, 3 CPU
            int load=info.triplet && t.primary && after?rotation[poll%rotation.Length]-'0':0;
            command.IssuePluginEventAndData(callback,token+load,new IntPtr((long)t.serial));
            Graphics.ExecuteCommandBuffer(command);
        }

        private void Drain()
        {
            if (writer.IsFaulted) writer.GetAwaiter().GetResult();
            while (count>0)
            {
                ref var t=ref pending[head];
                int phase=CrossingGpuRead(t.serial,out var result);
                if (phase is >=1 and <=3) return;
                if (phase!=4 || result.serial!=t.serial)
                    throw new InvalidDataException("Stale Metal clock ticket.");
                t.row=result;
                if (result.result!=1 || result.unityQueue!=1) info.failed++;
                if (!completed.TryAdd(t)) throw new InvalidDataException("Metal clock writer backlog full.");
                head=(head+1)%pending.Length;
                count--;
            }
        }

        private void Write()
        {
            using var output=new StreamWriter(Path.Combine(folder,"metal.csv"),false);
            string controls=info.triplet?",load,threads,gpuRounds,cpuRounds,cpuNs,first,last,cpuHash":"";
            output.WriteLine("serial,name,stage,i,frame,camera,edge,width,height,phase,result,issued,event,buffer,registry,thread,mainThread,unityQueue,encoder,status,error,gpuStart,gpuEnd,complete"+controls);
            foreach (var t in completed.GetConsumingEnumerable())
            {
                var r=t.row;
                string stage=t.cycle==0?"settle":"sample", camera=t.primary?"primary":"mirror", edge=t.after?"after":"before";
                string sample=info.triplet?FormattableString.Invariant($",{r.load},{r.threads},{r.gpuRounds},{r.cpuRounds},{r.cpuNs},{r.first},{r.last},{r.cpuHash}"):"";
                output.WriteLine(FormattableString.Invariant($"{t.serial},cycle{t.cycle},{stage},{t.poll},{t.frame},{camera},{edge},{t.width},{t.height},4,{r.result},{t.issued:R},{r.eventHost:R},{r.buffer},{r.registry},{r.thread},{r.mainThread},{r.unityQueue},{r.encoder},{r.status},{r.error},{r.start:R},{r.end:R},{r.complete:R}{sample}"));
            }
        }

        // The last tags can finish after Watch has stopped updating. Yield
        // outside all timed cycles and let Unity submit its outstanding work.
        internal IEnumerable Finish(int timeout)
        {
            double deadline=Time.realtimeSinceStartupAsDouble+timeout;
            while (count>0)
            {
                Drain();
                if (count==0) break;
                if (Time.realtimeSinceStartupAsDouble>=deadline)
                    throw new TimeoutException("Outstanding Watch command buffers.");
                yield return null;
            }
            if (info.events==0 || info.failed!=0 || info.events!=2*(info.polls+info.mirrors))
                throw new InvalidDataException("Incomplete Metal command buffer evidence.");
            info.sealedTrace=true;
        }

        public void Dispose()
        {
            // Also runs when CheckedWatch closes an interrupted iterator.
            // Callbacks retain only native slots, never managed output storage.
            bool written=false;
            try
            {
                completed.CompleteAdding();
                writer.GetAwaiter().GetResult();
                written=true;
            }
            finally
            {
                command.Release();
                completed.Dispose();
                info.pending=count;
                info.sealedTrace &= written;
                File.WriteAllText(Path.Combine(folder,"gpu-info.json"),JsonUtility.ToJson(info));
            }
        }
    }
}
#endif
