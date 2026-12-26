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

            internal Plan(int width,int height,Vector4 survey,float parcelDepth,Mode mode)
            {
                Width=width;
                Height=height;
                FirstMip=mode==Mode.Mip1 ? 1 : 0;
                // The road mask extends past the fields on coastal boards.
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
        }

        internal static void Release(Material stone,RenderTexture? tint,RenderTexture? relief)
        {
            Detach(stone);
            if (tint!=null) tint.Release();
            if (relief!=null) relief.Release();
        }

        internal static void Compose(Mode mode,RidgeMap layout,Material stone,Texture2D? parcels,Texture2D? soil,
            List<(MeshCollider surface,Rect area)> ridges,List<Object> owned,
            ref RenderTexture? parcelTint,ref RenderTexture? parcelRelief)
        {
            if (mode==Mode.Detail || !layout.Wilds || parcels==null || soil==null)
            {
                Release(stone,parcelTint,parcelRelief);
                if (mode==Mode.Detail) Debug.Log("Public ground detail only");
                return;
            }
            int pass=stone.FindPass("ParcelSurvey");
            if (pass<0 || SystemInfo.supportedRenderTargetCount<2)
            {
                Release(stone,parcelTint,parcelRelief);
                Debug.LogWarning("No public ground pass or second colour target. Retaining detailed field materials.");
                return;
            }
            Detach(stone);
            var plan=new Plan(parcels.width,parcels.height,stone.GetVector("_RouteExtent"),
                stone.GetFloat("_ParcelDepth"),mode);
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
                Debug.LogWarning("Ground survey textures unavailable. Retaining detailed field materials.");
                return;
            }

            RenderTexture? fullTint=null, fullRelief=null, depth=null;
            bool submitted=false;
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
                        Debug.LogWarning($"Ground mip pair unavailable: {fullTint.graphicsFormat}/{fullRelief.graphicsFormat} " +
                            $"created={fullTint.IsCreated()}/{fullRelief.IsCreated()} levels={fullTint.mipmapCount}/{fullRelief.mipmapCount} " +
                            $"resident={tint.mipmapCount}/{relief.mipmapCount}. Retaining detailed field materials.");
                        return;
                    }
                }
                var a=fullTint ?? tint;
                var b=fullRelief ?? relief;
                // On Metal an MRT with no depth binding left only a 64x64
                // clear and no surveyed pixels. Match the source rectangle,
                // even when the resident pair starts at the second mip.
                // Use the same colour/depth allocation as the working
                // immediate draw, but bind only its depth plane. Neither
                // permanent colour target carries depth across frames.
                depth=RenderTexture.GetTemporary(a.width,a.height,24,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);
                if (!Ready(depth) || depth.depthStencilFormat==GraphicsFormat.None)
                {
                    Debug.LogWarning($"Ground survey depth unavailable: created={depth.IsCreated()} " +
                        $"format={depth.depthStencilFormat}. Retaining detailed field materials.");
                    return;
                }
                Debug.Log($"Ground pass {a.width}x{a.height} depth={depth.depthStencilFormat} levels={a.mipmapCount}/{b.mipmapCount}");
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
                Graphics.ExecuteCommandBuffer(bake);
                submitted=true;
            }
            finally
            {
                if (depth!=null) RenderTexture.ReleaseTemporary(depth);
                if (fullRelief!=null) RenderTexture.ReleaseTemporary(fullRelief);
                if (fullTint!=null) RenderTexture.ReleaseTemporary(fullTint);
                if (!submitted) Release(stone,tint,relief);
            }
            stone.SetTexture("_ParcelTint",tint);
            stone.SetTexture("_ParcelRelief",relief);
            stone.SetFloat("_ParcelLod",plan.Pitch);
            Debug.Log($"Public ground submitted {width}x{height}, soil {soil.width}x{soil.height}");
            if (plan.FirstMip!=0)
                Debug.Log($"Ground mip {plan.FirstMip} {tint.graphicsFormat} levels={tint.mipmapCount} " +
                    $"pairBytes={plan.PairBytes(plan.FirstMip)} temporaryPairBytes={plan.PairBytes(0)}");
        }
    }
}
