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
        // Additional opening seams follow the three paired basins on each
        // bank. Linked yards start after all surveyed openings, even unused ones.
        public int FoundingSites=>SiteCount+(SurveyBasins-StartsPerBank)*Banks;
        private int InlandSites=>FoundingSites+Pairs*PairSize;
        // Each catchment contributes one alloy and one rare seam per
        // bank. Each pair of catchments contributes three shoal pairs.
        // All readers use the same public site IDs and observation mask.
        public const int MaxShoreSeams=CatchmentBelts*RidgeCoast.SeamCount;
        public const int MaxWaterShoals=CatchmentBelts/2*RidgeCoast.ShoalCount;
        internal int ResourceSlots=>PairedMaxSites+(FoundingSites-SiteCount);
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
        private bool OccupiedSite(int x,int y,int w,int d)
        {
            if(access!=null && access.Worksite(x,y,w,d)) return true;
            if(ApproachOccupied(x,y,w,d)) return true;
            for(int i=0;i<ActivePads;i++)
            {
                var p=Pad(i);
                var size=Scale.Site(Structure(i));
                if(p==default) continue;
                if(Math.Abs(x-p.X)<=w+size.HalfX && Math.Abs(y-p.Y)<=d+size.HalfY) return true;
                if(Structure(i)!=Hull.Base || homeOre[i]==default) continue;
                var ore=homeOre[i];
                var body=Scale.DryOre(0);
                int sx=Math.Min(p.X-size.HalfX,ore.X-body.HalfX);
                int tx=Math.Max(p.X+size.HalfX,ore.X+body.HalfX);
                if(x>=sx-w && x<=tx+w && y>=Math.Min(p.Y,ore.Y-body.HalfY)-d &&
                    y<=Math.Max(p.Y,ore.Y+body.HalfY)+d)return true;
            }
            for(int bank=0;bank<Banks;bank++)
            for(int i=0;i<WorkyardCount;i++)
            {
                var p=Workyard(bank,i);
                if(Math.Abs(x-p.X)<=w+p.Width && Math.Abs(y-p.Y)<=d+p.Depth) return true;
            }
            return false;
        }

        // A flood on the surveyed relief mesh, before public lots, private
        // deployments or any engineered approaches. Each accepted edge has
        // a full worker sweep. Islands remain land, but may not silently
        // become the starting district or receive its public loading bays.
        internal const int AccessPitch=ReliefPitch;
        partial void CampusGradeProbe(in RidgeSite plate,int slot);

        private sealed class SurveyAccess
        {
            private readonly RidgeMap map;
            private readonly RidgeTileRanges obstacles;
            private readonly int columns,rows;
            private readonly System.Collections.BitArray connected;
            // Temporary component labels belong to terrain preparation.
            // A published survey retains only the selected access bitmap.
            private readonly int inset;
            internal enum ShoreAccess : byte { None, SharedFrontage, Separate }
            internal readonly struct Region
            {
                internal readonly int Id,Area,East,North,Extent;
                internal readonly ShoreAccess Port;
                internal Region(int id,int count,int x,int y,int extent,ShoreAccess port=ShoreAccess.None) =>
                    (Id,Area,East,North,Extent,Port)=(id,count,x,y,extent,port);
                // Area contributes as linear working room. An outlet is
                // an opportunity, not a substitute for space for an army.
                internal int Reach => (int)Math.Sqrt(Area)*AccessPitch;
            }
            private readonly (int[] Cells,System.Collections.Generic.List<Region> Regions)[] banks=
                new (int[],System.Collections.Generic.List<Region>)[Banks];
            private readonly int[] selection=new int[Banks];
            internal void Choose(int bank,int id)
            {
                if(selection[bank]==id)return;
                int count=columns*rows;
                var cells=banks[bank].Cells;
                for(int i=0;i<count;i++)connected[bank*count+i]=cells[i]==id;
                selection[bank]=id;
            }
            internal System.Collections.Generic.List<Region> Regions(int bank)=>banks[bank].Regions;

            internal void Release()
            {
                foreach(var b in banks)
                    if(b.Cells!=null) System.Buffers.ArrayPool<int>.Shared.Return(b.Cells);
                Array.Clear(banks,0,banks.Length);
            }
            private readonly RidgeSite[] works=new RidgeSite[Banks*CampusSites];
            private bool complete;
            internal void UseWorksites(bool include) { complete=include; }
            internal void Finish() { complete=true; }
            internal (int X,int Y) Site(int bank,int slot)
            {
                var body=works[bank*CampusSites+slot];
                return (body.X,body.Y);
            }

            // Deposits come later. Guard only the physical foundations,
            // their doors and the northbound run to each ore seam.
            internal bool Worksite(int x,int y,int w,int d)
            {
                if(!complete) return false;
                int clearance=map.Scale.Wall(Hull.Worker);
                for(int i=0;i<works.Length;i++)
                {
                    var site=works[i];
                    int dx=Math.Abs(x-site.X);
                    if(dx<=w+site.HalfX && Math.Abs(y-site.Y)<=d+site.HalfY) return true;
                    if(dx>w+clearance) continue;
                    int first=i%CampusSites<2 ? CampusReport.OreAt(map,site.X,site.Y).Y :
                        site.Y+site.HalfY+CampusReport.StandOff;
                    if(y>=first-d-clearance && y<=site.Y+site.HalfY+CampusReport.StandOff+d+clearance)
                        return true;
                }
                return false;
            }

            // Only the occupied surveyed anchor or civic footprint
            // displaces stems. A preview, reservation or move cuts none.
            internal bool CanExpand(in RidgeSite body)
            {
                if(!complete || (uint)body.Seat>=Banks) return false;
                int first=body.Seat*CampusSites;
                for(int i=0;i<CampusSites;i++)
                    if(body.SameOccupancy(works[first+i])) return true;
                var seat=works[first];
                return body.SameOccupancy(CampusReport.Proposed(body.Seat,Side.FarShore,seat.X,seat.Y,false,scale:map.Scale)) ||
                    body.SameOccupancy(CampusReport.Service(body.Seat,map)) ||
                    body.SameOccupancy(CampusReport.Landed(body.Seat,map));
            }

            // An attached strip of bank must support the same physical
            // workshops as the mainland. Reject a cul-de-sac where the
            // workers fit but no whole building or ore frontage does.
            internal bool CanSeat(int bank) =>
                Find(bank,false) || Find(bank,true);

            private long DistrictArea=>(long)map.SurveyBasins*4*RidgeHomestead.Radius*RidgeHomestead.Radius;

            // A supported plate can close the only channel between two
            // working districts. Start just outside the proposed footprint
            // and rejoin its neighbours on the same public worker graph.
            // A small dead end may be lost. A second viable district must
            // not be sealed off by the automatically placed civic works.
            private bool DividesDistrict(int bank,RidgeSite plate,RidgeSite? wing)
            {
                int sign=BankSign(bank),radius=map.Scale.Wall(Hull.Worker);
                int cx=sign*(plate.X-OriginX)-inset,cy=plate.Y-map.Top;
                int w=plate.HalfX+radius,d=plate.HalfY+radius;
                int left=Math.Max(0,(cx-w-1)/AccessPitch),right=Math.Min(columns-1,(cx+w)/AccessPitch+1);
                int top=Math.Max(0,(cy-d-1)/AccessPitch),bottom=Math.Min(rows-1,(cy+d)/AccessPitch+1);
                var margin=new HashSet<int>();
                for(int j=top;j<=bottom;j++)
                for(int i=left;i<=right;i++)
                {
                    if(i>left && i<right && j>top && j<bottom || !Member(bank,i,j)) continue;
                    int x=X(sign,i),y=Y(j);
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
                        int x=X(sign,col),y=Y(row);
                        for(int j=row-1;j<=row+1;j++)
                        for(int i=col-1;i<=col+1;i++)
                        {
                            if(!Member(bank,i,j)) continue;
                            int next=j*columns+i;
                            if(reached.Contains(next)) continue;
                            int tx=X(sign,i),ty=Y(j);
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

            private bool Find(int bank,bool anchor)
            {
                int offset=bank*CampusSites;
                bool Room(int slot,string key,bool refine=false)
                {
                    var size=map.Scale.Get(key);
                    int hx=size.HalfX,hy=size.HalfY;
                    bool paired=refine || slot%2!=0;
                    var prior=paired ? works[offset+(slot^1)] : default;
                    var basin=map.Pad(Candidate(bank,0));
                    long nearest=long.MaxValue;
                    // Ring order is by squared distance. Inside a ring
                    // keep the exact original column/row tie order. Once a
                    // ring supplies a legal site, no later ring can win.
                    System.Collections.Generic.IEnumerable<(int X,int Y)> Nearby()
                    {
                        int sign=BankSign(bank);
                        int cx=sign*(basin.X-OriginX)-inset;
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
                                if(d>inner && d<=outer && d<nearest && Member(bank,i,j)) yield return (X(sign,i),Y(j));
                            }
                            if(nearest!=long.MaxValue || outer>=limit) yield break;
                            inner=outer;
                        }
                    }
                    foreach(var p in refine ? Nearby() : Sites(bank))
                    {
                        int x=p.X,y=p.Y-hy-CampusReport.StandOff;
                        long dx=x-basin.X,dy=y-basin.Y;
                        long distance=dx*dx+dy*dy;
                        if(distance>=nearest || Math.Abs(x-OriginX)<=hx || y-hy<map.Top ||
                           Math.Abs(x-OriginX)+hx>map.Margin ||
                           obstacles.Intersects((x-hx,y-hy,x+hx,y+hy))) continue;
                        // Reserve the actual founding footprints, haul
                        // faces and occupied work sites in OccupiedSite.
                        var body=new RidgeSite(-1-bank,bank,Hull.Depot,x,y,hx,hy,scale:map.Scale);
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
                        if(!map.TimberClear(body) && (!anchor && !refine ||
                            slot==1 && !map.TimberClear(CampusReport.Proposed(bank,Side.FarShore,x,y,false,0,map.Scale)))) continue;
                        map.CampusGradeProbe(body,slot);
                        if(!body.Foundation(map).Supported || map.BridgeOverlap(body) ||
                            map.OccupiedSite(x,y,hx,hy) || map.OccupiedSite(x,p.Y,radius,radius)) continue;
                        if(slot<2)
                        {
                            var point=CampusReport.OreAt(map,x,y);
                            var door=CampusReport.DoorAt(map,Side.FarShore,x,y,true);
                            int mid=(point.Y+door.Y)>>1;
                            if(map.OccupiedSite(x,mid,radius,radius+Math.Max(mid-point.Y,door.Y-mid)) ||
                                !Reached(bank,point.X,point.Y) ||
                                !Supports(door.X,door.Y,point.X,point.Y)) continue;
                        }
                        else if(DividesDistrict(bank,body,paired ? prior : null)) continue;
                        works[offset+slot]=body;
                        if(!refine) return true;
                        nearest=distance;
                    }
                    return nearest!=long.MaxValue;
                }
                if(!Room(0,"FS-Anchored") || !Room(1,"FS-Anchored") ||
                   !Room(2,"CU-District") || !Room(3,"CU-Service")) return false;
                // With both site pairs secured, favour the actual founding
                // basin. Preserve the companion's space during each move.
                if(map.Pad(Candidate(bank,0))==default) return true;
                return Room(0,"FS-Anchored",true) && Room(1,"FS-Anchored",true) &&
                    Room(2,"CU-District",true) && Room(3,"CU-Service",true);
            }

            internal SurveyAccess(RidgeMap m,RidgeTileRanges obstacles)
            {
                map=m;
                this.obstacles=obstacles;
                // A meander can carry a whole promontory across the
                // chart origin. Cover its true extent at survey pitch.
                int reach=0;
                foreach(int u in m.course!)reach=Math.Max(reach,Math.Abs(u-OriginX));
                inset=ApproachOffset-(reach+ApproachOffset+AccessPitch-1)/AccessPitch*AccessPitch;
                columns=(m.Margin-inset)/AccessPitch+1;
                rows=(m.Bottom-m.Top)/AccessPitch+1;
                int count=checked(columns*rows);
                connected=new System.Collections.BitArray(checked(count*Banks));
                var pool=System.Buffers.ArrayPool<int>.Shared;
                m.inlandTravel??=new TravelSheet(m,true);
                m.coastalTravel??=new TravelSheet(m,false);
                _=m.Timber;
                _=m.Trimmed;
                // Classify cells by the real wet divide, not the centre
                // column. Water and complete swept bodies decide links.
                void Flood(int bank)
                {
                    int[] queue=pool.Rent(count);
                    try
                    {
                        int[] members=pool.Rent(count);
                        var regions=new System.Collections.Generic.List<Region>();
                        banks[bank]=(members,regions);
                        int sign=BankSign(bank);
                        Array.Clear(members,0,count);
                        for(int r=0;r<rows;r++)
                        {
                            int y=Y(r);
                            int limit=y>=m.MainY-DrainageStart ? ApproachOffset :
                                sign*(m.MainCourse(y)-OriginX);
                            int clipped=Math.Clamp((limit-inset+AccessPitch-1)/AccessPitch,0,columns);
                            members.AsSpan(r*columns,clipped).Fill(-1);
                        }
                        long area=DistrictArea;
                        for(int seed=0;seed<count;seed++)
                        {
                            if(members[seed]!=0) continue;
                            int px=X(sign,seed%columns),py=Y(seed/columns);
                            if(!Supports(px,py,px,py)) { members[seed]=-1;continue; }
                            int head=0,tail=1,component=seed+1;
                            long east=0,north=0;
                            int extent=int.MinValue;
                            queue[0]=seed;
                            members[seed]=component;
                            while(head<tail)
                            {
                                int id=queue[head++],col=id%columns,row=id/columns;
                                int x=X(sign,col),y=Y(row);
                                east+=x;north+=y;
                                extent=Math.Max(extent,sign*(x-OriginX));
                                for(int j=Math.Max(0,row-1);j<=row+1 && j<rows;j++)
                                for(int i=Math.Max(0,col-1);i<=col+1 && i<columns;i++)
                                {
                                    int next=j*columns+i;
                                    if(members[next]!=0 || !Supports(x,y,X(sign,i),Y(j))) continue;
                                    members[next]=component;
                                    queue[tail++]=next;
                                }
                            }
                            if((long)tail*AccessPitch*AccessPitch>=area)
                                regions.Add(new Region(component,tail,(int)(east/tail),(int)(north/tail),extent));
                        }
                    }
                    finally { pool.Return(queue); }
                }
                RidgePreparation.Run(Banks,Flood,Release,PreparationSite.Survey);
                try
                {
                    for(int bank=0;bank<Banks;bank++)
                    {
                        var proposal=SurveyPorts(bank,true);
                        if(proposal==null) continue;
                        // Change only an unserved, dry local tie. Rebuild
                        // the affected navigation, then repeat the berth
                        // and inland sweep tests on the finished surface.
                        // Failure restores both the surface and its labels.
                        var saved=banks[bank];
                        var travel=m.coastalTravel;
                        banks[bank]=default;
                        try
                        {
                            m.Coast.SetFan(proposal,true);
                            m.coastalTravel=new TravelSheet(m,false);
                            Flood(bank);
                            SurveyPorts(bank,false,proposal);
                            var a=proposal.Lip.Landing;
                            var b=proposal.Inland;
                            int id=District(bank,b.X,b.Y);
                            if(banks[bank].Regions.Exists(r=>r.Id==id && r.Port==ShoreAccess.Separate) &&
                               Supports(a.X,a.Y,b.X,b.Y) && Supports(b.X,b.Y,a.X,a.Y))
                            {
                                m.Coast.AcceptFan(proposal);
                                continue;
                            }
                            m.Coast.SetFan(proposal,false);
                            m.coastalTravel=travel;
                            (saved,banks[bank])=(banks[bank],saved);
                        }
                        finally { pool.Return(saved.Cells); }
                    }
                }
                catch { Release(); throw; }
            }

            // Associate dry work faces and ferry landings with the same
            // pre-existing district, before selecting or grading a crossing.
            // A launch by itself is not evidence that a crew can board.
            private RidgeCoast.Fan? SurveyPorts(int bank,bool shape,RidgeCoast.Fan? join=null)
            {
                var regions=banks[bank].Regions;
                var piers=new Dictionary<int,List<(ShoreSite Site,RidgeSite Lot)>>();
                foreach(var r in regions) piers.Add(r.Id,new());
                int radius=map.Scale.Wall(Hull.Worker);
                foreach(var pier in map.Coast.Beaches(bank,OriginX,map.ShelfTop,true))
                {
                    if(!RidgeFleet.CanLaunch(map,pier,bank)) continue;
                    var lot=RidgeSiting.Site(map,0,bank,Hull.Dock,pier.X,pier.Y,pier.Heading,bank);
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
                    if(occupied) continue;
                    foreach(var face in RidgeSiting.DockFaces(pier,lot.LocalHalfX))
                    {
                        int id=District(bank,face.X,face.Y,lot);
                        if(!piers.TryGetValue(id,out var sites)) continue;
                        if(sites.Count==0 || !sites[sites.Count-1].Lot.SameOccupancy(lot))
                            sites.Add((pier,lot));
                    }
                }

                var ramps=new Dictionary<int,List<(ShoreSite Site,(int X,int Y) Turn)>>();
                foreach(var r in regions) ramps.Add(r.Id,new());
                int gap=map.Scale.Gap(Hull.Worker,Hull.Worker);
                var beaches=map.Coast.Beaches(bank,OriginX,map.ShelfTop,false);
                foreach(var beach in beaches)
                {
                    var foot=beach.Landing;
                    if(!Supports(foot.X,foot.Y,foot.X,foot.Y)) continue;
                    int id=District(bank,foot.X,foot.Y);
                    if(join!=null && join.Lip.Landing==foot)
                    {
                        // A complete walk can cross the edge of a small
                        // raster component between two sampling rows.
                        var end=join.Inland;
                        if(Supports(foot.X,foot.Y,end.X,end.Y) && Supports(end.X,end.Y,foot.X,foot.Y))
                            id=District(bank,end.X,end.Y);
                    }
                    var berth=beach.LandingBerth;
                    if(!map.Coast.TryRamp(berth.X,berth.Y,out var back) || back.Region!=bank ||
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
                            !ramps.TryGetValue(District(bank,q.X,q.Y),out options)) return false;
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
                int largest=0;
                for(int i=0;i<regions.Count;i++)
                {
                    var r=regions[i];
                    regions[i]=new Region(r.Id,r.Area,r.East,r.North,r.Extent,Frontage(r.Id));
                    if(r.Area>regions[largest].Area) largest=i;
                }
                if(!shape || regions.Count==0 || regions[largest].Port!=ShoreAccess.None) return null;
                // Before any draw, keep a natural outlet wherever a real
                // settlement fits. A detached quay on a sandbar cannot
                // veto a supported tie on the occupied mainland.
                var candidates=regions.FindAll(r=>piers[r.Id].Count>0);
                candidates.Sort((a,b)=>(a.Port!=ShoreAccess.Separate,-a.Area,a.Id)
                    .CompareTo((b.Port!=ShoreAccess.Separate,-b.Area,b.Id)));
                try
                {
                    foreach(var region in candidates)
                    {
                        Choose(bank,region.Id);
                        if(!CanSeat(bank)) continue;
                        if(region.Port==ShoreAccess.Separate) return null;
                        if(region.Port!=ShoreAccess.None) continue;
                        var trial=FindFan(bank,region.Id,beaches,piers[region.Id],false) ??
                            FindFan(bank,region.Id,beaches,piers[region.Id],true);
                        if(trial!=null) return trial;
                    }
                    return null;
                }
                finally
                {
                    // The next flood can replace the cell labels. Do not
                    // reuse this provisional selection or its work sites.
                    selection[bank]=0;
                    connected.SetAll(false);
                    Array.Clear(works,bank*CampusSites,CampusSites);
                }
            }

            // Prefer a reversible beach within one pier length. On a
            // steep oblique coast, test actual nearby footholds on this
            // shelf. Respect the shoreline, outcrops, standing timber,
            // the pier footprint and a clear sailing lane.
            private RidgeCoast.Fan? FindFan(int bank,int district,List<ShoreSite> beaches,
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
                       reverse.Region!=bank || (reverse.X,reverse.Y)!=(beach.X,beach.Y) ||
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
                                if(District(bank,end.X,end.Y)==district) yield return end;
                            }
                            yield break;
                        }
                        int sign=BankSign(bank),extent=RidgeCoast.Slope;
                        int dx=(a.X-OriginX)*sign-inset,dy=a.Y-map.Top;
                        for(int i=Math.Max(0,(dx-extent)/AccessPitch);i<columns && i*AccessPitch<=dx+extent;i++)
                        for(int j=Math.Max(0,(dy-extent)/AccessPitch);j<rows && j*AccessPitch<=dy+extent;j++)
                        {
                            if(!Member(bank,i,j)) continue;
                            int x=X(sign,i),y=Y(j);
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
                        // The old tile maxima can disqualify a trial but
                        // never approve it. Rebuild before accepting above.
                        if(Supports(a.X,a.Y,b.X,b.Y) && Supports(b.X,b.Y,a.X,a.Y) &&
                            District(bank,b.X,b.Y)==district)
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

            private int X(int sign,int col)=>OriginX+sign*(inset+col*AccessPitch);
            private int Y(int row)=>map.Top+row*AccessPitch;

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
                if(!map.Coast.Dry(cx,cy,hx,hy) ||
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
            internal bool Member(int bank,int col,int row) =>
                (uint)bank<Banks && (uint)col<columns && (uint)row<rows &&
                connected[(bank*rows+row)*columns+col];

            internal int District(int bank,int x,int y,RidgeSite? lot=null)
            {
                int sign=BankSign(bank),d=(x-OriginX)*sign-inset;
                if(d<0 || !map.Contains(x,y,Clearance))return 0;
                var cells=banks[bank].Cells;
                int col=d/AccessPitch,row=(y-map.Top)/AccessPitch;
                for(int j=row;j<=row+1 && j<rows;j++)
                for(int i=col;i<=col+1 && i<columns;i++)
                {
                    int id=cells[j*columns+i];
                    if(id<=0 || !Supports(x,y,X(sign,i),Y(j))) continue;
                    if(lot.HasValue)
                    {
                        int radius=map.Scale.Wall(Hull.Worker);
                        if(lot.Value.IntersectsPath(x,y,X(sign,i),Y(j),radius,radius,false)) continue;
                    }
                    return id;
                }
                return 0;
            }

            internal bool Reached(int bank,int x,int y)
            {
                if((uint)bank>=Banks || !map.Contains(x,y,Clearance)) return false;
                int sign=BankSign(bank),r=(x-OriginX)*sign-inset;
                if(r<0) return false;
                int col=r/AccessPitch,row=(y-map.Top)/AccessPitch;
                for(int j=row;j<=row+1 && j<rows;j++)
                for(int i=col;i<=col+1 && i<columns;i++)
                    if(connected[(bank*rows+j)*columns+i] &&
                        Supports(x,y,X(sign,i),Y(j))) return true;
                return false;
            }

            // Prefer an exposed alloy seam that a folded shop could
            // actually exploit. This is a proposal for an existing share,
            // with the same loading, access and terrain checks as any ore.
            internal System.Collections.Generic.IEnumerable<(int X,int Y)> ShopSeams(int bank,int type,
                ArraySegment<(int X,int Y,int Width,int Depth)> deposits)
            {
                var home=Site(bank,0);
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
                    var plate=CampusReport.Proposed(bank,Side.FarShore,x,y,true,scale:map.Scale);
                    var rig=CampusReport.Proposed(bank,Side.FarShore,x,y,false,scale:map.Scale);
                    var size=map.Scale.DryOre(type);
                    var swept=Duel.ShopSweep(rig,home.X,home.Y);
                    if(!SupportsBody(plate) || !SupportsBody(swept)) continue;
                    var ore=CampusReport.OreAt(map,x,y);
                    var face=CampusReport.DoorAt(map,Side.FarShore,x,y,true);
                    if(!Reached(bank,ore.X,ore.Y) || !Supports(ore.X,ore.Y,face.X,face.Y)) continue;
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

            internal System.Collections.Generic.IEnumerable<(int X,int Y)> Sites(int bank)
            {
                int sign=BankSign(bank);
                for(int i=0;i<columns;i++)
                for(int j=0;j<rows;j++)
                    if(connected[(bank*rows+j)*columns+i]) yield return (X(sign,i),Y(j));
            }
        }

        private SurveyAccess access=null!;
        internal bool MainlandAccess(int bank,int x,int y)=>Survey.access.Reached(bank,x,y);

        // Public district geometry only, before any seat has chosen its
        // actual position. Keep the outer half of the interval between
        // opposing suggestions free for exploration. Scale each home
        // against the entire opposite bank, never a private assignment.
        public bool InHomeland(int bank,int pad,int x,int y)
        {
            if((uint)bank>=Banks || (uint)pad>=ActivePads || Owner(pad)!=bank ||
               Structure(pad)!=Hull.Base || !Contains(x,y,Clearance))return false;
            var start=Pad(pad);
            long dx=x-start.X,dy=y-start.Y,distance=dx*dx+dy*dy;
            for(int i=0;i<SurveyBasins;i++)
            {
                var other=Pad(Candidate(1-bank,i));
                long u=other.X-start.X,v=other.Y-start.Y;
                if(distance*16>u*u+v*v)return false;
            }
            return MainlandAccess(bank,x,y);
        }
        internal System.Collections.Generic.IEnumerable<(int X,int Y)> MainlandSites(int bank)=>
            Survey.access.Sites(bank);

        // Streams, cliffs and the forest precede the first extraction site.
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
                // The width is a coverage target. Adjacent catchments overlap
                // and neither bank shares a random draw with the other.
                int Radius(int district,int key,int margin)
                {
                    int start=Math.Max(margin,district*width-width/5);
                    int end=Math.Min(m.LandMargin-margin,(district+1)*width+width/5);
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
                // All dry deposits use the finished land. For home and yard
                // supplies seek the nearest exposed shelf to their receiver.
                // An unsuitable shelf never reserves a gap in the forest.
                Inland=new (int,int)[m.InlandSites];
                var sites=new (int X,int Y,int Width,int Depth)[m.DrySites];
                var aprons=new (int X,int Y,int Half)[m.DrySites];
                (int X,int Y,int Half) Apron(int bank,int type,int x,int y)
                {
                    var end=m.SurveyPickup((bank,type,x,y),0);
                    return (x,end.Y,Math.Abs(end.X-x));
                }
                for(int slot=0;slot<sites.Length;slot++)
                {
                    bool local=slot<m.FoundingSites;
                    int seam=slot-Inland.Length;
                    (int bank,int type)=seam<0 ? m.InlandResource(slot) :
                        (seam%Banks,seam%RidgeCoast.SeamCount>=Banks ? 4 : 3);
                    int district=seam<0 ? Math.Max(0,(slot-m.FoundingSites)/PairSize) : seam/RidgeCoast.SeamCount;
                    var anchor=local ? m.PreferredSite(slot) : default;
                    bool rare=IsRare(type);
                    var size=m.Scale.DryOre(type);
                    int w=size.HalfX,d=size.HalfY,apron=Math.Max(w,d)+Clearance;
                    if(type==0)
                    {
                        // The complete loading yard was checked with its HQ.
                        Inland[slot]=anchor;
                        sites[slot]=(anchor.X,anchor.Y,w,d);
                        aprons[slot]=Apron(bank,type,anchor.X,anchor.Y);
                        continue;
                    }
                    int best=int.MinValue;
                    (int X,int Y) location=default;
                    // A narrow basin may miss every random point. Walk
                    // known public mainland cells before proving absence.
                    using var cells=m.MainlandSites(bank).GetEnumerator();
                    using var shop=!local && !rare && seam<0 && slot>=Inland.Length-PairSize ?
                        m.access.ShopSeams(bank,type,new ArraySegment<(int,int,int,int)>(sites,0,slot)).GetEnumerator() : null;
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
                        else if(local && sample<128)
                        {
                            int span=sample==0 ? 0 : RidgeCoast.DockHalf<<(sample/32);
                            x=anchor.X+m.WildRange(key,-span,span);
                            y=anchor.Y+m.WildRange(key+1,-span,span);
                            if((x-OriginX)*BankSign(bank)<apron) continue;
                        }
                        else
                        {
                            int radius=sample<128 ? Radius(district,key,apron) :
                                m.WildRange(key,apron,m.LandMargin-apron);
                            x=OriginX+BankSign(bank)*radius;
                            y=m.WildRange(key+1,m.ShelfTop-RidgeCoast.Apron,m.Bottom-apron);
                        }
                        if(!coast.Dry(x,y,w+Clearance,d+Clearance) || m.RiverWet(x,y) ||
                            m.TidalBank(x,y,w+Clearance,d+Clearance) || m.CliffBank(x,y,w,d)) continue;
                        if(y+apron>=m.MainY-DrainageStart && Math.Abs(x-OriginX)<=ThirdHalf+apron) continue;
                        int room=width*3/2;
                        for(int n=0;n<slot;n++)
                        {
                            var p=sites[n];
                            int dx=Math.Abs(p.X-x),dy=Math.Abs(p.Y-y);
                            if(dx<=p.Width+w+Clearance && dy<=p.Depth+d+Clearance) { room=0; break; }
                            room=Math.Min(room,Math.Max(dx,dy));
                        }
                        if(room==0 || m.WoodedEdge(w+d+Clearance,x,y,static _=>true)>=0 ||
                            m.OccupiedSite(x,y,w+Clearance,d+Clearance)) continue;
                        int h=m.Grade(x,y);
                        int variation=Math.Max(Math.Max(Math.Abs(h-m.Grade(x-w,y-d)),Math.Abs(h-m.Grade(x+w,y+d))),
                            Math.Max(Math.Abs(h-m.Grade(x-w,y+d)),Math.Abs(h-m.Grade(x+w,y-d))));
                        if(h<=RidgeCoast.Water || variation>NodeHalfZ) continue;
                        // Exposed high benches host rare stone. Look for
                        // washed alloy on low terraces and old stream edges.
                        int score;
                        if(local)
                            score=-Math.Max(Math.Abs(x-anchor.X),Math.Abs(y-anchor.Y))-variation;
                        else
                        {
                            bool wetEdge=!rare && m.MineralWaterEdge(x,y,2*RidgeCoast.DockHalf);
                            score=room/4-variation*24+m.WildRange(key+2,0,RidgeCoast.DockHalf)
                                +(rare ? h/2 : (wetEdge ? RidgeCoast.DockHalf : 0)-h/2);
                        }
                        if(score<=best) continue;
                        // A new deposit cannot occupy an earlier loading
                        // lane. Check the converse as well. The worker body
                        // needs the entire frontage, independent of slot.
                        var row=Apron(bank,type,x,y);
                        if((row.Y+Clearance>=m.MainY-DrainageStart &&
                            Math.Abs(x-OriginX)<=row.Half+ThirdHalf+Clearance) ||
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
                        if(!m.access.Supports(a.X,a.Y,b.X,b.Y) || !m.MainlandAccess(bank,x,a.Y)) continue;
                        location=(x,y);
                        best=score;
                        if(nearby) break;
                    }
                    if(best==int.MinValue) throw new UnsupportedOpening($"No exposed ground for deposit {slot}.");
                    if(seam<0) Inland[slot]=location;
                    else Seams[seam]=location;
                    sites[slot]=(location.X,location.Y,w,d);
                    aprons[slot]=Apron(bank,type,location.X,location.Y);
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
                    int bank=i%Banks, pair=i/Banks;
                    int zone=pair/2;
                    int segment=(coast.Bottom-coast.ShelfTop)/flankPairs;
                    int reach=m.LandMargin/shelfPairs;
                    int best=int.MinValue;
                    for(int sample=0;sample<256;sample++)
                    {
                        if(sample>=128 && best!=int.MinValue) break;
                        int key=1800000+2048*i+sample*4;
                        bool flank=(pair&1)!=0 && sample<224;
                        int lo=sample<128 ? Math.Max(clearance,zone*reach-reach/4) : clearance;
                        int hi=sample<128 ? Math.Min(m.LandMargin,(zone+1)*reach+reach/4) : m.LandMargin;
                        int radius=flank ? m.LandMargin+m.WildRange(key,clearance,RidgeCoast.FlankReach-clearance)
                            : m.WildRange(key,lo,hi);
                        int x=OriginX+BankSign(bank)*radius;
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
        internal static int HomeStock(RidgeConfig config,int bank)=>config.Deposit(HomeNode(Candidate(bank,0)));
        public int Deposit(RidgeConfig config,int id,int seats)
        {
            if((uint)id>=SiteTotal) throw new ArgumentOutOfRangeException(nameof(id));
            if(seats<RidgeCapacity.PairedSeats || seats>RidgeCapacity.Participants)
                throw new ArgumentOutOfRangeException(nameof(seats));
            var site=Site(id);
            // An independent opening receives its bank's whole home grant.
            // An explicitly shared seam still has a single finite stock.
            if(site.Type==0) return HomeStock(config,site.Seat);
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
