#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Crossing
{
    // The site survey sets floor and fill. Clip only the uphill skin inside
    // the top face of the plate and close the revealed edge with retaining
    // panels. The public terrain, pathfinding and bank colliders are unchanged.
    internal sealed class RidgeFootingCuts : IDisposable
    {
        internal const float Corner = .15f, Bevel = .022f;
        private const float Border = Bevel + .008f, Cell = 2;
        private const float HalfX = RidgeLayout.PadHalfX * .001f, HalfZ = RidgeLayout.PadHalfZ * .001f;
        private readonly ValleyScene valley;
        private readonly MeshFilter lining;
        private readonly Index index = new();
        private Texture2D? map;

        // One directory per observed valley. Neither camera motion nor the
        // distance between settlements changes the size of a page.
        internal sealed class Index
        {
            private const int Shift = 2, Side = 1 << Shift, Cells = Side * Side, Stride = 1 + Cells / 4;
            private readonly List<(RidgeSite site,long sighting,int from,long after)> known = new();
            private readonly List<(Vector3 position,Quaternion turn,float reach,int x0,int z0,int x1,int z1)> pads = new();
            private readonly Dictionary<(int x,int z),int> pages = new();
            private readonly List<(int bucket,int x,int z)> ordered = new();
            private int[] counts = Array.Empty<int>();
            private RidgeMap? survey;
            private DuelView? perspective;
            internal int Texels { get; private set; }
            internal Vector4 Grid { get; private set; }

            internal bool Observe(DuelView? view)
            {
                if (view == null || view.Map != Arena.Ridge || !view.Layout.WorldScale)
                {
                    if (survey == null) return false;
                    Clear();
                    return true;
                }
                bool changed = survey != view.Layout.Survey || perspective==null || !RidgeSelection.SamePerspective(perspective,view);
                if(changed) known.Clear();
                int n = 0;
                // The report itself is the visibility boundary. No remembered
                // sites, pending plans, or shoreline anchors of docks.
                foreach (var c in view.Contacts)
                {
                    if (c.Health <= 0 || !c.WorldScale || c.Kind == Hull.Dock || !RidgeDesigns.Building(c.Kind)) continue;
                    if (n < known.Count)
                    {
                        var (prev,sighting,from,after) = known[n];
                        if (prev.Id != c.Id || prev.Seat != c.Seat || prev.X != c.X || prev.Y != c.Y ||
                            prev.Heading != c.Heading || prev.Kind != c.Kind || sighting != c.Sighting ||
                            from != c.SeenFrom || after != c.SeenAfter || prev.Scale.PhysicalRevision != c.Scale.PhysicalRevision)
                        {
                            known[n] = (new RidgeSite(c,bank:view.BankOf(c.Seat)),c.Sighting,c.SeenFrom,c.SeenAfter);
                            changed = true;
                        }
                    }
                    else
                    {
                        known.Add((new RidgeSite(c,bank:view.BankOf(c.Seat)),c.Sighting,c.SeenFrom,c.SeenAfter));
                        changed = true;
                    }
                    n++;
                }
                if (n < known.Count) { known.RemoveRange(n,known.Count-n); changed = true; }
                if (!changed) return false;
                survey = view.Layout.Survey;
                perspective=view;
                Prepare(view.Layout);
                return true;
            }

            internal void Clear()
            {
                known.Clear();
                survey = null;
                perspective = null;
                ResetPages();
            }

            private void ResetPages()
            {
                pages.Clear();
                ordered.Clear();
                pads.Clear();
                Grid = Vector4.zero;
                Texels = 0;
            }

            private void Prepare(RidgeMap layout)
            {
                ResetPages();
                if (known.Count == 0) return;
                foreach (var (site,_,_,_) in known)
                {
                    var grade = site.Foundation(layout);
                    bool cut = grade.Cut * .001f >= RidgeIndustry.PadHeight - .04f;
                    Vector3 p = RidgeField.World(site.X,site.Y,layout.Station);
                    p.y = grade.Floor * .001f + RidgeIndustry.PadHeight;
                    float reach = Mathf.Min(4.25f,.00053f*Mathf.Min(site.LocalHalfX,site.LocalHalfY));
                    float dx = site.HalfX*.001f+reach, dz = site.HalfY*.001f+reach;
                    int x0 = Mathf.FloorToInt((p.x-dx)/Cell), x1 = Mathf.FloorToInt((p.x+dx)/Cell);
                    int z0 = Mathf.FloorToInt((p.z-dz)/Cell), z1 = Mathf.FloorToInt((p.z+dz)/Cell);
                    pads.Add((p,Quaternion.Euler(0,site.Heading*.1f,0),cut ? reach : -reach,x0,z0,x1,z1));
                    for (int z=Page(z0);z<=Page(z1);z++)
                    for (int x=Page(x0);x<=Page(x1);x++)
                        pages[(x,z)] = 0;
                }

                // Bucket heads are direct hits. Collisions are ordered by
                // signed page coordinates for bounded binary search in HLSL.
                int buckets = Mathf.NextPowerOfTwo(pages.Count);
                foreach (var (x,z) in pages.Keys)
                {
                    uint h = unchecked((uint)x*0x9e3779b1u ^ (uint)z*0x85ebca77u);
                    ordered.Add(((int)((h^(h>>16)) & (uint)(buckets-1)),x,z));
                }
                ordered.Sort();
                for (int i=0;i<ordered.Count;i++) pages[(ordered[i].x,ordered[i].z)] = i;
                Grid = new Vector4(buckets-1,Side,1/Cell,pads.Count);
                int length = checked(ordered.Count*Cells);
                if (counts.Length < length) counts = new int[Mathf.NextPowerOfTwo(length)];
                else Array.Clear(counts,0,length);
                VisitCells(default);
                int texels = checked(2*pads.Count + buckets + ordered.Count*Stride);
                for (int i=0;i<length;i++)
                    if (counts[i] > 1) texels = checked(texels + (counts[i]+4)/4);
                // Numeric offsets in RGBAFloat must be exactly representable.
                if (texels > 1<<24) throw new InvalidOperationException("Foundation texture address overflow.");
                Texels = texels;
            }

            private static int Page(int cell) => cell >> Shift;

            // First count memberships, then scatter into their reserved
            // channels. A single pad stays inline. Crowded cells store a
            // negative texel address for [count, id+1, id+1, ...].
            private void VisitCells(Span<Color> data,int first = 0)
            {
                for (int i=0;i<pads.Count;i++)
                {
                    var pad = pads[i];
                    for (int z=pad.z0;z<=pad.z1;z++)
                    for (int x=pad.x0;x<=pad.x1;x++)
                    {
                        int px=Page(x), pz=Page(z);
                        int page=pages[(px,pz)], cell=(z-pz*Side)*Side + x-px*Side;
                        if (data.IsEmpty) { counts[page*Cells+cell]++; continue; }
                        int channel=(first+page*Stride+1)*4 + cell;
                        int entry=(int)data[channel/4][channel%4];
                        if (entry < 0)
                        {
                            // The list count doubles as its write cursor.
                            int used=(int)++data[-entry].r;
                            channel=-entry*4+used;
                        }
                        data[channel/4][channel%4]=i+1;
                    }
                }
            }

            internal void Write(Span<Color> data)
            {
                data.Clear();
                for (int i=0;i<pads.Count;i++)
                {
                    var (p,turn,reach,_,_,_,_) = pads[i];
                    var site = known[i].site;
                    Vector3 right = turn * Vector3.right;
                    data[2*i] = new Color(p.x,p.z,right.x,right.z);
                    data[2*i+1] = new Color(site.LocalHalfX*.001f,site.LocalHalfY*.001f,p.y,reach);
                }
                int table = 2*pads.Count;
                int first = table+(int)Grid.x+1;
                int tail = first+ordered.Count*Stride;
                for (int i=0;i<ordered.Count;i++)
                {
                    var (bucket,x,z) = ordered[i];
                    int head = first+i*Stride;
                    ref var range = ref data[table+bucket];
                    if (range.b==0) range = new Color(x,z,head,0);
                    range.a = head+Stride;
                    data[head] = new Color(x,z,0,0);
                    for (int j=0;j<Cells;j++)
                    {
                        int count = counts[i*Cells+j];
                        if (count<2) continue;
                        data[head+1+j/4][j%4] = -tail;
                        tail += (count+4)/4;
                    }
                }
                VisitCells(data,first);
            }

            internal void Line(RidgeMap layout, ValleyMesh walls)
            {
                for (int i=0;i<pads.Count;i++)
                {
                    var pad=pads[i];
                    if (pad.reach>0) Retain(layout,walls,known[i].site,pad.position,pad.turn);
                }
            }
        }

        internal RidgeFootingCuts(Transform parent, ValleyScene valley, Material works)
        {
            this.valley = valley;
            var edges = new GameObject("Visible uphill retaining panels") { layer = 8 };
            edges.transform.SetParent(parent,false);
            lining = edges.AddComponent<MeshFilter>();
            edges.AddComponent<MeshRenderer>().sharedMaterial = works;
        }

        internal void Present(DuelView? view)
        {
            if (!index.Observe(view)) return;
            ReleaseLining();
            if (index.Texels == 0)
            {
                ReleaseMap();
                return;
            }
            if (map == null || map.width*map.height < index.Texels || map.width*map.height > 4*index.Texels)
            {
                if (map != null) Object.Destroy(map);
                int width = Mathf.NextPowerOfTwo(Mathf.CeilToInt(Mathf.Sqrt(index.Texels)));
                int height = Mathf.NextPowerOfTwo((index.Texels+width-1)/width);
                map = new Texture2D(width,height,TextureFormat.RGBAFloat,false,true)
                {
                    name = "Observed foundation cuts", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp
                };
            }
            // Write directly into the texture's CPU storage. No second full
            // Color[] and no global buffer binding on unrelated materials.
            index.Write(map.GetRawTextureData<Color>().AsSpan());
            map.Apply(false,false);
            valley.BindFootingCuts(map,index.Grid,new Vector4(HalfX,HalfZ,Border,Corner));
            var walls = new ValleyMesh();
            index.Line(view!.Layout,walls);
            if (walls.HasFaces) lining.sharedMesh = walls.Bake("Ridge | local cut and fill");
        }

        // Follow the graded cut in short sections. Both this octagon and the
        // fragment test use the slab's *local* clipped corners before rotation.
        private static void Retain(RidgeMap layout,ValleyMesh walls,RidgeSite site,Vector3 p,Quaternion turn)
        {
            float sx = site.LocalHalfX*.001f / HalfX, sz = site.LocalHalfY*.001f / HalfZ;
            Vector3 Edge(int k)
            {
                bool end = k==0 || k==3 || k==4 || k==7;
                float x = (HalfX - Border - (end ? 0 : Corner)) * sx;
                float z = (HalfZ - Border - (end ? Corner : 0)) * sz;
                return p + turn * new Vector3(k==0 || k==1 || k>=6 ? x : -x,0,k<4 ? z : -z);
            }
            float Rise(Vector3 q)
            {
                int x = site.X + Mathf.RoundToInt((q.x-p.x)*1000);
                int y = site.Y - Mathf.RoundToInt((q.z-p.z)*1000);
                return layout.Grade(x,y)*.001f - p.y + .055f;
            }
            for (int k=0;k<8;k++)
            {
                Vector3 a=Edge(k), b=Edge((k+1)%8);
                int count=Mathf.CeilToInt(Vector3.Distance(a,b));
                Vector3 last=a;
                float low=Rise(a);
                for (int j=1;j<=count;j++)
                {
                    Vector3 next=Vector3.Lerp(a,b,j/(float)count);
                    float high=Rise(next);
                    if (low > 0 || high > 0)
                    {
                        Vector3 u=last + Vector3.up * Mathf.Max(.01f,low);
                        Vector3 v=next + Vector3.up * Mathf.Max(.01f,high);
                        Vector3 innerA=(p-last).normalized*.09f, innerB=(p-next).normalized*.09f;
                        const uint lining=0x01525c62, coping=0x027a8286;
                        walls.Quad(next+innerB, v+innerB, u+innerA, last+innerA,lining);
                        walls.Quad(u+innerA, v+innerB, v, u,coping);
                        walls.Quad(last, u, v, next,lining);
                    }
                    last=next;
                    low=high;
                }
            }
        }

        private void ReleaseLining()
        {
            if (lining.sharedMesh == null) return;
            Object.Destroy(lining.sharedMesh);
            lining.sharedMesh = null;
        }

        private void ReleaseMap()
        {
            valley.BindFootingCuts(null,Vector4.zero,Vector4.zero);
            if (map != null) Object.Destroy(map);
            map = null;
        }

        public void Dispose()
        {
            index.Clear();
            ReleaseMap();
            ReleaseLining();
        }
    }
}
