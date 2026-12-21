#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Normals=Crossing.RidgePlantSubmission.Normals;

namespace Crossing
{
    internal sealed partial class RidgePlanting
    {
        // Only selected, authorized sites acquire a row. The table belongs to
        // one field and one viewer. Reordering draws changes indices, never
        // the site's original transform or the inverse used for its normals.
        private sealed class SiteTable
        {
            private GraphicsBuffer? poses,normals,selection;
            private readonly MaterialPropertyBlock properties=new();
            private readonly Matrix4x4[] pending=new Matrix4x4[Capacity];
            private readonly Normals[] axes=new Normals[Capacity];
            private int[] slots=Array.Empty<int>(),visible=Array.Empty<int>();
            private int stored,buffered,valid,begin,end;
#if UNITY_EDITOR
            internal Func<int,int,GraphicsBuffer>? Allocate;
            internal int Uploaded;
#endif
            private Material? canopy,bark;
            internal int Size=>slots.Length;
            internal int Count=>stored+buffered;

            internal static bool Fits(int rows,long bytes) =>
                rows>0 && (long)rows*RidgePlantSubmission.MatrixBytes<=bytes;

            private GraphicsBuffer Create(int rows,int stride)
            {
#if UNITY_EDITOR
                if(Allocate!=null) return Allocate(rows,stride);
#endif
                return new GraphicsBuffer(GraphicsBuffer.Target.Structured,rows,stride);
            }

            internal bool Start(int rows,bool reset)
            {
                if(rows>Size)
                {
                    Clear();
                    try
                    {
                        slots=new int[rows];
                        visible=new int[rows];
                        poses=Create(rows,RidgePlantSubmission.MatrixBytes);
                        normals=Create(rows,RidgePlantSubmission.NormalBytes);
                        selection=Create(rows,sizeof(int));
                    }
                    catch(Exception error) when(error is OutOfMemoryException or UnityException)
                    {
                        Clear();
                        return false;
                    }
                    if(!poses.IsValid() || !normals.IsValid() || !selection.IsValid())
                    {
                        Clear();
                        return false;
                    }
                    properties.SetBuffer("_PlantPoses",poses);
                    properties.SetBuffer("_PlantNormals",normals);
                    properties.SetBuffer("_PlantRows",selection);
                }
                else if(reset)
                {
                    Array.Clear(slots,0,rows);
                    stored=buffered=0;
                }
                begin=rows;
                end=0;
                return true;
            }

            // A stand is append-only. Its local index is shared across LODs.
            // The base changes only when this catalogue is rebuilt.
            internal bool Choose(Stand source,int first,int[] selected,int start,int count,int output)
            {
                int origin=first+source.First;
                for(int i=0;i<count;i++)
                {
                    int local=selected[start+i];
                    ref int slot=ref slots[origin+local];
                    if(slot==0)
                    {
                        var pose=source.Matrices[local];
                        if(!Normals.TryAffine(pose,out axes[buffered])) return false;
                        pending[buffered++]=pose;
                        slot=Count;
                        if(buffered==pending.Length) Flush();
                    }
                    int at=output+i;
                    if(at<valid && visible[at]==slot-1) continue;
                    visible[at]=slot-1;
                    if(at<begin) begin=at;
                    if(at>=end) end=at+1;
                }
                return true;
            }

            private void Flush()
            {
                if(buffered==0) return;
                poses!.SetData(pending,0,stored,buffered);
                normals!.SetData(axes,0,stored,buffered);
                stored+=buffered;
                buffered=0;
            }

            internal void Publish(int rows)
            {
                Flush();
                // A lens change can leave all row addresses intact. Publish
                // at most one range, including newly exposed trailing rows.
                if(end>begin) selection!.SetData(visible,begin,begin,end-begin);
                valid=rows;
#if UNITY_EDITOR
                Uploaded=Math.Max(0,end-begin);
#endif
            }

            internal void Refresh(Material wood,Material leaves)
            {
                static void Copy(ref Material? target,Material source)
                {
                    if(!target || target!.shader!=source.shader)
                    {
                        Release(ref target);
                        target=new Material(source){hideFlags=HideFlags.HideAndDontSave};
                    }
                    target!.CopyPropertiesFromMaterial(source);
                    target.EnableKeyword(RidgePlantSubmission.Keyword);
                }
                Copy(ref bark,wood);
                Copy(ref canopy,leaves);
            }

            internal void Draw(RenderParams settings,Mesh mesh,bool leaf,int start,int count)
            {
                properties.SetInteger("_PlantFirst",start);
                settings.matProps=properties;
                settings.material=leaf ? canopy! : bark!;
                Graphics.RenderMeshPrimitives(settings,mesh,0,count);
            }

            private static void Release(ref Material? material)
            {
                if(!material) return;
                if(Application.isPlaying) UnityEngine.Object.Destroy(material);
                else UnityEngine.Object.DestroyImmediate(material);
                material=null;
            }

