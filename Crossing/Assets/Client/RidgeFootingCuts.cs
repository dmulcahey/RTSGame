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

        // Metres to zero influence, never an excavation or navigation
        // clearance. At a reported HQ the packed forecourt crosses the
        // first muster line, then feathers out over a half delivery front.
        // Both distances follow the real rotated plate and its worker fit.
        internal static float ApronReach(in RidgeSite site)
        {
            if(site.Kind!=Hull.Base)
                return Mathf.Min(4.25f,.00053f*Mathf.Min(site.LocalHalfX,site.LocalHalfY));
            var muster=site.Muster(2);
            var outer=site.Delivery(0,false);
            double width=Math.Abs(site.ToLocal(outer.X,outer.Y).X);
            return .001f*(float)(site.Distance(muster.X,muster.Y)+width);
        }

        // Receiver, strand and fractured stone share the installed dry footprint. Use the
        // real service stand and keep the shoulder in world millimetres.
        internal static (int Rear,int Half) FirmExtent(RidgePier pier)=>
            (-pier.ServiceDistance-200,pier.DockHalf+2600);
        internal static (int L,int T,int R,int B) FirmBounds(ShoreSite site)
        {
            var firm=FirmExtent(site.Pier);
            return site.Bounds(firm.Rear,0,firm.Half);
        }

        // A short wheel run starts on the actual service stand and can
        // turn towards a facing woodlot. Consult only the
        // public survey. Occupants, felling, orders and remembered buildings
        // can neither open the run nor reveal themselves by closing it.
        internal static bool TryService(RidgeMap map,ShoreSite site,out float reach,out float bend)
        {
            reach=bend=0;
            var chart=map.Survey;
            var sea=chart.Coast;
            int bank=site.Region;
            var pier=site.Pier;
            const int half=(int)(1000*RidgeSettlements.DriveHalfWidth);
            // As on the settlement drives, check both shoulders and centre
            // at half-metre pitch. Include the final contact on uneven runs.
            const float step=.5f, limit=RidgeCoast.Slope*.001f;
            float Open(float run,float offset)
            {
                int count=Mathf.CeilToInt((run-RidgeSettlements.DriveHalfWidth)/step);
                float clear=0;
                for (int i=0;i<=count;i++)
                {
                    float d=Mathf.Min(run,RidgeSettlements.DriveHalfWidth+step*i);
                    int along=-pier.DryLength-Mathf.RoundToInt(1000*d);
                    int across=Mathf.RoundToInt(1000*RidgeSettlements.DriveOffset(d,run,offset));
                    var centre=site.At(along,across);
                    if (!sea.Dry(centre.X,centre.Y,half,half)) return clear;
                    for (int edge=-1;edge<=1;edge++)
                    {
                        var p=site.At(along,across+edge*half);
                        if (chart.Blocked(p.X,p.Y) || chart.Grade(p.X,p.Y)<=RidgeCoast.Water) return clear;
                    }
                    clear=d;
                }
                return clear;
            }
            const float minimum=2*RidgeSettlements.DriveReach;
            // Compound groves can wrap the work face or leave a
            // channel through their bounds. Prefer the actual clear
            // approach. Fade the wheel marks before its first blocked
            // shoulder, never at an arbitrary point in an open field.
            float straight=Open(limit,0);
            if(straight>=minimum && straight<limit)
            {
                reach=straight;
                return true;
            }
            if((uint)bank>=RidgeMap.Banks) return false;
            float best=0,turn=0;
            void Approach(int x,int y)
            {
                float run=(float)(-site.Along(x,y)-pier.DryLength)*.001f;
                float offset=(float)site.Across(x,y)*.001f;
                // Only a nearby facing edge with a shallow turn. Stop on
                // the open side of the public reservation, never inside it.
                if (run<minimum || run>limit ||
                    3*Mathf.Abs(offset)>run || best>0 && run*run+offset*offset>=best*best+turn*turn ||
                    Open(run,offset)<run) return;
                best=run;
                turn=offset;
            }
            const int setback=half+RidgeLayout.Clearance;
            for (int i=0;i<chart.GroveCount;i++)
            {
                // A grove can wrap around the landing. Use its
                // exposed survey faces, never the enclosing rectangle.
                // Project the installed centreline onto each facing run.
                foreach(var edge in chart.GroveLips(RidgeFeature.Grove(bank,i)))
                {
                    bool acrossX=edge.T==edge.B;
                    if((acrossX ? site.DY : site.DX)==0) continue;
                    int x=edge.L+(acrossX ? 0 : Math.Sign(site.DX)*setback);
                    int y=edge.T+(acrossX ? Math.Sign(site.DY)*setback : 0);
                    int dx=edge.R-edge.L,dy=edge.B-edge.T;
                    double a=site.Across(x,y),b=site.Across(x+dx,y+dy);
                    double t=a==b ? 0 : Math.Clamp(a/(a-b),0,1);
                    Approach(x+(int)Math.Round(t*dx),y+(int)Math.Round(t*dy));
                }
            }
            reach=best;
            bend=turn;
            return reach>0;
        }

        // One directory per observed valley. Neither camera motion nor the
        // distance between settlements changes the size of a page.
        internal sealed class Index
        {
            private const int Shift = 2, Side = 1 << Shift, Cells = Side * Side, Stride = 1 + Cells / 4;
            private readonly List<(RidgeSite site,long sighting,int from,long after,(float reach,float bend) service)> known = new();
            private readonly List<(Vector3 position,Quaternion turn,Color surface,int x0,int z0,int x1,int z1)> pads = new();
            private readonly Dictionary<(int x,int z),int> pages = new();
            private readonly List<(int bucket,int x,int z)> ordered = new();
            private int[] counts = Array.Empty<int>();
            private RidgeMap? survey;
            private RidgeSelection.Perspective perspective;
            internal int Texels { get; private set; }
            internal Vector4 Grid { get; private set; }

            // VisitCells is the fragment shader's directory. A positive
            // cut cannot remove ground outside these inclusive lookup cells.
            // Dock dressing and non-cutting pads leave the full ground intact.
            internal int PadCount=>pads.Count;
            internal bool Opening(int i,out Rect box)
            {
                var p=pads[i];
                box=Rect.MinMaxRect(p.x0*Cell,p.z0*Cell,(p.x1+1)*Cell,(p.z1+1)*Cell);
                return p.surface.a>0;
            }

            internal bool Observe(DuelView? view)
            {
                if (view == null || view.Map != Arena.Ridge)
                {
                    if (survey == null) return false;
                    Clear();
                    return true;
                }
                bool changed = survey != view.Layout.Survey || !perspective.Matches(view);
                if(changed)
                {
                    known.Clear();
                    perspective=new RidgeSelection.Perspective(view,retain:true);
                }
                int n = 0;
                // Only the reported structures. A placed terminal can dress
                // the dry ground but must never cut a pad at its shore anchor.
                foreach (var c in view.Contacts)
                {
                    if (c.Health <= 0) continue;
                    ShoreSite dock=default;
                    if (c.Kind==Hull.Dock ? !ValleyScene.InstalledApron(view,c,out dock) :
                        !RidgeDesigns.Building(c.Kind)) continue;
                    (float,float) Service() => c.Kind==Hull.Dock && TryService(view.Layout,dock,out float run,out float bend)
                        ? (run,bend) : default;
                    if (n < known.Count)
                    {
                        var (prev,sighting,from,after,_) = known[n];
                        if (prev.Id != c.Id || prev.Seat != c.Seat || prev.X != c.X || prev.Y != c.Y ||
                            prev.Heading != c.Heading || prev.Kind != c.Kind || sighting != c.Sighting ||
                            from != c.SeenFrom || after != c.SeenAfter || prev.Scale.PhysicalRevision != c.Scale.PhysicalRevision)
                        {
                            known[n] = (new RidgeSite(c,bank:view.BankOf(c.Seat)),c.Sighting,c.SeenFrom,c.SeenAfter,Service());
                            changed = true;
                        }
                    }
                    else
                    {
                        known.Add((new RidgeSite(c,bank:view.BankOf(c.Seat)),c.Sighting,c.SeenFrom,c.SeenAfter,Service()));
                        changed = true;
                    }
                    n++;
                }
                if (n < known.Count) { known.RemoveRange(n,known.Count-n); changed = true; }
                if (!changed) return false;
                survey = view.Layout.Survey;
                Prepare(view.Layout);
                return true;
            }

            internal void Clear()
            {
                known.Clear();
                survey = null;
                perspective = default;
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

            private void Add(Vector3 p,Quaternion turn,Color surface,Vector3 centre,float dx,float dz)
            {
                int x0=Mathf.FloorToInt((centre.x-dx)/Cell), x1=Mathf.FloorToInt((centre.x+dx)/Cell);
                int z0=Mathf.FloorToInt((centre.z-dz)/Cell), z1=Mathf.FloorToInt((centre.z+dz)/Cell);
                pads.Add((p,turn,surface,x0,z0,x1,z1));
                for (int z=Page(z0);z<=Page(z1);z++)
                for (int x=Page(x0);x<=Page(x1);x++) pages[(x,z)]=0;
            }

            private void Landing(RidgeMap layout,RidgeSite site,Quaternion turn)
            {
                // Match the installed kit, including the rounded fleet centre
                // and the unscaled pivot offset. The origin lies on the sill.
                var centre=RidgeExploration.BuildingCentre(layout,Hull.Dock,site.X,site.Y,site.Heading);
                // Both factions share the five-metre opening and surveyed
                // footprint. The loading shoe affects only bank excavation.
                var scale=layout.Scale.Site(Hull.Dock);
                float half=RidgeCoast.DockHalf*.001f*scale.ScaleX;
                float dry=RidgeCoast.DryLength*.001f*scale.ScaleZ;
                var right=turn*Vector3.right;
                var sea=turn*Vector3.forward;
                var sill=RidgeField.World(centre.X,centre.Y,layout.Station)
                         -sea*(RidgePier.For(layout.Scale).Offset*.001f+dry);

                // A short silt wash along the shore and the rounded
                // working apron. Longer service runs index separately.
                float width=half+16,depth=.5f*(dry+8);
                Vector3 middle=sill+sea*(dry-depth);
                // Zero reach is reserved for a non-cutting dock. B carries
                // the native half-width of the scaled five-metre opening.
                Add(sill,turn,new Color(half,dry,2.5f*scale.ScaleX,0),middle,
                    Mathf.Abs(right.x)*width+Mathf.Abs(sea.x)*depth,
                    Mathf.Abs(right.z)*width+Mathf.Abs(sea.z)*depth);
            }

            private void Prepare(RidgeMap layout)
            {
                ResetPages();
                if (known.Count == 0) return;
                foreach (var (site,_,_,_,_) in known)
                {
                    var turn=Quaternion.Euler(0,site.Heading*.1f,0);
                    if (site.Kind==Hull.Dock) { Landing(layout,site,turn); continue; }
                    var grade = site.Foundation(layout);
                    bool cut = grade.Cut * .001f >= RidgeIndustry.PadHeight - .04f;
                    Vector3 p = RidgeField.World(site.X,site.Y,layout.Station);
                    p.y = grade.Floor * .001f + RidgeIndustry.PadHeight;
                    float reach=ApronReach(site);
                    float dx = site.HalfX*.001f+reach, dz = site.HalfY*.001f+reach;
                    Add(p,turn,new Color(site.LocalHalfX*.001f,site.LocalHalfY*.001f,p.y,cut ? reach : -reach),p,dx,dz);
                }

                // A verified woodland run has its own narrow page range.
                // Append after structural rows to preserve the retaining
                // mesh indices. A negative width denotes a flush run only.
                for (int i=0;i<known.Count;i++)
                {
                    var (reach,bend)=known[i].service;
                    if (reach<=0) continue;
                    var pad=pads[i];
                    var right=pad.turn*Vector3.right;
                    var sea=pad.turn*Vector3.forward;
                    const float half=RidgeSettlements.DriveHalfWidth;
                    float width=.5f*Mathf.Abs(bend)+half+1.6f;
                    float depth=.5f*reach;
                    var centre=pad.position+.5f*bend*right-depth*sea;
                    Add(pad.position,pad.turn,new Color(-half,reach,bend,0),centre,
                        Mathf.Abs(right.x)*width+Mathf.Abs(sea.x)*depth,
                        Mathf.Abs(right.z)*width+Mathf.Abs(sea.z)*depth);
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
                    var (p,turn,surface,_,_,_,_) = pads[i];
                    Vector3 right = turn * Vector3.right;
                    data[2*i] = new Color(p.x,p.z,right.x,right.z);
                    data[2*i+1] = surface;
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
                    if (pad.surface.a>0) Retain(layout,walls,known[i].site,pad.position,pad.turn);
                }
            }
        }

        internal RidgeFootingCuts(Transform parent, ValleyScene valley, Material works)
        {
            if(valley.Footings!=null) throw new InvalidOperationException("Duplicate observer footing owner.");
            this.valley = valley;
            var edges = new GameObject("Visible uphill retaining panels") { layer = 8 };
            edges.transform.SetParent(parent,false);
            lining = edges.AddComponent<MeshFilter>();
            edges.AddComponent<MeshRenderer>().sharedMaterial = works;
            valley.Footings=this;
        }

        // Use the very same authorized rows for terrain visibility and the
        // subsequent material update. No texture or lining enters the cube.
        private bool dirty,prepared;
        private DuelView? observer;
        internal Index Prepare(DuelView? view)
        {
            dirty|=index.Observe(view);
            prepared=true;
            observer=view;
            return index;
        }

        internal void Present(DuelView? view)
        {
            // CutView clears the outgoing audience even on an aborted frame.
            if(!prepared || (view==null && observer!=null)) Prepare(view);
            if(!ReferenceEquals(observer,view))
                throw new InvalidOperationException("Footing observer changed during presentation.");
            prepared=false;
            observer=null;
            if(!dirty) return;
            Publish(view);
            dirty=false;
        }

        private void Publish(DuelView? view)
        {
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
            observer=null;
            valley.Footings=null;
            index.Clear();
            ReleaseMap();
            ReleaseLining();
        }
    }
}
