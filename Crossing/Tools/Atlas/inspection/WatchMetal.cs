// Installed only in the offscreen Watch client. Use the same camera history and
// Unity MetalFX execution path. Preserve every input before comparing outputs.
#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering.Universal.Internal;
namespace Crossing
{
    using System.Runtime.InteropServices;
    using UnityEngine.Experimental.Rendering;
    using UnityEngine.Rendering;
    using UnityEngine.Rendering.RenderGraphModule;
    using UnityEngine.Rendering.Universal;

    internal sealed partial class DuelDesk
    {
        // Functional held replay only. The compute verifier still checks every
        // generated bin. These controls instead remove one family's consumer
        // and read back the actual lens targets and URP main-light shadow maps.
        private sealed class WalkerPasses : ScriptableRenderPass, RidgeCompany.IWalkerPasses, IDisposable
        {
            [Serializable] private sealed class Surface
            {
                public string status="missing", format="", sha="";
                public int width, height;
            }
            [Serializable] private sealed class Row
            {
                public string shot="", plan="", family="", sweeps="", poses="";
                public int frame, omit;
                public ulong session, sequence;
                public string[] cameras=new string[2], transforms=new string[2];
                public int[] generated=new int[4], submitted=new int[4];
                public Surface[] images={new(),new(),new(),new()};
                public long witnesses, verified, markers, pending;
            }
            private sealed class Copy
            {
                internal WalkerPasses owner=null!;
                internal int lens;
                internal TextureHandle depth;
            }
            private readonly string directory,shot,plan;
            private readonly RidgeCompany.MeshFamily family;
            private readonly Camera?[] lenses=new Camera?[2];
            private readonly RenderTexture?[] shadows=new RenderTexture?[2];
            private GraphicsBuffer.IndirectDrawIndexedArgs[] args=Array.Empty<GraphicsBuffer.IndirectDrawIndexedArgs>();
            private readonly CopyDepthPass? depth;
            private RidgeCompany.MetalDiagnostics before;
            private Row row=null!;
            private bool armed;

            internal WalkerPasses(string folder,string shot,string plan)
            {
                this.shot=shot;
                this.plan=plan;
                var requested=Environment.GetEnvironmentVariable("CROSSING_WATCH_WALKER_FAMILY");
                if (!Enum.TryParse(requested,out family) || family.ToString()!=requested ||
                    family<=RidgeCompany.MeshFamily.None || family>=RidgeCompany.MeshFamily.Count)
                    throw new InvalidDataException("Unknown walker family.");
                directory=Directory.CreateDirectory(Path.Combine(folder,"walker-passes")).FullName;
                renderPassEvent=RenderPassEvent.AfterRendering;
                if (GraphicsSettings.TryGetRenderPipelineSettings<UniversalRendererResources>(out var resources) &&
                    resources.copyDepthPS && SystemInfo.IsFormatSupported(GraphicsFormat.R32_SFloat,GraphicsFormatUsage.Render))
                    depth=new CopyDepthPass(renderPassEvent,resources.copyDepthPS);
                RenderPipelineManager.beginCameraRendering+=CameraBegin;
            }

            internal void Begin(int omit,RidgeCompany.MetalDiagnostics current)
            {
                before=current;
                row=new Row { shot=shot,plan=plan,family=family.ToString(),frame=Time.frameCount,omit=omit };
            }

            public void Bind(Camera primary,Camera? river,ReadOnlySpan<byte> sweeps,ReadOnlySpan<byte> poses)
            {
                if (armed || !river || primary==river) throw new InvalidDataException("Missing distinct walker lenses.");
                lenses[0]=primary;
                lenses[1]=river;
                row.sweeps=WatchDigest(sweeps.ToArray());
                row.poses=WatchDigest(poses.ToArray());
                armed=true;
            }

            public bool Include(RidgeCompany.MeshFamily body,bool reflection,GraphicsBuffer buffer,
                                int first,int bin,int bins,ref RenderParams draw)
            {
                if (body!=family) return true;
                int lens=reflection ? 1 : 0;
                if (!armed || draw.camera!=lenses[lens]) throw new InvalidDataException("Changed walker lens.");
                // All LOD and caster commands for this lens have been
                // generated together. Read the exact interval only once.
                if (bin==0)
                {
                    if (args.Length!=bins) args=new GraphicsBuffer.IndirectDrawIndexedArgs[bins];
                    buffer.GetData(args,0,first,bins);
                }
                int count=checked((int)args[bin].instanceCount);
                bool color=draw.shadowCastingMode!=ShadowCastingMode.ShadowsOnly;
                bool cast=draw.shadowCastingMode!=ShadowCastingMode.Off;
                if (color) row.generated[lens]+=count;
                if (cast) row.generated[lens+2]+=count;
                // On contributes to both passes. Keep the unaltered pass
                // even when the omitted pass shared the same draw command.
                if (row.omit==lens) color=false;
                if (row.omit==lens+2) cast=false;
                if (!color && !cast) return false;
                if (color) row.submitted[lens]+=count;
                if (cast) row.submitted[lens+2]+=count;
                draw.shadowCastingMode=!color ? ShadowCastingMode.ShadowsOnly :
                    cast ? ShadowCastingMode.On : ShadowCastingMode.Off;
                return true;
            }

