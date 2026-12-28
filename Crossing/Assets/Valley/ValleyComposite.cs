#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Experimental.Rendering;
using Object = UnityEngine.Object;

namespace Crossing
{
    // One global UV rectangle across adjacent terrain meshes. The optional
    // coarser resident pair is a suffix of the public survey chain. Rendering
    // directly at half resolution would change derivatives, clip coverage,
    // and the field material itself before filtering.
    internal static class ValleyComposite
    {
        internal enum Mode { Reference, Detail, Mip1 }
        private static readonly int MipBias=Shader.PropertyToID("_GlobalMipBias");

        // The two real final mip chains guard one transient attachment. A
        // rejected or lost proof retains exactly this lease and closes entry.
        private static GroundProof? pending;
        internal static bool Outstanding=>pending!=null;
        internal static bool Owns(RenderTexture? tint,RenderTexture? relief) =>
            pending!=null && (ReferenceEquals(pending.Tint,tint) || ReferenceEquals(pending.Relief,relief));
        internal static bool Supervised
        {
            get
            {
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                return RidgePlanting.LandscapeEnvelope.Active;
#else
                return false;
#endif
            }
        }

        internal static void CheckPlan(int width,int height,int edge,bool busy)
        {
            if(busy || width<1 || height<1 || width>edge || height>edge)
                throw new InvalidOperationException($"Invalid or overlapping ground bake {width}x{height}, limit={edge}.");
        }

        private static void DropDepth(RenderTexture target)
        {
            target.Release();
            if(Application.isPlaying) Object.Destroy(target);
            else Object.DestroyImmediate(target);
        }

        private sealed class GroundProof
        {
            private int confirmed;
            internal RenderTexture Tint=null!, Relief=null!, Depth=null!;
            internal RenderTexture? FullTint,FullRelief;
            internal bool Submitted { get; private set; }
            internal bool Failed { get; private set; }
            internal bool Complete=>confirmed==3 && !Failed;

            internal void Submit()
            {
                if(Submitted || Failed) throw new InvalidOperationException("Repeated landscape bake.");
                Submitted=true;
            }

            internal void Resolve(int plane,bool valid)
            {
                if(!Submitted || !valid || (plane!=1 && plane!=2) || (confirmed&plane)!=0)
                    Failed=true;
                else confirmed|=plane;
            }

            internal static bool Pixel(int width,int height,int layers,int bytes) =>
                width==1 && height==1 && layers==1 && bytes==4;

            internal void Accept(int plane,AsyncGPUReadbackRequest result)
            {
                Resolve(plane,result.done && !result.hasError &&
                    Pixel(result.width,result.height,result.layerCount,result.layerDataSize));
                if(!Complete) return;
                if(pending!=this || !Depth)
                    throw new InvalidOperationException("Lost or stale ground attachment.");
                DropDepth(Depth);
                if(FullTint!=null) RenderTexture.ReleaseTemporary(FullTint);
                if(FullRelief!=null) RenderTexture.ReleaseTemporary(FullRelief);
                pending=null;
            }

            // Only the cold survey bake. No polling, per-frame readbacks,
            // or waits on unrelated requests. Both reads precede any viewer.
            internal void FinishColdLoad()
            {
                var color=AsyncGPUReadback.Request(Tint,Tint.mipmapCount-1);
                var relief=AsyncGPUReadback.Request(Relief,Relief.mipmapCount-1);
                color.WaitForCompletion();
                Accept(1,color);
                relief.WaitForCompletion();
                Accept(2,relief);
                if(!Complete) throw new InvalidOperationException("Unconfirmed public ground bake.");
            }
        }
#if UNITY_EDITOR
        // Null-only. No camera, texture or graphics request is created.
        public static void CheckGroundProof()
        {
            if(!Application.isBatchMode || Application.isPlaying ||
               SystemInfo.graphicsDeviceType!=GraphicsDeviceType.Null || !RidgePlanting.Submissions.CensusOnly)
                throw new InvalidOperationException("Ground proof controls require the closed Null census.");
            const int edge=8192;
            CheckPlan(edge,edge,edge,false);
            foreach(var (width,height,busy) in new[]{(edge+1,edge,false),(edge,edge+1,false),(0,edge,false),(edge,edge,true)})
            {
                try { CheckPlan(width,height,edge,busy); }
                catch(InvalidOperationException) { continue; }
                throw new InvalidOperationException("Oversized or overlapping ground bake accepted.");
            }
            var good=new GroundProof();
            good.Submit();
            good.Resolve(2,true);
            if(good.Complete) throw new InvalidOperationException("One target admitted the viewer.");
            good.Resolve(1,true);
            if(!good.Complete || !GroundProof.Pixel(1,1,1,4) || GroundProof.Pixel(2,1,1,8) ||
               GroundProof.Pixel(1,1,2,4) || GroundProof.Pixel(1,1,1,8))
                throw new InvalidOperationException("Incorrect ground readback proof.");
            bool rejected=false;
            try { good.Submit(); }
            catch(InvalidOperationException) { rejected=true; }
            if(!rejected) throw new InvalidOperationException("Duplicate bake accepted.");
            foreach(int bad in new[]{0,1,2})
            {
                var failed=new GroundProof();
                failed.Submit();
                failed.Resolve(1,true);
                failed.Resolve(bad,bad!=2);
                failed.Resolve(2,true);
                if(!failed.Failed || failed.Complete)
                    throw new InvalidOperationException("Invalid or late ground proof accepted.");
            }
        }
#endif
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
        private static bool proving;
        private static int retiredFrame=-1;
        internal static bool GroundReady
        {
            get
            {
                if(!Supervised || !proving || pending?.Failed==true)
                    throw new InvalidOperationException("Missing or failed landscape bake.");
                return !Outstanding && retiredFrame>=0 && Time.frameCount>retiredFrame;
            }
        }

