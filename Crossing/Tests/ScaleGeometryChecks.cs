#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Check all wire bearings and both profiles. Only a truly axial
        // projection has an exact zero. A rounded oblique projection can
        // lose a millimetre of real swept clearance.
        private static void HeadingChecks(RidgeMap map)
        {
            const int turn=360*10;
            const Hull kind=Hull.Thimble;
            var size=map.Scale.Site(kind);
            static bool Same(double a,double b) =>
                BitConverter.DoubleToInt64Bits(a)==BitConverter.DoubleToInt64Bits(b);
            void Compare(RidgeScaleSnapshot profile,bool reverse)
            {
                var shape=profile.Site(kind);
                for(int i=0;i<turn;i++)
                {
                    int heading=reverse ? turn-1-i : i;
                    double angle=heading*(Math.PI/(turn/2));
                    double c=Math.Cos(angle),s=Math.Sin(angle),rc=Math.Round(c,10),rs=Math.Round(s,10);
                    ref readonly var axis=ref RidgeHeading.At(heading);
                    Require(DirectiveCodec.Bearing(heading) && Same(c,axis.Cos) && Same(s,axis.Sin) &&
                        Same(rc,axis.SiteCos) && Same(rs,axis.SiteSin),"Discrete heading basis changed");
                    var site=new RidgeSite(1,0,kind,0,0,heading,profile);
                    Require(site.HalfX==Math.Ceiling(Math.Abs(rc)*shape.HalfX+Math.Abs(rs)*shape.HalfY) &&
                        site.HalfY==Math.Ceiling(Math.Abs(rs)*shape.HalfX+Math.Abs(rc)*shape.HalfY),
                        "Rotated footprint used the wrong profile or projection");
                    var pier=new ShoreSite(0,0,1,0,0,heading,profile);
                    Require(pier.Along(1,0)==rs && pier.Along(0,1)==-rc,
                        "Pier should use the site basis");
                    var sweep=RidgeConvoy.SweepBody(kind,0,0,shape.Depth,0,heading,profile);
                    double lateral=heading==turn/4 || heading==3*turn/4 ? 0 : Math.Abs(shape.Depth*c);
                    double forward=heading==0 || heading==turn/2 ? 0 : Math.Abs(shape.Depth*s);
                    Require(sweep.LocalHalfX==RidgeConvoy.Half(shape.Width)+Math.Ceiling(lateral*.5) &&
                        sweep.LocalHalfY==RidgeConvoy.Half(shape.Depth)+Math.Ceiling(forward*.5),
                        "Translation lost an exact axis or rounded a real displacement");
                }
            }
            Compare(map.Scale,false);
            Compare(map.Scale.With(new RidgeScaleEdit(size.Key,width:size.Width+2)),true);
            // A four-metre straight Thimble run gained a false millimetre
            // when reversed. Preserve even a one-mm real sidestep.
            foreach(var (dx,dy,heading) in new[]{(0,-2*size.Depth,0),(2*size.Depth,0,turn/4)})
            {
                var outRun=RidgeConvoy.SweepBody(kind,0,0,dx,dy,heading,map.Scale);
                var back=RidgeConvoy.SweepBody(kind,dx,dy,0,0,heading+turn/2,map.Scale);
                var shift=RidgeConvoy.SweepBody(kind,0,0,dx+Math.Sign(dy),dy+Math.Sign(dx),heading,map.Scale);
                Require(outRun.LocalHalfX==RidgeConvoy.Half(size.Width) &&
                    outRun.LocalHalfY==RidgeConvoy.Half(size.Depth)+size.Depth &&
                    outRun.LocalHalfX==back.LocalHalfX && outRun.LocalHalfY==back.LocalHalfY &&
                    shift.LocalHalfX==outRun.LocalHalfX+1,"Cardinal swept envelope depends on direction");
                int edge=outRun.X+outRun.HalfX;
                foreach(var run in new[]{outRun,back})
                    Require(!run.OverlapsBox(edge,run.Y-1,edge+2,run.Y+1) &&
                        run.OverlapsBox(edge-1,run.Y-1,edge+1,run.Y+1),
                        "Cardinal sweep lost a real one-mm obstruction");
            }
            var natural=new ShoreSite(0,0,-1,0,0);
            Require(natural.Heading==3*turn/4 && natural.At(2,1)==(-2,-1),"Implicit shore direction");
            Require(!default(RidgeSite).SameOccupancy(new RidgeSite(0,0,default,0,0,0,0)),
                "Zero heading must retain an identity basis");
            foreach(int heading in new[]{-1,turn})
            {
                Require(!DirectiveCodec.Bearing(heading) &&
                    !RidgeConvoy.Fits(map,kind,OriginX,0,heading),"Invalid command heading accepted");
                bool invalid=false;
                try { RidgeConvoy.SweepBody(kind,0,0,1,0,heading); }
                catch(ArgumentOutOfRangeException ex) when(ex.ParamName=="heading") { invalid=true; }
                Require(invalid,"Invalid sweep heading accepted");
            }
        }

        // Staged geometry control in SCALE. A corner-only estimate can
        // admit an unsupported building. Clip the actual terrain triangles
        // independently in site space, on a small patch per heading.
        // Revisit this oracle if the survey changes its triangle split.
        private static (int Low,int High) ClippedBearing(RidgeMap map,RidgeSite site)
        {
            const int pitch=RidgeMap.ReliefPitch;
            var grid=map.ReliefSurface;
            var polygon=new List<(double X,double Y,double Z)>();
            var work=new List<(double X,double Y,double Z)>();
            int low=int.MaxValue,high=int.MinValue;
            void Clip(int x,int y,int half)
            {
                if(polygon.Count==0) return;
                var a=polygon[polygon.Count-1];
                double d=half-x*a.X-y*a.Y;
                work.Clear();
                foreach(var b in polygon)
                {
                    double e=half-x*b.X-y*b.Y;
                    if((d<0)!=(e<0))
                    {
                        double t=d/(d-e);
                        work.Add((a.X+(b.X-a.X)*t,a.Y+(b.Y-a.Y)*t,a.Z+(b.Z-a.Z)*t));
                    }
                    if(e>=0) work.Add(b);
                    a=b; d=e;
                }
                (work,polygon)=(polygon,work);
            }
            void Add(int x,int y)
            {
                var p=site.ToLocal(x,y);
                polygon.Add((p.X,p.Y,map.Grade(x,y)));
            }
            int left=grid.Left+(site.X-site.HalfX-grid.Left)/pitch*pitch;
            int top=grid.Top+(site.Y-site.HalfY-grid.Top)/pitch*pitch;
            for(int y=top;y<site.Y+site.HalfY;y+=pitch)
            for(int x=left;x<site.X+site.HalfX;x+=pitch)
            for(int half=0;half<2;half++)
            {
                polygon.Clear();
                Add(x,y); Add(x+pitch,y+pitch);
                Add(x+half*pitch,y+(1-half)*pitch);
                Clip(1,0,site.LocalHalfX); Clip(-1,0,site.LocalHalfX);
                Clip(0,1,site.LocalHalfY); Clip(0,-1,site.LocalHalfY);
                foreach(var p in polygon)
                {
                    int z=(int)Math.Round(p.Z,MidpointRounding.AwayFromZero);
                    low=Math.Min(low,z); high=Math.Max(high,z);
                }
            }
            return (low,high);
        }

        // The oriented plate is legal up to the cut. Its nearest integer
        // corner can lie just seaward. Move the plate one real mm across
        // the edge as the invalid control, holding the heading fixed.
        private static void ReliefLipCheck(RidgeMap map)
        {
            var sea=map.Coast!;
            const int pitch=RidgeMap.ReliefPitch;
            foreach(var cut in sea.Cuts)
            {
                int dx=cut.EndX-cut.X,dy=cut.EndY-cut.Y;
                if(Math.Min(Math.Abs(dx),Math.Abs(dy))<2*pitch) continue;
                int x=(cut.X+cut.EndX)/2,y=(cut.Y+cut.EndY)/2;
                // A sweep includes half a wire mm on each axis. The
                // rounded interval boundary is only a candidate. Verify
                // the last reachable centre and one mm past it separately.
                const decimal radius=Clearance+.5m;
                decimal contact=cut.X+((decimal)dx*(y-cut.Y)-radius*(Math.Abs(dx)+Math.Abs(dy)))/dy;
                if(contact<cut.Bounds.L-radius || contact>cut.Bounds.R+radius) continue;
                int edge=(int)Math.Round(contact);
                int direction=Math.Sign(dy);
                int dryX=direction*(int)Math.Floor(direction*contact);
                if(!map.GroundPassage(dryX-direction,y,dryX,y,Clearance,Clearance)) continue;
                var stand=new RidgeSite(-2,0,Hull.Depot,edge+pitch/2,y+pitch+map.Scale.Service(Hull.Worker),
                    2*pitch,pitch,0);
                Require(map.ExposedFrontage(stand).Any(p=>p.X==edge && p.Y==y) &&
                    map.Clear(dryX-direction,y,dryX,y) && !map.Clear(dryX-direction,y,dryX+direction,y),
                    $"Worker frontage on {map.Code} at {edge},{y}, last dry X {dryX}, blocked X {dryX+direction}");
                bool across=Math.Abs(dy)>Math.Abs(dx);
                foreach(int heading in new[]{1,437,450,1337,2750,150,3461})
                {
                    RidgeSite At(int step) => new RidgeSite(-2,0,Hull.Depot,
                        x-(across ? Math.Sign(dy)*step : 0),y+(across ? 0 : Math.Sign(dx)*step),
                        pitch/8,pitch/6,heading);
                    int wet=0,dry=pitch/2;
                    if(!sea.OverlapsWater(At(wet)) || sea.OverlapsWater(At(dry))) continue;
                    while(dry-wet>1)
                    {
                        int mid=(wet+dry)/2;
                        if(sea.OverlapsWater(At(mid))) wet=mid; else dry=mid;
                    }
                    var lot=At(dry);
                    if(!map.SiteObstaclesClear(lot) || map.BridgeOverlap(lot)) continue;
                    // A fractured lip has no uniform elevation. The dry
                    // extension over the whole envelope bounds the plate.
                    var range=sea.DryBounds(lot.X-lot.HalfX,lot.Y-lot.HalfY,lot.X+lot.HalfX,lot.Y+lot.HalfY);
                    if(range.Low<=RidgeCoast.Water || range.High-range.Low>RidgeSite.MaxRelief) continue;
                    foreach(int u in new[]{-lot.LocalHalfX,lot.LocalHalfX})
                    foreach(int v in new[]{-lot.LocalHalfY,lot.LocalHalfY})
                    {
                        var corner=lot.ToWorld(u,v);
                        if(!sea.Wet(corner.X,corner.Y)) continue;
                        var footing=lot.Foundation(map);
                        int lip=sea.DryGrade(corner.X,corner.Y);
                        Require(footing.Low>=range.Low && footing.Low<=lip && footing.High>=lip &&
                            footing.High<=range.High && footing.Supported && map.Fits(lot) && !map.Fits(At(wet)),
                            $"Rounded a legal lip into water on {map.Code} at {x},{y}, heading {heading}");
                        return;
                    }
                }
            }
            throw new InvalidOperationException("No near-tangent dry control on "+map.Code);
        }

        // A face can now rise or fall in either direction. Sample every
        // rounded wire point along all four edges plus every enclosed
        // coastal vertex, independently of the production bounds query.
        private static bool ReliefCoastPlate(RidgeMap map,int seat,bool rear)
        {
            const int pitch=RidgeMap.ReliefPitch,half=2*pitch;
            var sea=map.Coast;
            int sign=seat==0 ? -1 : 1;
            (int X,int Y) At(int t,int d) => rear
                ? (OriginX+sign*(sea.SideStart+d),t) : (OriginX+sign*t,map.ShelfTop-d);
            int first=(rear ? map.ShelfTop : Bank)+half,last=(rear ? map.Bottom : sea.SideStart)-half;
            int span=rear ? sea.MaximumSideEnd-sea.SideStart : sea.MaximumNorthSlope;
            int hx=rear ? pitch : half,hy=rear ? half : pitch;
            int best=int.MinValue;
            (int X,int Y) centre=default;
            for(int d=span/2;d>half && best<=0;d-=pitch)
            for(int t=first;t<=last;t+=pitch)
            {
                var p=At(t,d);
                if(!sea.Dry(p.X,p.Y,half,half)) continue;
                int a=sea.DryGrade(p.X-hx,p.Y-hy),b=sea.DryGrade(p.X+hx,p.Y-hy);
                int c=sea.DryGrade(p.X-hx,p.Y+hy),e=sea.DryGrade(p.X+hx,p.Y+hy);
                int min=Math.Min(Math.Min(a,b),Math.Min(c,e)),max=Math.Max(Math.Max(a,b),Math.Max(c,e));
                int h=sea.DryGrade(p.X,p.Y),miss=Math.Max(h-max,min-h);
                if(miss>best) { centre=p; best=miss; }
            }
            Require(best>int.MinValue,$"No dry coastal plate on {map.Code}, bank {seat}, rear {rear}");
            int lo=int.MaxValue,hi=int.MinValue;
            void Include(int dx,int dy)
            {
                int z=sea.DryGrade(centre.X+dx,centre.Y+dy);
                lo=Math.Min(lo,z); hi=Math.Max(hi,z);
            }
            void Vertices(bool rotated)
            {
                int col=(centre.X-sea.Left)/pitch,row=(centre.Y-sea.Top)/pitch;
                for(int x=col-2;x<=col+2;x++)
                for(int y=row-2;y<=row+2;y++)
                {
                    int dx=Math.Abs(sea.Left+x*pitch-centre.X),dy=Math.Abs(sea.Top+y*pitch-centre.Y);
                    if(rotated ? (dx+dy)*(dx+dy)>2*pitch*pitch : dx>hx || dy>hy) continue;
                    Include(sea.Left+x*pitch-centre.X,sea.Top+y*pitch-centre.Y);
                }
            }
            var lot=new RidgeSite(-2,seat,Hull.Base,centre.X,centre.Y,hx,hy,0);
            for(int dx=-hx;dx<=hx;dx++) { Include(dx,-hy); Include(dx,hy); }
            for(int dy=-hy;dy<=hy;dy++) { Include(-hx,dy); Include(hx,dy); }
            Vertices(false);
            var actual=lot.Grade(map);
            Require(!sea.OverlapsWater(lot) && actual==(lo,hi),
                $"Coast bearing {map.Code} at {centre}: expected {lo}..{hi}, found {actual}");

            // A 45-degree square has constant Manhattan radius. Its
            // perimeter rounds to the two adjacent integer rings.
            var diamond=new RidgeSite(-2,seat,Hull.Depot,centre.X,centre.Y,pitch,pitch,450);
            double radius=Math.Sqrt(2)*pitch;
            int tip=(int)Math.Round(radius);
            lo=int.MaxValue; hi=int.MinValue;
            for(int ring=(int)radius;ring<=Math.Ceiling(radius);ring++)
            for(int x=-tip;x<=tip;x++)
            {
                int y=ring-Math.Abs(x);
                if(y<0 || y>tip) continue;
                Include(x,y); Include(x,-y);
            }
            Vertices(true);
            actual=diamond.Grade(map);
            Require(!sea.OverlapsWater(diamond) && actual==(lo,hi),
                $"Rotated coast bearing {map.Code} at {centre}: expected {lo}..{hi}, found {actual}");
            return best>0;
        }

        // The old channel strip rejected level, dry land even where the
        // catchment departed from the centre. Independent clipping of the
        // actual mesh must also reject wet roots and interior peaks. Keep
        // this small local geometry control in SCALE as that terrain evolves.
        private static void SoilAndTimberChecks(RidgeMap map)
        {
            const int pitch=RidgeMap.ReliefPitch;
            bool dry=false,wet=false,steep=false,meander=false;
            // ClippedBearing is an inland-only oracle. Keep both outside
            // rows of mesh vertices out of the coast and wake handoffs.
            var tower=new RidgeSite(1,0,Hull.Tower,OriginX,0,437,map.Scale);
            int inset=tower.HalfY+pitch;
            void Probe(int x,int y,bool plate=false)
            {
                if(Math.Abs(x-OriginX)+tower.HalfX+pitch>=map.LandMargin) return;
                var site=plate ? new RidgeSite(-2,0,Hull.Depot,x,y,pitch/4,pitch/4,437) :
                    new RidgeSite(1,0,Hull.Tower,x,y,437,map.Scale);
                var clip=ClippedBearing(map,site);
                var footing=site.Foundation(map);
                Require((footing.Low,footing.High)==clip,$"Footprint extrema diverged at ({site.X},{y}): {footing} versus clipped {clip}");
                if(clip.Low<=RidgeCoast.Water)
                {
                    Require(!footing.Supported && !map.Fits(site),"A wet bearing carried a tower");
                    wet|=!plate;
                }
                else if(clip.High-clip.Low>2*RidgeSite.MaxRetainingDepth)
                {
                    Require(!footing.Supported && !map.Fits(site),"A cliff carried a tower");
                    steep|=!plate;
                }
                else if((plate || !dry) && map.SiteObstaclesClear(site) && !map.BridgeOverlap(site))
                {
                    // Modest cut and fill on opposite sides can together
                    // exceed the single-step relief of a tower.
                    int floor=map.Grade(x,y);
                    if((plate ? clip.High-clip.Low : Math.Max(clip.High-floor,floor-clip.Low))>RidgeSite.MaxRelief) return;
                    Require(footing.Supported && map.Fits(site) && !map.WithSites(new[]{site}).Fits(site),
                        $"Dry land rejected or duplicate site admitted on {map.Code} at {x},{y}");
                    if(plate) meander=true; else dry=true;
                }
            }
            // The former straight reservation must stay buildable wherever
            // the river leaves dry ground. A small staged plate isolates
            // that rule from the ability to fit a full tower on the slope.
            int first=map.ShelfTop+inset,last=map.MainY-RidgeMap.DrainageStart-inset;
            for(int y=first;y<last && !(meander && wet && steep);y+=pitch)
            {
                Probe(OriginX,y);
                if(!wet) Probe(map.MainCourse(y),y);
                if(!meander) Probe(OriginX,y,plate:true);
            }
            // Require the actual rotated tower on the same survey. Use a
            // whole footprint as the sampling step across the watershed.
            for(int y=first;y<last && !dry;y+=2*tower.HalfY)
            for(int x=OriginX-map.LandMargin+tower.HalfX+2*pitch;x<OriginX+map.LandMargin && !dry;x+=2*tower.HalfX)
                Probe(x,y);
            Require(dry && wet && steep && meander,
                $"Missing soil controls on {map.Code}: dry={dry}, wet={wet}, steep={steep}, meander={meander}");

            // No placement modifies the public survey. Only the installed
            // plate clears a local root, including on a rotated footprint.
            foreach(var tree in map.HighlandForest())
            {
                int x=tree.X,y=tree.Y;
                var site=new RidgeSite(1,0,Hull.Tower,x,y,437,map.Scale);
                if(!map.StandingTree(x,y) || !map.Fits(site) || !site.WorkFrontage(map).Any()) continue;
                bool Free(RidgeMap field)=>field.TimberClear(x,y,x,y,0,0);
                int r=(int)Math.Round(.002*tree.Radius*RidgeMap.FlareMmPerMetre);
                Require(!Free(map) && !map.TimberClear(x-pitch,y,x+pitch,y,0,0,out var hit) &&
                    (hit.X,hit.Y)==(x,y) && hit.Radius==r &&
                    !map.TimberClear(x+r,y,x+r,y,0,0) && map.TimberClear(x+r+1,y,x+r+1,y,0,0),
                    "A stem vanished, changed size or blocked yielding ground beyond its base");
                var field=map.WithSites(new[]{site});
                Require(Free(field) && !Free(map) && !Free(field.WithSites(Array.Empty<RidgeSite>())),
                    "Occupation leaked into a different report or persisted without its footing");
                var cuts=new HashSet<(int X,int Y)>();
                map.TrimRoots(site,cuts);
                Require(cuts.Contains((x,y)) && cuts.All(p=>site.Distance(p.X,p.Y)<=RidgeMap.MaxFlare+.5),
                    "A footing erased trees beyond its root contacts");
                return;
            }
            throw new InvalidOperationException("No accessible timber site on "+map.Code);
        }

        // Exercise legal field spans with and without trees at their feet.
        // Choose by actual circle/plate distances before installing steel.
        // A public approach may already have displaced a surveyed root.
        private static bool DeckTimberChecks(RidgeMap map)
        {
            var trees=map.HighlandForest().ToArray();
            const int width=RidgeMap.BridgeHalfWidth;
            int field=-1;
            // Select by measured physical conditions, independently of the
            // renderer and the tree-removal query under test.
            double Distance(int ax,int ay,int bx,int by,int x,int y)
            {
                double dx=bx-ax,dy=by-ay,length=Math.Sqrt(dx*dx+dy*dy);
                double along=((x-ax)*dx+(y-ay)*dy)/length;
                double across=((y-ay)*dx-(x-ax)*dy)/length;
                double a=along-Math.Clamp(along,0,length);
                double b=Math.Max(0,Math.Abs(across)-width);
                return a*a+b*b;
            }
            int Root(int radius)=>Math.Clamp((int)Math.Round(.002*radius*RidgeMap.FlareMmPerMetre),
                RidgeMap.MinFlare,RidgeMap.MaxFlare);
            for(int i=map.PublicCount;i<map.SpanCount;i++)
            {
                var d=map.Spans[i];
                if(!map.CanBridge(i,d.Y,d.TY)) continue;
                if(field<0) field=i;
                if(trees.Any(t=>Distance(d.X,d.Y,d.TX,d.TY,t.X,t.Y)<=Math.Pow(Root(t.Radius),2) &&
                    map.StandingTree(t.X,t.Y))) { field=i;break; }
            }
            if(field<0) return false;
            var deck=map.Spans[field];
            int y=deck.Y,far=deck.TY;
            var joined=map.WithGround(map.OpenMask.With(field),field,y,map.ClearedMask,farY:far);
            var lost=joined.WithPassages(map.OpenMask);
            bool Crosses(RidgeMap land)=>RidgeConvoy.Clear(land,Hull.Worker,deck.X,y,deck.TX,far);
            var passage=(Bare:Crosses(map),Built:Crosses(joined),Broken:Crosses(lost),
                Repaired:Crosses(lost.WithPassages(joined.OpenMask)));
            Require(passage==(false,true,false,true),$"Worker deck on {map.Code} at {field}: bare/built/broken/repaired {passage}");
            int cx=map.SpanX(field),cy=map.SpanY(field);
            Require(joined.DeckMeetsStem(field,cx,cy,0) && !lost.DeckMeetsStem(field,cx,cy,0) &&
                lost.DeckMeetsStem(field,deck.TX,far,1),"A failed deck retained steel inside the missing section");
            var cuts=new HashSet<(int X,int Y)>();
            bool mixed=true;
            int gap=lost.GapHalf(field)+1;
            int left=cx-gap,right=cx+gap;
            int At(int x)=>(int)Math.Round(y+(double)(far-y)*(x-deck.X)/(deck.TX-deck.X),MidpointRounding.AwayFromZero);
            foreach(var land in new[]{joined,lost})
            {
                cuts.Clear();
                land.TrimDeckRoots(field,cuts);
                int contact=0,seated=0,near=0;
                foreach(var tree in trees)
                {
                    int x=tree.X,z=tree.Y;
                    if(x<deck.X-2*width || x>deck.TX+2*width ||
                        z<Math.Min(y,far)-2*width || z>Math.Max(y,far)+2*width) continue;
                    int radius=Root(tree.Radius);
                    double distance=land.Open(field) ? Distance(deck.X,y,deck.TX,far,x,z) :
                        Math.Min(Distance(deck.X,y,left,At(left),x,z),Distance(right,At(right),deck.TX,far,x,z));
                    bool touches=distance<=(long)radius*radius;
                    bool standing=map.StandingTree(x,z);
                    Require(cuts.Contains((x,z))==touches && land.TimberClear(x,z,x,z,0,0)==(touches || !standing) &&
                        map.TimberClear(x,z,x,z,0,0)!=standing,"Landed roots and public woodland diverged");
                    if(touches) { contact++; if(standing) seated++; }
                    else if(standing && distance<=(long)width*width) near++;
                }
                Require(contact==cuts.Count,"Deck removed a root outside its footprint");
                mixed&=seated>0 && near>0;
                // Last integer centre touching the outer shoe and first clear one.
                int tx=land.Open(field) ? deck.X : right,ty=land.Open(field) ? y : At(right);
                int edge=deck.TX;
                while(Distance(tx,ty,deck.TX,far,edge+1,far)<=RidgeMap.MaxFlare*RidgeMap.MaxFlare) edge++;
                Require(land.DeckMeetsStem(field,edge,far,RidgeMap.MaxFlare) &&
                    !land.DeckMeetsStem(field,edge+1,far,RidgeMap.MaxFlare),"Landing root tangency changed");
            }
            var reports=new RidgePassage[map.SpanCount];
            DuelView View()=>new DuelView { Seat=0,Layout=joined,Passages=reports }
                .WithRoster(RidgeRoster.Pair(Side.Custodians,Side.FarShore,false));
            var hidden=View();
            Require((map.PublicCount==0 || RidgeMap.ReportedTimberDeck(hidden,0)==map.Survey) &&
                RidgeMap.ReportedTimberDeck(hidden,field)==null,"Unreported bridge disclosed by root trim");
            reports[field]=new RidgePassage{Builder=1,Y=y,FarY=far,Open=true};
            Require(RidgeMap.ReportedTimberDeck(View(),field)==null,"A pending reservation cleared roots");
            reports[field].Built=true;
            reports[field].LastSeen=-1;
            Require(RidgeMap.ReportedTimberDeck(View(),field)==null,"A never-observed field deck cleared roots");
            reports[field].LastSeen=1;
            Require(RidgeMap.ReportedTimberDeck(View(),field)==joined,"Reported deck failed to seat");
            reports[field].FarY++;
            Require(RidgeMap.ReportedTimberDeck(View(),field)==null,"Mismatched hidden landing disclosed");
            return mixed;
        }

        private static void ReliefBearingChecks()
        {
            const int pitch=RidgeMap.ReliefPitch;
            bool mixed=DeckTimberChecks(RidgeMap.Reference.ForDeployment());
            foreach(bool compact in new[]{false,true})
            {
                var map=RidgeMap.Generate(68231,compact).WithSites(Array.Empty<RidgeSite>());
                SoilAndTimberChecks(map);
                mixed|=DeckTimberChecks(map);
                ReliefLipCheck(map);
                var sea=map.Coast!;
                var grid=map.ReliefSurface;
                bool missedCoast=false;
                foreach(int pad in map.Homelands)
                {
                    var plan=RidgeHomestead.Opening(map,0,pad,RidgeConfig.Standard);
                    Require(plan.Allowed && map.Fits(plan.Site) && plan.Site.Foundation(map).Supported,
                        $"Lost surveyed home on {map.Code}, pad {pad}");
                }
                for(int seat=0;seat<RidgeMap.Banks;seat++)
                {
                    int sign=seat==0 ? -1 : 1;
                    int peak=-1,x=0,y=0;
                    for(int j=0;j<=(grid.Bottom-grid.Top)/pitch;j++)
                    for(int i=0;i<=(grid.Right-grid.Left)/pitch;i++)
                    {
                        int px=grid.Left+i*pitch;
                        if((px-OriginX)*sign<=0 || grid.Height(i,j)<=peak) continue;
                        peak=grid.Height(i,j); x=px; y=grid.Top+j*pitch;
                    }
                    var crest=new RidgeSite(-2,seat,Hull.Base,x+pitch,y-pitch,5*pitch,4*pitch,437);
                    bool missed=map.Grade(crest.X,crest.Y)<peak;
                    foreach(int dx in new[]{-crest.LocalHalfX,crest.LocalHalfX})
                    foreach(int dy in new[]{-crest.LocalHalfY,crest.LocalHalfY})
                    {
                        var p=crest.ToWorld(dx,dy);
                        missed&=map.Grade(p.X,p.Y)<peak;
                    }
                    Require(missed && crest.Grade(map).High==peak,
                        $"Interior crest lost on {map.Code}, bank {seat}, at {x},{y} expected {peak}");
                    var hall=new RidgeSite(1,seat,Hull.Hall,x+pitch,y-pitch,1325);
                    var bearing=ClippedBearing(map,hall);
                    Require(bearing.High==peak && hall.Grade(map)==bearing,
                        $"Rotated hall on {map.Code}, bank {seat}, missed the surveyed crest");
                    foreach(int dx in new[]{-hall.LocalHalfX,hall.LocalHalfX})
                    foreach(int dy in new[]{-hall.LocalHalfY,hall.LocalHalfY})
                    {
                        var p=hall.ToWorld(dx,dy);
                        Require(map.Grade(p.X,p.Y)<peak,
                            "A four-corner estimate must miss this foundation's highest point");
                    }
                    foreach(int heading in new[]{0,437,900,1337})
                    {
                        var lot=new RidgeSite(-2,seat,Hull.Base,x+3*pitch,y-pitch,pitch*4,pitch*2,heading);
                        var expected=ClippedBearing(map,lot);
                        var actual=lot.Grade(map);
                        Require(actual==expected,$"Rotated relief on {map.Code}, bank {seat}, heading {heading}: {actual} vs {expected}");
                    }
                    // This narrow support stays inside one cell. A
                    // diagonal crossing is its only possible mesh edge.
                    var narrow=new RidgeSite(-2,seat,Hull.Depot,x+pitch/2,y+pitch/2,pitch/4,pitch/8,437);
                    Require(narrow.Grade(map)==ClippedBearing(map,narrow),
                        $"Missed the interior diagonal on {map.Code}, bank {seat}, cell {x},{y}");
                    missedCoast|=ReliefCoastPlate(map,seat,true);
                    missedCoast|=ReliefCoastPlate(map,seat,false);
                    int side=OriginX+sign*sea.SideStart;
                    var seam=new RidgeSite(-2,seat,Hull.Base,side,map.ShelfTop,pitch,pitch,450);
                    var join=seam.Grade(map);
                    int low=int.MaxValue,high=int.MinValue;
                    for(int i=-pitch;i<=pitch;i++)
                    {
                        int a=sea.DryGrade(side+i,map.ShelfTop),b=sea.DryGrade(side,map.ShelfTop+i);
                        low=Math.Min(low,Math.Min(a,b)); high=Math.Max(high,Math.Max(a,b));
                    }
                    Require(low<high && join.Low<=low && join.High>=high,
                        $"Rear and north seam mismatch on {map.Code}, bank {seat}: {join} missed {low}..{high}");
                    // Use the physical return, including local cuts. The
                    // edge and all interior vertices contribute to support.
                    bool rejected=false;
                    for(int t=map.ShelfTop+pitch;t<=map.Bottom-pitch && !rejected;t+=4*pitch)
                    for(int run=sea.MaximumSideEnd-sea.SideStart;run>=2*pitch;run-=pitch)
                    {
                        int span=run/2;
                        var steep=new RidgeSite(-2,seat,Hull.Base,side+sign*span,t,span,pitch);
                        if(sea.OverlapsWater(steep)) continue;
                        var footing=steep.Foundation(map);
                        if(footing.Supported) break;
                        int l=steep.X-span,r=steep.X+span;
                        var bounds=sea.DryBounds(l,t-pitch,r,t+pitch);
                        Require(footing.Low==bounds.Low && footing.High==bounds.High && !map.Fits(steep),
                            $"Unsupported return slope accepted on {map.Code}, bank {seat}");
                        rejected=true;
                        break;
                    }
                    Require(rejected,$"No unsupported coastal slope on {map.Code}, bank {seat}");
                }
                Require(missedCoast,$"No control on {map.Code} rejected the four-corner coast estimate");
            }
            Require(mixed,"No legal field landing seated a standing tree while retaining an adjacent one");
        }

        // Pure geometry cases. No gameplay, fog, payments or deployment are
        // substituted here. The ordering and actor tests cover those layers.
        internal static void ScaleGeometryChecks()
        {
            var map=RidgeMap.Reference.WithSites(Array.Empty<RidgeSite>());
            var (x,y)=OpenBearingPatch(map);
            HeadingChecks(map);
            ReliefBearingChecks();
            var home=new RidgeSite(1,0,Hull.Base,x,y);
            var tower=new RidgeSite(2,0,Hull.Tower,x,y);
            var size=RidgeScale.Site(Hull.Base);
            Require(home.LocalHalfX==size.HalfX && home.LocalHalfY==size.HalfY &&
                map.Margin==RidgeMap.Reference.Margin && map.Top==RidgeMap.Reference.Top &&
                map.Bottom==RidgeMap.Reference.Bottom,"Scaled site dimensions and unchanged survey");
            Require(home.Blocks(x+size.HalfX+Clearance,y+size.HalfY) &&
                !home.Blocks(x+size.HalfX+Clearance+1,y+size.HalfY),
                "Home clearance must include exactly the occupied boundary");
            Require(!map.Fits(new RidgeSite(3,0,Hull.Base,int.MaxValue,int.MinValue,35)),
                "Off-map order rejected without integer overflow");
            bool invalid=false;
            try { _=new RidgeSite(1,0,Hull.Base,x,y,3600); }
            catch (ArgumentOutOfRangeException) { invalid=true; }
            Require(invalid,"Reject malformed heading");

            foreach (int seat in new[]{0,1})
            foreach (var kind in new[]{Hull.Base,Hull.Tower,Hull.Depot,Hull.Hall})
            {
                var axis=new RidgeSite(1,seat,kind,0,0);
                foreach (int heading in new[]{0,1,137,450,899,900,1427,1800,2300,2700,3599})
                {
                    var site=new RidgeSite(1,seat,kind,x,y,heading);
                    void Rotates((int X,int Y) local,(int X,int Y) actual)
                    {
                        var expected=site.ToWorld(local.X,local.Y);
                        Require(expected==actual,"Every service position follows the same local rotation");
                        var p=site.ToLocal(actual.X,actual.Y);
                        Require(Math.Abs(p.X-local.X)<=.71 && Math.Abs(p.Y-local.Y)<=.71,
                            "Round-trip to the nearest world millimetre");
                    }
                    for (int i=0;i<RidgeSite.Faces;i++)
                    {
                        Rotates(axis.Approach(i),site.Approach(i));
                        Rotates(axis.Exit(i),site.Exit(i));
                        Rotates(axis.ExitAt(i,3500),site.ExitAt(i,3500));
                        var p=site.Exit(i);
                        Require(!site.Blocks(p.X,p.Y) && Math.Abs(site.Distance(p.X,p.Y)-RidgeScale.Service(Hull.Worker))<.71,
                            "Turning clearance must leave all ordinary service stands usable");
                    }
                    for (int i=0;i<SlotCount;i++)
                    {
                        Rotates(axis.Delivery(i,false),site.Delivery(i,false));
                        Rotates(axis.Delivery(i,true),site.Delivery(i,true));
                    }
                    for (int i=0;i<BerthCount;i++) Rotates(axis.Muster(i),site.Muster(i));
                    var outer=site.ToWorld(site.LocalHalfX+3000,0);
                    var near=site.Nearest(outer.X,outer.Y);
                    Require(site.Contains(near.X,near.Y) && Math.Abs(site.Distance(outer.X,outer.Y)-3000)<.71,
                        "Nearest rotated facade is on the body");
                }
            }

            var axisTower=new RidgeSite(2,0,Hull.Tower,x+home.HalfX+tower.HalfX,y);
            var intruding=new RidgeSite(2,0,Hull.Tower,axisTower.X-1,y);
            Require(!home.Overlaps(axisTower) && !axisTower.Overlaps(home) && home.Overlaps(intruding) &&
                !home.OverlapsBox(x+home.HalfX,y,x+home.HalfX+1,y+1) &&
                home.OverlapsBox(x+home.HalfX-1,y,x+home.HalfX,y+1),
                "Flush is legal and a one millimetre incursion is physical overlap");
            Require(!home.Blocks(x+home.HalfX+1000,y+home.HalfY+1000) &&
                home.Blocks(x+home.HalfX+800,y+home.HalfY+800),
                "Turning clearance follows a circular corner");
            var angled=new RidgeSite(1,0,Hull.Base,x,y,450);
            var free=angled.ToWorld(0,-angled.LocalHalfY-2400);
            var small=new RidgeSite(-2,1,Hull.Depot,free.X,free.Y,800,1500,316);
            var touch=angled.ToWorld(0,-angled.LocalHalfY-1100);
            var solid=new RidgeSite(-2,1,Hull.Depot,touch.X,touch.Y,800,1500,316);
            Require(!angled.Contains(free.X,free.Y) && !angled.Overlaps(small) && !small.Overlaps(angled) &&
                solid.Overlaps(angled) && angled.Overlaps(solid),"Rotated bodies separate on their local axes");
            var occupied=map.WithSites(new[]{angled});
            Require(occupied.Fits(small) && !occupied.Fits(solid) &&
                !occupied.Blocked(free.X,free.Y) && occupied.Blocked(touch.X,touch.Y),
                "No invisible rectangle around a diagonal building");
            var support=map.WithSites(Array.Empty<RidgeSite>(),new[]{angled});
            Require(support.Fits(small) && !support.Fits(solid) && !support.Blocked(free.X,free.Y) &&
                support.Blocked(touch.X,touch.Y),"Rotated equipment blocks its own body");
            var mirror=occupied.WithSites(new[]{new RidgeSite(1,0,Hull.Base,x,y,3150)});
            Require(!ReferenceEquals(occupied,mirror) && mirror.Structures[0].Heading==3150 &&
                mirror.Blocked(free.X,free.Y) && !occupied.Blocked(free.X,free.Y),
                "Equal broad-phase bounds do not alias different orientations");

            var from=angled.ToWorld(-14000,0);
            var to=angled.ToWorld(14000,0);
            var face=angled.Nearest(from.X,from.Y);
            var far=angled.Nearest(to.X,to.Y);
            Require(occupied.Visible(from.X,from.Y,face.X,face.Y) &&
                !occupied.Visible(from.X,from.Y,far.X,far.Y) && !occupied.Visible(from.X,from.Y,to.X,to.Y) &&
                occupied.Visible(from.X,from.Y,x,y),"Only the near facade and owner centre are exposed");
            var a=angled.ToWorld(-3500,-angled.LocalHalfY-1350);
            var b=angled.ToWorld(3500,-angled.LocalHalfY-1350);
            Require(occupied.Visible(a.X,a.Y,b.X,b.Y) && occupied.Clear(a.X,a.Y,b.X,b.Y) &&
                occupied.Route(a.X,a.Y,b.X,b.Y)?.Count==1,"An angled walkable strip inside the bounding box");
            var laneA=angled.ToWorld(-4500,-angled.LocalHalfY-2300);
            var laneB=angled.ToWorld(4500,-angled.LocalHalfY-2300);
            Require(!angled.IntersectsPath(laneA.X,laneA.Y,laneB.X,laneB.Y,500,2000,false) &&
                angled.IntersectsPath(laneA.X,laneA.Y,laneB.X,laneB.Y,500,3000,false),
                "The full width and length of an aligned convoy must clear an oblique wall");
            foreach (var layer in new[]{occupied,support})
            {
                Require(!layer.Clear(from.X,from.Y,to.X,to.Y),"Movement cannot cut through a wall");
                var path=layer.Route(from.X,from.Y,to.X,to.Y);
                Require(path!=null && path.Count>1,"Find a route around the true corners");
                var at=from;
                foreach (var next in path!)
                {
                    Require(layer.Clear(at.X,at.Y,next.X,next.Y),"Every planned leg physically clears the site");
                    at=next;
                }
                Require(at==to,"Path retains the exact goal");
            }

            var north=new RidgeSite(3,0,Hull.Base,x,y-home.HalfY*2);
            var south=new RidgeSite(4,0,Hull.Base,x,y+home.HalfY*2);
            var west=new RidgeSite(5,0,Hull.Tower,x-home.HalfX-tower.HalfX,y);
            var ring=new[]{north,south,west,axisTower};
            var sealedMap=map.WithSites(ring);
            Require(Array.TrueForAll(ring,map.Fits) && sealedMap.Fits(home),
                "Permit a real four-sided seal without a strategic route reservation");
            int goal=axisTower.X+tower.HalfX+2500;
            Require(sealedMap.Route(x,y,goal,y)==null,"An enclosed mover stays enclosed");
            var built=map.WithSites(new[]{north,south,west,axisTower,home});
            for (int i=0;i<RidgeSite.ExitCount;i++)
            {
                var door=home.Exit(i);
                Require(built.Blocked(door.X,door.Y),"Sealed producer has no substitute exit");
            }
            var reopened=map.WithSites(new[]{north,south,west});
            Require(reopened.Route(x,y,goal,y)?.Count==1 && sealedMap.Route(x,y,goal,y)==null,
                "Removal opens the route without mutating the earlier snapshot");
            var left=new RidgeSite(-4,0,Hull.Base,x-2200,north.Y,5400,north.HalfY,0);
            var right=new RidgeSite(-5,0,Hull.Base,x+7400,north.Y,1400,north.HalfY,0);
            var opening=map.WithSites(new[]{south,west,axisTower,home},new[]{left,right});
            Require(Enumerable.Range(0,RidgeSite.Faces).Select(home.Approach).All(p=>opening.Blocked(p.X,p.Y)),
                "The service opening must miss every original stand");
            Require(!home.WorkFrontage(built).Any() && home.WorkFrontage(opening).Any(p=>
                p.X>x+4350 && p.X<x+4850 && p.Y==y-home.HalfY-RidgeScale.Service(Hull.Worker) &&
                opening.Clear(p.X,p.Y,p.X,y-home.HalfY*4)),
                "Find the remaining half-metre of usable frontage, and respect a complete seal");

            EarthworkChecks(map);
        }

        // Keep the staged routing controls independent of any particular
        // site's hills and trees. The ring extends three base half-depths
        // from its centre, plus the worker's outside clearance.
        private static (int X,int Y) OpenBearingPatch(RidgeMap map)
        {
            var size=map.Scale.Site(Hull.Base);
            int half=3*Math.Max(size.HalfX,size.HalfY)+map.Scale.Service(Hull.Worker);
            const int pitch=RidgeMap.ReliefPitch;
            for(int y=map.Bottom-half;y>map.ShelfTop+half;y-=4*pitch)
            for(int x=OriginX+Bank+half;x<OriginX+map.LandMargin-half;x+=4*pitch)
            {
                var area=new RidgeSite(-2,1,Hull.Base,x,y,half,half);
                if(!map.SiteObstaclesClear(area) || map.BridgeOverlap(area)) continue;
                // Each building levels its own footprint. A neighbourhood
                // can slope substantially and still support the whole ring.
                bool Bears(Hull kind,int dx,int dy,int heading=0) =>
                    new RidgeSite(1,1,kind,x+dx,y+dy,heading).Foundation(map).Supported;
                int side=size.HalfX+map.Scale.Site(Hull.Tower).HalfX;
                if(Bears(Hull.Base,0,0) && Bears(Hull.Base,0,0,450) &&
                    Bears(Hull.Base,0,-2*size.HalfY) && Bears(Hull.Base,0,2*size.HalfY) &&
                    Bears(Hull.Tower,-side,0) && Bears(Hull.Tower,side,0))
                    return (x,y);
            }
            throw new InvalidOperationException($"No unobstructed bearing patch on {map.Code}");
        }

        // Find the controls from measured ground on this survey. Neither
        // a prescribed ramp nor a fixed elevation is a terrain requirement.
        private static void EarthworkChecks(RidgeMap map)
        {
            const int pitch=RidgeMap.ReliefPitch;
            bool supported=false,deep=false,blocked=false;
            for(int bank=0;bank<RidgeMap.Banks && !blocked;bank++)
            for(int i=0;i<map.GroveCount && !blocked;i++)
            foreach(var body in map.GroveBodies(bank,i))
            {
                var lot=new RidgeSite(1,bank,Hull.Base,body.X,body.Y,450);
                if(!lot.Foundation(map).Supported) continue;
                Require(!map.SiteObstaclesClear(lot) && !map.Fits(lot),
                    "A supported bearing plate cannot erase a stand of trees");
                blocked=true;
                break;
            }
            const int half=10*pitch;
            for(int t=map.ShelfTop+half;t<map.Bottom-half && !(supported && deep);t+=4*pitch)
            for(int r=Bank+half;r<map.LandMargin-half && !(supported && deep);r+=4*pitch)
            {
                int x=OriginX+r;
                int floor=map.Grade(x,t);
                if(!deep && Math.Abs(map.Grade(x+half,t)-floor)>RidgeSite.MaxRetainingDepth)
                {
                    var large=new RidgeSite(-2,1,Hull.Base,x,t,half,5*pitch/2);
                    Require(!large.Foundation(map).Supported && !map.Fits(large),
                        "Earthwork deeper than a retaining step was accepted");
                    deep=true;
                }
                if(supported) continue;
                var site=new RidgeSite(1,1,Hull.Base,x,t,450);
                if(!map.SiteObstaclesClear(site) || map.BridgeOverlap(site)) continue;
                var grade=ClippedBearing(map,site);
                int cut=grade.High-floor,fill=floor-grade.Low;
                if(cut<=0 || fill<=0 || cut+fill<=RidgeSite.MaxRelief ||
                    Math.Max(cut,fill)>RidgeSite.MaxRelief) continue;
                var foundation=site.Foundation(map);
                Require(foundation.Supported && foundation.Floor==floor && foundation.Cut==cut &&
                    foundation.Fill==fill && map.Fits(site),
                    $"Sloped bearing mismatch at {x},{t}, expected floor {floor}, cut {cut}, fill {fill}");
                supported=true;
            }
            Require(supported && deep && blocked,
                $"Missing survey controls on {map.Code}: cut and fill {supported}, too deep {deep}, obstruction {blocked}");
        }
    }
}
