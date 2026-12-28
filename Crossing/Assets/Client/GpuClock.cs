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
using Unity.Profiling;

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
            internal ulong firstTick, lastTick, anchorGpu, anchorCpu, anchorLowNs, anchorHighNs, signpost;
            internal uint witness;
            internal int probe;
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
            public long events, polls, mirrors, failed, frameEdges, probeBegins, probeEnds;
            public string frameScope="Watch update through end of frame on Unity Metal queue";
            public string riverDigest="";
            public int riverTurns,riverPairs,unavailableEdges;
            internal string Prefix=>riverTurns==0 ? "" : "river-";
        }

        private struct Tag
        {
            internal ulong serial;
            internal int frame, cycle, poll, width, height;
            internal bool primary, after, boundary;
            internal long cameras, setPass, allocated, memory;
            internal int ordered, tick;
            internal double issued;
            internal Reply row;
        }

        private readonly Camera lens, mirror;
        private readonly RidgeField field;
        private readonly string folder;
        private readonly Info info;
        private readonly CommandBuffer command;
        private readonly IntPtr callback;
        private readonly int token;
        private readonly Tag[] pending;
        private readonly BlockingCollection<Tag> completed;
        private readonly Task writer;
        private int head, count, cycle, poll;
        private int frame=-1, order, tick;
        private Camera? expected, rendering;
        private bool tail, disposed;
        private string? failure;
        private ProfilerRecorder setPass, allocated, memory;
        // Turn indexes the camera path (zero is settle). Only actual mirrors
        // increment the dense native ticket and completed-pair counters.
        private int pairedFrame=-1, riverTurn;
        internal bool VariableMirror=>RidgeField.VariableMirror(info.riverDigest);
        internal bool River=>info.riverTurns>0;

        // Private landmark route only. The launcher owns the exclusive
        // measurement lease and the ordinary player stop. The still path
        // does not open a plugin or emit tags. These brackets include idle
        // and synchronization on Unity's queue, not exclusive GPU busy time.
        internal static GpuClock? OpenRiver(string folder,RidgeField field)
        {
            string? key=Environment.GetEnvironmentVariable("CROSSING_WATCH_RIVER_QUEUE");
            string? tags=Environment.GetEnvironmentVariable("CROSSING_GPU_TAGS");
            if((tags!=null && tags!="0") || Environment.GetEnvironmentVariable("CROSSING_GPU_CONTROL")!=null)
                throw new InvalidOperationException("Landscape does not accept general GPU tags.");
            if(key==null) return null;
            var digest=Environment.GetEnvironmentVariable("CROSSING_WATCH_LANDSCAPE_SHA256");
            if(key!="queue-v1" || !Application.isBatchMode ||
                SystemInfo.graphicsDeviceType!=GraphicsDeviceType.Metal ||
                Environment.GetEnvironmentVariable("CROSSING_WATCH_LANDSCAPE")==null || digest==null || digest.Length!=64)
                throw new InvalidOperationException("Unbound private river queue request.");
            // The landscape owner validates this digest against both the
            // actual camera file and the approved map before the first draw.
            var water=field.EffectMirror.targetTexture;
            var info=new Info {
                riverDigest=digest, riverTurns=(digest==RidgeField.ConfluenceDigest || RidgeField.VariableMirror(digest)) ? RidgeField.ConfluenceCount+1 : 2,
                frameScope="Watch river mirror request on Unity Metal queue", coverage="mirror request only",
                target="Watch river RenderTexture", renderWidth=water.width,renderHeight=water.height,
                format=water.graphicsFormat.ToString()
            };
            return OpenTrace(folder,field,info);
        }

        internal static GpuClock? Open(string folder, RidgeField field)
        {
            string? control=Environment.GetEnvironmentVariable("CROSSING_GPU_CONTROL");
            bool requested=Environment.GetEnvironmentVariable("CROSSING_GPU_TAGS")=="1";
            if (control!=null && (!requested || control!="triplet" || !Application.isBatchMode))
                throw new InvalidOperationException("Use the triplet control only with tagged offscreen Watch.");
            if (!requested) return null;
            var target=field.Lens.targetTexture;
            var info=new Info { triplet=control!=null, renderWidth=target.width, renderHeight=target.height, format=target.graphicsFormat.ToString() };
            return OpenTrace(folder,field,info);
        }

        private static GpuClock OpenTrace(string folder,RidgeField field,Info info)
        {
            if(!field.Lens || !field.EffectMirror || field.Lens==field.EffectMirror)
                throw new InvalidDataException("Watch GPU lenses must be distinct.");
            try
            {
                var callback=CrossingGpuEvent(out int token, Marshal.SizeOf<Reply>(), out info.ring);
                if(callback==IntPtr.Zero || info.ring<=0 || info.ring<4*info.riverTurns)
                    throw new InvalidOperationException("Metal command buffer diagnostics unavailable in this player.");
                info.plugin="IUnityGraphicsMetalV2";
                return new GpuClock(folder,field,info,callback,token);
            }
            catch
            {
                File.WriteAllText(Path.Combine(folder,info.Prefix+"gpu-info.json"),JsonUtility.ToJson(info));
                throw;
            }
        }

        private GpuClock(string folder, RidgeField field, Info info, IntPtr callback, int token)
        {
            this.folder=folder;
            this.field=field;
            lens=field.Lens;
            mirror=field.EffectMirror;
            this.info=info;
            this.callback=callback;
            this.token=token;
            // One outstanding tag per native slot. The CSV worker owns only
            // completed values, with bounded backlog independent of run length.
            int capacity=River ? 4*info.riverTurns : info.ring;
            pending=new Tag[capacity];
            completed=new BlockingCollection<Tag>(capacity);
            command=new CommandBuffer { name="Watch GPU tag" };
            if(!info.triplet)
            {
                // A recorder can be absent on a particular player. These are
                // latest observations only, never a GPU source-frame clock.
                if(!River)
                {
                    setPass=ProfilerRecorder.StartNew(ProfilerCategory.Render,"SetPass Calls Count");
                    allocated=ProfilerRecorder.StartNew(ProfilerCategory.Memory,"GC Allocated In Frame");
                    memory=ProfilerRecorder.StartNew(ProfilerCategory.Memory,"Total Used Memory");
                }
                RenderPipelineManager.beginCameraRendering+=Starting;
                RenderPipelineManager.endCameraRendering+=Rendered;
            }
            writer=Task.Run(Write);
        }

        internal void OpenMirror(Camera camera,Camera direct)
        {
            if(!River || camera!=mirror || direct!=lens || !mirror.isActiveAndEnabled ||
                info.polls!=info.riverPairs || riverTurn>=info.riverTurns || pairedFrame>=Time.frameCount)
                throw new InvalidDataException("Unbound or repeated mirror turn.");
            Begin(riverTurn==0 ? 0 : 1,riverTurn);
            Mark(mirror,false);
        }

        internal void CloseMirror(Camera camera)
        {
            if(!River || camera!=mirror || order!=2 || failure!=null || info.probeBegins!=0 || info.probeEnds!=0)
                throw new InvalidDataException(failure ?? "Missing or repeated mirror callback.");
            Mark(mirror,true);
            tick=0;
            Issue(null,true);
            pairedFrame=frame;
            frame=-1;
        }

        internal void ConfirmRiverPair(Camera direct,Camera reflected,bool submitted)
        {
            // Watch validated every requested camera callback and queued its
            // witness. A dry turn has no clock edges, including a dry settle.
            if(!River || direct!=lens || reflected!=mirror || submitted!=mirror.isActiveAndEnabled ||
                riverTurn>=info.riverTurns || frame!=-1 || expected!=null || rendering!=null || failure!=null ||
                (submitted ? pairedFrame!=Time.frameCount :
                    !VariableMirror || pairedFrame>=Time.frameCount ||
                    RidgeField.MirrorRequired(info.riverDigest,Math.Max(0,riverTurn-1))) ||
                info.polls!=info.riverPairs+(submitted ? 1 : 0) || info.frameEdges!=2*info.polls ||
                info.mirrors!=info.polls || info.events!=2*info.polls)
                throw new InvalidDataException("Missing paired river presentation.");
            if(submitted) info.riverPairs++;
            pairedFrame=Time.frameCount;
            riverTurn++;
        }

        internal void Begin(int cycle, int poll)
        {
            Drain();
            this.cycle=cycle;
            this.poll=poll;
            info.polls++;
            if (info.triplet) return;
            if(frame!=-1) throw new InvalidDataException("Overlapping Watch GPU frames.");
            frame=Time.frameCount;
            order=0;
            tick=-1;
            Issue(null,false);
        }

        // A cold survey draws the static environment into cubemaps inside
        // LateUpdate, before either explicit request. Count those callbacks
        // inside the frame without crediting a probe as a gameplay lens.
        private bool Probe(Camera camera) => order==0 && !tail && expected==null &&
            camera!=lens && camera!=mirror && field.ProbeCapture==camera;

        private void Unexpected(string edge, Camera camera)
        {
            failure??=$"Watch camera {edge} out of order: {camera.name} ({camera.cameraType}), "+
                $"frame={frame} order={order} expected={expected?.name} rendering={rendering?.name} "+
                $"probe={field.ProbeCapture?.name} tail={tail}.";
        }

        private void Starting(ScriptableRenderContext context,Camera camera)
        {
            if(frame!=Time.frameCount) return;
            if(rendering!=null) Unexpected("begin",camera);
            if(Probe(camera)) info.probeBegins++;
            else if(expected!=camera) Unexpected("begin",camera);
            rendering=camera;
        }

        private void Rendered(ScriptableRenderContext context,Camera camera)
        {
            if(frame!=Time.frameCount) return;
            if(rendering!=camera) Unexpected("end",camera);
            rendering=null;
            if(Probe(camera)) { info.probeEnds++; return; }
            if(expected!=camera) Unexpected("end",camera);
            expected=null;
            order=order*10+(camera==lens?1:2);
        }

        internal void Mark(Camera camera, bool after)
        {
            if (camera!=lens && camera!=mirror) throw new InvalidDataException("Unidentified Watch camera.");
            if(!info.triplet)
            {
                if(frame!=Time.frameCount || expected!=null || rendering!=null || tail)
                    throw new InvalidDataException("Incomplete Watch camera callback.");
                if(!after) expected=camera;
            }
            Issue(camera,after);
        }

        // Queue after the camera owners' frame-tail callbacks. Retain
        // subscriptions across the yield to detect any later context.
        internal async void CloseFrame(int at)
        {
            if(info.triplet) return;
            tail=true;
            tick=at;
            try
            {
                await Awaitable.EndOfFrameAsync(Application.exitCancellationToken);
                if(disposed) return;
                if(Time.frameCount!=frame || expected!=null || rendering!=null || order is not (1 or 12 or 21))
                    throw new InvalidDataException("Missing or late Watch frame tail.");
                Issue(null,true);
            }
            catch(Exception error) { failure??=error.Message; }
            finally { tail=false; }
        }

        internal void CheckFrame()
        {
            if(info.triplet) return;
            if(failure!=null || info.probeBegins!=info.probeEnds || tail || frame<0 || frame>=Time.frameCount || info.frameEdges!=2*info.polls)
                throw new InvalidDataException(failure ?? $"Watch GPU frame did not close. " +
                    $"frame={frame} now={Time.frameCount} tail={tail} order={order} polls={info.polls} " +
                    $"edges={info.frameEdges} probes={info.probeBegins}/{info.probeEnds}");
            frame=-1;
        }

        private static long Latest(ProfilerRecorder recorder) =>
            recorder.Valid && recorder.Count>0 ? recorder.LastValue : -1;

        private void Issue(Camera? camera,bool after)
        {
            if (count==pending.Length) throw new InvalidDataException("Metal clock completion ring full.");
            ref var t=ref pending[(head+count)%pending.Length];
            bool boundary=camera==null;
            var target=(camera ?? lens).targetTexture;
            t=new Tag { serial=(ulong)(info.events+info.frameEdges)+1, frame=Time.frameCount, cycle=cycle, poll=poll,
                primary=camera==lens, after=after, width=target.width, height=target.height, boundary=boundary,
                ordered=order, tick=tick };
            if (CrossingGpuReserve(t.serial,out t.issued)!=1)
                throw new InvalidDataException("Metal clock serial still in use.");
            count++;
            if(boundary)
            {
                info.frameEdges++;
                if(after && !River)
                {
                    t.setPass=Latest(setPass);
                    t.allocated=Latest(allocated);
                    t.memory=Latest(memory);
                }
                else if(River) t.setPass=t.allocated=t.memory=-1;
            }
            else
            {
                info.events++;
                if (!t.primary && !after) info.mirrors++;
            }
            t.cameras=info.events;
            command.Clear();
            const string rotation="123231312132321213"; // 1 reference, 2 GPU, 3 CPU
            int load=boundary ? (after?5:4) : info.triplet && t.primary && after?rotation[poll%rotation.Length]-'0':0;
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
                if(River && t.boundary && result.probe!=1) info.unavailableEdges++;
                if (!completed.TryAdd(t)) throw new InvalidDataException("Metal clock writer backlog full.");
                head=(head+1)%pending.Length;
                count--;
            }
        }

        private void Write()
        {
            using var output=new StreamWriter(Path.Combine(folder,info.Prefix+"metal.csv"),false);
            using var frames=info.triplet?null:new StreamWriter(Path.Combine(folder,info.Prefix+"frame-gpu.csv"),false);
            frames?.WriteLine("ticket,cycle,i,frame,edge,tick,cameras,order,result,status,error,unityQueue,buffer,registry,issued,event,gpuStart,gpuEnd,complete,probe,firstTick,lastTick,anchorGpu,anchorCpu,anchorLowNs,anchorHighNs,witness,signpost,setPass,allocated,memory");
            string controls=info.triplet?",load,threads,gpuRounds,cpuRounds,cpuNs,first,last,cpuHash":"";
            output.WriteLine("serial,name,stage,i,frame,camera,edge,width,height,phase,result,issued,event,buffer,registry,thread,mainThread,unityQueue,encoder,status,error,gpuStart,gpuEnd,complete"+controls);
            foreach (var t in completed.GetConsumingEnumerable())
            {
                var r=t.row;
                string stage=t.cycle==0?"settle":"sample", camera=t.primary?"primary":"mirror", edge=t.after?"after":"before";
                if(t.boundary)
                {
                    frames!.WriteLine(FormattableString.Invariant($"{t.serial},{t.cycle},{t.poll},{t.frame},{r.load},{t.tick},{t.cameras},{t.ordered},{r.result},{r.status},{r.error},{r.unityQueue},{r.buffer},{r.registry},{t.issued:R},{r.eventHost:R},{r.start:R},{r.end:R},{r.complete:R},{r.probe},{r.firstTick},{r.lastTick},{r.anchorGpu},{r.anchorCpu},{r.anchorLowNs},{r.anchorHighNs},{r.witness},{r.signpost},{t.setPass},{t.allocated},{t.memory}"));
                    continue;
                }
                string sample=info.triplet?FormattableString.Invariant($",{r.load},{r.threads},{r.gpuRounds},{r.cpuRounds},{r.cpuNs},{r.first},{r.last},{r.cpuHash}"):"";
                output.WriteLine(FormattableString.Invariant($"{t.cameras},cycle{t.cycle},{stage},{t.poll},{t.frame},{camera},{edge},{t.width},{t.height},4,{r.result},{t.issued:R},{r.eventHost:R},{r.buffer},{r.registry},{r.thread},{r.mainThread},{r.unityQueue},{r.encoder},{r.status},{r.error},{r.start:R},{r.end:R},{r.complete:R}{sample}"));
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
            if(River && (frame!=-1 || riverTurn!=info.riverTurns || info.polls!=info.riverPairs ||
                info.frameEdges!=2*info.polls || info.mirrors!=info.polls || failure!=null))
                throw new InvalidDataException(failure ?? "Incomplete river queue trace.");
            if (info.events==0 || info.failed!=0 || info.events!=2*(River ? info.mirrors : info.polls+info.mirrors))
                throw new InvalidDataException("Incomplete Metal command buffer evidence.");
            info.sealedTrace=true;
        }

        public void Dispose()
        {
            if(disposed) return;
            // Also runs when CheckedWatch closes an interrupted iterator.
            // Callbacks retain only native slots, never managed output storage.
            disposed=true;
            if(!info.triplet)
            {
                RenderPipelineManager.beginCameraRendering-=Starting;
                RenderPipelineManager.endCameraRendering-=Rendered;
                if(!River)
                {
                    setPass.Dispose();
                    allocated.Dispose();
                    memory.Dispose();
                }
            }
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
                File.WriteAllText(Path.Combine(folder,info.Prefix+"gpu-info.json"),JsonUtility.ToJson(info));
            }
        }
    }
}
#endif