            private void CameraBegin(ScriptableRenderContext _,Camera camera)
            {
                if (!armed || Array.IndexOf(lenses,camera)<0) return;
                camera.GetUniversalAdditionalCameraData().scriptableRenderer.EnqueuePass(this);
            }

            public override void RecordRenderGraph(RenderGraph graph,ContextContainer frame)
            {
                int i=Array.IndexOf(lenses,frame.Get<UniversalCameraData>().camera);
                if (!armed || i<0 || row.cameras[i]!=null) throw new InvalidDataException("Wrong walker render graph.");
                var camera=lenses[i]!;
                row.cameras[i]=camera.GetEntityId().ToString();
                var matrices=new[]{camera.worldToCameraMatrix,camera.projectionMatrix};
                row.transforms[i]=WatchDigest(MemoryMarshal.AsBytes(matrices.AsSpan()).ToArray());
                var image=row.images[i+2];
                var source=frame.Get<UniversalResourceData>().mainShadowsTexture;
                if (!source.IsValid()) return;
                var desc=source.GetDescriptor(graph);
                if (desc.width<=1 || desc.height<=1) { image.status="empty"; return; }
                if (depth==null) { image.status="copy-unavailable"; return; }
                image.status="queued";
                var copy=graph.CreateTexture(new TextureDesc(desc.width,desc.height)
                    { name="Walker shadow depth",format=GraphicsFormat.R32_SFloat });
                depth.Render(graph,frame,copy,source,false,"Walker shadow copy");
                using var builder=graph.AddUnsafePass<Copy>("Walker shadow witness",out var pass);
                pass.owner=this;
                pass.lens=i;
                pass.depth=copy;
                builder.UseTexture(copy);
                builder.AllowPassCulling(false);
                builder.AllowGlobalStateModification(true);
                builder.SetRenderFunc(static (Copy d,UnsafeGraphContext context) =>
                    d.owner.Preserve(CommandBufferHelpers.GetNativeCommandBuffer(context.cmd),d.lens,d.depth));
            }

            private void Preserve(CommandBuffer cmd,int i,Texture source)
            {
                var target=shadows[i]??=new RenderTexture(source.width,source.height,0,GraphicsFormat.R32_SFloat);
                if (target.width!=source.width || target.height!=source.height ||
                    !target.IsCreated() && !target.Create()) throw new InvalidDataException("Walker shadow target changed.");
                cmd.CopyTexture(source,0,0,target,0,0);
                row.images[i+2].status="copied";
            }

            private void Read(Surface image,RenderTexture target)
            {
                image.width=target.width;
                image.height=target.height;
                image.format=target.graphicsFormat.ToString();
                if (!SystemInfo.IsFormatSupported(target.graphicsFormat,GraphicsFormatUsage.ReadPixels))
                { image.status="format-readback-unsupported"; return; }
                var request=AsyncGPUReadback.Request(target,0);
                request.WaitForCompletion();
                if (!request.done || request.hasError || request.width!=target.width || request.height!=target.height)
                { image.status="readback-failed"; return; }
                var bytes=request.GetData<byte>().ToArray();
                image.sha=WatchDigest(bytes);
                var file=Path.Combine(directory,image.sha+".raw");
                if (!File.Exists(file)) File.WriteAllBytes(file,bytes);
                image.status="captured";
            }

            internal void Capture()
            {
                if (!armed) throw new InvalidDataException("Walker pass drew no Metal page.");
                armed=false;
                for (int i=0;i<lenses.Length;i++)
                {
                    if (row.cameras[i]==null || !lenses[i]!.targetTexture)
                        throw new InvalidDataException("Missing walker lens graph or target.");
                    Read(row.images[i],lenses[i]!.targetTexture);
                    if (row.images[i+2].status=="copied") Read(row.images[i+2],shadows[i]!);
                }
            }

            internal void Finish(RidgeCompany.MetalDiagnostics after)
            {
                if (after.Frames!=before.Frames+1 || after.Busy!=before.Busy || after.Fallbacks!=before.Fallbacks ||
                    after.Errors!=0 || after.MainRendered!=before.MainRendered+1 ||
                    after.MirrorRendered!=before.MirrorRendered+1 || after.MainCamera!=row.cameras[0] ||
                    after.MirrorCamera!=row.cameras[1])
                    throw new InvalidDataException("Walker submission missing, busy or attributed to another camera.");
                row.session=after.Session;
                row.sequence=after.Sequence;
                row.witnesses=after.Witnesses-before.Witnesses;
                row.verified=after.Verified-before.Verified;
                row.markers=after.PageMarkers-before.PageMarkers;
                row.pending=after.Pending;
                File.AppendAllText(Path.Combine(directory,"passes.jsonl"),JsonUtility.ToJson(row)+"\n");
            }

            public void Dispose()
            {
                RenderPipelineManager.beginCameraRendering-=CameraBegin;
                depth?.Dispose();
                foreach (var rt in shadows)
                    if (rt) { rt!.Release(); UnityEngine.Object.Destroy(rt); }
            }
        }

