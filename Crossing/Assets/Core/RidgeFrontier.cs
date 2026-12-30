#nullable enable
using System;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class RidgeMap
    {
        // Current survey wire range. Five shelf shapes for each combination
        // of richer resources and expanded operations. Reject all other IDs.
        private const int FirstExtension=366, Settings=4;
        private static bool AssignedExtension(int n)=>
            n>=FirstExtension && n<FirstExtension+Settings*ShelfVariants;
        private static int CurrentExtension(int seed,bool expanded,bool rich)=>
            FirstExtension+((expanded?2:0)+(rich?1:0))*ShelfVariants+(int)((uint)seed%ShelfVariants);
        private int ShelfShape=>(plan[Extension]-FirstExtension)%ShelfVariants+1;
        private int ResourceSettings=>(plan[Extension]-FirstExtension)/ShelfVariants;
        public bool Expanded=>(ResourceSettings&2)!=0;
        public bool Rich=>(ResourceSettings&1)!=0;
        public const int WidenedNear=23000;
        public int NearEdge=>WidenedNear;
        public int FarEdge=>ShelfFar;
        public const int BasinDepth=544*StationStep;
        public const int BasinEnd=BasinDepth-(MaxY-SouthY);
        public const int LowestY=SouthY-BasinEnd-RidgeCoast.Reach;
        public int NorthEnd=>BasinEnd;
        public int GateRadius(int gate)=>gate switch
        {
            0=>WildRange(0,85000,132000),
            1=>WildRange(1,158000,185000),
            _=>throw new ArgumentOutOfRangeException(nameof(gate))
        };

        // A linked alloy and rare deposit per bank form one increment.
        private const int PairSize=4;
        public int Pairs=>(Rich?1:0)+(Expanded?1:0);
        // Two mineral budgets occupy rows 0..9. Each further public
        // homeland receives one independent starting seam after that base.
        public int FoundingSites=>10+Capacity-2;
        private int InlandSites=>FoundingSites+Pairs*PairSize;
        // Each catchment contributes one alloy and one rare seam per
        // bank. Each pair of catchments contributes three shoal pairs.
        // All readers use the same public site IDs and observation mask.
        public const int MaxShoreSeams=CatchmentBelts*RidgeCoast.SeamCount;
        public const int MaxWaterShoals=CatchmentBelts/2*RidgeCoast.ShoalCount;
        internal int ResourceSlots=>FoundingSites+2*PairSize+MaxShoreSeams+MaxWaterShoals;
        private readonly ResourceFields? fieldSurvey;
        internal (int X,int Y)[]? SurveySeams=>Survey.fieldSurvey?.Seams;
        internal (int X,int Y)[]? SurveyShoals=>Survey.fieldSurvey?.Shoals;
        public int DrySites=>InlandSites+MaxShoreSeams;
        public int SiteTotal=>DrySites+MaxWaterShoals;
        public bool CoastNode(int id)=>id>=InlandSites && id<SiteTotal;
        public bool WetNode(int id)=>id>=DrySites && id<SiteTotal;

        // Dry() also rejects an out-of-chart rectangle. Clip the test to
        // the chart before treating that rejection as evidence of water.
        public bool MineralWaterEdge(int x,int y,int reach)
        {
            if(TidalBank(x,y,reach,reach)) return true;
            var sea=Coast;
            int left=Math.Max(x-reach,sea.Left),right=Math.Min(x+reach,sea.Right);
            int top=Math.Max(y-reach,sea.Top),bottom=Math.Min(y+reach,sea.Bottom);
            int w=(right-left)/2,d=(bottom-top)/2;
            return !sea.Dry(left+w,top+d,w,d);
        }

        // Keep deposits off physical fixtures without changing land heights
        // or forest cover. No road corridors or potential clearing envelopes.
        private bool OccupiedSite(int x,int y,int w,int d,int ownPad=-1)
        {
            if(access!=null && access.Worksite(x,y,w,d)) return true;
            if(ApproachOccupied(x,y,w,d)) return true;
            for(int i=0;i<ActivePads;i++)
            {
                var p=Pad(i);
                var size=Scale.Site(Structure(i));
                if(p==default) continue;
                if(Math.Abs(x-p.X)<=w+size.HalfX && Math.Abs(y-p.Y)<=d+size.HalfY) return true;
                if(i==ownPad || Structure(i)!=Hull.Base || homeOre[i]==default) continue;
                var ore=homeOre[i];
                var body=Scale.DryOre(0);
                if(Math.Abs(x-ore.X)<=w+body.HalfX && Math.Abs(y-ore.Y)<=d+body.HalfY) return true;
                var a=SurveyPickup((InlandResource(HomeNode(i)).Seat,0,ore.X,ore.Y),0,HomeNode(i));
                var b=SurveyPickup((InlandResource(HomeNode(i)).Seat,0,ore.X,ore.Y),SlotCount-1,HomeNode(i));
                int wall=Scale.Wall(Hull.Worker);
                if(Math.Abs(y-a.Y)<=d+wall && x>=Math.Min(a.X,b.X)-w-wall &&
                    x<=Math.Max(a.X,b.X)+w+wall) return true;
            }
            for(int bank=0;bank<Banks;bank++)
            for(int i=0;i<WorkyardCount;i++)
            {
                var p=Workyard(bank,i);
                if(Math.Abs(x-p.X)<=w+p.Width && Math.Abs(y-p.Y)<=d+p.Depth) return true;
            }
            return false;
        }

        // Physical worker components before grading. A founder chooses one
        // component. Commerce can use any adequate, connected district.
        internal const int AccessPitch=ReliefPitch;
        partial void CampusGradeProbe(in RidgeSite plate,int slot);

        private sealed class SurveyAccess
        {
            private readonly RidgeMap map;
            private readonly RidgeTileRanges obstacles;
            private readonly int columns,rows;
            // A temporary positive label denotes one physical worker
            // component. All pads in one component share a single bitmap.
            // No player or team allocation is stored on the survey.
            private readonly Dictionary<int,System.Collections.BitArray> connected=new();
            private readonly Dictionary<int,int> selection=new();
            private readonly int leftEdge;
            private readonly System.Collections.BitArray usable;
            internal enum ShoreAccess : byte { None, SharedFrontage, Separate }
            internal readonly struct Region
            {
                internal readonly int Id,Area,East,North;
                internal readonly ShoreAccess Port;
                internal Region(int id,int count,int x,int y,ShoreAccess port=ShoreAccess.None) =>
                    (Id,Area,East,North,Port)=(id,count,x,y,port);
                // Area contributes as linear working room. An outlet is
                // an opportunity, not a substitute for space for an army.
                internal int Reach => (int)Math.Sqrt(Area)*AccessPitch;
            }
            private (int[] Cells,List<Region> Regions) graph;
            internal void Choose(int pad,int id)
            {
                if(id<=0 || graph.Cells==null || id>columns*rows || graph.Cells[id-1]!=id)
                    throw new ArgumentOutOfRangeException(nameof(id));
                if(!connected.ContainsKey(id))
                {
                    var bits=new System.Collections.BitArray(columns*rows);
                    for(int i=0;i<bits.Count;i++) bits[i]=graph.Cells[i]==id;
                    connected.Add(id,bits);
                }
                selection[pad]=id;
            }
            internal void ClearChoices()
            {
                selection.Clear();
                connected.Clear();
                Array.Clear(works,0,works.Length);
                complete=false;
            }
            internal IReadOnlyList<Region> Regions()=>graph.Regions;

            internal void Release()
            {
                if(graph.Cells!=null) System.Buffers.ArrayPool<int>.Shared.Return(graph.Cells);
                graph=default;
            }
            private readonly RidgeSite[] works=new RidgeSite[PadCount*CampusSites];
            private bool complete;
            internal void UseWorksites(bool include) { complete=include; }
            internal void Finish() { complete=true; }
            internal bool TrySite(int pad,int slot,out (int X,int Y) point)
            {
                point=default;
                if(!selection.ContainsKey(pad) || (uint)slot>=CampusSites)return false;
                var site=works[pad*CampusSites+slot];
                if(site.LocalHalfX<=0)return false;
                point=(site.X,site.Y);
                return true;
            }

            // Deposits come later. Guard only the physical foundations,
            // their doors and the northbound run to each ore seam.
            internal bool Worksite(int x,int y,int w,int d,int skip=-1)
            {
                if(!complete && skip<0)return false;
                for(int i=0;i<works.Length;i++)
                    if(i/CampusSites!=skip && works[i].LocalHalfX>0 &&
                        WorkOverlap(works[i],i%CampusSites,x,y,w,d)) return true;
                return false;
            }

            private bool WorkOverlap(in RidgeSite site,int slot,int x,int y,int w,int d)
            {
                int dx=Math.Abs(x-site.X);
                if(dx<=w+site.HalfX && Math.Abs(y-site.Y)<=d+site.HalfY) return true;
                int clearance=map.Scale.Wall(Hull.Worker);
                if(dx>w+clearance) return false;
                int door=site.Y+site.HalfY+CampusReport.StandOff;
                int first=slot<2 ? CampusReport.OreAt(map,site.X,site.Y).Y : door;
                return y>=first-d-clearance && y<=door+d+clearance;
            }

            // The public ore anchor precedes the campus. Test the complete
            // worksite and its approach against the same occupied rectangles
            // that a later deposit and its loading row must clear. No private
            // location has been chosen during this survey.
            private bool BlocksOpening(in RidgeSite site,int slot)
            {
                var body=map.Scale.DryOre(0);
                foreach(int pad in map.Homelands)
                {
                    var ore=map.homeOre[pad];
                    if(WorkOverlap(site,slot,ore.X,ore.Y,body.HalfX+Clearance,body.HalfY+Clearance)) return true;
                    int id=HomeNode(pad);
                    var edge=map.SurveyPickup((map.InlandResource(id).Seat,0,ore.X,ore.Y),0,id);
                    if(WorkOverlap(site,slot,ore.X,edge.Y,Math.Abs(edge.X-ore.X)+Clearance,Clearance)) return true;
                }
                return false;
            }

            // Only the occupied surveyed anchor or civic footprint
            // displaces stems. A preview, reservation or move cuts none.
            internal bool CanExpand(in RidgeSite body)
            {
                if(!complete || (uint)body.Seat>=RidgeCapacity.Participants) return false;
                foreach(int pad in map.Homelands)
                {
                    if(TrySite(pad,0,out var start) &&
                       body.SameOccupancy(CampusReport.Proposed(body.Seat,Side.FarShore,start.X,start.Y,false,scale:map.Scale))) return true;
                    if(TrySite(pad,2,out var hall))
                    {
                        var linked=new CampusReport { X=hall.X,Y=hall.Y,Scale=map.Scale };
                        if(body.SameOccupancy(linked.Footprint(body.Seat,Side.Custodians)) ||
                           body.SameOccupancy(CampusReport.Landed(body.Seat,map,pad)))return true;
                    }
                    if(TrySite(pad,3,out _) && body.SameOccupancy(CampusReport.ServiceForHome(body.Seat,map,pad))) return true;
                    for(int i=0;i<2;i++)
                        if(TrySite(pad,i,out var anchor) && body.SameOccupancy(
                            CampusReport.Proposed(body.Seat,Side.FarShore,anchor.X,anchor.Y,true,scale:map.Scale))) return true;
                }
                return false;
            }

            // The same reachable ground can serve distinct public homes.
            // Site the two formations independently. A missing industrial
            // option never erases natural ground or an unrelated candidate.
            internal bool CanSeat(int pad)
            {
                if(!selection.TryGetValue(pad,out int component))return false;
                Array.Clear(works,pad*CampusSites,CampusSites);
                bool shop=Find(component,pad,0),civic=Find(component,pad,2);
                return shop || civic;
            }

            private static long DistrictArea=>(long)4*RidgeHomestead.Radius*RidgeHomestead.Radius;

            private bool DividesDistrict(int component,RidgeSite plate,RidgeSite? wing)
            {
                int radius=map.Scale.Wall(Hull.Worker);
                int cx=plate.X-leftEdge,cy=plate.Y-map.Top;
                int w=plate.HalfX+radius,d=plate.HalfY+radius;
                int left=Math.Max(0,(cx-w-1)/AccessPitch),right=Math.Min(columns-1,(cx+w)/AccessPitch+1);
                int top=Math.Max(0,(cy-d-1)/AccessPitch),bottom=Math.Min(rows-1,(cy+d)/AccessPitch+1);
                var margin=new HashSet<int>();
                for(int j=top;j<=bottom;j++)
                for(int i=left;i<=right;i++)
                {
                    if(i>left && i<right && j>top && j<bottom || !Member(component,i,j)) continue;
                    int x=X(i),y=Y(j);
                    if(!plate.Blocks(x,y,radius) && wing?.Blocks(x,y,radius)!=true) margin.Add(j*columns+i);
                }
                if(margin.Count<2) return false;
                var reached=new HashSet<int>();
                var queue=new Queue<int>();
                bool substantial=false;
                while(margin.Count!=0)
                {
                    int first;
                    using(var start=margin.GetEnumerator()) { start.MoveNext(); first=start.Current; }
                    margin.Remove(first);
                    reached.Add(first);
                    queue.Enqueue(first);
                    long area=0;
                    while(queue.Count!=0)
                    {
                        if(!substantial && margin.Count==0) return false;
                        area+=(long)AccessPitch*AccessPitch;
                        if(substantial && area>=DistrictArea) return true;
                        int id=queue.Dequeue(),col=id%columns,row=id/columns;
                        int x=X(col),y=Y(row);
                        for(int j=row-1;j<=row+1;j++)
                        for(int i=col-1;i<=col+1;i++)
                        {
                            if(!Member(component,i,j)) continue;
                            int next=j*columns+i;
                            if(reached.Contains(next)) continue;
                            int tx=X(i),ty=Y(j);
                            if(plate.IntersectsPath(x,y,tx,ty,radius,radius,false) ||
                                wing?.IntersectsPath(x,y,tx,ty,radius,radius,false)==true ||
                                !Supports(x,y,tx,ty)) continue;
                            reached.Add(next);
                            margin.Remove(next);
                            queue.Enqueue(next);
                        }
                    }
                    substantial|=area>=DistrictArea;
                }
                return false;
            }

            private bool Find(int component,int pad,int first)
            {
                int offset=pad*CampusSites;
                int node=HomeNode(pad);
                var ore=map.Scale.DryOre(0);
                var seam=map.PreferredSite(node);
                var pickup=map.SurveyPickup((map.InlandResource(node).Seat,0,seam.X,seam.Y),SlotCount/2,node);
                bool Room(int slot,string key,bool anchor)
                {
                    var size=map.Scale.Get(key);
                    int hx=size.HalfX,hy=size.HalfY;
                    bool paired=slot%2!=0;
                    var prior=paired ? works[offset+(slot^1)] : default;
                    var basin=map.Pad(pad);
                    long nearest=long.MaxValue;
                    // Ring order is by squared distance. Inside a ring
                    // keep the exact original column/row tie order. Once a
                    // ring supplies a legal site, no later ring can win.
                    System.Collections.Generic.IEnumerable<(int X,int Y)> Nearby()
                    {
                        int cx=basin.X-leftEdge;
                        int cy=basin.Y+hy+CampusReport.StandOff-map.Top;
                        long inner=-1;
                        long farX=Math.Max(Math.Abs(cx),Math.Abs((columns-1)*AccessPitch-cx));
                        long farY=Math.Max(Math.Abs(cy),Math.Abs((rows-1)*AccessPitch-cy));
                        long limit=farX*farX+farY*farY;
                        for(int radius=RidgeHomestead.Radius+Math.Max(hx,hy);;radius*=2)
                        {
                            long outer=(long)radius*radius;
                            int right=Math.Min(columns-1,(cx+radius)/AccessPitch);
                            int bottom=Math.Min(rows-1,(cy+radius)/AccessPitch);
                            for(int i=Math.Max(0,(cx-radius)/AccessPitch);i<=right;i++)
                            for(int j=Math.Max(0,(cy-radius)/AccessPitch);j<=bottom;j++)
                            {
                                long dx=i*AccessPitch-cx,dy=j*AccessPitch-cy;
                                long d=dx*dx+dy*dy;
                                if(d>inner && d<=outer && d<nearest && Member(component,i,j)) yield return (X(i),Y(j));
                            }
                            if(nearest!=long.MaxValue || outer>=limit) yield break;
                            inner=outer;
                        }
                    }
                    foreach(var p in Nearby())
                    {
                        int x=p.X,y=p.Y-hy-CampusReport.StandOff;
                        long dx=x-basin.X,dy=y-basin.Y;
                        long distance=dx*dx+dy*dy;
                        if(distance>=nearest || y-hy<map.Top ||
                           Math.Abs(x-OriginX)+hx>map.Margin ||
                           obstacles.Intersects((x-hx,y-hy,x+hx,y+hy))) continue;
                        // Reserve the actual founding footprints, haul
                        // faces and occupied work sites in OccupiedSite.
                        var body=new RidgeSite(-1,0,Hull.Depot,x,y,hx,hy,scale:map.Scale);
                        // A folded shop can occupy only one anchor at a
                        // time. Its alternative still needs a distinct
                        // plate and both actual worker approaches. Civic
                        // wings occupy both sites simultaneously.
                        if(paired && (slot<2 ? body.Overlaps(prior) :
                            Math.Abs(prior.X-x)<prior.HalfX+hx+2*CampusReport.StandOff &&
                            Math.Abs(prior.Y-y)<prior.HalfY+hy+2*CampusReport.StandOff)) continue;
                        int radius=map.Scale.Wall(Hull.Worker);
                        // Check water and roots before tracing the plate
                        // across the survey triangles for cut and fill.
                        if(!map.Contains(x,p.Y,radius) || !map.DryBearing(body)) continue;
                        // Keep clear sites first. When those cannot fit,
                        // allow roots under a final occupied footprint.
                        // A folded shop always needs a clear approach.
                        if(!map.TimberClear(body) && (!anchor ||
                            slot==1 && !map.TimberClear(CampusReport.Proposed(0,Side.FarShore,x,y,false,0,map.Scale)))) continue;
                        map.CampusGradeProbe(body,slot);
                        if(!body.Foundation(map).Supported || map.BridgeOverlap(body) ||
                            Worksite(x,y,hx,hy,pad) || Worksite(x,p.Y,radius,radius,pad) ||
                            map.OccupiedSite(x,y,hx,hy) || map.OccupiedSite(x,p.Y,radius,radius) ||
                            BlocksOpening(body,slot)) continue;
                        if(slot<2)
                        {
                            var point=CampusReport.OreAt(map,x,y);
                            var door=CampusReport.DoorAt(map,Side.FarShore,x,y,true);
                            int mid=(point.Y+door.Y)>>1;
                            if(Worksite(x,mid,radius,radius+Math.Max(mid-point.Y,door.Y-mid),pad) ||
                                map.OccupiedSite(x,mid,radius,radius+Math.Max(mid-point.Y,door.Y-mid)) ||
                                !InComponent(component,point.X,point.Y) ||
                                !Supports(door.X,door.Y,point.X,point.Y)) continue;
                        }
                        else if(DividesDistrict(component,body,paired ? prior : null)) continue;
                        // A clear loading row can still lose its return to the HQ.
                        // Trial the occupied formation before shortening the search.
                        var previous=works[offset+slot];
                        works[offset+slot]=body;
                        if(!SuppliesHome(node,seam.X,seam.Y,pickup.Y,ore.HalfX,ore.HalfY))
                        {
                            works[offset+slot]=previous;
                            continue;
                        }
                        nearest=distance;
                    }
                    return nearest!=long.MaxValue;
                }
                bool Pair(bool anchor) =>
                    Room(first,first==0 ? "FS-Anchored" : "CU-District",anchor) &&
                    Room(first+1,first==0 ? "FS-Anchored" : "CU-Service",anchor);
                if(Pair(false) || Pair(true))return true;
                Array.Clear(works,offset+first,2);
                return false;
            }

            internal SurveyAccess(RidgeMap m,RidgeTileRanges obstacles)
            {
                map=m;
                this.obstacles=obstacles;
                // A channel can meander around (or close behind) a district.
                // Only a failed physical sweep separates adjacent cells.
                leftEdge=OriginX-m.Margin;
                columns=2*m.Margin/AccessPitch+1;
                rows=(m.Bottom-m.Top)/AccessPitch+1;
                int count=checked(columns*rows);
                usable=new System.Collections.BitArray(count);
                var pool=System.Buffers.ArrayPool<int>.Shared;
                m.inlandTravel??=new TravelSheet(m,true);
                m.coastalTravel??=new TravelSheet(m,false);
                _=m.Timber;
                _=m.Trimmed;
                // One chart, one positive label per reachable component.
                // Rent only during composition. The public graph publishes
                // compact access sets and retains no mutable flood storage.
                void Flood()
                {
                    int[] queue=pool.Rent(count);
                    try
                    {
                        int[] members=pool.Rent(count);
                        var regions=new System.Collections.Generic.List<Region>();
                        graph=(members,regions);
                        Array.Clear(members,0,count);
                        long area=DistrictArea;
                        for(int seed=0;seed<count;seed++)
                        {
                            if(members[seed]!=0) continue;
                            int px=X(seed%columns),py=Y(seed/columns);
                            if(!Supports(px,py,px,py)) { members[seed]=-1;continue; }
                            int head=0,tail=1,component=seed+1;
                            long east=0,north=0;
                            queue[0]=seed;
                            members[seed]=component;
                            while(head<tail)
                            {
                                int id=queue[head++],col=id%columns,row=id/columns;
                                int x=X(col),y=Y(row);
                                east+=x;north+=y;
                                for(int j=Math.Max(0,row-1);j<=row+1 && j<rows;j++)
                                for(int i=Math.Max(0,col-1);i<=col+1 && i<columns;i++)
                                {
                                    int next=j*columns+i;
                                    if(members[next]!=0 || !BothWays(x,y,X(i),Y(j))) continue;
                                    members[next]=component;
                                    queue[tail++]=next;
                                }
                            }
                            if((long)tail*AccessPitch*AccessPitch>=area)
                                regions.Add(new Region(component,tail,(int)(east/tail),(int)(north/tail)));
                        }
                    }
                    finally { pool.Return(queue); }
                }
                try
                {
                    Flood();
                    for(int rank=0;rank<Math.Min(RidgeCapacity.PairedSeats,graph.Regions!.Count);rank++)
                    {
                        var proposal=SurveyPorts(rank,true);
                        bool backup=false;
                        while(proposal!=null)
                        {
                            // Change only an unserved, dry local tie. Rebuild
                            // the affected navigation, then repeat the berth
                            // and inland sweep tests on the finished surface.
                            // Failure restores both the surface and its labels.
                            var saved=graph;
                            var travel=m.coastalTravel;
                            graph=default;
                            try
                            {
                                m.Coast.SetFan(proposal,true);
                                m.coastalTravel=new TravelSheet(m,false);
                                Flood();
                                var next=SurveyPorts(rank,proposal.Quay && !backup,proposal);
                                var a=proposal.Quay ? proposal.Lip.Service : proposal.Lip.Landing;
                                var b=proposal.Inland;
                                int id=District(b.X,b.Y);
                                bool served=proposal.Quay ?
                                    graph.Regions!.Exists(r=>r.Id==id) &&
                                    RidgeSiting.DryApron(m,proposal.Lip) && District(a.X,a.Y)==id :
                                    graph.Regions!.Exists(r=>r.Id==id && r.Port==ShoreAccess.Separate);
                                if(served &&
                                   Supports(a.X,a.Y,b.X,b.Y) && Supports(b.X,b.Y,a.X,a.Y))
                                {
                                    m.Coast.AcceptFan(proposal);
                                    backup=true;
                                    proposal=next;
                                    continue;
                                }
                                m.Coast.SetFan(proposal,false);
                                m.coastalTravel=travel;
                                (saved,graph)=(graph,saved);
                                break;
                            }
                            finally { if(saved.Cells!=null) pool.Return(saved.Cells); }
                        }
                    }
                    // Extraction needs the swept pickup row and an actual
                    // connected approach, not a whole opening district.
                    var cells=graph.Cells!;
                    for(int i=0;i<count;i++)
                    {
                        int label=cells[i];
                        if(label>0 && label!=i+1) usable[i]=usable[label-1]=true;
                    }
                }
                catch { Release(); throw; }
            }

            // Associate dry work faces and ferry landings with the same
            // pre-existing district, before selecting or grading a crossing.
            // A launch by itself is not evidence that a crew can board.
            private RidgeCoast.Fan? SurveyPorts(int rank,bool shape,RidgeCoast.Fan? join=null)
            {
                var regions=graph.Regions;
                // Shore sections carry chart IDs. They do not assign inland
                // ownership. A district can reach either set of lips.
                List<ShoreSite> Shores(bool dock)
                {
                    var sites=new List<ShoreSite>();
                    for(int section=0;section<Banks;section++)
                        sites.AddRange(map.Coast.Beaches(section,OriginX,map.ShelfTop,dock));
                    return sites;
                }
                var piers=new Dictionary<int,List<(ShoreSite Site,RidgeSite Lot)>>();
                foreach(var r in regions) piers.Add(r.Id,new());
                int radius=map.Scale.Wall(Hull.Worker);
                var coves=new List<(ShoreSite Site,RidgeSite Lot)>();
                foreach(var pier in Shores(true))
                {
                    var lot=RidgeSiting.Site(map,0,0,Hull.Dock,pier.X,pier.Y,pier.Heading);
                    if(!RidgeSiting.TryShore(map,lot,out var seated) || seated.Exit!=pier.Exit) continue;
                    bool occupied=false;
                    foreach(int i in new RidgeTileRanges.Candidates(obstacles,lot.X-lot.HalfX,lot.Y-lot.HalfY,
                        lot.X+lot.HalfX,lot.Y+lot.HalfY))
                    {
                        var box=obstacles.Boxes[i];
                        if(!lot.OverlapsBox(box.L,box.T,box.R,box.B)) continue;
                        occupied=true;
                        break;
                    }
                    if(occupied || !RidgeFleet.ServiceSlip(map,pier,lot)) continue;
                    if(shape) coves.Add((pier,lot));
                    if(!RidgeSiting.DryApron(map,pier)) continue;
                    foreach(var face in RidgeSiting.DockFaces(pier,lot.LocalHalfX))
                    {
                        if(!RidgeSiting.DockStand(map,lot,face)) continue;
                        int id=District(face.X,face.Y,lot);
                        if(!piers.TryGetValue(id,out var sites)) continue;
                        if(sites.Count==0 || !sites[sites.Count-1].Lot.SameOccupancy(lot))
                            sites.Add((pier,lot));
                    }
                }

                var ramps=new Dictionary<int,List<(ShoreSite Site,(int X,int Y) Turn)>>();
                foreach(var r in regions) ramps.Add(r.Id,new());
                int gap=map.Scale.Gap(Hull.Worker,Hull.Worker);
                var beaches=Shores(false);
                foreach(var beach in beaches)
                {
                    var foot=beach.Landing;
                    if(!Supports(foot.X,foot.Y,foot.X,foot.Y)) continue;
                    int id=District(foot.X,foot.Y);
                    if(join!=null && !join.Quay && join.Lip.Landing==foot)
                    {
                        // A complete walk can cross the edge of a small
                        // raster component between two sampling rows.
                        var end=join.Inland;
                        if(Supports(foot.X,foot.Y,end.X,end.Y) && Supports(end.X,end.Y,foot.X,foot.Y))
                            id=District(end.X,end.Y);
                    }
                    var berth=beach.LandingBerth;
                    if(!map.Coast.TryRamp(berth.X,berth.Y,out var back) || back.Region!=beach.Region ||
                        back.Landing!=foot || (back.X,back.Y)!=(beach.X,beach.Y)) continue;
                    // As in live disembarkation, clear an inland turn for
                    // the actual passenger before crediting a landing.
                    bool Turn(int along,int across)
                    {
                        var q=beach.At(-beach.Step-along,across);
                        if(!Supports(foot.X,foot.Y,q.X,q.Y) || !Supports(q.X,q.Y,foot.X,foot.Y)) return false;
                        // A lip between flood samples can still release
                        // directly into a supported inland turn.
                        if(!ramps.TryGetValue(id,out var options) &&
                            !ramps.TryGetValue(District(q.X,q.Y),out options)) return false;
                        options.Add((beach,q));
                        return true;
                    }
                    RidgeGangway.Disperse(gap,0,Turn);
                }

                // One supported combination suffices. The berth must be
                // clear of the seated pier and its launch. Never run the
                // global route planner for every dock and beach pairing.
                ShoreAccess Frontage(int id)
                {
                    foreach(var (pier,lot) in piers[id])
                    foreach(var (beach,turn) in ramps[id])
                    {
                        var p=beach.Landing;
                        var berth=beach.LandingBerth;
                        if(RidgeFleet.InApproach(pier,berth.X,berth.Y) ||
                           lot.Distance(berth.X,berth.Y)<=pier.Marine.HullRadius ||
                           lot.IntersectsPath(p.X,p.Y,turn.X,turn.Y,radius,radius,false)) continue;
                        return ShoreAccess.Separate;
                    }
                    // The projection covers only the underlying flood.
                    // A pier and landing on one short frontage can share
                    // access to another after the crossing is engineered.
                    // Do not discard their district or credit them as
                    // independent operations before occupied route checks.
                    return piers[id].Count>0 && ramps[id].Count>0 ?
                        ShoreAccess.SharedFrontage : ShoreAccess.None;
                }
                for(int i=0;i<regions.Count;i++)
                {
                    var r=regions[i];
                    regions[i]=new Region(r.Id,r.Area,r.East,r.North,Frontage(r.Id));
                }
                // Evaluate the largest physical catchments once each. Never
                // assume that a candidate sits on its nominal chart half.
                regions.Sort((a,b)=>(-a.Area,a.Id).CompareTo((-b.Area,b.Id)));
                if(!shape || regions.Count<=rank) return null;
                var target=regions[rank];
                // Before any draw, keep a natural outlet wherever a real
                // settlement fits. A detached quay on a sandbar cannot
                // veto a supported tie on the occupied mainland.
                var used=piers[target.Id];
                // A second berth against the same apron is still one point
                // of failure. Seek a separate low tie outside both fans.
                bool Separate(ShoreSite a,ShoreSite b)
                {
                    long x=a.X-b.X,y=a.Y-b.Y;
                    long gap=2L*RidgeCoast.Apron;
                    return x*x+y*y>=gap*gap;
                }
                if(used.Count==0 || !used.Exists(p=>Separate(used[0].Site,p.Site)))
                {
                    if(used.Count!=0) coves.RemoveAll(c=>used.Exists(p=>!Separate(c.Site,p.Site)));
                    var proposal=FindQuay(target.Id,coves);
                    // A narrow headland can have a working ramp between two
                    // pier-length samples. Recheck it on the survey pitch
                    // before settling for a detached secondary district.
                    if(proposal==null && used.Count==0)
                        proposal=FindQuay(target.Id,coves,true);
                    if(proposal!=null) return proposal;
                    if(used.Count==0)
                    {
                        var others=regions.FindAll(r=>r.Id!=target.Id && piers[r.Id].Count==0);
                        others.Sort((a,b)=>b.Area.CompareTo(a.Area));
                        foreach(var region in others)
                        {
                            proposal=FindQuay(region.Id,coves);
                            if(proposal!=null)return proposal;
                        }
                    }
                }
                if(target.Port!=ShoreAccess.None) return null;
                var candidates=regions.FindAll(r=>piers[r.Id].Count>0);
                candidates.Sort((a,b)=>(a.Port!=ShoreAccess.Separate,-a.Area,a.Id)
                    .CompareTo((b.Port!=ShoreAccess.Separate,-b.Area,b.Id)));
                foreach(var region in candidates)
                {
                    if(region.Port==ShoreAccess.Separate) return null;
                    if(region.Port!=ShoreAccess.None) continue;
                    var trial=FindFan(region.Id,beaches,piers[region.Id],false) ??
                        FindFan(region.Id,beaches,piers[region.Id],true);
                    if(trial!=null) return trial;
                }
                return null;
            }

            // A missing or shared frontage can gain one independent outlet.
            // Compare viable dry ties by displaced material. Preserve the
            // surveyed lip, the rock, the woodlots and every wet boundary.
            private RidgeCoast.Fan? FindQuay(int district,List<(ShoreSite Site,RidgeSite Lot)> coves,bool detailed=false)
            {
                var chart=map.Coast;
                int wall=map.Scale.Wall(Hull.Worker),rise=map.TurnGrade(Hull.Worker);
                RidgeCoast.Fan? best=null;
                foreach(var (pier,lot) in coves)
                {
                    var a=pier.Service;
                    if(!chart.Dry(a.X,a.Y,wall,wall)) continue;
                    int step=detailed ? AccessPitch : pier.Pier.DryLength;
                    int rays=detailed ? 4 : 2;
                    for(int depth=step;depth<=(detailed ? RidgeCoast.Slope : RidgeCoast.Apron);depth+=step)
                    for(int side=-2*rays;side<=2*rays;side++)
                    {
                        var goal=pier.At(-pier.Pier.ServiceDistance-depth,depth*side/rays);
                        int i=(goal.X-leftEdge+AccessPitch/2)/AccessPitch;
                        int j=(goal.Y-map.Top+AccessPitch/2)/AccessPitch;
                        if((uint)i>=columns || (uint)j>=rows || graph.Cells[j*columns+i]!=district) continue;
                        var b=(X:X(i),Y:Y(j));
                        if(!DrySegment(a.X,a.Y,b.X,b.Y,wall) || !map.TimberClear(a.X,a.Y,b.X,b.Y,wall,wall) ||
                            lot.IntersectsPath(a.X,a.Y,b.X,b.Y,wall,wall,false)) continue;
                        var trial=chart.ProposeQuay(pier,b,wall,rise,best?.Earthwork??long.MaxValue);
                        if(trial==null) continue;
                        chart.SetFan(trial,true);
                        bool outward=false;
                        for(int extra=AccessPitch;extra<=RidgeCoast.Slope;extra+=AccessPitch)
                        {
                            var e=pier.At(-pier.Pier.ServiceDistance-depth-extra,(depth+extra)*side/rays);
                            if(!Supports(b.X,b.Y,e.X,e.Y)) break;
                            if(extra>=pier.Pier.DockHalf && District(e.X,e.Y)==district) {outward=true;break;}
                        }
                        if(outward && RidgeSiting.DryApron(map,pier) && RidgeSiting.DockStand(map,lot,a) &&
                            Supports(a.X,a.Y,b.X,b.Y) && Supports(b.X,b.Y,a.X,a.Y) && Supports(b.X,b.Y,b.X,b.Y))
                            best=trial;
                        chart.SetFan(trial,false);
                    }
                }
                return best;
            }

            // Prefer a reversible beach within one pier length. On a
            // steep oblique coast, test actual nearby footholds on this
            // shelf. Respect the shoreline, outcrops, standing timber,
            // the pier footprint and a clear sailing lane.
            private RidgeCoast.Fan? FindFan(int district,List<ShoreSite> beaches,
                List<(ShoreSite Site,RidgeSite Lot)> piers,bool oblique)
            {
                var chart=map.Coast;
                int wall=map.Scale.Wall(Hull.Worker),rise=map.TurnGrade(Hull.Worker);
                RidgeCoast.Fan? best=null;
                bool Independent(ShoreSite beach,(ShoreSite Site,RidgeSite Lot) pier)
                {
                    var berth=beach.LandingBerth;
                    return !RidgeFleet.InApproach(pier.Site,berth.X,berth.Y) &&
                        pier.Lot.Distance(berth.X,berth.Y)>map.Marine.HullRadius;
                }
                foreach(var beach in beaches)
                {
                    var a=beach.Landing;
                    var berth=beach.LandingBerth;
                    if(!Supports(a.X,a.Y,a.X,a.Y) ||
                       !chart.TryRamp(berth.X,berth.Y,out var reverse) || reverse.Landing!=a ||
                       reverse.Region!=beach.Region || (reverse.X,reverse.Y)!=(beach.X,beach.Y) ||
                       !piers.Exists(p=>Independent(beach,p))) continue;
                    IEnumerable<(int X,int Y)> Footholds()
                    {
                        if(!oblique)
                        {
                            int run=beach.Pier.DryLength+beach.Pier.WetLength;
                            for(int side=-2;side<=2;side++)
                            for(int depth=AccessPitch;depth<=run;depth+=AccessPitch)
                            {
                                var end=beach.At(-beach.Step-depth,side*depth/2);
                                if(!DrySegment(a.X,a.Y,end.X,end.Y,wall) ||
                                   !map.TimberClear(a.X,a.Y,end.X,end.Y,wall,wall)) break;
                                if(District(end.X,end.Y)==district) yield return end;
                            }
                            yield break;
                        }
                        int extent=RidgeCoast.Slope;
                        int dx=a.X-leftEdge,dy=a.Y-map.Top;
                        for(int i=Math.Max(0,(dx-extent)/AccessPitch);i<columns && i*AccessPitch<=dx+extent;i++)
                        for(int j=Math.Max(0,(dy-extent)/AccessPitch);j<rows && j*AccessPitch<=dy+extent;j++)
                        {
                            if(!Member(district,i,j)) continue;
                            int x=X(i),y=Y(j);
                            long u=x-a.X,v=y-a.Y;
                            if(u*u+v*v>(long)extent*extent ||
                               !DrySegment(a.X,a.Y,x,y,wall) || !map.TimberClear(a.X,a.Y,x,y,wall,wall) ||
                               !piers.Exists(p=>Independent(beach,p) &&
                                   !p.Lot.IntersectsPath(a.X,a.Y,x,y,wall,wall,false))) continue;
                            yield return (x,y);
                        }
                    }
                    foreach(var b in Footholds())
                    {
                        if(Supports(a.X,a.Y,b.X,b.Y) && Supports(b.X,b.Y,a.X,a.Y)) return null;
                        var trial=chart.ProposeFan(beach,b,wall,rise,best?.Earthwork??long.MaxValue);
                        if(trial==null) continue;
                        chart.SetFan(trial,true);
                        // Pending vertices bypass their cached tile maxima.
                        // Rebuild the sheet before accepting above.
                        if(Supports(a.X,a.Y,b.X,b.Y) && Supports(b.X,b.Y,a.X,a.Y) &&
                            District(b.X,b.Y)==district)
                            best=trial;
                        chart.SetFan(trial,false);
                    }
                }
                if(best==null) return null;
                var lip=best.Lip;
                var goal=lip.LandingBerth;
                // One water route for the best dry tie, with the actual
                // pier as an obstacle. Orders recheck against live traffic.
                var foot=lip.Landing;
                var source=piers.Find(p=>Independent(lip,p) && (!oblique ||
                    !p.Lot.IntersectsPath(foot.X,foot.Y,best.Inland.X,best.Inland.Y,wall,wall,false)));
                var start=source.Site.Exit;
                return chart.Route(start.X,start.Y,goal.X,goal.Y,piers:new[]{source.Lot})==null ? null : best;
            }

            private int X(int col)=>leftEdge+col*AccessPitch;
            private int Y(int row)=>map.Top+row*AccessPitch;

            internal bool BothWays(int x,int y,int tx,int ty) =>
                Supports(x,y,tx,ty) && Supports(tx,ty,x,y);

            internal bool Supports(int x,int y,int tx,int ty)
            {
                int radius=map.Scale.Wall(Hull.Worker);
                return DrySegment(x,y,tx,ty,radius) &&
                    map.GroundPassage(x,y,tx,ty,radius,radius,map.TurnGrade(Hull.Worker));
            }

            // Civil works may replace a slope, never a surveyed waterway,
            // outcrop or harvestable stand. Follow the same swept body.
            internal bool DrySegment(int x,int y,int tx,int ty,int radius,
                int timberFrom=int.MaxValue,int core=0)
            {
                int cx=(x+tx)>>1,cy=(y+ty)>>1;
                int hx=((Math.Abs(x-tx)+1)>>1)+radius,hy=((Math.Abs(y-ty)+1)>>1)+radius;
                if(map.CrossesWake(x,y,tx,ty,radius,radius) || !map.Coast.Dry(cx,cy,hx,hy) ||
                   map.TidalBank(cx,cy,hx,hy) && !map.DryTidalSweep(x,y,tx,ty,radius,radius)) return false;
                return ClearApproach(x,y,tx,ty,radius,timberFrom,core);
            }

            // A dry road and a span over water both need the same physical
            // corridor through outcrops and the surviving sides of stands.
            internal bool ClearApproach(int x,int y,int tx,int ty,int radius,int timberFrom,int core)
            {
                int cx=(x+tx)>>1,cy=(y+ty)>>1;
                int hx=((Math.Abs(x-tx)+1)>>1)+radius,hy=((Math.Abs(y-ty)+1)>>1)+radius;
                foreach(int id in new RidgeTileRanges.Candidates(obstacles,cx-hx,cy-hy,cx+hx,cy+hy))
                {
                    var w=obstacles.Boxes[id];
                    // Keep the normal body sweep for fixed terrain. The
                    // final survey alone may enter a grove fringe, inset
                    // equally on each face so its short axis keeps the
                    // original root plate plus the full road shoulder.
                    int reach=id>=timberFrom ? 0 : radius;
                    if(core>0 && id>=timberFrom)
                        reach=Math.Min(0,core-Math.Min(w.R-w.L,w.B-w.T)/2);
                    double enter=0,leave=1;
                    if(Battlefield.Clip(x,tx-x,w.L-reach,w.R+reach,ref enter,ref leave) &&
                       Battlefield.Clip(y,ty-y,w.T-reach,w.B+reach,ref enter,ref leave)) return false;
                }
                return true;
            }
            internal bool Member(int component,int col,int row)
            {
                if(component<=0 || (uint)col>=columns || (uint)row>=rows)return false;
                int cell=row*columns+col;
                return graph.Cells!=null ? graph.Cells[cell]==component :
                    connected.TryGetValue(component,out var known) && known[cell];
            }

            internal int District(int x,int y,RidgeSite? lot=null)
            {
                int d=x-leftEdge;
                if(d<0 || !map.Contains(x,y,Clearance))return 0;
                var cells=graph.Cells;
                int col=d/AccessPitch,row=(y-map.Top)/AccessPitch;
                for(int j=row;j<=row+1 && j<rows;j++)
                for(int i=col;i<=col+1 && i<columns;i++)
                {
                    int id=cells[j*columns+i];
                    if(id<=0 || !BothWays(x,y,X(i),Y(j))) continue;
                    if(lot.HasValue)
                    {
                        int radius=map.Scale.Wall(Hull.Worker);
                        if(lot.Value.IntersectsPath(x,y,X(i),Y(j),radius,radius,false)) continue;
                    }
                    return id;
                }
                return 0;
            }

            internal bool Reached(int pad,int x,int y) =>
                selection.TryGetValue(pad,out int component) && InComponent(component,x,y);
            internal bool Extraction(int x,int y) => Access(0,x,y);
            internal bool InComponent(int component,int x,int y)=>component>0 && Access(component,x,y);

            private bool Access(int component,int x,int y)
            {
                if(!map.Contains(x,y,Clearance)) return false;
                int r=x-leftEdge;
                if(r<0) return false;
                int col=r/AccessPitch,row=(y-map.Top)/AccessPitch;
                for(int j=row;j<=row+1 && j<rows;j++)
                for(int i=col;i<=col+1 && i<columns;i++)
                    if((component==0 ? usable[j*columns+i] : Member(component,i,j)) &&
                       BothWays(x,y,X(i),Y(j))) return true;
                return false;
            }

            // A home deposit can face a cul-de-sac connected to the district
            // only through the proposed HQ. Keep the public home and the ore
            // itself solid while following the same worker survey edges both
            // ways. A distant expansion has no promised local receiver.
            internal bool SuppliesHome(int id,int x,int y,int face,int w,int d)
            {
                // Only an opening promises a particular receiving HQ.
                // All other fields already passed the loaded worker sweep
                // and physical service check, independent of any start.
                if(id>=map.FoundingSites || map.InlandResource(id).Type!=0) return true;
                int pad=OpeningPad(id);
                if(!selection.TryGetValue(pad,out int district))return false;
                var lot=map.PadSite(pad);
                const int reach=RidgeHomestead.SearchReach;
                int start=pad*CampusSites;
                return Reaches(start,1) && Reaches(start+2,2);

                bool Reaches(int first,int count)
                {
                    int radius=map.Scale.Wall(Hull.Worker);
                    var receiver=lot.Delivery(SlotCount/2,y<lot.Y);
                    bool Clear(int sx,int sy,int tx,int ty)
                    {
                        if(lot.IntersectsPath(sx,sy,tx,ty,radius,radius,false)) return false;
                        for(int i=first;i<first+count;i++)
                            if(works[i].LocalHalfX>0 && works[i].IntersectsPath(sx,sy,tx,ty,radius,radius,false)) return false;
                        double enter=0,leave=1;
                        if(Battlefield.Clip(sx,tx-sx,x-w-radius,x+w+radius,ref enter,ref leave) &&
                           Battlefield.Clip(sy,ty-sy,y-d-radius,y+d+radius,ref enter,ref leave)) return false;
                        return Supports(sx,sy,tx,ty) && Supports(tx,ty,sx,sy);
                    }
                    if(Clear(x,face,receiver.X,receiver.Y)) return true;
                    var seen=new HashSet<int>();
                    var queue=new Queue<int>();
                    void Add(int sx,int sy,int i,int j)
                    {
                        if(!Member(district,i,j)) return;
                        int index=j*columns+i;
                        if(seen.Contains(index)) return;
                        int tx=X(i),ty=Y(j);
                        if(Math.Abs(tx-lot.X)>reach || Math.Abs(ty-lot.Y)>reach ||
                            !Clear(sx,sy,tx,ty)) return;
                        seen.Add(index);
                        queue.Enqueue(index);
                    }
                    int col=(x-leftEdge)/AccessPitch,row=(face-map.Top)/AccessPitch;
                    for(int j=row;j<=row+1;j++)
                    for(int i=col;i<=col+1;i++) Add(x,face,i,j);
                    while(queue.Count!=0)
                    {
                        int index=queue.Dequeue();
                        col=index%columns;row=index/columns;
                        int sx=X(col),sy=Y(row);
                        if(Clear(sx,sy,receiver.X,receiver.Y)) return true;
                        for(int j=row-1;j<=row+1;j++)
                        for(int i=col-1;i<=col+1;i++) Add(sx,sy,i,j);
                    }
                    return false;
                }
            }

            // Prefer an exposed alloy seam that a folded shop could
            // actually exploit. This is a proposal for an existing share,
            // with the same loading, access and terrain checks as any ore.
            internal IEnumerable<(int X,int Y)> ShopSeams(int type,ArraySegment<(int X,int Y,int Width,int Depth)> deposits)
            {
                for(int index=0;index<map.Capacity;index++)
                    foreach(var point in AtWorkshop(HomelandPad(index),type,deposits)) yield return point;
            }

            private IEnumerable<(int X,int Y)> AtWorkshop(int pad,int type,
                ArraySegment<(int X,int Y,int Width,int Depth)> deposits)
            {
                if(!TrySite(pad,0,out var home)) yield break;
                int width=map.Scale.Get("FS-Anchored").Width;
                int reach=CampusReport.SeamOffset(map,type);
                bool SupportsBody(RidgeSite body)
                {
                    // The survey has not yet published its resource walls.
                    // Test the resolved half-extents already allocated, as
                    // the finished map will for both travel and anchoring.
                    foreach(var d in deposits)
                        if(body.OverlapsBox(d.X-d.Width,d.Y-d.Depth,d.X+d.Width,d.Y+d.Depth)) return false;
                    return map.Contains(body.X,body.Y,Math.Max(body.HalfX,body.HalfY)) &&
                        !obstacles.Intersects((body.X-body.HalfX,body.Y-body.HalfY,
                            body.X+body.HalfX,body.Y+body.HalfY)) &&
                        map.DryBearing(body) && !map.BridgeOverlap(body) &&
                        map.TimberClear(body) && body.Foundation(map).Supported;
                }
                for(int r=width/ReliefPitch*ReliefPitch;r>0;r-=ReliefPitch)
                for(int i=-1;i<=1;i++)
                for(int j=-1;j<=1;j++)
                {
                    if(i==0 && j==0) continue;
                    int x=home.X+i*r,y=home.Y+j*r;
                    var plate=CampusReport.Proposed(0,Side.FarShore,x,y,true,scale:map.Scale);
                    var rig=CampusReport.Proposed(0,Side.FarShore,x,y,false,scale:map.Scale);
                    var size=map.Scale.DryOre(type);
                    var swept=Duel.ShopSweep(rig,home.X,home.Y);
                    if(!SupportsBody(plate) || !SupportsBody(swept)) continue;
                    var ore=CampusReport.OreAt(map,x,y);
                    var face=CampusReport.DoorAt(map,Side.FarShore,x,y,true);
                    if(!Reached(pad,ore.X,ore.Y) || !Supports(ore.X,ore.Y,face.X,face.Y)) continue;
                    for(int a=-1;a<=1;a++)
                    for(int b=-1;b<=1;b++)
                    {
                        // Keep the shop's own north-facing haul road open.
                        if(a==0 && b<=0) continue;
                        int px=x+a*reach,py=y+b*reach;
                        long dx=px-home.X,dy=py-home.Y;
                        if(dx*dx+dy*dy<=(long)width*width ||
                            (long)a*a*reach*reach+(long)b*b*reach*reach>(long)width*width ||
                            swept.OverlapsBox(px-size.HalfX,py-size.HalfY,px+size.HalfX,py+size.HalfY)) continue;
                        yield return (px,py);
                    }
                }
            }

            // A berth needs a real launch, a dry stand and a reversible
            // connection to a working district with the pier itself solid.
            // The survey is public. None of its alternatives knows a seat's
            // actual start, visibility or newly drawn mineral positions.
            internal IEnumerable<Quay> Outlets(RidgeMap empty,int district)
            {
                var turns=new List<ShoreSite>();
                int wall=map.Scale.Wall(Hull.Worker);
                IEnumerable<Quay> Faces(ShoreSite lip)
                {
                    var lot=RidgeSiting.Site(empty,0,0,Hull.Dock,lip.X,lip.Y,lip.Heading);
                    if(!empty.Fits(lot)) yield break;
                    foreach(var face in RidgeSiting.WorkFaces(empty,lot))
                    {
                        int col=(face.X-leftEdge)/AccessPitch,row=(face.Y-map.Top)/AccessPitch;
                        for(int j=row;j<=row+1;j++)
                        for(int i=col;i<=col+1;i++)
                        {
                            if(!Member(district,i,j)) continue;
                            var to=(X:X(i),Y:Y(j));
                            if(lot.IntersectsPath(face.X,face.Y,to.X,to.Y,wall,wall,false) ||
                               !RidgeConvoy.Clear(empty,Hull.Worker,face.X,face.Y,to.X,to.Y) ||
                               !RidgeConvoy.Clear(empty,Hull.Worker,to.X,to.Y,face.X,face.Y)) continue;
                            yield return new Quay(lot,face,to);
                        }
                    }
                }
                for(int section=0;section<Banks;section++)
                foreach(var lip in empty.Coast.Beaches(section,OriginX,empty.ShelfTop,true))
                {
                    foreach(var q in Faces(lip))yield return q;
                    turns.Add(lip);
                }
                // A poor head-on turn can still permit an oblique landing.
                // Use the same legal bearings as a crew at this lip.
                foreach(var lip in turns)
                foreach(var option in RidgeSiting.ObliqueDocks(empty,lip))
                foreach(var q in Faces(option)) yield return q;
            }

            internal IEnumerable<(int X,int Y)> Sites(int component)
            {
                for(int i=0;i<columns;i++)
                for(int j=0;j<rows;j++)
                    if(Member(component,i,j)) yield return (X(i),Y(j));
            }
            internal IEnumerable<(int X,int Y)> FromHome(int pad)=>
                selection.TryGetValue(pad,out int id) ? Sites(id) : throw new ArgumentOutOfRangeException(nameof(pad));
            internal IEnumerable<int> Components()=>connected.Keys;
            internal IEnumerable<(int X,int Y)> ExtractionSites()
            {
                for(int i=0;i<columns;i++)
                for(int j=0;j<rows;j++)
                    if(usable[j*columns+i]) yield return (X(i),Y(j));
            }
        }

        private SurveyAccess access=null!;
        internal bool MainlandAccess(int pad,int x,int y)=>Survey.access.Reached(pad,x,y);
        internal bool ExtractionAccess(int x,int y)=>Survey.access.Extraction(x,y);

        // Use public candidate regions only. The same physical component
        // may contain several homelands, whether occupied or not. Keep
        // a margin between them for development outside the opening.
        public bool InHomeland(int pad,int x,int y)
        {
            if(!AcceptsHome(pad) || !Contains(x,y,Clearance)) return false;
            var start=Pad(pad);
            long dx=x-start.X,dy=y-start.Y,distance=dx*dx+dy*dy;
            foreach(int id in Homelands)
            {
                if(id==pad) continue;
                var other=Pad(id);
                long u=other.X-start.X,v=other.Y-start.Y;
                if(distance*16>u*u+v*v)return false;
            }
            return MainlandAccess(pad,x,y);
        }
        internal IEnumerable<(int X,int Y)> MainlandSites(int pad)=>Survey.access.FromHome(pad);

        private sealed class ResourceFields
        {
            internal readonly (int X,int Y)[] Inland;
            internal readonly (int X,int Y)[] Seams=new (int,int)[MaxShoreSeams];
            internal readonly (int X,int Y)[] Shoals=new (int,int)[MaxWaterShoals];

            internal ResourceFields(RidgeMap m)
            {
                if(m.SiteTotal>m.ResourceSlots || m.ResourceSlots>MaxSites || m.ResourceSlots>SeamMask.Capacity)
                    throw new InvalidOperationException("Survey exceeds the supported resource slots.");
                var coast=m.Coast;
                int width=m.LandMargin/CatchmentBelts;
                // Sample overlapping belts across the whole landscape. Budget
                // labels name stock, never a permitted side of the river.
                int Belt(int zone,int count,int key,int min,int max)
                {
                    int w=(max-min)/count;
                    int start=Math.Max(min,min+zone*w-w/5);
                    int end=Math.Min(max,min+(zone+1)*w+w/5);
                    return m.WildRange(key,start,end);
                }
                static int Nearest((int X,int Y)[] points,int count,int x,int y,int cap)
                {
                    int d=cap;
                    for(int j=0;j<count;j++)
                    {
                        var p=points[j];
                        d=Math.Min(d,Math.Max(Math.Abs(p.X-x),Math.Abs(p.Y-y)));
                    }
                    return d;
                }
                // Only the founding delivery has a specific receiving lot.
                // All expansion fields compete on the finished landscape.
                Inland=new (int,int)[m.InlandSites];
                var sites=new (int X,int Y,int Width,int Depth)[m.DrySites];
                var aprons=new (int X,int Y,int Half)[m.DrySites];
                // Access is a public property of the terrain. The first
                // viable link can open a new route into a catchment.
                var served=new bool[PadCount];
                (int X,int Y,int Half) Apron(int bank,int type,int x,int y)
                {
                    var end=m.SurveyPickup((bank,type,x,y),0);
                    return (x,end.Y,Math.Abs(end.X-x));
                }
                for(int slot=0;slot<sites.Length;slot++)
                {
                    int seam=slot-Inland.Length;
                    (int bank,int type)=seam<0 ? m.InlandResource(slot) :
                        (seam%Banks,seam%RidgeCoast.SeamCount>=Banks ? 4 : 3);
                    int district=seam<0 ? m.WildIndex(24000000+slot*2048,CatchmentBelts) :
                        seam/RidgeCoast.SeamCount;
                    bool rare=IsRare(type);
                    var size=m.Scale.DryOre(type);
                    int w=size.HalfX,d=size.HalfY,apron=Math.Max(w,d)+Clearance;
                    if(type==0)
                    {
                        // The complete loading yard was checked with its HQ.
                        var anchor=m.PreferredSite(slot);
                        Inland[slot]=anchor;
                        sites[slot]=(anchor.X,anchor.Y,w,d);
                        aprons[slot]=Apron(bank,type,anchor.X,anchor.Y);
                        continue;
                    }
                    int best=int.MinValue;
                    bool opens=false;
                    (int X,int Y) location=default;
                    // A narrow basin may miss every random point. Walk
                    // actual serviceable terrain before proving absence.
                    using var cells=m.access.ExtractionSites().GetEnumerator();
                    using var shop=!rare && seam<0 && slot>=Math.Max(m.FoundingSites,Inland.Length-PairSize) ?
                        m.access.ShopSeams(type,new ArraySegment<(int,int,int,int)>(sites,0,slot)).GetEnumerator() : null;
                    for(int next=0;;)
                    {
                        bool nearby=shop!=null && shop.MoveNext();
                        int sample=nearby ? 0 : next++;
                        if(sample>=128 && best!=int.MinValue) break;
                        int key=(seam<0 ? 24000000+slot*2048 : 1600000+seam*2048)+sample*4;
                        int x,y;
                        if(nearby) (x,y)=shop!.Current;
                        else if(sample>=256)
                        {
                            if(!cells.MoveNext()) break;
                            var face=cells.Current;
                            x=face.X;y=face.Y-d-m.Scale.Service(Hull.Worker);
                        }
                        else
                        {
                            int low=OriginX-m.LandMargin+apron,high=OriginX+m.LandMargin-apron;
                            x=sample<128 ? Belt(district,CatchmentBelts,key,low,high) : m.WildRange(key,low,high);
                            y=m.WildRange(key+1,m.ShelfTop-RidgeCoast.Apron,m.Bottom-apron);
                        }
                        if(!m.OreFooting(x,y,w,d,-1,out int h,out int variation)) continue;
                        int room=width*3/2;
                        for(int n=0;n<slot;n++)
                        {
                            var p=sites[n];
                            int dx=Math.Abs(p.X-x),dy=Math.Abs(p.Y-y);
                            if(dx<=p.Width+w+Clearance && dy<=p.Depth+d+Clearance) { room=0; break; }
                            room=Math.Min(room,Math.Max(dx,dy));
                        }
                        if(room==0) continue;
                        // Exposed high benches host rare stone. Look for
                        // washed alloy on low terraces and old stream edges.
                        bool wetEdge=!rare && m.MineralWaterEdge(x,y,2*RidgeCoast.DockHalf);
                        int score=room/4-variation*24+m.WildRange(key+2,0,RidgeCoast.DockHalf)
                            +(rare ? h/2 : (wetEdge ? RidgeCoast.DockHalf : 0)-h/2);
                        // A new deposit cannot occupy an earlier loading
                        // lane. Check the converse as well. The worker body
                        // needs the entire frontage, independent of slot.
                        var row=Apron(bank,type,x,y);
                        if(m.CrossesWake(x,row.Y,x,row.Y,row.Half+Clearance,Clearance) ||
                            m.BridgeOverlap(x,row.Y,row.Half,0) ||
                            m.OccupiedSite(x,row.Y,row.Half+Clearance,Clearance)) continue;
                        bool occupied=false;
                        for(int n=0;n<slot;n++)
                        {
                            var prior=sites[n];
                            var parked=aprons[n];
                            int dx=Math.Abs(x-prior.X);
                            if((dx<=w+parked.Half+Clearance && Math.Abs(y-parked.Y)<=d+Clearance) ||
                               (dx<=prior.Width+row.Half+Clearance && Math.Abs(row.Y-prior.Y)<=prior.Depth+Clearance))
                            {
                                occupied=true;break;
                            }
                        }
                        if(occupied) continue;
                        var mark=(bank,type,x,y);
                        var a=m.SurveyPickup(mark,0);
                        var b=m.SurveyPickup(mark,SlotCount-1);
                        if(!m.access.BothWays(a.X,a.Y,b.X,b.Y) || !m.ExtractionAccess(x,a.Y)) continue;
                        // Reward a distant working approach on occupied-capable
                        // ground. A nearby rival's pad cannot count as remote.
                        // A disconnected deposit remains eligible as an
                        // engineering or sea opportunity on its own geology.
                        bool firstLink=false;
                        if(seam>=0)
                        {
                            int nearest=int.MaxValue;
                            foreach(int pad in m.Homelands)
                            {
                                if(!m.MainlandAccess(pad,x,a.Y))continue;
                                var p=m.Pad(pad);
                                nearest=Math.Min(nearest,(int)Length(x,a.Y,p.X,p.Y));
                                firstLink|=!served[pad];
                            }
                            // The local gap between neighbouring mineral bodies
                            // already contributes to the geological score. It
                            // cannot bound the reach of an entire catchment.
                            if(nearest<int.MaxValue)score+=nearest/4;
                        }
                        // Prefer opening another useful approach within
                        // this geological sample. Do not reject a district
                        // or disallow independent maritime opportunities.
                        if(firstLink!=opens ? !firstLink : score<=best)continue;
                        opens=firstLink;
                        location=(x,y);
                        best=score;
                        if(nearby) break;
                    }
                    if(best==int.MinValue) throw new UnsupportedOpening($"No exposed ground for deposit {slot}.");
                    if(seam<0) Inland[slot]=location;
                    else Seams[seam]=location;
                    sites[slot]=(location.X,location.Y,w,d);
                    aprons[slot]=Apron(bank,type,location.X,location.Y);
                    if(seam>=0)
                        foreach(int pad in m.Homelands)
                            if(m.MainlandAccess(pad,location.X,aprons[slot].Y)) served[pad]=true;
                }

                // Deep-draft skimmers work the sea and return bays, never
                // ponds and inland streams. Prefer navigable bars beside
                // headlands and islands over an evenly spaced offshore row.
                int clearance=coast.Marine.StandOff;
                // Give long return channels their own searches. Interleave
                // them with the seaward shelf so lower density settings still
                // cover both. Old ship anchors do not dictate new locations.
                int pairs=Shoals.Length/Banks;
                int flankPairs=pairs/2, shelfPairs=pairs-flankPairs;
                for(int i=0;i<Shoals.Length;i++)
                {
                    int pair=i/Banks;
                    int zone=pair/2;
                    int segment=(coast.Bottom-coast.ShelfTop)/flankPairs;
                    int sweep=m.LandMargin-clearance;
                    int best=int.MinValue;
                    for(int sample=0;sample<256;sample++)
                    {
                        if(sample>=128 && best!=int.MinValue) break;
                        int key=1800000+2048*i+sample*4;
                        bool flank=(pair&1)!=0 && sample<224;
                        int x=flank ? OriginX+BankSign(m.WildIndex(key+3,Banks))*
                            (m.LandMargin+m.WildRange(key,clearance,RidgeCoast.FlankReach-clearance)) :
                            OriginX+(sample<128 ? Belt(zone,shelfPairs,key,-sweep,sweep) :
                                m.WildRange(key,-sweep,sweep));
                        int from=sample<128 ? Math.Max(coast.ShelfTop,coast.ShelfTop+zone*segment-segment/4) : coast.ShelfTop;
                        int to=sample<128 ? Math.Min(coast.Bottom-clearance,coast.ShelfTop+(zone+1)*segment+segment/4) : coast.Bottom-clearance;
                        int y=flank ? m.WildRange(key+1,from,to)
                            : m.WildRange(key+1,m.HabitatTop+clearance,coast.BaseY);
                        if(!coast.Navigable(x,y)) continue;
                        int depth=coast.Depth(x,y);
                        if(depth<RidgeCoast.Draft) continue;
                        int room=Nearest(Shoals,i,x,y,width);
                        if(room<2*clearance) continue;
                        int edge=3*clearance;
                        bool shelf=!coast.OpenWater(Math.Max(x-edge,coast.Left),Math.Max(y-edge,coast.Top),
                            Math.Min(x+edge,coast.Right),Math.Min(y+edge,coast.Bottom));
                        int rise=RidgeCoast.Sounding(RidgeCoast.SoundingRange)-depth;
                        int score=room/5+(shelf ? edge : 0)+rise*12+m.WildRange(key+2,0,clearance);
                        if(score<=best) continue;
                        Shoals[i]=(x,y);
                        best=score;
                    }
                    if(best==int.MinValue) throw new UnsupportedOpening($"No navigable shoal {i}.");
                }
            }
        }

        public int GroveCount { get; }

        private (int Seat,int Type) InlandResource(int id)
        {
            int basis=ReserveBase(id);
            if(basis<6) return (basis/3,basis%3);
            if(basis<10) return ((basis-6)/2,3+basis%2);
            return (basis%Banks,0);
        }

        // Private minerals are axis-aligned boxes. A pier can be rotated.
        // Protect only a viable combination, never an empty coastal strip.
        private readonly struct Quay
        {
            private readonly RidgeSite lot;
            private readonly (int X,int Y) stand,turn;
            internal Quay(RidgeSite pier,(int,int) from,(int,int) to)=>(lot,stand,turn)=(pier,from,to);

            internal bool Clear(RidgeMap map,ReadOnlySpan<(int Id,int X,int Y)> fields)
            {
                int radius=lot.Scale.Wall(Hull.Worker);
                foreach(var p in fields)
                {
                    if(map.WetNode(p.Id)) continue;
                    var size=map.Scale.DryOre(map.DepositClass(p.Id).Type);
                    int w=size.HalfX,d=size.HalfY;
                    if(lot.OverlapsBox(p.X-w,p.Y-d,p.X+w,p.Y+d)) return false;
                    double start=0,end=1;
                    if(Battlefield.Clip(stand.X,turn.X-stand.X,p.X-w-radius,p.X+w+radius,ref start,ref end) &&
                       Battlefield.Clip(stand.Y,turn.Y-stand.Y,p.Y-d-radius,p.Y+d+radius,ref start,ref end)) return false;
                }
                return true;
            }
        }

        // Reuse accepted public alternatives across backtracking. No
        // hidden placement or candidate list is cached on a seat map.
        private sealed class Outlets : IDisposable
        {
            private readonly RidgeMap empty;
            private readonly List<IEnumerator<Quay>> trials=new();
            private readonly List<List<Quay>> available=new();
            internal Outlets(RidgeMap survey)
            {
                empty=survey.WithDisclosedDeposits(default).ForDeployment();
                foreach(int component in survey.access.Components())
                {
                    trials.Add(survey.access.Outlets(empty,component).GetEnumerator());
                    available.Add(new List<Quay>());
                }
            }

            internal bool Served(ReadOnlySpan<(int Id,int X,int Y)> fields)
            {
                for(int i=0;i<trials.Count;i++)
                {
                    var cached=available[i];
                    int j=0;
                    for(;j<cached.Count;j++) if(cached[j].Clear(empty,fields)) break;
                    if(j<cached.Count) continue;
                    var options=trials[i];
                    while(options.MoveNext())
                    {
                        var option=options.Current;
                        cached.Add(option);
                        if(option.Clear(empty,fields)) break;
                        j++;
                    }
                    // A district without a natural berth makes no claim.
                    if(cached.Count>0 && j==cached.Count) return false;
                }
                return true;
            }

            public void Dispose() { foreach(var trial in trials) trial.Dispose(); }
        }

        // Draw once on the authority, independently of terrain and seat
        // selection. Recovery owns the realized millimetres and yield codes,
        // never the random stream. A seat cannot become an authority.
        internal RidgeMap WithPrivateDeposits()
        {
            if(HasPrivateDeposits) return this;
            if(!DepositProposal) throw new InvalidOperationException("Seat geometry cannot found a match.");
            if(this!=Survey) return ReplaceDeposits(Survey.WithPrivateDeposits().resources);

            var rows=new (int Id,int X,int Y)[SiteTotal];
            var yields=new ushort[SiteTotal];
            using var random=System.Security.Cryptography.RandomNumberGenerator.Create();
            var pool=new byte[1024];
            int cursor=pool.Length;
            int Draw(int length)
            {
                if(length<=0) throw new ArgumentOutOfRangeException(nameof(length));
                uint n=(uint)length;
                uint floor=unchecked(0u-n)%n;
                while(true)
                {
                    if(cursor==pool.Length) { random.GetBytes(pool); cursor=0; }
                    uint value=BitConverter.ToUInt32(pool,cursor);
                    cursor+=sizeof(uint);
                    if(value>=floor) return (int)(value%n);
                }
            }
            // Search effort is bounded per district. Keep independent
            // fallbacks near the usable shelf as well as the wider basin.
            // These are preparation limits, never match economy settings.
            const int perRing=32, choices=8;
            var domains=new List<(int Id,int X,int Y)>[SiteTotal];
            for(int i=0;i<SiteTotal;i++)
            {
                var p=resources.Sites[i];
                var area=ProspectArea(i);
                var points=domains[i]=new List<(int,int,int)>(choices);
                for(int ring=0;ring<10 && points.Count<choices;ring++)
                {
                    var centre=ring==0 ? area : (p.X,p.Y);
                    int radius=Math.Max(1,DuelView.ProspectHalfWidth>>ring);
                    int goal=Math.Min(points.Count+2,choices);
                    for(int trial=0;trial<perRing && points.Count<goal;trial++)
                    {
                        int x=centre.X+Draw(2*radius+1)-radius;
                        int y=centre.Y+Draw(2*radius+1)-radius;
                        if((x,y)==(p.X,p.Y) || points.Contains((i,x,y)) || !DepositFits(i,x,y,default)) continue;
                        points.Add((i,x,y));
                    }
                }
                if(points.Count==0)
                    throw new UnsupportedOpening("Mineral search exhausted before finding a usable frontage.");
                // Zero encodes an authored amount without variation.
                yields[i]=checked((ushort)(1+Draw(ushort.MaxValue)));
            }

            using var service=new Outlets(this);
            if(!FitDeposits(domains,rows,checked(SiteTotal*choices*choices),out bool exhausted,service))
                throw new UnsupportedOpening(exhausted ? "Joint mineral search exhausted." :
                    "No joint solution in the sampled mineral sites.");
            return ReplaceDeposits(new SurveyResources(this,rows,yields));
        }

        // A greedy placement can occupy the only remaining frontage of a
        // later resource. Resolve the smallest viable domain first. Reserving
        // a point is local to this search, not an exclusive claim in play.
        private bool FitDeposits(List<(int Id,int X,int Y)>[] domains,(int Id,int X,int Y)[] rows,
            int budget,out bool exhausted,Outlets? service=null)
        {
            var chosen=new (int Id,int X,int Y)[domains.Length];
            var assigned=new bool[domains.Length];
            int remaining=budget;
            bool Place(int depth)
            {
                if(depth==domains.Length) return true;
                int which=-1,best=int.MaxValue;
                for(int id=0;id<domains.Length;id++)
                {
                    if(assigned[id]) continue;
                    int count=0;
                    foreach(var p in domains[id])
                    {
                        if(ClearOfDeposits(p.Id,p.X,p.Y,chosen.AsSpan(0,depth)) && ++count>=best) break;
                    }
                    if(count==0) return false;
                    if(count<best) { best=count; which=id; }
                }
                assigned[which]=true;
                foreach(var p in domains[which])
                {
                    if(!ClearOfDeposits(p.Id,p.X,p.Y,chosen.AsSpan(0,depth))) continue;
                    if(--remaining<0) break;
                    chosen[depth]=p;
                    if(!WetNode(p.Id) && service!=null && !service.Served(chosen.AsSpan(0,depth+1))) continue;
                    if(Place(depth+1)) return true;
                    if(remaining<0) break;
                }
                assigned[which]=false;
                return false;
            }
            bool solved=Place(0);
            exhausted=remaining<0;
            if(solved) foreach(var p in chosen) rows[p.Id]=p;
            return solved;
        }

        // Every dry proposal needs the same usable ground as a private
        // draw, including canopy clearance around the whole ore body.
        // The public survey has no realized deposit table at this point.
        private bool OreFooting(int x,int y,int w,int d,int pad,out int h,out int variation)
        {
            h=variation=0;
            if(CrossesWake(x,y,x,y,w+Clearance,d+Clearance)) return false;
            if(!Coast.Dry(x,y,w+Clearance,d+Clearance) || RiverWet(x,y) ||
                TidalBank(x,y,w+Clearance,d+Clearance) || CliffBank(x,y,w,d) ||
                OccupiedSite(x,y,w+Clearance,d+Clearance,pad) ||
                WoodedEdge(w+d+Clearance,x,y,static _=>true)>=0) return false;
            h=Grade(x,y);
            variation=Math.Max(Math.Max(Math.Abs(h-Grade(x-w,y-d)),Math.Abs(h-Grade(x+w,y+d))),
                Math.Max(Math.Abs(h-Grade(x-w,y+d)),Math.Abs(h-Grade(x+w,y-d))));
            if(h<=RidgeCoast.Water || variation>NodeHalfZ) return false;
            return true;
        }

        // Valid for a whole authority and for the disclosed subset. Unknown
        // neighbours cannot influence acceptance of the latter. Grade, water,
        // public occupied land and the complete worker frontage are common.
        private bool DepositFits(int id,int x,int y,ReadOnlySpan<(int Id,int X,int Y)> prior)
        {
            if(!Contains(x,y) || ProspectArea(x,y)!=ProspectArea(id)) return false;
            if(!ClearOfDeposits(id,x,y,prior)) return false;
            if(WetNode(id)) return Coast.Navigable(x,y) && Coast.Depth(x,y)>=RidgeCoast.Draft;
            var kind=DepositClass(id);
            var size=Scale.DryOre(kind.Type);
            int w=size.HalfX,d=size.HalfY,pad=-1;
            if(kind.Type==0)
            {
                pad=OpeningPad(id);
                var home=Pad(pad);
                if(Math.Abs(x-home.X)>RidgeHomestead.Radius || Math.Abs(y-home.Y)>RidgeHomestead.Radius)
                    return false;
            }
            if(!OreFooting(x,y,w,d,pad,out _,out _)) return false;
            var a=SurveyPickup((kind.Seat,kind.Type,x,y),0,id);
            var b=SurveyPickup((kind.Seat,kind.Type,x,y),SlotCount-1,id);
            int reach=Math.Abs(a.X-x);
            if(BridgeOverlap(x,a.Y,reach,0) || OccupiedSite(x,a.Y,reach+Clearance,Clearance,pad) ||
                !access.BothWays(a.X,a.Y,b.X,b.Y) || !ExtractionAccess(x,a.Y)) return false;
            return access.SuppliesHome(id,x,y,a.Y,w,d);
        }

        private bool ClearOfDeposits(int id,int x,int y,ReadOnlySpan<(int Id,int X,int Y)> prior)
        {
            if(prior.IsEmpty) return true;
            if(WetNode(id))
            {
                int gap=2*Coast.Marine.StandOff;
                foreach(var q in prior)
                    if(WetNode(q.Id) && Math.Max(Math.Abs(q.X-x),Math.Abs(q.Y-y))<gap) return false;
                return true;
            }
            var kind=DepositClass(id);
            var size=Scale.DryOre(kind.Type);
            int w=size.HalfX,d=size.HalfY;
            var a=SurveyPickup((kind.Seat,kind.Type,x,y),0,id);
            int reach=Math.Abs(a.X-x);
            foreach(var q in prior)
            {
                if(WetNode(q.Id)) continue;
                var old=DepositClass(q.Id);
                var body=Scale.DryOre(old.Type);
                int dx=Math.Abs(x-q.X);
                if(dx<=body.HalfX+w+Clearance && Math.Abs(y-q.Y)<=body.HalfY+d+Clearance) return false;
                var load=SurveyPickup((old.Seat,old.Type,q.X,q.Y),0,q.Id);
                if(dx<=w+Math.Abs(load.X-q.X)+Clearance && Math.Abs(y-load.Y)<=d+Clearance ||
                    dx<=body.HalfX+reach+Clearance && Math.Abs(a.Y-q.Y)<=body.HalfY+Clearance) return false;
            }
            return true;
        }

        private (int X,int Y) ResourcePoint(int id)
        {
            var p=Site(id);
            return (p.X,p.Y);
        }

        private (int Seat,int Type,int X,int Y) SurveyResource(int id)
        {
            var field=fieldSurvey!;
            if(id<InlandSites)
            {
                var p=field.Inland[id];
                var kind=InlandResource(id);
                return (kind.Seat,kind.Type,p.X,p.Y);
            }
            if(WetNode(id))
            {
                int shoal=id-DrySites;
                var p=field.Shoals[shoal];
                return (shoal%Banks,3,p.X,p.Y);
            }
            // Survey seam positions alternate banks. Preserve the public
            // tray ordering by bank, then material within each catchment.
            int index=id-InlandSites,local=index%RidgeCoast.SeamCount;
            int bank=local/2,material=local%2;
            var seam=field.Seams[index-local+material*Banks+bank];
            return (bank,3+material,seam.X,seam.Y);
        }

        public (int X,int Y,int Width,int Depth) Grove(int seat,int id)
        {
            if((uint)seat>=Banks)throw new ArgumentOutOfRangeException(nameof(seat));
            if((uint)id>=GroveCount)throw new ArgumentOutOfRangeException(nameof(id));
            return woodland[RidgeFeature.Grove(seat,id)];
        }
        // Only the linked inland pairs divide a yard grant. In particular,
        // the same ID on a larger survey can be an independent opening.
        public int ReserveBase(int id)
        {
            if((uint)id>=SiteTotal) throw new ArgumentOutOfRangeException(nameof(id));
            return id<FoundingSites || id>=InlandSites ? id : Mine(0)+(id-FoundingSites)%PairSize;
        }
        public int Shares(int id)
        {
            int basis=ReserveBase(id);
            return basis>=Mine(0) && basis<Mine(0)+PairSize ? Pairs+1 : 1;
        }
        private static int OpeningPad(int id)=>HomelandPad(id<10 ? id/3 : 2+id-10);
        public int OpeningStock(RidgeConfig config,int node)
        {
            if((uint)node>=FoundingSites || InlandResource(node).Type!=0)
                throw new ArgumentOutOfRangeException(nameof(node));
            return config.Deposit(HomeNode(HomelandPad(InlandResource(node).Seat)));
        }
        public int Deposit(RidgeConfig config,int id,int seats)
        {
            if((uint)id>=SiteTotal) throw new ArgumentOutOfRangeException(nameof(id));
            if(seats<RidgeCapacity.PairedSeats || seats>RidgeCapacity.Participants)
                throw new ArgumentOutOfRangeException(nameof(seats));
            var site=DepositClass(id);
            // An independent opening receives the whole configured grant.
            // An explicitly shared seam still has a single finite stock.
            if(site.Type==0) return OpeningStock(config,id);
            bool rare=IsRare(site.Type);
            if(WetNode(id)) return config.ExpansionShare(false,config.ShoalAlloy,seats,SiteTotal-DrySites);
            if(CoastNode(id)) return config.ExpansionShare(rare,rare ? config.CoastRare : config.CoastAlloy,
                seats,CatchmentBelts*Banks);
            int basis=ReserveBase(id),parts=Shares(id);
            int total=config.ExpansionShare(rare,config.Deposit(basis),seats,1);
            // Linked yards divide their full grant, including the expansion
            // reserve. Keep the division remainder at the original receiver.
            int share=total/parts;
            return id==basis ? total-share*(parts-1) : share;
        }
    }
}
