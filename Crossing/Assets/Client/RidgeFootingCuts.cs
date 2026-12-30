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

        // One observed HQ, one receiver. The five working stations can
        // share a loading run only where the disclosed pickup face
        // meets them. A rotated, remote or displaced building keeps its
        // own short forecourt. Never infer a road to a proposed start.
        internal readonly struct Receiver
        {
            internal readonly float Half,Pitch,Offset,Run,Bend,PickupHalf,StockEnd;
            internal readonly int Source,Side;
            // Millimetres in the survey become local metres here. The sign
            // selects the working face. Only the brake marks reach the pad.
            internal Color Channels=>new Color(Half,Pitch,Offset,Side*Mathf.Min(Run,Offset*1.12f));
            internal float Margin=>Mathf.Max(StockEnd,Mathf.Abs(Bend)+PickupHalf+Offset);

            internal Receiver(RidgeMap survey,in RidgeSite site)
            {
                this=default;
                if(site.Kind!=Hull.Base) return;
                var first=site.Delivery(0,false);
                Half=.001f*(float)Math.Abs(site.ToLocal(first.X,first.Y).X);
                Pitch=2*Half/(RidgeLayout.SlotCount-1);
                Offset=.001f*site.Scale.Service(Hull.Worker);
                if(site.Heading!=0) return;
                // Only the reported pose and this viewer's disclosed stock
                // can connect a work lane. Ownership cannot locate a pad.
                foreach(int pad in survey.Homelands)
                {
                    int id=RidgeLayout.HomeNode(pad);
                    if(!survey.TrySite(id,out _) || survey.Pad(pad)!=(site.X,site.Y)) continue;
                    bool north=survey.NorthFace(pad,id);
                    var give=site.Delivery(0,north);
                    var take=survey.PickupAt(id,0);
                    var last=survey.PickupAt(id,RidgeLayout.SlotCount-1);
                    var load=survey.PickupAt(id,RidgeLayout.SlotCount/2);
                    int sign=north ? -1 : 1;
                    if(take.Y!=last.Y || (load.Y-give.Y)*sign<=0) return;
                    Source=id;
                    Side=sign;
                    Half=.001f*Math.Abs(give.X-site.X);
                    Pitch=2*Half/(RidgeLayout.SlotCount-1);
                    Run=.001f*((load.Y-site.Y)*sign-site.LocalHalfY);
                    Bend=.001f*(load.X-site.X);
                    PickupHalf=.0005f*Math.Abs(take.X-last.X);
                    StockEnd=Run+Offset+.002f*site.Scale.DryOre(0).HalfY;
                    break;
                }
            }

            // Signed distance to the fan swept by the five real work lanes.
            // Interpolate each row's centre and span independently. A worker
            // can turn at the stops without cutting a rectangle to the ore.
            internal float Verge(float across,float beyond)
            {
                float t=Mathf.InverseLerp(Offset,Run,beyond);
                return Mathf.Abs(across-t*Bend)-Mathf.Lerp(Half,PickupHalf,t);
            }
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
        // turn towards a facing woodlot. Consult disclosed ground without
        // occupants, felling, orders or remembered buildings.
        internal static bool TryService(RidgeMap map,ShoreSite site,out float reach,out float bend) =>
            ServiceRun(map.DepositGround(),site,out reach,out bend);

        private static bool ServiceRun(RidgeMap chart,ShoreSite site,out float reach,out float bend)
        {
            reach=bend=0;
            var sea=chart.Coast;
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
            float straight=Open(limit,0);
            float best=0,turn=0;
            bool Approach(int x,int y,bool projected)
            {
                float run=(float)(-site.Along(x,y)-pier.DryLength)*.001f;
                float offset=(float)site.Across(x,y)*.001f;
                // Only a nearby facing edge with a shallow turn. Stop on
                // the open side of the public reservation, never inside it.
                if(run<minimum || run>limit || 3*Mathf.Abs(offset)>run) return false;
                bool closer=best==0 || run*run+offset*offset<best*best+turn*turn;
                if((!projected && !closer) || Open(run,offset)<run) return false;
                if(closer) (best,turn)=(run,offset);
                return true;
            }
            const int setback=half+RidgeLayout.Clearance;
            const int pitch=RidgeMap.ReliefPitch/4;
            int reachBox=pier.DryLength+2*RidgeCoast.Slope;
            // A failed projection can miss an open approach elsewhere along
            // the same exposed face. Keep its actual setbacks and shoulders.
            for(int id=0;id<RidgeFeature.Limit;id++)
            {
                if(!RidgeFeature.IsGrove(id) || !RidgeFeature.Exists(chart,id)) continue;
                foreach(var edge in chart.GroveLips(id))
                {
                    bool acrossX=edge.T==edge.B;
                    if((acrossX ? site.DY : site.DX)==0) continue;
                    int x=edge.L+(acrossX ? 0 : Math.Sign(site.DX)*setback);
                    int y=edge.T+(acrossX ? Math.Sign(site.DY)*setback : 0);
                    int dx=edge.R-edge.L,dy=edge.B-edge.T;
                    if(site.X<x-reachBox || site.X>x+dx+reachBox ||
                        site.Y<y-reachBox || site.Y>y+dy+reachBox) continue;
                    double a=site.Across(x,y),b=site.Across(x+dx,y+dy);
                    double t=a==b ? 0 : Math.Clamp(a/(a-b),0,1);
                    if(Approach(x+(int)Math.Round(t*dx),y+(int)Math.Round(t*dy),projected:true)) continue;
                    int span=Math.Max(dx,dy);
                    for(int d=0;d<span;d+=pitch)
                        Approach(x+(acrossX ? d : 0),y+(acrossX ? 0 : d),projected:false);
                    Approach(x+dx,y+dy,projected:false);
                }
            }
            // Prefer a full run to a reachable grove over a straight mark
            // that stops short at an obstruction. Keep the truncated mark
            // when it is the only grounded approach.
            reach=best>0 ? best : straight>=minimum && straight<limit ? straight : 0;
            bend=turn;
            return reach>0;
        }

        // One directory per observed valley. Neither camera motion nor the
        // distance between settlements changes the size of a page.
        internal sealed class Index
        {
            private const int Shift = 2, Side = 1 << Shift, Cells = Side * Side, Stride = 1 + Cells / 4;
            private readonly List<(RidgeSite site,long sighting,int from,long after,(float reach,float bend) service)> known = new();
            private readonly List<(RidgeSite site,int part)> fixedWorks = new();
            private readonly List<(int row,Color channels)> presses = new();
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
                var deposits=survey!=null && survey.FreePlacement==view.Layout.FreePlacement &&
                    survey.SameSurvey(view.Layout) && survey.SameDeposits(view.Layout)
                    ? survey : view.Layout.DepositGround();
                bool changed = deposits!=survey || !perspective.Matches(view);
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
                    (float,float) Service() => c.Kind==Hull.Dock && ServiceRun(deposits,dock,out float run,out float bend)
                        ? (run,bend) : default;
                    if (n < known.Count)
                    {
                        var (prev,sighting,from,after,_) = known[n];
                        if (prev.Id != c.Id || prev.Seat != c.Seat || prev.X != c.X || prev.Y != c.Y ||
                            prev.Heading != c.Heading || prev.Kind != c.Kind || sighting != c.Sighting ||
                            from != c.SeenFrom || after != c.SeenAfter || prev.Scale.PhysicalRevision != c.Scale.PhysicalRevision)
                        {
                            known[n] = (new RidgeSite(c),c.Sighting,c.SeenFrom,c.SeenAfter,Service());
                            changed = true;
                        }
                    }
                    else
                    {
                        known.Add((new RidgeSite(c),c.Sighting,c.SeenFrom,c.SeenAfter,Service()));
                        changed = true;
                    }
                    n++;
                }
                if (n < known.Count) { known.RemoveRange(n,known.Count-n); changed = true; }
                // A campus is a separate report, never an implicit start lot.
                // Follow only the same installed poses as RidgeCampusScene.
                int seen=0;
                void Installed(RidgeSite site,int part)
                {
                    if(seen==fixedWorks.Count) fixedWorks.Add((site,part));
                    else if(fixedWorks[seen].part!=part || !fixedWorks[seen].site.SameOccupancy(site))
                        fixedWorks[seen]=(site,part);
                    else { seen++; return; }
                    changed=true;
                    seen++;
                }
                if(RidgeCampusScene.Reported(view))
                    for(int seat=0;seat<view.SeatCount;seat++)
                    {
                        var report=view.WorksFor(seat);
                        if(report.Phase==SitePhase.None) continue;
                        var side=view.FactionOf(seat);
                        int part=RidgeCampusScene.Part(report,side==Crossing.Side.FarShore);
                        if(part==0) continue; // Travelling plant, no permanent apron.
                        Installed(report.Footprint(seat,side),part);
                        if(part==2) Installed(report.Service(seat,view.Layout),3);
                    }
                if(seen<fixedWorks.Count)
                {
                    fixedWorks.RemoveRange(seen,fixedWorks.Count-seen);
                    changed=true;
                }
                if (!changed) return false;
                survey = deposits;
                Prepare(view.Layout,deposits);
                return true;
            }

            internal void Clear()
            {
                known.Clear();
                fixedWorks.Clear();
                survey = null;
                perspective = default;
                ResetPages();
            }

            private void ResetPages()
            {
                pages.Clear();
                ordered.Clear();
                pads.Clear();
                presses.Clear();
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

            // Overlapping, oblique patches of crushed fines fan out into
            // the surveyed pickup. The fall of the surface sets the stagger
            // and angle. Nothing here depends on changing cargo or traffic.
            private void Transfer(RidgeMap map,RidgeSite site,Receiver bay)
            {
                var node=map.Site(bay.Source);
                var size=site.Scale.DryOre(node.Type);
                var stock=RidgeField.World(node.X,node.Y,map.Station);
                float hx=size.HalfX*.001f,hz=size.HalfY*.001f;
                float lip=2.18f*bay.Offset;
                // Unlinked stationary end. Keep actual stand clearance at
                // the receiving row and never continue tracks past the ore.
                presses.Add((pads.Count,new Color(bay.PickupHalf,2*bay.PickupHalf/(RidgeLayout.SlotCount-1),bay.Offset,0)));
                Add(stock,Quaternion.identity,new Color(hx,hz,0,-lip),stock,hx+lip,hz+lip);
                var give=site.Delivery(RidgeLayout.SlotCount/2,bay.Side<0);
                var take=map.PickupAt(bay.Source,RidgeLayout.SlotCount/2);
                int x=(give.X+take.X)/2,y=(give.Y+take.Y)/2;
                int span=Mathf.RoundToInt(1000*bay.Half);
                float fall=Mathf.Clamp((map.Grade(x+span,y)-map.Grade(x-span,y))/(.16f*span),-1,1);
                var start=RidgeField.World(give.X,give.Y,map.Station);
                var end=RidgeField.World(take.X,take.Y,map.Station);
                var axis=end-start;
                float lane=axis.magnitude;
                float yaw=Mathf.Atan2(axis.x,axis.z)*Mathf.Rad2Deg;
                for(int side=-1;side<=1;side+=2)
                {
                    float t=.5f+side*(.055f+.045f*fall);
                    float spread=Mathf.Lerp(bay.Half,bay.PickupHalf,t);
                    var u=start+axis*t+Vector3.right*(side*spread*.48f);
                    var turn=Quaternion.Euler(0,yaw+bay.Side*side*(16+7*fall),0);
                    // Oblique shoulders follow the haul bearing. Keep both
                    // skids within the short run between the actual stops.
                    float width=spread*(.59f+.05f*side),depth=.12f*bay.Offset;
                    float reach=lane*(.69f-.04f*side*fall);
                    float radius=reach+width+depth;
                    Add(u,turn,new Color(width,depth,0,-reach),u,radius,radius);
                }
            }

            private void Prepare(RidgeMap layout,RidgeMap deposits)
            {
                ResetPages();
                if (known.Count==0 && fixedWorks.Count==0) return;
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

                // Fixed campus floors are not excavations. The ring only
                // has a receiving face. Never emboss a square under it.
                foreach(var (site,part) in fixedWorks)
                {
                    var turn=Quaternion.Euler(0,site.Heading*.1f,0);
                    var fit=RidgeCampusScene.Fit(part,site.Scale);
                    var p=RidgeCampusScene.Foot(layout,site,part)+Vector3.up*(RidgeCampusArt.Kerb*fit.y);
                    float stop=site.Scale.Service(Hull.Worker)*.001f;
                    if(part!=1)
                    {
                        float reach=.92f*stop;
                        Add(p,turn,new Color(site.LocalHalfX*.001f,site.LocalHalfY*.001f,p.y,-reach),p,
                            site.HalfX*.001f+reach,site.HalfY*.001f+reach);
                    }
                    // Feather compacted stone from the lift, desk or
                    // entrance axis. Its ends stay local to that doorway.
                    foreach(float offset in RidgeCampusArt.Front(part))
                    {
                        var sill=p+turn*new Vector3(offset*fit.x,0,-site.LocalHalfY*.001f);
                        float reach=2.42f*stop;
                        float radius=reach+stop*1.19f;
                        Add(sill,turn,new Color(stop*1.14f,stop*.26f,p.y,-reach),sill,radius,radius);
                    }
                }
                // Structural and campus rows are complete. The shared
                // loading area has no wall or terrain cut of its own.
                for(int i=0;i<known.Count;i++)
                {
                    var site=known[i].site;
                    if(site.Kind!=Hull.Base) continue;
                    var bay=new Receiver(deposits,site);
                    presses.Add((i,bay.Channels));
                    if(bay.Run>0) Transfer(deposits,site,bay);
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
                // Axis and section pairs are followed by one work-face
                // record per slot. Only activated loading ends use it.
                int texels = checked(3*pads.Count + buckets + ordered.Count*Stride);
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
                foreach(var entry in presses)
                    data[2*pads.Count+entry.row]=entry.channels;
                int table = 3*pads.Count;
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
                // Additional service rows are not structures. All visible
                // grading shares the existing observer mesh and lifetime.
                for (int i=0;i<known.Count;i++)
                {
                    var pad=pads[i];
                    var site=known[i].site;
                    if (pad.surface.a>0) Retain(layout,walls,site,pad.position,pad.turn);
                    if (site.Kind is Hull.Base or Hull.Depot)
                        Shoulder(layout.Survey,walls,site,pad.position,pad.turn);
                }
                int row=known.Count;
                foreach(var (site,part) in fixedWorks)
                {
                    var pad=pads[row];
                    // Ring row starts at the central door. Other types
                    // start with the non-cutting perimeter then their doors.
                    if(part!=1)
                    {
                        Shoulder(layout.Survey,walls,site,pad.position,pad.turn,part);
                        row++;
                    }
                    for(int j=0;j<RidgeCampusArt.Front(part).Length;j++)
                    {
                        var sill=pads[row++];
                        Threshold(layout.Survey,walls,site,sill.position,sill.turn*Vector3.right,
                            sill.turn*Vector3.back,.001f*site.Scale.Service(Hull.Worker));
                    }
                }
            }
        }

        internal RidgeFootingCuts(Transform parent, ValleyScene valley, Material works)
        {
            if(valley.Footings!=null) throw new InvalidOperationException("Duplicate observer footing owner.");
            this.valley = valley;
            var edges = new GameObject("Observed cuts and graded foundations") { layer = 8 };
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

        // One battered loading edge across a whole bank of sockets.
        // Only the inner sill is straight. Each outer sample follows
        // actual grade, burying the tapered apron before the worker stop.
        private static void Threshold(RidgeMap survey,ValleyMesh mesh,RidgeSite site,Vector3 sill,
                                      Vector3 along,Vector3 outward,float half)
        {
            float stop=site.Scale.Service(Hull.Worker)*.001f;
            int count=Mathf.Max(3,Mathf.CeilToInt(2*half/1.18f));
            float pitch=2*half/count;
            Vector3 At(float across,float distance)=>sill+along*across+outward*distance;
            bool Bed(ref Vector3 q)
            {
                int x=RidgeLayout.OriginX+Mathf.RoundToInt(q.x*1000);
                int y=survey.MainY-Mathf.RoundToInt(q.z*1000);
                if(!survey.Contains(x,y)) return false;
                int grade=survey.Grade(x,y);
                q.y=grade*.001f;
                return grade>RidgeCoast.Water;
            }
            var west=At(-half,.62f*stop);
            var east=At(half,.62f*stop);
            if(!Bed(ref west) || !Bed(ref east)) return;
            int drain=west.y<east.y ? 0 : count-1;
            const uint coping=0x01929083, lip=0x01797161, joint=0x01494a42,
                dry=0x01a79a82, worn=0x01877b65, loose=0x01786c54, stone=0x01958972;
            Vector3 back=default,rim=default,seat=default,breakage=default,foot=default;
            bool attached=false;
            uint state=unchecked((uint)Mathf.RoundToInt(sill.x*1000)*0xa24baed5u^
                                 (uint)Mathf.RoundToInt(sill.z*1000)*0x9fb21c65u);
            float Grain()
            {
                state=unchecked(state*1664525u+1013904223u);
                return (state>>8)*(1f/16777216);
            }
            for(int i=0;i<=count;i++)
            {
                bool corner=i==0 || i==count;
                float x=corner ? (i==0?-half:half) : pitch*(i+.48f*(Grain()-.5f))-half;
                float run=stop*(corner ? .64f : .79f+.19f*Grain());
                var a=At(x,-.025f);
                var b=At(x,.095f*run);
                var c=At(x,.276f*run);
                var d=At(x,(.45f+.32f*Grain())*run);
                var e=At(x,run);
                bool valid=Bed(ref d) && Bed(ref e) && Mathf.Abs(sill.y-e.y)<.66f*run &&
                    Mathf.Abs(d.y-e.y)<.22f*run && d.y<sill.y+.06f;
                if(valid)
                {
                    // Erode the apron into gravel in cross-section. Keep
                    // the bearing narrower at both ends; no shelf lips.
                    a.y=sill.y-.009f;
                    b.y=a.y-.012f;
                    c.y=Mathf.Lerp(b.y,e.y,.20f)-.009f;
                    d.y+=corner ? -.035f : .028f+.046f*Grain();
                    e.y-=.057f;
                    if(attached)
                    {
                        bool outlet=i-1==drain;
                        mesh.Quad(back,a,b,rim,coping);
                        mesh.Quad(rim,b,c,seat,outlet?joint:lip);
                        // A single low drain protects the door. Bright
                        // bridges sit on the recess, clear of the path.
                        if(outlet)
                        {
                            var up=Vector3.up*.011f;
                            for(int n=0;n<4;n++)
                            {
                                float u=.075f+n*.25f;
                                mesh.Quad(Vector3.Lerp(rim,b,u)+up,Vector3.Lerp(rim,b,u+.096f)+up,
                                    Vector3.Lerp(seat,c,u+.096f)+up,Vector3.Lerp(seat,c,u)+up,coping);
                            }
                        }
                        uint binder=Grain()<.42f ? worn : dry;
                        mesh.Triangle(seat,c,d,binder);
                        mesh.Triangle(seat,d,breakage,Grain()<.27f ? stone : binder);
                        mesh.Triangle(breakage,d,e,Grain()<.47f ? loose : stone);
                        mesh.Triangle(breakage,e,foot,loose);
                    }
                    else
                    {
                        var toe=a-Vector3.up*(stop*.65f)-along*.026f;
                        mesh.Triangle(a,c,toe,joint);
                        mesh.Triangle(c,d,toe,worn);
                    }
                }
                if((attached && !valid) || (valid && i==count))
                {
                    var first=valid?a:back;
                    var second=valid?c:seat;
                    var third=valid?d:breakage;
                    var toe=first-Vector3.up*(stop*.65f)+along*.026f;
                    mesh.Triangle(first,toe,second,joint);
                    mesh.Triangle(second,toe,third,worn);
                }
                back=a; rim=b; seat=c; breakage=d; foot=e; attached=valid;
            }
        }

        // The slab stays on the surveyed floor. Against its exposed side,
        // taper irregular packed fill into real grade and break a few of
        // the higher banks with angular stones. Confine the relief to the
        // plate's trim: no collision, path reservation or new world state.
        // The material's 01 channel is the non-metallic aggregate finish.
        internal static void Shoulder(RidgeMap survey,ValleyMesh mesh,RidgeSite site,Vector3 p,Quaternion turn,int part=0)
        {
            float hx=.001f*site.LocalHalfX,hz=.001f*site.LocalHalfY;
            float stop=site.Scale.Service(Hull.Worker)*.001f;
            bool campus=part!=0;
            float AtStand((int X,int Y) pt,bool lateral=false)
            {
                var q=site.ToLocal(pt.X,pt.Y);
                return .001f*(float)Math.Abs(lateral ? q.Y : q.X);
            }
            float entry=campus ? 0 : AtStand(site.Delivery(0,false));
            float other=campus ? 0 : AtStand(site.Delivery(0,true));
            const uint earth=0x01655b48, packed=0x018c7964, pale=0x01948572,
                       slate=0x01676057, dark=0x014e4a41, flake=0x01847c6f;
            var doorScale=campus ? RidgeCampusScene.Fit(part,site.Scale).x : 0;
            uint state=unchecked((uint)site.X*0x8da6b343u^(uint)site.Y*0xd8163841u);
            float Pick()
            {
                state=unchecked(state*1664525u+1013904223u);
                return (state>>8)*(1f/16777216);
            }
            bool Grade(ref Vector3 q)
            {
                int x=site.X+Mathf.RoundToInt((q.x-p.x)*1000);
                int y=site.Y-Mathf.RoundToInt((q.z-p.z)*1000);
                if(!survey.Contains(x,y)) return false;
                int h=survey.Grade(x,y);
                q.y=h*.001f;
                return h>RidgeCoast.Water;
            }
            // Moving in order around the plate makes along x out point up.
            // Tuck under the actual chamfer, not the enclosing rectangle.
            void Face(Vector3 along,Vector3 outward,float width,float depth,float trim,float door)
            {
                float half=width-trim;
                if(half<=0) return;
                Vector3 origin=p+outward*depth;
                int pieces=Mathf.Max(1,Mathf.CeilToInt(2*half/1.12f));
                float step=2*half/pieces,previous=0;
                Vector3 inner=default,mid=default,toe=default;
                bool join=false;
                for(int n=0;n<=pieces;n++)
                {
                    float d=n==0 ? -half : n==pieces ? half : -half+step*(n+.52f*(Pick()-.5f));
                    var a=origin+along*d;
                    bool dry=Grade(ref a);
                    float lift=p.y-a.y;
                    // Stay below the sill, including where the ground rises
                    // into an existing retaining panel. The working throat
                    // is levelled, never dressed with proud rocks.
                    float work=door>0 ? 1-Mathf.SmoothStep(0,1,Mathf.InverseLerp(door,door+stop,Mathf.Abs(d))) : 0;
                    if(campus && outward==-(turn*Vector3.forward))
                        foreach(float lane in RidgeCampusArt.Front(part))
                            if(Mathf.Abs(d-lane*doorScale)<stop) work=1;
                    float fill=Mathf.Clamp01(lift/.32f);
                    float extent=Mathf.Min(.89f*stop,(.45f+.42f*fill+.31f*Pick())*(1-.32f*work));
                    var b=a+outward*(extent*(.23f+.31f*Pick()));
                    var c=a+outward*extent;
                    dry&=Grade(ref b);
                    dry&=Grade(ref c);
                    bool seat=dry && lift>-.05f && Mathf.Abs(c.y-a.y)<.53f*extent;
                    if (seat)
                    {
                        a-=outward*.045f;
                        if(n==0 || n==pieces)
                        {
                            a.y-=.036f;
                            b.y-=.052f;
                        }
                        else if(work>.64f)
                        {
                            // The buried underside also backs a lip on an
                            // uneven grade where no hard ramp can sit.
                            a.y=Mathf.Min(p.y-.058f,a.y+.52f*lift);
                            b.y+=Mathf.Min(.025f,.18f*lift);
                        }
                        else
                        {
                            a.y=Mathf.Min(p.y-.034f,a.y+.105f+.23f*fill);
                            b.y+=Mathf.Min(.18f,Mathf.Max(.012f,(a.y-b.y)*(.57f+.24f*Pick())));
                        }
                        c.y-=.064f;
                        if(join)
                        {
                            bool throat=work>.64f || door>0 && Mathf.Min(Mathf.Abs(d),Mathf.Abs(previous))<=door+stop*.56f;
                            mesh.Quad(inner,a,b,mid,throat ? packed : Pick()<.54f ? earth : packed);
                            mesh.Quad(mid,b,c,toe,throat ? packed : Pick()<.62f ? earth : slate);
                            if(!throat && Pick()<.71f)
                            {
                                float length=d-previous;
                                float u=previous+length*(.38f+.24f*Pick());
                                var stone=origin+along*u+outward*extent*(.52f+.29f*Pick());
                                float span=length*(.17f+.18f*Pick());
                                float front=extent*(.14f+.15f*Pick());
                                float rise=.051f+.104f*Pick();
                                // Independent feet follow the survey. Sink
                                // each toe to keep all tilted faces planted.
                                var t=stone-along*span-outward*front;
                                var r=stone+along*span*.44f-outward*front;
                                var f=stone+along*span+outward*front*.43f;
                                var l=stone-along*span*.72f+outward*front;
                                if(Grade(ref t) && Grade(ref r) && Grade(ref f) && Grade(ref l))
                                {
                                    float bottom=Mathf.Min(Mathf.Min(t.y,r.y),Mathf.Min(f.y,l.y));
                                    float top=Mathf.Max(Mathf.Max(t.y,r.y),Mathf.Max(f.y,l.y));
                                    if(top-bottom<.13f)
                                    {
                                        var crest=stone+along*span*.21f-outward*front*.17f;
                                        var knuckle=stone-along*span*.57f;
                                        crest.y=top+rise;
                                        knuckle.y=top+rise*.61f;
                                        t.y-=.054f; r.y-=.054f; f.y-=.054f; l.y-=.054f;
                                        mesh.Triangle(t,r,crest,slate);
                                        mesh.Triangle(t,crest,knuckle,pale);
                                        mesh.Triangle(r,f,crest,dark);
                                        mesh.Triangle(f,l,knuckle,slate);
                                        mesh.Triangle(f,knuckle,crest,flake);
                                        mesh.Triangle(l,t,knuckle,dark);
                                    }
                                }
                            }
                        }
                    }
                    previous=d;
                    inner=a; mid=b; toe=c; join=seat;
                }
            }
            var east=turn*Vector3.right;
            var north=turn*Vector3.forward;
            float side=campus ? 0 : AtStand(site.Approach(6),true);
            float flank=campus ? .30f : hx*Corner/HalfX, end=campus ? .30f : hz*Corner/HalfZ;
            Face(east,-north,hx,hz,flank,entry);
            Face(north,east,hz,hx,end,side);
            Face(-east,north,hx,hz,flank,other);
            Face(-north,-east,hz,hx,end,side);
            if(campus) return;
            // Fit the contiguous landing to each bank's actual extreme
            // mouths. Keep the plate bevel exposed at both corners.
            float Band(float extent,float clearance)=>Mathf.Min(clearance,extent+.51f*stop);
            Threshold(survey,mesh,site,p-north*hz,east,-north,Band(entry,hx-flank));
            Threshold(survey,mesh,site,p+north*hz,-east,north,Band(other,hx-flank));
            Threshold(survey,mesh,site,p+east*hx,north,east,Band(side,hz-end));
            Threshold(survey,mesh,site,p-east*hx,-north,-east,Band(side,hz-end));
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