        internal static void ProveGround()
        {
            var proof=pending ?? throw new InvalidOperationException("No submitted public ground.");
            var tint=proof.Tint;
            var relief=proof.Relief;
            if(!Supervised || proving || !proof.Submitted || proof.Failed || proof.Depth==null ||
               tint==null || !tint.IsCreated() || relief==null || !relief.IsCreated() || tint==relief)
                throw new InvalidOperationException("No distinct submitted ground pair.");
            proving=true;
            void Done(int plane,AsyncGPUReadbackRequest result)
            {
                proof.Accept(plane,result);
                if(!proof.Complete) return;
                retiredFrame=Time.frameCount;
                Debug.Log($"PILOT GROUND proved=2 scratch=released frame={retiredFrame}");
            }
            var color=AsyncGPUReadback.Request(tint,tint.mipmapCount-1,r=>Done(1,r));
            if(color.hasError || proof.Failed) throw new InvalidOperationException("Ground color proof rejected.");
            var height=AsyncGPUReadback.Request(relief,relief.mipmapCount-1,r=>Done(2,r));
            if(height.hasError || proof.Failed) throw new InvalidOperationException("Ground relief proof rejected.");
        }
#endif

        internal static Mode Select(string[] args,CopyTextureSupport support)
        {
            if (Array.IndexOf(args,"-valley-parcel-detail")>=0) return Mode.Detail;
            if (Array.IndexOf(args,"-valley-parcel-mip1")<0) return Mode.Reference;
            return (support & CopyTextureSupport.Basic)!=0 ? Mode.Mip1 : Mode.Reference;
        }

        internal readonly struct Plan
        {
            internal readonly int Width, Height, FirstMip;
            internal readonly Rect Area;
            internal int Columns => Math.Max(1,Width>>FirstMip);
            internal int Rows => Math.Max(1,Height>>FirstMip);
            internal float Pitch => Area.width/Columns;

            // Both modes bake at full resolution. The temporary attachment
            // supplies depth/stencil only. The two MRT outputs own colour.
            internal long DepthBytes(GraphicsFormat format) => checked((long)Width*Height*(format switch
            {
                GraphicsFormat.D32_SFloat_S8_UInt=>8,
                GraphicsFormat.D24_UNorm_S8_UInt=>4,
                _=>throw new InvalidOperationException("Missing full ground depth and stencil.")
            }));

            internal void CheckDepth(GraphicsFormat required,GraphicsFormat actual,GraphicsFormat color,
                int width,int height,int samples,int mips)
            {
                if(required!=actual || color!=GraphicsFormat.None || width!=Width || height!=Height ||
                   samples!=1 || mips!=1 || DepthBytes(actual)<=0)
                    throw new InvalidOperationException("Unexpected public ground depth attachment.");
            }

            internal Plan(int width,int height,Vector4 survey,float parcelDepth,Mode mode)
            {
                Width=width;
                Height=height;
                FirstMip=mode==Mode.Mip1 ? 1 : 0;
                // The survey extends past the field texture into the tidal zone.
                Area=new Rect(-survey.z,-survey.w,survey.x,parcelDepth);
            }

            // Logical bytes of the two linear RGBA8 chains. The temporary
            // source pair is additional storage until Unity retires the pool.
            internal long PairBytes(int firstMip)
            {
                long total=0;
                for (int level=firstMip;;level++)
                {
                    int w=Math.Max(1,Width>>level), h=Math.Max(1,Height>>level);
                    total+=(long)w*h*8;
                    if (w==1 && h==1) return total;
                }
            }
        }

