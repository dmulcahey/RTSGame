#nullable enable
using System;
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
        private int InlandSites=>SiteCount+Pairs*PairSize;
        // Each catchment contributes one alloy and one rare seam per
        // bank. Each pair of catchments contributes three shoal pairs.
        // The observation word and public site ids are shared by all readers.
        public const int MaxShoreSeams=CatchmentBelts*RidgeCoast.SeamCount;
        public const int MaxWaterShoals=CatchmentBelts/2*RidgeCoast.ShoalCount;
        internal int ResourceSlots=>MaxSites;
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
            for(int i=0;i<PadCount;i++)
            {
                var p=Pad(i);
                var size=Scale.Site(Structure(i));
                int south=Structure(i)==Hull.Base ? HomeSeam(p).Y-p.Y+Scale.DryOre(0).HalfY : size.HalfY;
                if(Math.Abs(x-p.X)<=w+size.HalfX && y>=p.Y-d-size.HalfY && y<=p.Y+d+south) return true;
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
            private System.Collections.BitArray? primary;
            private System.Collections.BitArray? larger;
            internal int BanksWithChoices {get;private set;}
            internal int DistantBanks {get;private set;}

            internal void Choose(int switchBanks,int inland,System.Collections.BitArray?[] interior)
            {
                if(BanksWithChoices==0) return;
                int count=columns*rows;
                for(int bank=0;bank<Banks;bank++)
                    if((BanksWithChoices&(1<<bank))!=0)
                    {
                        if((inland&(1<<bank))!=0)
                        {
                            var cells=interior[bank]!;
                            for(int i=0;i<count;i++) connected[bank*count+i]=cells[i];
                            continue;
                        }
                        var source=(switchBanks&(1<<bank))==0 ? primary! : larger!;
                        for(int i=bank*count;i<(bank+1)*count;i++) connected[i]=source[i];
                    }
            }
            private readonly RidgeSite[] works=new RidgeSite[Banks*CampusSites];
            private bool complete;
            internal void UseWorksites(bool include) { complete=include; }
            internal void Finish() { primary=null;larger=null;complete=true; }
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

            // Anchoring the folded shop can displace stems inside its
            // occupied footprint. Only the surveyed expansion qualifies.
            // Merely choosing, viewing or reserving it never cuts roots.
            internal bool CanExpand(in RidgeSite body)
            {
                if(!complete || (uint)body.Seat>=Banks) return false;
                return body.SameOccupancy(works[body.Seat*CampusSites+1]);
            }

            // An attached strip of bank must support the same physical
            // workshops as the mainland. Reject a cul-de-sac where the
            // workers fit but no whole building or ore frontage does.
            internal bool CanSeat(int bank) =>
                Find(bank,false) || Find(bank,true);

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
                        int cx=sign*(basin.X-OriginX)-ApproachOffset;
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
                        bool open=true;
                        for(int i=0;i<StartsPerBank;i++)
                        {
                            var home=map.Pad(Candidate(bank,i));
                            if(home!=default && Math.Abs(x-home.X)<=hx+RidgeHomestead.Radius &&
                                Math.Abs(y-home.Y)<=hy+RidgeHomestead.Radius) open=false;
                        }
                        if(!open) continue;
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
                        // The second plate is only an expansion option.
                        // Once both locations are secured, favour the
                        // nearest legal folded site to the current HQ.
                        // Only actual expansion may remove a stem.
                        if(!map.TimberClear(body) && (slot!=1 || !anchor && !refine ||
                            !map.TimberClear(CampusReport.Proposed(bank,Side.FarShore,x,y,false,0,map.Scale)))) continue;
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

            internal SurveyAccess(RidgeMap m,RidgeTileRanges obstacles,System.Collections.BitArray?[] interior)
            {
                map=m;
                this.obstacles=obstacles;
                columns=(m.Margin-ApproachOffset)/AccessPitch+1;
                rows=(m.Bottom-m.Top)/AccessPitch+1;
                int count=checked(columns*rows);
                connected=new System.Collections.BitArray(checked(count*Banks));
                var pool=System.Buffers.ArrayPool<int>.Shared;
                // Only the geographic flood is independent. Both workers
                // read the same frozen slope, forest and water indexes.
                // Never race on a packed access bit, a workshop or a choice.
                m.inlandTravel??=new TravelSheet(m,true);
                m.coastalTravel??=new TravelSheet(m,false);
                _=m.Timber;
                _=m.Trimmed;
                var banks=new (int[] Cells,int Best,System.Collections.Generic.List<(long Near,int NegArea,int Id)> Regions)[Banks];
                void Release()
                {
                    foreach(var b in banks) if(b.Cells!=null) pool.Return(b.Cells);
                    Array.Clear(banks,0,banks.Length);
                }
                void Flood(int bank)
                {
                    int[] queue=pool.Rent(count);
                    try
                    {
                        int[] members=pool.Rent(count);
                        banks[bank].Cells=members;
                        int sign=BankSign(bank);
                        Array.Clear(members,0,count);
                        int best=0,size=0;
                        var regions=new System.Collections.Generic.List<(long Near,int NegArea,int Id)>();
                        const long range=HomeDepth;
                        long area=(long)StartsPerBank*4*RidgeHomestead.Radius*RidgeHomestead.Radius;
                        // Flood from the public channel. Prefer the closest
                        // viable district, then larger area, then its first cell.
                        for(int c=0;c<columns;c++)
                        for(int r=0;r<rows;r++)
                        {
                            int seed=r*columns+c;
                            if(members[seed]!=0) continue;
                            int px=X(sign,c),py=Y(r);
                            if(!Supports(px,py,px,py)) { members[seed]=-1;continue; }
                            int head=0,tail=1,component=seed+1;
                            long near=long.MaxValue,far=0;
                            queue[0]=seed;
                            members[seed]=component;
                            while(head<tail)
                            {
                                int id=queue[head++],col=id%columns,row=id/columns;
                                int x=X(sign,col),y=Y(row);
                                long radial=Math.Abs(x-OriginX),along=Math.Min(Math.Abs(y-m.MainY),Math.Abs(y-m.BypassY));
                                long approach=radial-ApproachOffset;
                                near=Math.Min(near,approach*approach+along*along);
                                far=Math.Max(far,radial*radial+along*along);
                                for(int j=Math.Max(0,row-1);j<=row+1 && j<rows;j++)
                                for(int i=Math.Max(0,col-1);i<=col+1 && i<columns;i++)
                                {
                                    int next=j*columns+i;
                                    if(members[next]!=0 || !Supports(x,y,X(sign,i),Y(j))) continue;
                                    members[next]=component;
                                    queue[tail++]=next;
                                }
                            }
                            // Prefer a region touching a real crossing if
                            // it reaches the opening belt. A cut-off bank still
                            // needs a viable mainland before engineering access.
                            bool broad=far>=range*range && (long)tail*AccessPitch*AccessPitch>=area;
                            if(broad) regions.Add((near,-tail,component));
                            if(tail>size) { size=tail;best=component; }
                        }
                        regions.Sort();
                        banks[bank].Best=best;
                        banks[bank].Regions=regions;
                    }
                    finally { pool.Return(queue); }
                }
                try
                {
                    RidgePreparation.Run(Banks,Flood,Release,PreparationSite.Survey);
                    for(int bank=0;bank<Banks;bank++)
                    {
                        var (members,best,regions)=banks[bank];
                        bool Room(int id)
                        {
                            for(int i=0;i<count;i++) connected[bank*count+i]=members[i]==id;
                            return CanSeat(bank);
                        }
                        int joined=0;
                        foreach(var region in regions)
                        {
                            if(!Room(region.Id)) continue;
                            joined=region.Id;
                            break;
                        }
                        // If the closest district is also the largest,
                        // the other shore need not be the same component.
                        // Keep the crossing district as the fallback and
                        // consider a genuine port with enough room inland.
                        if(joined!=0 && (joined!=best || regions.Count>1))
                        {
                            var faces=HarborFaces(bank);
                            bool Harbor(int id)=>faces.Exists(q=>Reached(bank,q.X,q.Y,members,id));
                            if(!Harbor(joined))
                            {
                                foreach(var region in regions)
                                {
                                    if(region.Id==joined || !Harbor(region.Id)) continue;
                                    if(!Room(region.Id)) continue;
                                    best=joined;
                                    joined=region.Id;
                                    break;
                                }
                            }
                        }
                        // The nearest workshop and the broadest district
                        // may be the same short approach. Keep one distinct
                        // district for a longer trip to the far bank. Rank
                        // by area times squared distance to the nearer span.
                        // These estimates never replace live route checks.
                        bool distant=false;
                        if(joined!=0 && joined==best && regions.Count>1)
                        {
                            regions.Sort((a,b)=>
                            {
                                int order=(a.Near*a.NegArea).CompareTo(b.Near*b.NegArea);
                                return order!=0 ? order : a.CompareTo(b);
                            });
                            foreach(var region in regions)
                            {
                                if(region.Id==joined || !Room(region.Id)) continue;
                                best=region.Id;
                                distant=true;
                                DistantBanks|=1<<bank;
                                break;
                            }
                        }
                        // Retain a distinct inland choice for the draw. A
                        // harbour can itself be the largest district, and
                        // the nearest remaining bank can be cut off from
                        // the crossing. In that case use the largest other
                        // broad district. Equal areas keep surveyed order.
                        bool choice=joined!=0 && joined!=best;
                        int spare=banks[bank].Best;
                        if(distant)
                        {
                            // The far pairing can overshoot the other bank.
                            // Retain the broadest remaining basin that can
                            // actually seat workshops, with survey tie order.
                            spare=0;
                            regions.Sort((a,b)=>a.NegArea!=b.NegArea ?
                                a.NegArea.CompareTo(b.NegArea) : a.CompareTo(b));
                            foreach(var region in regions)
                            {
                                if(region.Id==joined || region.Id==best || !Room(region.Id)) continue;
                                spare=region.Id;
                                break;
                            }
                        }
                        else if(choice && spare!=0 && (spare==best || spare==joined))
                        {
                            int area=0;
                            spare=0;
                            foreach(var region in regions)
                            {
                                if(region.Id==joined || region.Id==best || -region.NegArea<=area) continue;
                                area=-region.NegArea;
                                spare=region.Id;
                            }
                        }
                        if(choice && spare!=0)
                        {
                            // DistrictPairs still tests the worksites, six
                            // starts and real routes after prior pairs fail.
                            var cells=interior[bank]=new System.Collections.BitArray(count);
                            for(int i=0;i<count;i++) cells[i]=members[i]==spare;
                        }
                        if(choice)
                        {
                            BanksWithChoices|=1<<bank;
                            primary??=new System.Collections.BitArray(connected.Length);
                            larger??=new System.Collections.BitArray(connected.Length);
                        }
                        for(int i=0;i<count;i++)
                        {
                            int k=bank*count+i;
                            connected[k]=members[i]==(choice?joined:best) && best!=0;
                            if(choice)
                            {
                                primary![k]=connected[k];
                                larger![k]=members[i]==best;
                            }
                        }
                    }
                }
                finally { Release(); }
            }

            // Survey projected docks once per bank. A diagonal berth
            // can clear an outcrop even if its bounding box touches it.
            // Actual orders still need the live sight, site and route.
            private System.Collections.Generic.List<(int X,int Y)> HarborFaces(int bank)
            {
                var faces=new System.Collections.Generic.List<(int X,int Y)>();
                foreach(var pier in map.Coast.Beaches(bank,OriginX,map.ShelfTop,true))
                {
                    // As in live siting, only a seated footing displaces
                    // stems. Reached still checks the standing trees along
                    // the entire approach to the outside work face.
                    if(!RidgeFleet.CanLaunch(map,pier,bank)) continue;
                    var lot=RidgeSiting.Site(map,0,bank,Hull.Dock,pier.X,pier.Y,pier.Heading,bank);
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
                    faces.AddRange(RidgeSiting.DockFaces(pier,lot.LocalHalfX));
                }
                return faces;
            }

            private static int X(int sign,int col)=>OriginX+sign*(ApproachOffset+col*AccessPitch);
            private int Y(int row)=>map.Top+row*AccessPitch;

            internal bool Supports(int x,int y,int tx,int ty)
            {
                int radius=map.Scale.Wall(Hull.Worker);
                return DrySegment(x,y,tx,ty,radius) &&
                    map.GroundPassage(x,y,tx,ty,radius,radius,map.TurnGrade(Hull.Worker));
            }

            // Civil works may replace a slope, never a surveyed waterway,
            // outcrop or harvestable stand. Follow the same swept body.
            internal bool DrySegment(int x,int y,int tx,int ty,int radius,int timberFrom=int.MaxValue)
            {
                int cx=(x+tx)>>1,cy=(y+ty)>>1;
                int hx=((Math.Abs(x-tx)+1)>>1)+radius,hy=((Math.Abs(y-ty)+1)>>1)+radius;
                if(map.TidalBank(cx,cy,hx,hy) || !map.Coast.Dry(cx,cy,hx,hy)) return false;
                foreach(int id in new RidgeTileRanges.Candidates(obstacles,cx-hx,cy-hy,cx+hx,cy+hy))
                {
                    var w=obstacles.Boxes[id];
                    // A new road can cut back a harvestable edge, but
                    // its centre line cannot be laid through the grove.
                    int reach=id>=timberFrom ? 0 : radius;
                    double enter=0,leave=1;
                    if(Battlefield.Clip(x,tx-x,w.L-reach,w.R+reach,ref enter,ref leave) &&
                       Battlefield.Clip(y,ty-y,w.T-reach,w.B+reach,ref enter,ref leave)) return false;
                }
                return true;
            }
            internal bool Member(int bank,int col,int row) =>
                (uint)bank<Banks && (uint)col<columns && (uint)row<rows &&
                connected[(bank*rows+row)*columns+col];

            internal bool Reached(int bank,int x,int y)=>Reached(bank,x,y,null,0);

            private bool Reached(int bank,int x,int y,int[]? members,int region)
            {
                if((uint)bank>=Banks || !map.Contains(x,y,Clearance)) return false;
                int sign=BankSign(bank),r=(x-OriginX)*sign-ApproachOffset;
                if(r<0) return false;
                int col=r/AccessPitch,row=(y-map.Top)/AccessPitch;
                for(int j=row;j<=row+1 && j<rows;j++)
                for(int i=col;i<=col+1 && i<columns;i++)
                    if((members==null ? connected[(bank*rows+j)*columns+i] : members[j*columns+i]==region) &&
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
                if(m.InlandSites+Seams.Length+Shoals.Length>sizeof(ulong)*8)
                    throw new InvalidOperationException("Survey exceeds the observed resource mask.");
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
                    bool local=slot<SiteCount;
                    int seam=slot-Inland.Length;
                    (int bank,int type)=seam<0 ? InlandResource(slot) :
                        (seam%Banks,seam%RidgeCoast.SeamCount>=Banks ? 4 : 3);
                    int district=seam<0 ? Math.Max(0,(slot-SiteCount)/PairSize) : seam/RidgeCoast.SeamCount;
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
                        if(nearby || local && sample==0) break;
                    }
                    if(best==int.MinValue) throw new InvalidOperationException($"No exposed ground for deposit {slot}.");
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
                    if(best==int.MinValue) throw new InvalidOperationException($"No navigable shoal {i}.");
                }
            }
        }

        public int GroveCount { get; }

        private static (int Seat,int Type) InlandResource(int id)
        {
            if(id<6) return (id/3,id%3);
            if(id<10) return ((id-6)/2,3+id%2);
            if(id<SiteCount) return (id%2,0);
            int offset=(id-SiteCount)%PairSize;
            return (offset/2,3+offset%2);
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
        public static int ReserveBase(int id)=>id<SiteCount?id:6+(id-SiteCount)%PairSize;
        public int Shares(int id)=>!CoastNode(id) && ReserveBase(id)>=6 && ReserveBase(id)<10?Pairs+1:1;
        public int Deposit(RidgeConfig config,int id)
        {
            if((uint)id>=SiteTotal) throw new ArgumentOutOfRangeException(nameof(id));
            // Coastal sources have independent budgets. A denser coast
            // must not take stock from established inland routes.
            if(WetNode(id)) return config.ShoalAlloy;
            if(CoastNode(id)) return IsRare(Site(id).Type) ? config.CoastRare : config.CoastAlloy;
            if(Pairs==0 || id<6 || id>=10 && id<SiteCount) return config.Deposit(id);
            // Linked parts share active/density settings. Leave any integer
            // remainder at the old receiver. No new raw stock on a larger map.
            int basis=ReserveBase(id);
            int total=config.Deposit(basis), share=total/(1+Pairs);
            return id<SiteCount ? total-share*Pairs : share;
        }
    }
}