            // Commands that use a property block are queued for all cameras.
            // Detach on a cut immediately, retain the submitted buffers through
            // this frame, and let Unity own subsequent driver synchronization.
            internal async void Retire()
            {
                try { await Awaitable.EndOfFrameAsync(Application.exitCancellationToken); }
                catch(OperationCanceledException) { }
                finally { Clear(); }
            }

#if UNITY_EDITOR
            internal void Inspect(int length,Action<Matrix4x4[],Normals[],int[]> visit)
            {
                var transforms=new Matrix4x4[Count];
                var basis=new Normals[Count];
                var rows=new int[length];
                poses!.GetData(transforms,0,0,Count);
                normals!.GetData(basis,0,0,Count);
                selection!.GetData(rows,0,0,length);
                visit(transforms,basis,rows);
            }
#endif

            internal void Clear()
            {
                properties.Clear();
                poses?.Dispose();
                normals?.Dispose();
                selection?.Dispose();
                poses=normals=selection=null;
                slots=visible=Array.Empty<int>();
                stored=buffered=valid=0;
                Release(ref bark);
                Release(ref canopy);
            }
        }

        // One list per Ridge field. The same ordered sources drive the regular
        // instancing path, inspection, and the resident rows used on Metal.
        internal sealed class Submissions
        {
            private readonly bool supported;
            private readonly Material wood,leaves;
            private readonly Views planes=new();
            private readonly List<RidgePlanting> owners=new();
            private readonly List<Draw> draws=new();
            private readonly List<(int group,RidgePlanting field,Level level,int first,int start,int count)> parts=new();
            private readonly Dictionary<(Mesh,Material,int,uint),int> open=new();
            private SiteTable table=new();
            private Matrix4x4[] direct=Array.Empty<Matrix4x4>();
            private int seen,sites,directCount,indexed,emitted=-1;
            private bool combine,capture,changed,rebuild=true,available,rejected;
            private Vector3 eye;
            private float scale;
            internal Vector3 Eye=>eye;

            private struct Draw
            {
                internal Mesh Mesh;
                internal RenderParams Settings;
                internal int Start,Count;
                internal bool Resident;
            }

            internal Submissions(Material wood,Material leaves,bool supported)
            {
                this.wood=wood;
                this.leaves=leaves;
                this.supported=supported;
            }

            internal void Begin(Camera lens,bool reclaim,bool staticProbes)
            {
                capture=staticProbes;
                combine=supported && !reclaim && !capture;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                if(RidgePlantSubmission.Active!=null) combine=false;
#endif
                if(!combine && (owners.Count>0 || direct.Length>0 || table.Size>0)) Clear();
                seen=0;
                changed=false;
                (eye,scale)=ReadLens(lens,QualitySettings.lodBias,planes);
            }

            internal void Add(RidgePlanting? field,float foliage=1)
            {
                if(field==null) return;
                bool reused=field.Prepare(eye,scale,planes,field.captured ? foliage : 1);
                if(!combine)
                {
                    field.DrawPrepared(capture);
                    return;
                }
                if(seen==owners.Count)
                {
                    owners.Add(field);
                    rebuild=true;
                }
                else if(!ReferenceEquals(owners[seen],field))
                {
                    owners[seen]=field;
                    rebuild=true;
                }
                seen++;
                changed|=!reused;
            }

            // Preserve the original sector boundaries for casters and groups
            // absent from either frustum. Never let a union admit a hidden draw.
            private void Append(RidgePlanting field,Level level,Bounds bounds,int first,int start,int count)
            {
                var mesh=level.Mesh;
                var settings=level.Settings(bounds);
                bool plain=settings.shadowCastingMode is ShadowCastingMode.Off or ShadowCastingMode.On &&
                    settings.matProps==null && settings.camera==null &&
                    settings.lightProbeUsage==LightProbeUsage.Off && settings.receiveShadows &&
                    (settings.material==wood || settings.material==leaves);
                bool join=plain && settings.shadowCastingMode==ShadowCastingMode.Off &&
                    GeometryUtility.TestPlanesAABB(planes.Direct,bounds) &&
                    GeometryUtility.TestPlanesAABB(planes.Mirror,Reflected(bounds));
                var key=(mesh,settings.material,settings.layer,settings.renderingLayerMask);
                if(join && open.TryGetValue(key,out int index))
                {
                    var prior=draws[index];
                    if(prior.Count+count<=Capacity)
                    {
                        parts.Add((index,field,level,first,start,count));
                        prior.Count+=count;
                        var area=prior.Settings.worldBounds;
                        area.Encapsulate(bounds);
                        prior.Settings.worldBounds=area;
                        draws[index]=prior;
                        return;
                    }
                }
                if(join) open[key]=draws.Count;
                parts.Add((draws.Count,field,level,first,start,count));
                draws.Add(new Draw { Mesh=mesh, Settings=settings, Count=count, Resident=plain });
            }