        private sealed partial class WatchMetal : ScriptableRenderPass, IDisposable
        {
            [StructLayout(LayoutKind.Sequential)]
            private struct Request
            {
                public IntPtr color, depth, motion, output;
                public int seq, reset, reverse;
                public float nearZ, farZ, fov, aspect, dt, jx, jy;
            }
            [DllImport("CrossingWindow")] private static extern IntPtr CrossingMetalEvent(out int id, int size);
            [DllImport("CrossingWindow")] private static extern IntPtr CrossingMetalCopy(ref Request request);
            [DllImport("CrossingWindow")] private static extern int CrossingMetalReply();
            private readonly Camera lens;
            private readonly RenderTexture target, side;
            private readonly string arm, directory;
            private readonly bool up, generate;
            private readonly UniversalRenderPipelineAsset pipeline;
            private readonly float oldScale;
            private readonly IntPtr callback;
            private readonly int eventId;
            private int sequence, recorded, warm;
            private bool armed, reset;
            private Matrix4x4 pose, projection;
            private readonly RidgeMetalHistory history;
            private readonly CopyDepthPass depthPass;
            private string? savedUpscaler;
            private readonly DepthTextureMode oldDepth;
            private IUpscalerContext? nativeContext;
            private Vector2 jitter;
            private string formats = "", previous = "";

            internal WatchMetal(Camera camera, RenderTexture output, string folder)
            {
                arm = Environment.GetEnvironmentVariable("CROSSING_METAL_ARM") ?? "";
                if (arm!="native" && arm!="temporal" && arm!="interpolation" && arm!="combined")
                    throw new InvalidDataException("Set CROSSING_METAL_ARM to an explicit Watch arm.");
                up = arm=="temporal" || arm=="combined";
                generate = arm=="interpolation" || arm=="combined";
                lens = camera;
                target = output;
                pipeline = (UniversalRenderPipelineAsset)GraphicsSettings.currentRenderPipeline;
                oldScale = pipeline.renderScale;
                if (!Application.isBatchMode || SystemInfo.graphicsDeviceType!=GraphicsDeviceType.Metal ||
                    target.width!=1440 || target.height!=900 || target.graphicsFormat!=GraphicsFormat.R16G16B16A16_SFloat ||
                    lens.allowDynamicResolution || lens.orthographic || pipeline.msaaSampleCount!=1 || oldScale!=1)
                    throw new InvalidOperationException("Watch requires offscreen Metal, a fixed half-float target and 1x MSAA.");
                if (generate)
                {
                    callback = CrossingMetalEvent(out eventId, Marshal.SizeOf<Request>());
                    if (callback==IntPtr.Zero) throw new InvalidOperationException("Metal V2 interface or ABI unavailable.");
                }
                side = new RenderTexture(target.width,target.height,0,target.graphicsFormat) { enableRandomWrite=true };
                if (generate && !side.Create()) throw new InvalidOperationException("Missing MetalFX side output.");
                directory = Path.Combine(folder,"metal");
                Directory.CreateDirectory(directory);
                renderPassEvent = RenderPassEvent.AfterRenderingPostProcessing;
                oldDepth=lens.depthTextureMode;
                if (!GraphicsSettings.TryGetRenderPipelineSettings<UniversalRendererResources>(out var resources) ||
                    !resources.copyDepthPS) throw new InvalidOperationException("Missing URP depth copy.");
                depthPass=new CopyDepthPass(RenderPassEvent.AfterRenderingPostProcessing,resources.copyDepthPS);
                lens.depthTextureMode |= DepthTextureMode.Depth | DepthTextureMode.MotionVectors;
                ConfigureInput(ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Motion);
                ConfigureStudy();
                history=new RidgeMetalHistory(lens);
                RenderPipelineManager.beginCameraRendering += Begin;
                RenderPipelineManager.endCameraRendering += End;
            }

            internal void Prepare(StopShot shot, DuelView report, int index)
            {
                if (shot.inspect || shot.isolate.Length!=0 || shot.generation!=0 || ++sequence>120)
                    throw new InvalidDataException("Use a short ordinary Watch replay without inspection, suppression or fitting.");
                history.Prepare(report,(index==0 && (shot.action=="seek" || shot.action=="switch")) ||
                    pose!=lens.worldToCameraMatrix || projection!=lens.projectionMatrix,up ? .5f : 1f);
                reset=history.Reset;
                pose = lens.worldToCameraMatrix;
                projection = lens.projectionMatrix;
                if (reset) warm=0;
                nativeContext = null;
                jitter = Vector2.zero;
                PrepareEvidence(shot,index);
                proof.packet=report.IsAllSeatsObserver ? "" : PacketHash(report);
                proof.projection=StopMatrix(projection);
                proof.worldToCamera=StopMatrix(pose);
                armed = true;
            }

