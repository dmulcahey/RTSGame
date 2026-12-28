#nullable enable
using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace Crossing
{
    // URP's cubemap probes supply distant radiance, but a nearby moving girder
    // must stay attached to its reflection as the viewer moves. A second URP
    // camera per active view supplies that parallax using normal camera passes.
    internal sealed class RiverMirror : IDisposable
    {
        private readonly Camera source, reflected;
        internal Camera Lens => reflected;
        // The direct depth refresh follows the original water-volume test.
        // Only submitting and binding the second camera depends on exposure.
        internal bool WaterInView { get; private set; }
        private bool planar;
        // Keep the detailed public terrain in the direct lenses and its
        // coarser sibling in the river. Both exclude UI and private probes.
        internal const int Landscape=13, Return=14;
        private readonly Plane[] planes = new Plane[6];
        private readonly int clipMatrix, eye, texture;
        private readonly RenderTexture view;
        private TargetState viewState;
        // Use only referenced triangles, never the dry vertices of the sea
        // grid. The public survey and fixed strips have independent lifetimes.
        // A key selects storage only. A wide triangle expands its whole page,
        // including offshore corners well outside the nominal patch.
        internal sealed class Footprint
        {
            // Spatial index granularity, in metres. This partitions CPU work,
            // never water extent or draw distance. No per-frame allocations.
            private const int Patch = 8, PageShift = 4;
            private const float Padding = .0625f;
            private sealed class Page
            {
                internal Bounds Box;
                internal readonly Dictionary<(int x,int z,bool channel),(Bounds Box,Vector4 Support)> Patches = new();
                internal Page(Bounds first) => Box = first;
            }
            private readonly Dictionary<(int,int),Page> pages = new();
            private DryBank? bank;
            private float crest=float.NegativeInfinity;
            internal bool PendingCuts { get; set; }=true;
            internal void Clear()
            {
                bank=null;
                PendingCuts=true;
                crest=float.NegativeInfinity;
                pages.Clear();
            }

            // TidalBank appends Ground unchanged to the end of Surface. Only
            // that original draw can certify coverage, never a clipped copy.
            internal void BindBank(MeshFilter filter,Mesh visual,MeshCollider picker,Material stone)
                => bank=DryBank.Bind(filter,visual,picker,stone);

            internal bool SupportedBank=>bank?.Supported==true;

            internal bool Screened(Camera lens,Plane[] planes,Footprint fixedWater)
                => !PendingCuts && bank!=null && bank.Covers(lens,planes,this,fixedWater,Math.Max(crest,fixedWater.crest));

            internal void Add(Vector3 a, Vector3 b, Vector3 c, Vector3 expansion) =>
                Register(a,b,c,expansion,false);

            // Only a known, level upper-channel draw uses the tighter
            // displacement proof. A coincident sea or unknown mesh must
            // keep its own envelope, even within the same spatial patch.
            internal void AddChannel(Vector3 a, Vector3 b, Vector3 c, Vector3 expansion) =>
                Register(a,b,c,expansion,expansion.Equals(new Vector3(1,4,0)) &&
                    a.y==ValleyFall.Water && b.y==ValleyFall.Water && c.y==ValleyFall.Water);

            private void Register(Vector3 a, Vector3 b, Vector3 c, Vector3 expansion, bool channel)
            {
                var lo = Vector3.Min(a,Vector3.Min(b,c));
                var hi = Vector3.Max(a,Vector3.Max(b,c));
                int x = Mathf.FloorToInt(lo.x/Patch), z = Mathf.FloorToInt(lo.z/Patch);
                var id = (x >> PageShift,z >> PageShift);
                Bounds box = default;
                box.SetMinMax(lo,hi);
                // Same vertex displacement envelope as the actual mesh.
                // Include a small rounding guard at the far extent.
                box.Expand(expansion + Vector3.one*Padding);
                crest=Math.Max(crest,box.max.y);
                if (!pages.TryGetValue(id,out var page))
                    pages.Add(id,page = new Page(box));
                // The empty corner of a coastal box can cross the lens even
                // when its slanting bank is entirely outside. Enclose every
                // referenced vertex and its displacement along x±z as well.
                static Vector4 Diagonals(Vector3 p) => new(p.x+p.z,p.x-p.z,p.z-p.x,-p.x-p.z);
                var support=Vector4.Max(Vector4.Max(Diagonals(a),Diagonals(b)),Diagonals(c))
                    +Vector4.one*((expansion.x+expansion.z)*.5f+Padding);
                if (page.Patches.TryGetValue((x,z,channel),out var old))
                {
                    support=Vector4.Max(support,old.Support);
                    if (old.Box.Contains(box.min) && old.Box.Contains(box.max) && support.Equals(old.Support)) return;
                    box.Encapsulate(old.Box);
                }
                page.Patches[(x,z,channel)] = (box,support);
                page.Box.Encapsulate(box);
            }

            // The direct depth refresh keeps the full mesh envelope. For a
            // planar receiver wholly upstream of the drainage handoff, the
            // fixed wake has faded to zero (ValleyRiver.Vertex). SeaSwell
            // can lift a creek by .029 m, open tide by .057 m. Keep the
            // full half-metre tidal allowance and rounding margin. Tighten
            // only the level RiverBanks envelope, never an unknown bound.
            private static Bounds Receiver(Bounds patch)
            {
                if (patch.min.z < RidgeMap.DrainageStart*.001f) return patch;
                var size = patch.size;
                size.y = 1f+Padding;
                patch.size = size;
                return patch;
            }

            internal bool Intersects(Plane[] lens) => Intersects(lens,false,out _);

            internal bool Intersects(Plane[] lens, bool checkReceiver, out bool exposed)
            {
                exposed = false;
                bool volume = false;
                foreach (var page in pages.Values)
                {
                    if (!GeometryUtility.TestPlanesAABB(lens,page.Box)) continue;
                    foreach (var entry in page.Patches)
                    {
                        var patch = entry.Value.Box;
                        if (!GeometryUtility.TestPlanesAABB(lens,patch)) continue;
                        volume = true;
                        if (checkReceiver && entry.Key.channel && !GeometryUtility.TestPlanesAABB(lens,Receiver(patch))) continue;
                        exposed = true;
                        return true;
                    }
                }
                return volume;
            }

            // Distances to each pair of opposite side planes are proportional
            // to the two viewport margins at a point in front of the eye.
            // Bound the smaller margin over the entire expanded receiver by
            // combining its minimum distance with the opposite maximum.
            // Any uncertain or large window uses the original full lens.
            internal bool Window(Plane[] planes,ref Vector4 lower,ref Vector4 upper,ref int budget)
            {
                static float Margin(float low,float opposite) => low>0 ? low/(low+opposite) : 0;
                static float Reach(Vector3 n,Vector3 c,Vector3 e,Vector4 support,float pad,out float radius)
                {
                    float x=Mathf.Abs(n.x),z=Mathf.Abs(n.z);
                    radius=x*e.x+Mathf.Abs(n.y)*e.y+z*e.z+pad;
                    // Resolve the smaller horizontal component along
                    // its diagonal. The remaining axis keeps its box.
                    float corner=(n.x<0 ? -c.x : c.x)+(n.z<0 ? -c.z : c.z)+e.x+e.z;
                    float trim=corner-support[(n.x<0 ? 2 : 0)+(n.z<0 ? 1 : 0)];
                    return radius-Mathf.Min(x,z)*Mathf.Max(0,trim);
                }
                foreach (var page in pages.Values)
                {
                    if (!GeometryUtility.TestPlanesAABB(planes,page.Box)) continue;
                    foreach (var entry in page.Patches)
                    {
                        if (--budget<0) return false;
                        var patch=entry.Value;
                        var box=entry.Key.channel ? Receiver(patch.Box) : patch.Box;
                        if (!GeometryUtility.TestPlanesAABB(planes,box)) continue;
                        var c=box.center;
                        var e=box.extents;
                        var low=Vector4.zero;
                        var high=Vector4.zero;
                        bool outside=false;
                        for (int i=0;i<4;i++)
                        {
                            float distance=planes[i].GetDistanceToPoint(c);
                            high[i]=distance+Reach(planes[i].normal,c,e,patch.Support,Padding,out float radius);
                            low[i]=distance-radius;
                            if (high[i]<0) { outside=true; break; }
                        }
                        // An actual point must pass any positive combination
                        // of adjacent sides. In addition to their sum, test
                        // the combinations aligned to the patch diagonals.
                        // A sloping shore may miss a corner at a shallow
                        // angle even when equal weights admit it.
                        for (int i=0;i<2 && !outside;i++)
                        for (int j=2;j<4;j++)
                        {
                            if (low[i]>0 || low[j]>0) continue;
                            var a=planes[i]; var b=planes[j];
                            float da=a.GetDistanceToPoint(c),db=b.GetDistanceToPoint(c);
                            bool Miss(float x,float y)
                            {
                                if (!(x*y<0)) return false;
                                float t=Mathf.Abs(y)/(Mathf.Abs(x)+Mathf.Abs(y));
                                var n=a.normal*t+b.normal*(1-t);
                                return da*t+db*(1-t)+Reach(n,c,e,patch.Support,Padding,out _) < 0;
                            }
                            var u=a.normal; var v=b.normal;
                            if (da+db+Reach(u+v,c,e,patch.Support,2*Padding,out _) < 0 ||
                                Miss(u.x+u.z,v.x+v.z) || Miss(u.x-u.z,v.x-v.z))
                            {
                                outside=true;
                                break;
                            }
                        }
                        if (outside) continue;
                        var margins=new Vector4(Margin(low.x,high.y),Margin(low.y,high.x),
                            Margin(low.z,high.w),Margin(low.w,high.z));
                        // Keep the whole displaced patch in one group. Only
                        // split the proof if the two windows really separate.
                        if (margins.z>=.5f) upper=Vector4.Min(upper,margins);
                        else lower=Vector4.Min(lower,margins);
                        if (lower.Equals(Vector4.zero)) return false;
                    }
                }
                return true;
            }
        }
        // A ray hit is only a search hint. Certify a connected patch of
        // opaque triangles with no unpaired edge inside the padded receiver
        // window. Its signed winding is constant over that whole window.
        // A clockwise winding proves a front-facing cover even on a fold.
        private sealed class DryBank
        {
            private readonly MeshFilter filter;
            private readonly MeshCollider picker;
            private readonly Mesh visual,ground;
            private readonly MeshRenderer draw;
            private readonly Material stone;
            private readonly Shader shader;
            private readonly int stride;
            private const float Guard=.0625f; // metres, as for the water envelope
            // Bound CPU search only. A close dry view over fine shoreline
            // rows spans 1,000 faces but needs only 94 cross-row hints.
            // Exhausting either budget keeps the ordinary mirror.
            private const int Limit=1024, HintLimit=128;
            private readonly Plane[] window=new Plane[6];
            private readonly int[] queue=new int[Limit];
            private readonly HashSet<int> queued=new(Limit);
            private readonly HashSet<(int,int)> directed=new(3*Limit);
            private int count,open,winding;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            private bool observed;
#endif

            internal static DryBank? Bind(MeshFilter filter,Mesh visual,MeshCollider picker,Material stone)
            {
                Mesh ground=picker.sharedMesh;
                var renderer=filter.GetComponent<MeshRenderer>();
                if (!ground || !ground.isReadable || !renderer || !stone ||
                    stone.shader.name!="Crossing/ValleySurface" ||
                    ground.indexFormat!=IndexFormat.UInt32 || ground.subMeshCount!=1 ||
                    ground.GetSubMesh(0).baseVertex!=0 || ground.GetSubMesh(0).indexStart!=0 ||
                    ground.GetTopology(0)!=MeshTopology.Triangles ||
                    ground.GetVertexAttributeStream(VertexAttribute.Position)!=0 ||
                    ground.GetVertexAttributeOffset(VertexAttribute.Position)!=0 ||
                    ground.GetVertexAttributeFormat(VertexAttribute.Position)!=VertexAttributeFormat.Float32 ||
                    ground.GetVertexAttributeDimension(VertexAttribute.Position)!=3) return null;
                return new DryBank(filter,visual,picker,ground,renderer,stone);
            }

            private DryBank(MeshFilter filter,Mesh visual,MeshCollider picker,Mesh ground,
                MeshRenderer draw,Material stone)
            {
                this.filter=filter; this.visual=visual; this.picker=picker; this.ground=ground;
                this.draw=draw; this.stone=stone; shader=stone.shader;
                stride=ground.GetVertexBufferStride(0)/sizeof(float);
            }

            internal bool Supported=>shader && shader.isSupported;

            private bool Intact(Camera lens) =>
                filter && visual && picker && ground && draw && stone && shader &&
                draw.enabled && draw.gameObject.activeInHierarchy && !draw.forceRenderingOff &&
                picker.enabled && !picker.convex && picker.sharedMesh==ground && ground.isReadable &&
                filter.sharedMesh==visual && !draw.HasPropertyBlock() && !draw.isPartOfStaticBatch &&
                draw.localToWorldMatrix.Equals(Matrix4x4.identity) &&
                (lens.cullingMask & (1<<draw.gameObject.layer))!=0 &&
                draw.shadowCastingMode!=ShadowCastingMode.ShadowsOnly &&
                draw.sharedMaterial==stone && stone.shader==shader &&
                stone.renderQueue==(int)RenderQueue.Geometry && stone.GetShaderPassEnabled("UniversalForwardOnly") &&
                stone.GetFloat("_Surface")==1 && stone.GetFloat("_RidgeEquipment")==0 &&
                stone.GetFloat("_RidgeLoss")==0 && stone.GetVector("_FootingGrid").w==0;

            internal bool Covers(Camera lens,Plane[] planes,Footprint survey,Footprint fixedWater,float crest)
            {
                if (!(lens.transform.position.y>crest+Guard) || !float.IsFinite(crest) ||
                    lens.stereoEnabled || lens.orthographic || !Intact(lens)) return false;
                var p=lens.projectionMatrix;
                if (!(p.m00>0 && p.m11>0 && p.m01==0 && p.m10==0 && p.m02==0 && p.m12==0 &&
                      p.m20==0 && p.m21==0 && p.m32==-1 && p.m33==0 &&
                      lens.worldToCameraMatrix.determinant<0)) return false;
                int budget=Limit,hints=0;
                count=0;
                var lower=Vector4.one;
                var upper=Vector4.one;
                bool bounded=survey.Window(planes,ref lower,ref upper,ref budget) &&
                    fixedWater.Window(planes,ref lower,ref upper,ref budget);
                // A single rectangle spanning disjoint pieces of water
                // also includes the intervening dry shore. Prove each
                // piece independently, sharing the same face and ray limits.
                bool covered;
                if (bounded && lower.w+upper.z>1 && Bounded(lower) && Bounded(upper))
                    covered=Covered(lens,planes,lower,crest,ref hints) &&
                        Covered(lens,planes,upper,crest,ref hints);
                else
                    covered=Covered(lens,planes,bounded ? Vector4.Min(lower,upper) : Vector4.zero,crest,ref hints);
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                if (!observed && count>0)
                {
                    Debug.Log($"River dry bank covered={covered} triangles={count} open={open} winding={winding}");
                    observed=true;
                }
#endif
                return covered;
            }

            private static bool Bounded(Vector4 m)=>m.x+m.y<1 && m.z+m.w<1;

            private bool Covered(Camera lens,Plane[] planes,Vector4 margins,float crest,ref int hints)
            {
                var aim=new Vector3(.5f,.5f);
                if (Bounded(margins) && !margins.Equals(Vector4.zero))
                {
                    // The plane at fraction t between two opposite sides is
                    // (1-t)*nearSide - t*opposite. Normalize distance too.
                    for (int i=0;i<4;i++)
                    {
                        float t=margins[i];
                        var a=planes[i]; var b=planes[i^1];
                        var n=a.normal*(1-t)-b.normal*t;
                        float length=n.magnitude;
                        if (!(length>0)) return false;
                        window[i]=new Plane(n/length,(a.distance*(1-t)-b.distance*t)/length);
                    }
                    window[4]=planes[4]; window[5]=planes[5];
                    planes=window;
                    aim=new Vector3((1+margins.x-margins.y)*.5f,(1+margins.z-margins.w)*.5f);
                }
                if (!picker.Raycast(lens.ViewportPointToRay(aim),out var hit,
                    lens.farClipPlane) || hit.triangleIndex<0) return false;
                // No mesh copy, GPU readback or borrowed buffer across edits.
                using var data=Mesh.AcquireReadOnlyMeshData(ground);
                var patch=new Patch(data[0],stride,planes,crest,lens.transform.position.y,lens.nearClipPlane);
                return Trace(patch,hit.triangleIndex,ref hints);
            }

            private readonly struct Patch
            {
                private readonly NativeArray<int> indices;
                private readonly NativeArray<float> vertices;
                private readonly int stride;
                private readonly Plane[] planes;
                private readonly float crest,near,clearance;
                internal Patch(Mesh.MeshData mesh,int stride,Plane[] planes,float crest,float eye,float near)
                {
                    indices=mesh.GetIndexData<int>();
                    vertices=mesh.GetVertexData<float>(0);
                    this.stride=stride; this.planes=planes; this.crest=crest; this.near=near;
                    // For any descending ray, depth separation from the
                    // highest possible water is >= near/z * (y-crest)/(eye-crest).
                    // Keep four 16-bit depth units even after rounding.
                    clearance=(eye-crest)*(4f/65535f)/near;
                }
                internal int Triangles=>indices.Length/3;
                internal int At(int triangle,int side)=>indices[triangle*3+side];
                internal Vector3 Point(int vertex)
                {
                    int at=vertex*stride;
                    return new Vector3(vertices[at],vertices[at+1],vertices[at+2]);
                }
                internal bool Solid(Vector3 v)
                {
                    float depth=planes[4].GetDistanceToPoint(v);
                    return depth>Guard && planes[5].GetDistanceToPoint(v)>Guard &&
                        v.y-crest>Guard+clearance*(depth+near);
                }
                internal bool Has(int triangle,int a,int b)
                {
                    if ((uint)triangle>=(uint)Triangles) return false;
                    int i=At(triangle,0),j=At(triangle,1),k=At(triangle,2);
                    return i==a && j==b || j==a && k==b || k==a && i==b;
                }
                internal bool Outside(Vector3 a,Vector3 b,ref int winding)
                {
                    for(int i=0;i<4;i++)
                    {
                        if (!(planes[i].GetDistanceToPoint(a)<-Guard &&
                              planes[i].GetDistanceToPoint(b)<-Guard)) continue;
                        // Count intersections with the positive horizontal
                        // half-line. Only the right boundary can cross it.
                        if (i==1)
                        {
                            bool up=planes[2].GetDistanceToPoint(a)>planes[3].GetDistanceToPoint(a);
                            bool to=planes[2].GetDistanceToPoint(b)>planes[3].GetDistanceToPoint(b);
                            if (up!=to) winding+=to ? 1 : -1;
                        }
                        return true;
                    }
                    return false;
                }
            }

            private bool Enqueue(int face)
            {
                if (queued.Contains(face)) return true;
                if (count==Limit) return false;
                queued.Add(face);
                queue[count++]=face;
                return true;
            }

            private bool Edge(in Patch patch,int face,int a,int b,Vector3 u,Vector3 v)
            {
                if (patch.Outside(u,v,ref winding)) return true;
                if (!directed.Add((a,b))) return false;
                if (directed.Contains((b,a))) { open--; return true; }
                open++;
                // Most mates share this quad or its immediate neighbours.
                for(int offset=1;offset<=3;offset++)
                {
                    if (patch.Has(face+offset,b,a)) return Enqueue(face+offset);
                    if (patch.Has(face-offset,b,a)) return Enqueue(face-offset);
                }
                // Leave row breaks open. One seed in the next row can
                // close many of these edges by index alone.
                return true;
            }

            private bool Extend(in Patch patch,in Bounds bounds,ref int cursor,ref int hints)
            {
                // Visit each side at most once after all local mates have
                // been consumed. A missed hint never discharges an edge.
                while(cursor<3*count)
                {
                    int face=queue[cursor/3], side=cursor%3;
                    cursor++;
                    int a=patch.At(face,side), b=patch.At(face,(side+1)%3);
                    if (!directed.Contains((a,b)) || directed.Contains((b,a))) continue;
                    var u=patch.Point(a); var v=patch.Point(b);
                    var edge=v-u;
                    var across=new Vector3(-edge.z,0,edge.x);
                    float width=Mathf.Max(Mathf.Abs(edge.x),Mathf.Abs(edge.z));
                    if (!(width>0)) continue;
                    var middle=(u+v)*.5f;
                    middle.y=bounds.max.y+1;
                    // The next row can be only 1 mm wide even across a
                    // 2 m edge. Seek a quarter millimetre across it first,
                    // then use the wider hint if the ray rounded onto it.
                    for(int i=0;i<2;i++)
                    {
                        if (hints==HintLimit) return false;
                        hints++;
                        var offset=i==0 ? across*(.00025f/width) : across*.03125f;
                        var ray=new Ray(middle+offset,Vector3.down);
                        if (picker.Raycast(ray,out var hit,bounds.size.y+2) &&
                            patch.Has(hit.triangleIndex,b,a)) return Enqueue(hit.triangleIndex);
                    }
                }
                return false;
            }

            private bool Trace(in Patch patch,int first,ref int hints)
            {
                open=winding=0;
                queued.Clear(); directed.Clear();
                int ready=count,cursor=3*count;
                if ((uint)first>=(uint)patch.Triangles || !Enqueue(first)) return false;
                var bounds=picker.bounds;
                do
                {
                    while(ready<count)
                    {
                        int t=queue[ready++],a=patch.At(t,0),b=patch.At(t,1),c=patch.At(t,2);
                        var u=patch.Point(a); var v=patch.Point(b); var w=patch.Point(c);
                        if (!patch.Solid(u) || !patch.Solid(v) || !patch.Solid(w) ||
                            !Edge(patch,t,a,b,u,v) || !Edge(patch,t,b,c,v,w) ||
                            !Edge(patch,t,c,a,w,u)) return false;
                    }
                    if (open==0) return winding<0;
                }
                while(count<Limit && Extend(patch,bounds,ref cursor,ref hints));
                return false;
            }
        }
        private readonly bool wideRiver;
        private static readonly bool Packed = Array.IndexOf(Environment.GetCommandLineArgs(), "-river-packed-hdr") >= 0;
        private const GraphicsFormat PackedFormat = GraphicsFormat.B10G11R11_UFloatPack32;
        internal static readonly bool Lit = Array.IndexOf(Environment.GetCommandLineArgs(), "-river-lit") >= 0;
        private static readonly bool Disabled = Lit || Array.IndexOf(Environment.GetCommandLineArgs(), "-river-no-mirror") >= 0;

        internal static void Configure()
        {
            bool screen = Lit && Array.IndexOf(Environment.GetCommandLineArgs(), "-river-lit-base") < 0;
            if (UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline is not UniversalRenderPipelineAsset pipeline)
                return;
            bool found = false;
            foreach (var renderer in pipeline.rendererDataList)
            foreach (var feature in renderer.rendererFeatures)
            {
                if (feature is not ScreenSpaceReflectionRendererFeature reflections) continue;
                reflections.SetActive(screen);
                Debug.Log($"RIVER CONTROL lit={Lit} SSR={reflections.isActive} planar={!Disabled}");
                found = true;
            }
            if (screen && !found) throw new InvalidOperationException("Screen-space reflection comparison unavailable");
        }

        internal RiverMirror(Camera original, string suffix, int renderer = -1, bool wideRiver = false)
        {
            this.wideRiver = wideRiver;
            source = original;
            clipMatrix = Shader.PropertyToID("_RiverProjection" + suffix);
            eye = Shader.PropertyToID("_RiverEye" + suffix);
            texture = Shader.PropertyToID("_RiverView" + suffix);
            view = Target(suffix, Packed);
            reflected = new GameObject("River reflection " + suffix).AddComponent<Camera>();
            reflected.transform.SetParent(source.transform.parent, false);
            reflected.enabled = false;
            reflected.depth = suffix == "A" ? -12 : -14;
            reflected.clearFlags = CameraClearFlags.Skybox;
            reflected.allowHDR = true;
            reflected.allowMSAA = false;
            var data = reflected.GetUniversalAdditionalCameraData();
            if (renderer >= 0) data.SetRenderer(renderer);
            data.renderPostProcessing = false;
            data.requiresColorOption = CameraOverrideOption.Off;
            data.requiresDepthOption = CameraOverrideOption.Off;
            data.volumeLayerMask = 0;
            data.renderShadows = true;
            // The active mirror must be bound for adaptive resizing before Prepare.
            // Leave Ridge's unused companion unbound until its first visible pass.
            if (!wideRiver || suffix != "B") reflected.targetTexture = view;
        }

        private static void CheckPacked()
        {
            void Check(GraphicsFormat format)
            {
                GraphicsFormatUsage required = GraphicsFormatUsage.None, missing = GraphicsFormatUsage.None;
                bool Supports(GraphicsFormatUsage usage)
                {
                    required |= usage;
                    if (SystemInfo.IsFormatSupported(format, usage)) return true;
                    missing |= usage;
                    return false;
                }

                // Query every capability, even if the first one fails.
                bool render = Supports(GraphicsFormatUsage.Render);
                bool sample = Supports(GraphicsFormatUsage.Sample);
                bool linear = Supports(GraphicsFormatUsage.Linear);
                bool blend = Supports(GraphicsFormatUsage.Blend);
                bool combined = SystemInfo.IsFormatSupported(format, required);
                Debug.Log($"RIVER SUPPORT format={format} render={render} sample={sample} linear={linear} " +
                    $"blend={blend} combined={combined} missing={missing}");
                if (format == PackedFormat && (missing != GraphicsFormatUsage.None || !combined))
                    throw new NotSupportedException($"River comparison disqualified {format}: missing={missing}, combined={combined}.");
            }
#if UNITY_EDITOR || CROSSING_DIAGNOSTICS
            Check(GraphicsFormat.R16G16B16A16_SFloat);
#endif
            Check(PackedFormat);
        }

        // ValleyRiver samples only RGB with fractional LOD. Reject an unsupported
        // experiment explicitly so a substituted format cannot pass as packed HDR.
        internal static RenderTexture Target(string suffix, bool packed)
        {
            if (packed) CheckPacked();
            var target = new RenderTexture(1280, 720, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
            {
                name = "Reflected radiance " + suffix, wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Trilinear, useMipMap = true, autoGenerateMips = true
            };
            if (packed) target.graphicsFormat = PackedFormat;
            return target;
        }

        // Binding a camera can create the texture before first use, including
        // when the adaptive controller rebinds the same object after a resize.
        internal struct TargetState
        {
            private (int width, int height, GraphicsFormat format) observed;

            internal void Ensure(RenderTexture target, bool packed)
            {
                bool existing = target.IsCreated();
                if (!existing && !target.Create()) throw new InvalidOperationException("Cannot create " + target.name);
                var actual = (target.width, target.height, format: target.graphicsFormat);
                if (existing && actual == observed) return;
                observed = default;
                int levels = 1;
                for (int edge = Math.Max(actual.width, actual.height); edge > 1; edge >>= 1) levels++;
                var expected = packed ? PackedFormat : GraphicsFormat.R16G16B16A16_SFloat;
                if (actual.width < 1 || actual.height < 1 || actual.format != expected || target.sRGB ||
                    !target.useMipMap || !target.autoGenerateMips || target.mipmapCount != levels ||
                    target.filterMode != FilterMode.Trilinear)
                {
                    if (!existing) target.Release();
                    throw new InvalidOperationException($"Invalid river target {actual.width}x{actual.height} " +
                        $"{actual.format}, expected linear {expected} with {levels} trilinear mips.");
                }
                observed = actual;
#if UNITY_EDITOR || CROSSING_DIAGNOSTICS
                var bytes = GraphicsFormatUtility.ComputeMipChainSize(actual.width, actual.height, actual.format, levels);
                Debug.Log($"RIVER TARGET {target.name} packed={packed} format={actual.format} " +
                    $"size={actual.width}x{actual.height} mips={levels} colorBytes={bytes} depth={target.depthStencilFormat}");
#endif
            }
        }

        // The river shader perturbs the lookup ray. Give the wide lens a
        // guard band beyond the outer water pixels, preserving Rescue's FOV.
        internal static float WideFieldOfView(float degrees) =>
            2 * Mathf.Rad2Deg * Mathf.Atan(1.09f * Mathf.Tan(.5f * Mathf.Deg2Rad * degrees));

        // The independent CPU census also evaluates views without drawing
        // a mirror. Derive its envelope from this frame's source lens.
        // The caller mirrors the boxes, so keep the source's view transform.
        internal static void PlantFrustum(Camera source,Plane[] mirror)
        {
            var projection=Matrix4x4.Perspective(WideFieldOfView(source.fieldOfView),source.aspect,
                source.nearClipPlane,source.farClipPlane);
            GeometryUtility.CalculateFrustumPlanes(projection*source.worldToCameraMatrix,mirror);
        }

        // Compose Unity's oblique projection and view with one float rounding per
        // component. Matrix4x4.operator * can round each product on IL2CPP while
        // Mono keeps wider intermediates, even for identical camera inputs.
        internal static Matrix4x4 ProjectedView(in Matrix4x4 projection, in Matrix4x4 view)
        {
            static float Dot(Vector4 row, Vector4 column) =>
                (float)((double)row.x * column.x + (double)row.y * column.y +
                        (double)row.z * column.z + (double)row.w * column.w);
            Vector4 x = view.GetColumn(0), y = view.GetColumn(1), z = view.GetColumn(2), w = view.GetColumn(3);
            var result = new Matrix4x4();
            for (int i = 0; i < 4; ++i)
            {
                Vector4 row = projection.GetRow(i);
                result.SetRow(i, new Vector4(Dot(row, x), Dot(row, y), Dot(row, z), Dot(row, w)));
            }
            return result;
        }

        // The virtual eye is below the mean surface. Only the part of a
        // reflected ray above that plane belongs to the mirror. ValleyRiver
        // supplies the other leg from the moving surface to the real eye.
        private Vector4 AirOrigin()
        {
            if (!wideRiver || !planar || !source.isActiveAndEnabled || !reflected.isActiveAndEnabled ||
                reflected.targetTexture != view || Shader.GetGlobalTexture(texture) != view) return Vector4.zero;
            Vector3 origin = source.transform.position;
            if (origin.y <= ValleyFall.Water ||
                !Shader.GetGlobalVector(eye).Equals(new Vector4(origin.x,origin.y,origin.z,1))) return Vector4.zero;
            Vector3 mirror = reflected.transform.position;
            if (!mirror.Equals(ReflectedPosition(origin))) return Vector4.zero;
            return new Vector4(mirror.x,mirror.y,mirror.z,ValleyFall.Water);
        }

        private static Vector3 ReflectedPosition(Vector3 origin) =>
            new Vector3(origin.x,2 * ValleyFall.Water - origin.y,origin.z);

        // URP brackets the actual camera draw with CameraRenderingScope.
        // Identity matters: public probes can share a viewer's position.
        // Suspend a caller's binding across nested draws, including survey
        // captures, and never restore a replaced or invalidated mirror.
        internal sealed class AirBinding
        {
            internal static readonly int Id = Shader.PropertyToID("_RiverAirOrigin");
            private readonly RiverMirror command, close;
            private readonly Stack<(Camera lens, RiverMirror? mirror)> scopes = new();

            internal AirBinding(RiverMirror command, RiverMirror close)
            {
                this.command = command;
                this.close = close;
            }

            internal void Begin(Camera lens)
            {
                RiverMirror? match = lens == command.Lens ? command : lens == close.Lens ? close : null;
                if (match == null && scopes.Count == 0) return;
                scopes.Push((lens,match));
                try { Shader.SetGlobalVector(Id,match?.AirOrigin() ?? Vector4.zero); }
                catch { End(lens); throw; }
            }

            internal void End(Camera lens)
            {
                if (scopes.Count == 0) return;
                if (scopes.Pop().lens != lens) scopes.Clear();
                Shader.SetGlobalVector(Id,scopes.Count == 0 ? Vector4.zero :
                    scopes.Peek().mirror?.AirOrigin() ?? Vector4.zero);
            }

            internal void Clear()
            {
                if (scopes.Count == 0) return;
                scopes.Clear();
                Shader.SetGlobalVector(Id,Vector4.zero);
            }
        }

        internal void Prepare(Footprint fixedWater, Footprint? survey = null, bool deferBinding = false)
        {
            reflected.enabled = false;
            WaterInView = planar = false;
            // A public probe can run before either viewer. Never let it
            // sample a previous frame, even if it shares the viewer's eye.
            Shader.SetGlobalVector(eye, Vector4.zero);
            Shader.SetGlobalMatrix(clipMatrix, Matrix4x4.zero);
            Shader.SetGlobalTexture(texture, null);
            if (!source.isActiveAndEnabled || (source.cullingMask & (1 << 4)) == 0) return;
            GeometryUtility.CalculateFrustumPlanes(source, planes);
            bool exposed = true;
            // New footing apertures invalidate terrain occlusion below.
            // They cannot move even a fully exposed channel into the lens.
            if (!fixedWater.Intersects(planes) && (survey == null ||
                !survey.Intersects(planes,wideRiver,out exposed))) return;
            WaterInView = true;
            if (!exposed) return;
            if (wideRiver && survey!=null && survey.SupportedBank && survey.Screened(source,planes,fixedWater)) return;
            planar=true;
            if (Disabled) return;
            if (reflected.targetTexture == null) reflected.targetTexture = view;
            viewState.Ensure(view, Packed);
            Vector3 origin = source.transform.position;
            Vector3 mirror = ReflectedPosition(origin);
            // Reflecting forward AND up gives a regular right-handed camera,
            // with the horizontal image reversal encoded in its projection.
            // There is no global winding change to leak into the other camera.
            reflected.transform.SetPositionAndRotation(mirror, Quaternion.LookRotation(
                Vector3.Reflect(source.transform.forward, Vector3.up),
                Vector3.Reflect(source.transform.up, Vector3.up)));
            reflected.fieldOfView = wideRiver ? WideFieldOfView(source.fieldOfView) : source.fieldOfView;
            reflected.aspect = source.aspect;
            reflected.nearClipPlane = source.nearClipPlane;
            reflected.farClipPlane = source.farClipPlane;
            reflected.cullingMask = source.cullingMask & ~((1 << 4) | (1 << 5));
            if (wideRiver && (source.cullingMask & (1<<Landscape))!=0)
                reflected.cullingMask=(reflected.cullingMask & ~(1<<Landscape)) | (1<<Return);
            reflected.ResetProjectionMatrix();
            Matrix4x4 camera = reflected.worldToCameraMatrix;
            Vector3 normal = camera.MultiplyVector(Vector3.up).normalized;
            Vector3 cut = camera.MultiplyPoint(Vector3.up * (ValleyFall.Water - .075f));
            Vector4 plane = new Vector4(normal.x, normal.y, normal.z, -Vector3.Dot(normal, cut));
            reflected.projectionMatrix = reflected.CalculateObliqueMatrix(plane);
            reflected.enabled = true;
            if (!deferBinding) Publish();
        }

        internal void Publish()
        {
            if (!planar || Disabled) return;
            Vector3 origin = source.transform.position;
            if (!source.isActiveAndEnabled || !reflected.isActiveAndEnabled || reflected.targetTexture != view ||
                !reflected.transform.position.Equals(ReflectedPosition(origin)))
                throw new InvalidOperationException("River lens changed during survey preparation.");
            Shader.SetGlobalMatrix(clipMatrix,ProjectedView(reflected.projectionMatrix,reflected.worldToCameraMatrix));
            Shader.SetGlobalTexture(texture,view);
            Shader.SetGlobalVector(eye,new Vector4(origin.x,origin.y,origin.z,1));
        }

#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
        internal bool BindingReady => planar
            ? !Disabled && AirOrigin() != Vector4.zero
            : !reflected.isActiveAndEnabled && Shader.GetGlobalTexture(texture) == null &&
              Shader.GetGlobalVector(eye).Equals(Vector4.zero) && Shader.GetGlobalMatrix(clipMatrix).Equals(Matrix4x4.zero);
#endif

        public void Dispose()
        {
            // Destroy is deferred in play. Never send a final pass to the
            // display, or clear the replacement scene's globals on late unload.
            reflected.enabled = false;
            reflected.targetTexture = null;
            if (Shader.GetGlobalTexture(texture) == view)
            {
                Shader.SetGlobalVector(eye, Vector4.zero);
                Shader.SetGlobalMatrix(clipMatrix, Matrix4x4.zero);
                Shader.SetGlobalTexture(texture, null);
            }
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            // The command lens can still be sampling the reflected surface
            // after the mirror itself has completed. Retain only the target.
            try { PlantPass.RetireSurface(view); }
            finally { Object.Destroy(reflected.gameObject); }
#else
            view.Release();
            if (Application.isPlaying)
            {
                Object.Destroy(view);
                Object.Destroy(reflected.gameObject);
            }
            else
            {
                Object.DestroyImmediate(view);
                Object.DestroyImmediate(reflected.gameObject);
            }
#endif
        }
    }
}