            // Assign disjoint slices in draw order. Keep the same order and
            // bounds if a material or transform needs ordinary instancing.
            private bool Pack(bool resident)
            {
                if(resident && draws.Exists(draw=>draw.Resident) && !table.Start(sites,rebuild)) return false;
                indexed=directCount=0;
                for(int i=0;i<draws.Count;i++)
                {
                    var draw=draws[i];
                    draw.Resident&=resident;
                    draw.Start=draw.Resident ? indexed : directCount;
                    if(draw.Resident) indexed+=draw.Count;
                    else directCount+=draw.Count;
                    draw.Count=0;
                    draws[i]=draw;
                }
                if(direct.Length<directCount) direct=new Matrix4x4[directCount];
                bool valid=true;
                foreach(var (group,field,level,first,start,count) in parts)
                {
                    var draw=draws[group];
                    int output=draw.Start+draw.Count;
                    if(!draw.Resident) level.Copy(field.selected,start,direct,output,count);
                    else if(valid) valid=table.Choose(level.Source,first,field.selected,start,count,output);
                    draw.Count+=count;
                    draws[group]=draw;
                }
                if(valid && indexed>0) table.Publish(indexed);
                return valid;
            }

            private static bool Eligible(Material source) =>
                source.enableInstancing && source.shader.name=="Crossing/ValleySurface" &&
                source.shader.keywordSpace.FindKeyword(RidgePlantSubmission.Keyword).isValid &&
                RidgePlantSubmission.Compatible(source.GetFloat("_Surface"),source.GetFloat("_BronzeFinish"));

            private void Build(bool resident)
            {
                if(seen<owners.Count)
                {
                    owners.RemoveRange(seen,owners.Count-seen);
                    rebuild=true;
                }
                resident=resident && Eligible(wood) && Eligible(leaves);
                if(available!=resident) { available=resident; rebuild=true; }
                if(!changed && !rebuild) return;
                draws.Clear();
                int total=0;
                foreach(var field in owners)
                {
                    foreach(var (level,bounds,start,count) in field.batches)
                        Append(field,level,bounds,total,start,count);
                    total=checked(total+field.planted);
                }
                // Every stand is append-only. Any change in the owner set or
                // its total size invalidates the mapping from sites to rows.
                rebuild|=total!=sites;
                sites=total;
                // A rejected allocation or singular matrix must not trigger
                // another allocation on every pan. Retry on a fresh catalogue.
                if(rebuild) rejected=false;
                resident=resident && !rejected && SiteTable.Fits(sites,SystemInfo.maxGraphicsBufferSize);
                if(!Pack(resident))
                {
                    rejected=true;
                    table.Clear();
                    Pack(false);
                }
                if(indexed==0 && rebuild) table.Clear();
                open.Clear();
                parts.Clear();
                rebuild=changed=false;
            }

            internal void Submit()
            {
                if(!combine) return;
                // Two camera preparations in the same frame can still have
                // queued work against the first selection. Never overwrite it.
                if(emitted==Time.frameCount)
                {
                    for(int i=0;i<seen;i++) owners[i].DrawPrepared(false);
                    rebuild=true;
                    return;
                }
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                Build(!RidgePlantSubmission.Reference);
#else
                Build(true);
#endif
                if(indexed>0)
                {
                    table.Refresh(wood,leaves);
                    emitted=Time.frameCount;
                }
                foreach(var draw in draws)
                {
                    if(draw.Resident)
                        table.Draw(draw.Settings,draw.Mesh,draw.Settings.material==leaves,draw.Start,draw.Count);
                    else Graphics.RenderMeshInstanced(draw.Settings,draw.Mesh,0,direct,draw.Count,draw.Start);
                }
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                RidgePlantSubmission.Submitted(directCount,indexed,0);
#endif
            }

            internal void Clear()
            {
                owners.Clear();
                draws.Clear();
                parts.Clear();
                open.Clear();
                if(emitted==Time.frameCount && table.Size!=0 && Application.isPlaying)
                {
                    table.Retire();
                    table=new SiteTable();
                }
                else table.Clear();
                direct=Array.Empty<Matrix4x4>();
                sites=indexed=directCount=seen=0;
                changed=false;
                rebuild=true;
            }

#if UNITY_EDITOR
            internal void Inspect(Action<RenderParams,Mesh,Matrix4x4[],int,int> visit)
            {
                Build(false);
                foreach(var draw in draws) visit(draw.Settings,draw.Mesh,direct,draw.Start,draw.Count);
            }
            internal static bool FitsTable(int rows,long bytes)=>SiteTable.Fits(rows,bytes);
            internal int SelectionWrites=>table.Uploaded;
            internal Func<int,int,GraphicsBuffer>? Allocation { set=>table.Allocate=value; }
            internal ArraySegment<Matrix4x4> DirectRows=>new(direct,0,directCount);
            internal int InspectTable(Action<Matrix4x4[],Normals[],int[]> visit)
            {
                Build(true);
                if(indexed>0) table.Inspect(indexed,visit);
                return indexed;
            }
            internal int Retained=>direct.Length+table.Size;
            internal bool Combining=>combine;
#endif
        }
    }
}