            private void Begin(ScriptableRenderContext _, Camera c)
            {
                if (!armed || c!=lens) return;
                if (c.targetTexture!=target || !target.IsCreated() || target.width!=1440 || target.height!=900)
                    throw new InvalidDataException("New target requires a fresh Watch process.");
                var data = lens.GetUniversalAdditionalCameraData();
                if (!data.renderPostProcessing) throw new InvalidDataException("Post-processing disabled.");
                try
                {
                    if (up)
                    {
                        if (RenderPipelineManager.currentPipeline is not UniversalRenderPipeline urp)
                            throw new InvalidOperationException("Missing URP camera.");
                        savedUpscaler=RidgeMetalHistory.RestoreId(urp.activeUpscalerName,urp.availableUpscalerIds)
                            ?? throw new InvalidOperationException("Cannot restore the active URP camera filter.");
                        RidgeMetalHistory.Select(urp,pipeline,RidgeMetalHistory.Temporal,.5f);
                    }
                    history.Arm(data);
                    SelectInputs(data);
                    data.scriptableRenderer.EnqueuePass(this);
                }
                catch { RestoreCamera(); throw; }
            }
            private void End(ScriptableRenderContext _, Camera c)
            {
                if (armed && c==lens) RestoreCamera();
            }
            private void RestoreCamera()
            {
                RestoreInputs();
                if (savedUpscaler==null) return;
                if (RenderPipelineManager.currentPipeline is not UniversalRenderPipeline urp)
                    throw new InvalidOperationException("Lost URP camera.");
                RidgeMetalHistory.Select(urp,pipeline,savedUpscaler,oldScale);
                savedUpscaler=null;
            }
            private static Upscaling Framework() =>
                (Upscaling?)Field(typeof(UniversalRenderPipeline),"upscaling",
                    BindingFlags.NonPublic|BindingFlags.Static).GetValue(null)
                    ?? throw new InvalidOperationException("Missing URP upscaling framework.");
            private sealed class Pass
            {
                internal TextureHandle color, depth, motion, mask, alpha, resolved, depthCopy;
                internal WatchMetal owner = null!;
            }
            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
            {
                var resources = frame.Get<UniversalResourceData>();
                // Copy the exact depth fed to MetalFX, not the earlier camera depth
                // texture. Resolve D32/S8 into R32 without interpreting stencil.
                var depth=up && frame.Contains<UpscalingIO>() ? frame.Get<UpscalingIO>().cameraDepth : resources.cameraDepth;
                if (!depth.IsValid()) throw new InvalidDataException("Missing MetalFX input depth.");
                var depthInfo=depth.GetDescriptor(graph);
                var depthCopy=graph.CreateTexture(new TextureDesc(depthInfo.width,depthInfo.height) {
                    name="Watch MetalFX depth",format=GraphicsFormat.R32_SFloat });
                depthPass.Render(graph,frame,depthCopy,depth,false,"Watch MetalFX depth");
                using var builder = graph.AddUnsafePass<Pass>("Watch MetalFX witness",out var p);
                p.depthCopy=depthCopy;
                builder.UseTexture(depthCopy);
                p.owner=this;
                p.color=resources.activeColorTexture;
                p.depth=resources.cameraDepth;
                p.motion=resources.motionVectorColor;
                if (up)
                {
                    if (!frame.Contains<UpscalingIO>()) throw new InvalidDataException("Temporal pass missing.");
                    var io=frame.Get<UpscalingIO>();
                    if (io.preUpscaleResolution!=new Vector2Int(720,450) || io.postUpscaleResolution!=new Vector2Int(1440,900) ||
                        !io.cameraColor.IsValid() || io.cameraColor.GetDescriptor(graph).name!="_MetalFXTemporalOutput" ||
                        io.context?.GetType().Name!="MetalFXTemporalContext" || (reset && !io.resetHistory))
                        throw new InvalidDataException("Temporal fallback, stale history or unsupported scale.");
                    jitter=io.subpixelJitter;
                    nativeContext=io.context;
                    reset |= io.resetHistory;
                    if (reset) warm=0;
                    p.depth=io.cameraDepth;
                    p.motion=io.motionVectorColor;
                    ObserveGraph(graph,resources,io,p);
                }
                else if (frame.Contains<UpscalingIO>())
                    throw new InvalidDataException("Unexpected upscaler in a native-resolution arm.");
                if (!p.color.IsValid() || !p.motion.IsValid() || !p.depth.IsValid())
                    throw new InvalidDataException("Missing Watch color, motion or depth.");
                builder.UseTexture(p.color);
                builder.UseTexture(p.motion);
                builder.UseTexture(p.depth);
                if (up && p.resolved!=p.color) builder.UseTexture(p.resolved);
                if (useMask) { builder.UseTexture(p.mask); builder.UseTexture(p.alpha); }
                builder.AllowPassCulling(false);
                builder.AllowGlobalStateModification(true);
                builder.SetRenderFunc(static (Pass data, UnsafeGraphContext context) =>
                    data.owner.Encode(CommandBufferHelpers.GetNativeCommandBuffer(context.cmd),
                        data.color, data.depth, data.motion, data));
            }
            private void Encode(CommandBuffer commands,Texture color,Texture depth,Texture motion,Pass pass)
            {
                int factor=up?2:1;
                if (!armed || recorded!=sequence-1 || color.width!=1440 || color.height!=900 ||
                    color.graphicsFormat!=target.graphicsFormat || motion.width*factor!=1440 ||
                    motion.height*factor!=900 || depth.width!=motion.width || depth.height!=motion.height)
                    throw new InvalidDataException("Stale or mismatched Watch inputs.");
                if (up && !(nativeContext?.GetType().GetProperty("hasNativeContext")?.GetValue(nativeContext) is true))
                    throw new InvalidDataException("Missing native MetalFX temporal context.");
                formats=$"{color.graphicsFormat}/{depth.graphicsFormat}/{motion.graphicsFormat}";
                // A diagnostic CopyTexture may leave a Unity blit encoder active.
                // Encode first. The plugin only reads these scene inputs, so collecting
                // their witnesses afterwards does not change the observed surfaces.
                if (generate)
                {
                    var r = new Request { color=color.GetNativeTexturePtr(), motion=motion.GetNativeTexturePtr(),
                        depth=depth.GetNativeTexturePtr(), output=side.GetNativeTexturePtr(), seq=sequence, reset=reset?1:0,
                        reverse=SystemInfo.usesReversedZBuffer?1:0, nearZ=lens.nearClipPlane, farZ=lens.farClipPlane,
                        fov=lens.fieldOfView, aspect=lens.aspect, dt=1f/Duel.Rate, jx=jitter.x, jy=jitter.y };
                    if (r.color==IntPtr.Zero || r.motion==IntPtr.Zero || r.depth==IntPtr.Zero || r.output==IntPtr.Zero)
                        throw new InvalidDataException("Missing native Watch texture.");
                    commands.IssuePluginEventAndData(callback,eventId,CrossingMetalCopy(ref r));
                }
                ObserveDispatch(commands,pass,depth,motion);
                recorded=sequence;
            }
            internal void Finish(StopShot shot)
            {
                armed=false;
                if (recorded!=sequence) throw new InvalidDataException("Render graph witness did not execute.");
                history.Complete(reset);
                proof.generation=history.Generation;
                string id=sequence.ToString("D4");
                byte[] image=WatchImage(target,out var real);
                File.WriteAllBytes(Path.Combine(directory,id+"-real.png"),image);
                string mid="", state="off";
                if (generate)
                {
                    // WatchImage synchronously reads the target downstream of the event.
                    if (!System.Threading.SpinWait.SpinUntil(()=>CrossingMetalReply()!=0,1000) ||
                        CrossingMetalReply()!=sequence)
                        throw new InvalidDataException("MetalFX render event failed "+CrossingMetalReply());
                    state=reset?"reset":warm<2?"warmup":"candidate";
                    if (state=="candidate")
                    {
                        var png=WatchImage(side,out mid);
                        if (mid==real || mid==previous) state="copy";
                        File.WriteAllBytes(Path.Combine(directory,id+"-candidate.png"),png);
                    }
                }
                state=ClassifyOutput(state);
                File.AppendAllText(Path.Combine(directory,"frames.tsv"), FormattableString.Invariant(
                    $"{arm}\t{id}\t{shot.name}\t{shot.tick}\t{shot.pov}\t{reset}\t{formats}\t{jitter.x:R}\t{jitter.y:R}\t{real}\t{state}\t{mid}\n"));
                SaveEvidence(id,real,state,mid);
                previous=real;
                warm++;
            }
            public void Dispose()
            {
                RenderPipelineManager.beginCameraRendering -= Begin;
                RenderPipelineManager.endCameraRendering -= End;
                RestoreCamera();
                lens.depthTextureMode=oldDepth;
                history.Dispose();
                depthPass.Dispose();
                ReleaseStudy();
                side.Release();
                UnityEngine.Object.Destroy(side);
            }
        }
    }
}