        // Both chains belong to one survey. Detach them before either is
        // resized or retired, and publish only after all writes are submitted.
        private static void Detach(Material stone)
        {
            stone.SetFloat("_ParcelLod",0);
            stone.SetTexture("_ParcelTint",null);
            stone.SetTexture("_ParcelRelief",null);
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            RidgePlanting.LandscapeEnvelope.Pair(stone,null,null);
#endif
        }

        internal static void Release(Material stone,RenderTexture? tint,RenderTexture? relief)
        {
            if(Owns(tint,relief)) throw new InvalidOperationException("Unconfirmed ground bake still owns its attachments.");
            Detach(stone);
            if (tint!=null) tint.Release();
            if (relief!=null) relief.Release();
        }

        internal static void Compose(Mode mode,Material stone,Texture2D? parcels,Texture2D? soil,
            List<(MeshCollider surface,Rect area)> ridges,List<Object> owned,
            ref RenderTexture? parcelTint,ref RenderTexture? parcelRelief)
        {
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            if(Supervised && (proving || mode!=Mode.Reference || parcels==null || soil==null))
                throw new InvalidOperationException("Only one full-size Watch ground bake is admitted.");
#endif
            if(Outstanding) throw new InvalidOperationException("Unconfirmed ground bake prevents reuse.");
            if (mode==Mode.Detail || parcels==null || soil==null || SystemInfo.graphicsDeviceType==GraphicsDeviceType.Null)
            {
                Release(stone,parcelTint,parcelRelief);
                if (mode==Mode.Detail) Debug.Log("Public ground detail only");
                return;
            }
            int pass=stone.FindPass("ParcelSurvey");
            if (pass<0 || SystemInfo.supportedRenderTargetCount<2 || !SystemInfo.supportsAsyncGPUReadback)
            {
                Release(stone,parcelTint,parcelRelief);
                throw new InvalidOperationException("Missing ground pass, paired color targets or completion support.");
            }
            Detach(stone);
            var plan=new Plan(parcels.width,parcels.height,stone.GetVector("_RouteExtent"),
                stone.GetFloat("_ParcelDepth"),mode);
            CheckPlan(plan.Width,plan.Height,SystemInfo.maxTextureSize,Outstanding);
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            if(Supervised) RidgePlanting.LandscapeEnvelope.Ground(plan,ridges);
#endif
            int width=plan.Columns, height=plan.Rows;
            RenderTexture Prepare(ref RenderTexture? buffer,string name)
            {
                if (buffer==null)
                {
                    buffer=new RenderTexture(width,height,0,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear)
                    {
                        name=name, useMipMap=true, autoGenerateMips=false, wrapMode=TextureWrapMode.Clamp,
                        filterMode=FilterMode.Trilinear, anisoLevel=2
                    };
                    owned.Add(buffer);
                }
                else if (buffer.width!=width || buffer.height!=height)
                {
                    buffer.Release();
                    buffer.width=width;
                    buffer.height=height;
                }
                return buffer;
            }

            var tint=Prepare(ref parcelTint,"Public ground colour");
            var relief=Prepare(ref parcelRelief,"Public ground relief");
            // A lease can defer native allocation until its first binding.
            static bool Ready(RenderTexture target) => target.IsCreated() || target.Create();
            if (!Ready(tint) || !Ready(relief))
            {
                Release(stone,tint,relief);
                throw new InvalidOperationException("Ground survey textures unavailable.");
            }

            RenderTexture? fullTint=null, fullRelief=null, depth=null;
            GroundProof? claim=null;
            try
            {
                if (plan.FirstMip!=0)
                {
                    var desc=tint.descriptor;
                    desc.width=plan.Width;
                    desc.height=plan.Height;
                    desc.mipCount=Texture.GenerateAllMips;
                    fullTint=RenderTexture.GetTemporary(desc);
                    fullRelief=RenderTexture.GetTemporary(desc);
                    bool Matches(RenderTexture source,RenderTexture target) =>
                        Ready(source) && source.graphicsFormat==target.graphicsFormat &&
                        source.mipmapCount==target.mipmapCount+plan.FirstMip;
                    if (!Matches(fullTint,tint) || !Matches(fullRelief,relief))
                    {
                        throw new InvalidOperationException($"Ground mip pair unavailable: {fullTint.graphicsFormat}/{fullRelief.graphicsFormat} " +
                            $"created={fullTint.IsCreated()}/{fullRelief.IsCreated()} levels={fullTint.mipmapCount}/{fullRelief.mipmapCount} " +
                            $"resident={tint.mipmapCount}/{relief.mipmapCount}.");
                    }
                }
                var a=fullTint ?? tint;
                var b=fullRelief ?? relief;
                // On Metal an MRT with no depth binding left only a 64x64
                // clear and no surveyed pixels. Match the source rectangle,
                // even when the resident pair starts at the second mip.
                // Keep its depth format, dimensions and clear, without a
                // third unused RGBA target. Retire after BOTH mip proofs.
                if(!SystemInfo.IsFormatSupported(a.graphicsFormat,GraphicsFormatUsage.ReadPixels) ||
                   a.graphicsFormat!=b.graphicsFormat || a.mipmapCount!=b.mipmapCount ||
                   (Math.Max(a.width,a.height)>>(a.mipmapCount-1))!=1)
                    throw new InvalidOperationException("No readable ground mip pair.");
                var format=GraphicsFormatUtility.GetDepthStencilFormat(24,8);
                long scratch=plan.DepthBytes(format);
                depth=new RenderTexture(new RenderTextureDescriptor(a.width,a.height,GraphicsFormat.None,format,1));
                if(!Ready(depth)) throw new InvalidOperationException($"Ground survey depth unavailable for {format}.");
                plan.CheckDepth(format,depth.depthStencilFormat,depth.graphicsFormat,
                    depth.width,depth.height,depth.antiAliasing,depth.mipmapCount);
                Debug.Log($"Ground pass {a.width}x{a.height} depth={depth.depthStencilFormat} levels={a.mipmapCount}/{b.mipmapCount} scratchColor={depth.graphicsFormat} scratchBytes={scratch}");
                using var bake=new CommandBuffer { name="Compose public ground" };
                bake.SetRenderTarget(new RenderTargetIdentifier[] { a,b },depth);
                bake.SetViewport(new Rect(0,0,a.width,a.height));
                bake.DisableScissorRect();
                bake.ClearRenderTarget(true,true,Color.clear);
                // URP scales explicit gradients by exp2(camera bias). Before
                // the first camera this multiplier is zero. The public atlas
                // has its own texel pitch even after a scaled viewer frame.
                // Keep the override and restoration in the same GPU stream.
                var viewerBias=Shader.GetGlobalVector(MipBias);
                bake.SetGlobalVector(MipBias,new Vector4(0,1,0,0));
                foreach (var tile in ridges)
                    if (tile.area.Overlaps(plan.Area))
                        bake.DrawMesh(tile.surface.sharedMesh,Matrix4x4.identity,stone,0,pass);
                bake.SetGlobalVector(MipBias,viewerBias);
                bake.GenerateMips(a);
                bake.GenerateMips(b);
                if (plan.FirstMip!=0)
                {
                    for (int m=0;m<tint.mipmapCount;m++)
                    {
                        bake.CopyTexture(a,0,m+plan.FirstMip,tint,0,m);
                        bake.CopyTexture(b,0,m+plan.FirstMip,relief,0,m);
                    }
                }
                if(Supervised && depth.depthStencilFormat!=GraphicsFormat.D32_SFloat_S8_UInt)
                    throw new InvalidOperationException("Ground attachment format changed.");
                claim=pending=new GroundProof { Tint=tint, Relief=relief, Depth=depth,
                    FullTint=fullTint, FullRelief=fullRelief };
                claim.Submit();
                Graphics.ExecuteCommandBuffer(bake);
                if(!Supervised) claim.FinishColdLoad();
            }
            finally
            {
                // After submission even a thrown render call can have GPU
                // readers. Only the two positive completions retire the lease.
                if(claim==null)
                {
                    if(depth!=null) DropDepth(depth);
                    if (fullRelief!=null) RenderTexture.ReleaseTemporary(fullRelief);
                    if (fullTint!=null) RenderTexture.ReleaseTemporary(fullTint);
                    Release(stone,tint,relief);
                }
            }
            stone.SetTexture("_ParcelTint",tint);
            stone.SetTexture("_ParcelRelief",relief);
            stone.SetFloat("_ParcelLod",plan.Pitch);
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            RidgePlanting.LandscapeEnvelope.Pair(stone,tint,relief);
#endif
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            if(!Supervised) Debug.Log("Public ground proved=2 scratch=released");
#endif
            Debug.Log($"Public ground submitted {width}x{height}, soil {soil.width}x{soil.height}");
            if (plan.FirstMip!=0)
                Debug.Log($"Ground mip {plan.FirstMip} {tint.graphicsFormat} levels={tint.mipmapCount} " +
                    $"pairBytes={plan.PairBytes(plan.FirstMip)} temporaryPairBytes={plan.PairBytes(0)}");
        }
    }
}
