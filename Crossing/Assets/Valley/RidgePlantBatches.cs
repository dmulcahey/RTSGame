#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Crossing
{
    internal sealed partial class RidgePlanting
    {
        // One submission list belongs to a Ridge field. Owners still choose their
        // own LOD, visibility and authorized rows. Only identical non-casting
        // draws can share a call. Local-light shadow volumes stay sectorized.
        internal sealed class Submissions
        {
            private readonly bool supported;
            private readonly Material wood,leaves;
            private readonly Views planes=new();
            private readonly List<RidgePlanting> owners=new();
            private int seen;
            private bool combine,changed;
            private Vector3 eye;
            private float scale;
            internal Vector3 Eye=>eye;
            private readonly List<Draw> draws=new();
            private readonly Dictionary<(Mesh,Material,int,uint),int> open=new();
            private readonly List<(int group,Matrix4x4[] data,int start,int count)> copies=new();
            private Matrix4x4[] joined=Array.Empty<Matrix4x4>();
            private int required;

            private struct Draw
            {
                internal Mesh Mesh;
                internal RenderParams Settings;
                internal Matrix4x4[]? Data;
                internal int Start,Count;
            }

            internal Submissions(Material wood,Material leaves,bool supported)
            {
                this.wood=wood;
                this.leaves=leaves;
                this.supported=supported;
            }

            internal void Begin(Camera lens,bool reclaim)
            {
                combine=supported && !reclaim;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                if(RidgePlantSubmission.Active!=null) combine=false;
#endif
                if(!combine && (owners.Count>0 || joined.Length>0)) Clear();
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
                    field.DrawPrepared();
                    return;
                }
                if(seen==owners.Count)
                {
                    owners.Add(field);
                    changed=true;
                }
                else if(!ReferenceEquals(owners[seen],field))
                {
                    owners[seen]=field;
                    changed=true;
                }
                seen++;
                changed|=!reused;
            }

            // Source RenderParams all come from Stand, which fixes the remaining
            // flags. A custom material, camera, property block or caster is never
            // absorbed into a different draw. A union must not pull an absent
            // batch into either the direct or the reflected frustum.
            private void Append(Mesh mesh,RenderParams settings,Matrix4x4[] data,int start,int count)
            {
                bool eligible=settings.shadowCastingMode==ShadowCastingMode.Off &&
                    settings.matProps==null && settings.camera==null &&
                    settings.lightProbeUsage==LightProbeUsage.Off && settings.receiveShadows &&
                    (settings.material==wood || settings.material==leaves) &&
                    GeometryUtility.TestPlanesAABB(planes.Direct,settings.worldBounds) &&
                    GeometryUtility.TestPlanesAABB(planes.Mirror,Reflected(settings.worldBounds));
                var key=(mesh,settings.material,settings.layer,settings.renderingLayerMask);
                if(eligible && open.TryGetValue(key,out int index))
                {
                    var prior=draws[index];
                    if(prior.Count+count<=Capacity)
                    {
                        if(prior.Data!=null)
                        {
                            copies.Add((index,prior.Data,prior.Start,prior.Count));
                            required+=prior.Count;
                            prior.Data=null;
                        }
                        copies.Add((index,data,start,count));
                        required+=count;
                        prior.Count+=count;
                        var area=prior.Settings.worldBounds;
                        area.Encapsulate(settings.worldBounds);
                        prior.Settings.worldBounds=area;
                        draws[index]=prior;
                        return;
                    }
                }
                if(eligible) open[key]=draws.Count;
                draws.Add(new Draw{ Mesh=mesh, Settings=settings, Data=data, Start=start, Count=count });
            }

            private void Build()
            {
                if(seen<owners.Count)
                {
                    owners.RemoveRange(seen,owners.Count-seen);
                    changed=true;
                }
                if(!changed) return;
                draws.Clear();
                required=0;
                int selected=0;
                foreach(var field in owners)
                {
                    selected=checked(selected+field.used);
                    foreach(var (level,bounds,start,count) in field.batches)
                        Append(level.Mesh,level.Settings(bounds),field.poses,start,count);
                }
                Join(selected);
                changed=false;
            }

            private void Join(int selected)
            {
                // Full batches and unmatched tails keep pointing at their owner's
                // prepared poses. Copy just the ranges that span multiple sources.
                if(joined.Length<required)
                {
                    int size=(int)Math.Min(selected,Math.Max(required,joined.LongLength*2));
                    joined=new Matrix4x4[size];
                }
                int offset=0;
                for(int i=0;i<draws.Count;i++)
                {
                    var draw=draws[i];
                    if(draw.Data!=null) continue;
                    draw.Data=joined;
                    draw.Start=offset;
                    offset+=draw.Count;
                    draw.Count=0;
                    draws[i]=draw;
                }
                foreach(var (group,data,start,count) in copies)
                {
                    var draw=draws[group];
                    Array.Copy(data,start,joined,draw.Start+draw.Count,count);
                    draw.Count+=count;
                    draws[group]=draw;
                }
                copies.Clear();
                open.Clear();
            }

            internal void Submit()
            {
                if(!combine) return;
                Build();
                foreach(var draw in draws)
                    Graphics.RenderMeshInstanced(draw.Settings,draw.Mesh,0,draw.Data!,draw.Count,draw.Start);
            }

            internal void Clear()
            {
                owners.Clear();
                draws.Clear();
                copies.Clear();
                open.Clear();
                joined=Array.Empty<Matrix4x4>();
                required=seen=0;
                changed=false;
            }

#if UNITY_EDITOR
            internal void Inspect(Action<RenderParams,Mesh,Matrix4x4[],int,int> visit)
            {
                Build();
                foreach(var draw in draws) visit(draw.Settings,draw.Mesh,draw.Data!,draw.Start,draw.Count);
            }
            internal int JoinedRows=>required;
            internal int Retained=>joined.Length;
            internal bool Combining=>combine;
#endif
        }
    }
}