// Private synchronous readback. Never installed in a timing path.
namespace Crossing
{
    using System.IO.Compression;
    using UnityEngine.Experimental.Rendering;
    using UnityEngine.Rendering;
    using UnityEngine.Rendering.RenderGraphModule;
    using UnityEngine.Rendering.Universal;

    internal sealed partial class DuelDesk
    {
        private sealed partial class WatchMetal
        {
            [Serializable] private sealed class Evidence
            {
                public string arm="", opaque="", shot="", action="", device="", unity="", depth="", formats="";
                public int sequence, tick, pov, submitted, inputW, inputH, opaqueW, opaqueH, outputW, outputH;
                public bool requested, produced, allocated, contextMask, dispatchReady, reversed, reset;
                public string maskFormat="", source="", contextFormat="", mapping="", tonemap="", eventState="";
                public float scale, jitterX, jitterY, postExposure, preExposure;
                public bool threshold, componentMax, exposureTexture, hdrInput;
                public int maskW, maskH, nonzeroMask, motionW, motionH;
                public int generation;
                public string depthSha="", preEffectsSha="", packet="", maskSha="", velocitySha="", opaqueSha="", prePostSha="", alphaCopySha="";
                public float[] projection=Array.Empty<float>(), worldToCamera=Array.Empty<float>();
                public string resolvedSha="", realSha="", candidateSha="", interpolationSourceSha="", candidateLinearSha="";
                public string opaqueFormat="", prePostFormat="";
                public float reactiveThreshold, reactiveBinaryValue;
            }
            private Evidence proof = new();
            private bool useMask, halfOpaque, changed;
            private string priorLinear="";
            private Downsampling oldOpaque;
            private UpscalerOptions? options;
            private bool oldMask;
            private readonly Dictionary<string,RenderTexture> copies = new();
            private SourcePass? sourcePass;
            private OpaquePass? opaquePass;
            private const BindingFlags InstanceFields = BindingFlags.Instance|BindingFlags.NonPublic;
            private static FieldInfo Field(Type t,string name,BindingFlags flags=InstanceFields) =>
                t.GetField(name,flags) ?? throw new MissingFieldException(t.Name,name);
            private static FieldInfo OpaqueField => Field(typeof(UniversalRenderPipelineAsset),"m_OpaqueDownsampling");
            private static FieldInfo MaskField => Field(typeof(UpscalerOptions),"m_EnableReactiveMaskPass");
            private static void Require(bool ok,string why)
            {
                if (!ok) throw new InvalidDataException("MetalFX capture failed. "+why);
            }
            private void ConfigureStudy()
            {
                string? opaque=Environment.GetEnvironmentVariable("CROSSING_METAL_OPAQUE");
                string? mask=Environment.GetEnvironmentVariable("CROSSING_METAL_MASK");
                Require(opaque=="full" || opaque=="2x","Specify CROSSING_METAL_OPAQUE=full or 2x.");
                Require(mask=="off" || mask=="on","Specify CROSSING_METAL_MASK=off or on.");
                useMask=mask=="on";
                halfOpaque=opaque=="2x";
                Require(!useMask || up,"A reactive mask requires temporal reconstruction.");
                Require(SystemInfo.supportsAsyncGPUReadback && pipeline.supportsCameraOpaqueTexture,
                    "GPU readback and a camera opaque copy are required.");
                oldOpaque=pipeline.opaqueDownsampling;
                sourcePass=new SourcePass(this);
                opaquePass=new OpaquePass(this);
                Debug.Log($"MetalFX requested arm={arm} opaque={opaque} mask={mask}");
            }
            private void SelectInputs(UniversalAdditionalCameraData data)
            {
                Require(!changed,"Unclosed camera settings.");
                changed=true;
                var choice=halfOpaque?Downsampling._2xBilinear:Downsampling.None;
                OpaqueField.SetValue(pipeline,choice);
                Require(pipeline.opaqueDownsampling==choice,"Opaque setting rejected.");
                if (up)
                {
                    var framework=Framework();
                    var active=framework?.activeUpscaler;
                    Require(active?.upscalerId==RidgeMetalHistory.Temporal && active.isSupportedOnDevice,
                        "Temporal device support unavailable.");
                    var live=framework!.GetGlobalOptions(active!);
                    Require(live!=null && live.GetType().Name=="MetalFXTemporalOptions","No installed MetalFX options.");
                    options=live!;
                    oldMask=options.enableReactiveMaskPass;
                    MaskField.SetValue(options,useMask);
                    proof.source=active!.reactiveMaskSource.ToString();
                    Require(options.enableReactiveMaskPass==useMask && (!useMask || active.reactiveMaskSource==ReactiveMaskSource.Color),
                        "Installed upscaler has no color reactive-mask support.");
                    proof.scale=options.reactiveMaskScale;
                    proof.threshold=options.applyReactiveMaskThreshold;
                    proof.componentMax=options.reactiveMaskUseComponentMax;
                    proof.reactiveThreshold=options.reactiveMaskThreshold;
                    proof.reactiveBinaryValue=options.reactiveMaskBinaryValue;
                }
                data.scriptableRenderer.EnqueuePass(opaquePass!);
                data.scriptableRenderer.EnqueuePass(sourcePass!);
            }
            private void RestoreInputs()
            {
                if (!changed) return;
                OpaqueField.SetValue(pipeline,oldOpaque);
                if (options!=null) MaskField.SetValue(options,oldMask);
                options=null;
                changed=false;
            }
            private void PrepareEvidence(StopShot shot,int index)
            {
                proof=new Evidence { arm=arm, opaque=halfOpaque?"2x":"full", requested=useMask, shot=shot.name, action=shot.action,
                    sequence=sequence, tick=shot.tick, pov=shot.pov, submitted=index, device=SystemInfo.graphicsDeviceName,
                    unity=Application.unityVersion, outputW=target.width, outputH=target.height, reversed=SystemInfo.usesReversedZBuffer };
            }

            // URP records the entire BeforeRenderingOpaques interval before
            // drawing the scene. Use the first event after those draws, before
            // the skybox and the copy consumed by the reactive mask.
            private sealed class OpaquePass : ScriptableRenderPass
            {
                private readonly WatchMetal owner;
                internal OpaquePass(WatchMetal study)
                {
                    owner=study;
                    renderPassEvent=RenderPassEvent.AfterRenderingOpaques;
                }
                private sealed class Data
                {
                    internal WatchMetal study=null!;
                    internal TextureHandle color;
                }
                public override void RecordRenderGraph(RenderGraph graph,ContextContainer frame)
                {
                    using var builder=graph.AddUnsafePass<Data>("Watch opaque before effects",out var p);
                    p.study=owner;
                    p.color=frame.Get<UniversalResourceData>().activeColorTexture;
                    builder.UseTexture(p.color);
                    builder.AllowPassCulling(false);
                    builder.AllowGlobalStateModification(true);
                    builder.SetRenderFunc(static (Data d,UnsafeGraphContext context) =>
                        d.study.Preserve(CommandBufferHelpers.GetNativeCommandBuffer(context.cmd),"preEffects",d.color));
                }
            }
            // Collect the same opaque and post-transparency source pair in every arm.
            // URP itself only preserves cameraColorBeforePP when the mask pass is active.
            private sealed class SourcePass : ScriptableRenderPass
            {
                private readonly WatchMetal owner;
                internal SourcePass(WatchMetal study)
                {
                    owner=study;
                    renderPassEvent=RenderPassEvent.BeforeRenderingPostProcessing;
                    ConfigureInput(ScriptableRenderPassInput.Color);
                }
                private sealed class Data
                {
                    internal WatchMetal study=null!;
                    internal TextureHandle opaque, scene;
                }
                public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
                {
                    var resources=frame.Get<UniversalResourceData>();
                    using var builder=graph.AddUnsafePass<Data>("Watch scene inputs",out var p);
                    p.study=owner;
                    p.opaque=resources.cameraOpaqueTexture;
                    p.scene=resources.cameraColor;
                    Require(p.opaque.IsValid() && p.scene.IsValid(),"Missing opaque or pre-post color.");
                    builder.UseTexture(p.opaque);
                    builder.UseTexture(p.scene);
                    builder.AllowPassCulling(false);
                    builder.AllowGlobalStateModification(true);
                    builder.SetRenderFunc(static (Data d, UnsafeGraphContext context) =>
                        d.study.SceneInputs(CommandBufferHelpers.GetNativeCommandBuffer(context.cmd),d.opaque,d.scene));
                }
            }
            private void Preserve(CommandBuffer cmd,string key,Texture src)
            {
                if (!copies.TryGetValue(key,out var dest))
                {
                    dest=new RenderTexture(src.width,src.height,0,src.graphicsFormat) { name="Watch "+key };
                    Require(dest.Create(),"Cannot allocate "+key);
                    copies.Add(key,dest);
                }
                Require(dest.width==src.width && dest.height==src.height && dest.graphicsFormat==src.graphicsFormat,
                    "Copy format or resolution changed for "+key);
                cmd.CopyTexture(src,0,0,dest,0,0);
            }
            private void SceneInputs(CommandBuffer cmd,Texture opaque,Texture scene)
            {
                int ratio=halfOpaque?2:1;
                proof.inputW=scene.width;
                proof.inputH=scene.height;
                proof.opaqueW=opaque.width;
                proof.opaqueH=opaque.height;
                Require(scene.width==(up?720:1440) && scene.height==(up?450:900) &&
                    opaque.width*ratio==scene.width && opaque.height*ratio==scene.height,"Observed opaque or scene size disagrees with arm.");
                proof.opaqueFormat=opaque.graphicsFormat.ToString();
                proof.prePostFormat=scene.graphicsFormat.ToString();
                Require(opaque.graphicsFormat==GraphicsFormat.R16G16B16A16_SFloat &&
                    scene.graphicsFormat==opaque.graphicsFormat,"Cannot independently decode the mask color pair.");
                Preserve(cmd,"opaque",opaque);
                Preserve(cmd,"prepost",scene);
            }
            private void ObserveGraph(RenderGraph graph,UniversalResourceData resources,UpscalingIO io,Pass p)
            {
                proof.produced=io.reactiveMask.IsValid();
                proof.exposureTexture=io.exposureTexture.IsValid();
                proof.preExposure=io.preExposureValue;
                proof.hdrInput=io.hdrInput;
                proof.mapping=io.motionVectorDomain+"/"+io.motionVectorDirection;
                Require(io.motionVectorDomain==UpscalingIO.MotionVectorDomain.NDC &&
                    io.motionVectorDirection==UpscalingIO.MotionVectorDirection.PreviousFrameToCurrentFrame &&
                    io.invertedDepth==proof.reversed,"Unknown motion or depth convention.");
                Require(!proof.exposureTexture && io.options==options && options!=null &&
                    options.enableReactiveMaskPass==useMask,"Different exposure source or options.");
                Require(proof.produced==useMask, $"URP reactive pass requested={useMask} produced={proof.produced}. Check device support and opaque size guard.");
                p.resolved=io.cameraColor;
                if (!useMask) return;
                var desc=io.reactiveMask.GetDescriptor(graph);
                Require(desc.name=="Upscaler Reactive Mask" && desc.width==720 && desc.height==450 &&
                    desc.format==GraphicsFormat.R8_UNorm,"Wrong URP mask allocation.");
                p.mask=io.reactiveMask;
                var prop=typeof(UniversalResourceData).GetProperty("cameraColorBeforePP",InstanceFields)
                    ?? throw new MissingMemberException("cameraColorBeforePP");
                p.alpha=(TextureHandle)prop.GetValue(resources)!;
                Require(p.alpha.IsValid() && p.alpha.GetDescriptor(graph).width==desc.width &&
                    p.alpha.GetDescriptor(graph).height==desc.height,"Missing or mismatched URP post-alpha copy.");
            }
            private void ObserveDispatch(CommandBuffer cmd,Pass p,Texture depth,Texture motion)
            {
                Require(proof.inputW==motion.width && proof.inputH==motion.height &&
                    motion.graphicsFormat==GraphicsFormat.R16G16_SFloat,"Missing or mis-sized RG16F motion.");
                proof.motionW=motion.width;
                proof.motionH=motion.height;
                proof.depth=depth is RenderTexture d && d.depthStencilFormat!=GraphicsFormat.None ?
                    d.depthStencilFormat.ToString() : depth.graphicsFormat.ToString();
                Require(proof.depth!="None","Missing depth format.");
                proof.postExposure=VolumeManager.instance.stack.GetComponent<ColorAdjustments>()?.postExposure.value ?? 0f;
                proof.tonemap=VolumeManager.instance.stack.GetComponent<Tonemapping>()?.mode.value.ToString() ?? "None";
                proof.formats=formats;
                proof.reset=reset;
                proof.jitterX=jitter.x;
                proof.jitterY=jitter.y;
                Preserve(cmd,"depth",p.depthCopy);
                Preserve(cmd,"motion",motion);
                if (generate) Preserve(cmd,"source",p.color);
                if (!up) return;
                var context=nativeContext!;
                var type=context.GetType();
                // These fields are written only on successful creation from a non-null
                // GetNativeTexturePtr in the installed MetalFXTemporalUpscaler render function.
                proof.contextMask=(bool)Field(type,"m_ReactiveMaskEnabled").GetValue(context)!;
                proof.contextFormat=Field(type,"m_ReactiveMaskFormat").GetValue(context)!.ToString();
                proof.allocated=type.GetProperty("hasNativeContext")?.GetValue(context) is true;
                Require(proof.allocated && proof.contextMask==useMask &&
                    proof.contextFormat==(useMask?"R8_UNorm":"None"),"Native MetalFX context did not bind requested mask state.");
                Texture resolved=p.resolved;
                Require(resolved.width==1440 && resolved.height==900,"Incorrect temporal resolve.");
                Preserve(cmd,"resolve",resolved);
                if (useMask)
                {
                    Texture mask=p.mask;
                    proof.maskW=mask.width;
                    proof.maskH=mask.height;
                    proof.maskFormat=mask.graphicsFormat.ToString();
                    Require(proof.maskW==720 && proof.maskH==450 && proof.maskFormat==proof.contextFormat &&
                        mask.GetNativeTexturePtr()!=IntPtr.Zero,"Missing native mask resource.");
                    Preserve(cmd,"mask",mask);
                    Preserve(cmd,"alpha",p.alpha);
                }
                proof.dispatchReady=true;
            }
            private byte[] Read(string key)
            {
                var rt=copies[key];
                var request=AsyncGPUReadback.Request(rt,0);
                request.WaitForCompletion();
                Require(!request.hasError && request.done && request.width==rt.width && request.height==rt.height,
                    "GPU readback failed for "+key);
                return request.GetData<byte>().ToArray();
            }
            private string Store(string name,byte[] data)
            {
                using var stream=File.Open(Path.Combine(directory,name+".gz"),FileMode.CreateNew);
                using var zip=new GZipStream(stream,CompressionLevel.Fastest);
                zip.Write(data,0,data.Length);
                return WatchDigest(data);
            }
            private string ClassifyOutput(string state)
            {
                if (!generate) return state;
                proof.interpolationSourceSha=WatchDigest(Read("source"));
                if (state=="candidate" || state=="copy")
                {
                    var request=AsyncGPUReadback.Request(side,0);
                    request.WaitForCompletion();
                    Require(request.done && !request.hasError,"Cannot check the linear interpolation output.");
                    string hash=proof.candidateLinearSha=WatchDigest(request.GetData<byte>().ToArray());
                    if (hash==proof.interpolationSourceSha || hash==priorLinear) state="copy";
                }
                priorLinear=proof.interpolationSourceSha;
                return state;
            }
            private void SaveEvidence(string id,string real,string state,string candidate)
            {
                proof.realSha=real;
                proof.candidateSha=candidate;
                proof.eventState=state;
                var depth=Read("depth");
                Require(depth.Length==4*proof.motionW*proof.motionH,"Unexpected R32 depth byte count.");
                proof.depthSha=Store(id+".r32f",depth);
                var beforeSky=copies["preEffects"];
                Require(beforeSky.width==proof.inputW && beforeSky.height==proof.inputH &&
                    beforeSky.graphicsFormat==GraphicsFormat.R16G16B16A16_SFloat,
                    "Unexpected opaque draw surface.");
                proof.preEffectsSha=Store(id+".presky.rgba16f",Read("preEffects"));
                var motion=Read("motion");
                Require(motion.Length==4*proof.motionW*proof.motionH,"Velocity byte count mismatch.");
                proof.velocitySha=Store(id+".rg16f",motion);
                var opaque=Read("opaque");
                proof.opaqueSha=Store(id+".opaque.rgba16f",opaque);
                proof.prePostSha=Store(id+".alpha.rgba16f",Read("prepost"));
                if (up) proof.resolvedSha=WatchDigest(Read("resolve"));
                if (useMask)
                {
                    var mask=Read("mask");
                    Require(mask.Length==proof.maskW*proof.maskH,"Mask byte count mismatch.");
                    proof.nonzeroMask=mask.Count(v=>v!=0);
                    proof.maskSha=Store(id+".r8",mask);
                    proof.alphaCopySha=WatchDigest(Read("alpha"));
                    Require(proof.alphaCopySha==proof.prePostSha,"URP post-alpha differs from before-PP witness.");
                }
                File.AppendAllText(Path.Combine(directory,"evidence.jsonl"),JsonUtility.ToJson(proof)+"\n");
            }
            private void ReleaseStudy()
            {
                RestoreInputs();
                foreach (var rt in copies.Values)
                {
                    rt.Release();
                    UnityEngine.Object.Destroy(rt);
                }
                copies.Clear();
            }
        }
    }
}
