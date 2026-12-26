#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // A rounded site axis can lose a millimetre of swept clearance.
        // Exhaust the wire domain with the original scalar expressions. The
        // second pass reads the same rows in reverse after a profile change.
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
                    var site=new RidgeSite(true,1,0,kind,0,0,heading,profile);
                    Require(site.HalfX==Math.Ceiling(Math.Abs(rc)*shape.HalfX+Math.Abs(rs)*shape.HalfY) &&
                        site.HalfY==Math.Ceiling(Math.Abs(rs)*shape.HalfX+Math.Abs(rc)*shape.HalfY),
                        "Rotated footprint used the wrong profile or projection");
                    var pier=new ShoreSite(0,0,1,0,0,true,heading,profile);
                    Require(pier.Along(1,0)==rs && pier.Along(0,1)==-rc,
                        "Pier should use the site basis");
                    var sweep=RidgeConvoy.SweepBody(kind,0,0,shape.Depth,0,heading,profile);
                    Require(sweep.LocalHalfX==RidgeConvoy.Half(shape.Width)+Math.Ceiling(Math.Abs(shape.Depth*c)*.5) &&
                        sweep.LocalHalfY==RidgeConvoy.Half(shape.Depth)+Math.Ceiling(Math.Abs(shape.Depth*s)*.5),
                        "Translation must project with the unrounded basis");
                }
            }
            Compare(map.Scale,false);
            Compare(map.Scale.With(new RidgeScaleEdit(size.Key,width:size.Width+2)),true);
            var east=RidgeConvoy.SweepBody(kind,0,0,size.Depth,0,turn/4,map.Scale);
            Require(east.LocalHalfX==RidgeConvoy.Half(size.Width)+1 &&
                RidgeHeading.At(turn/4).SiteCos==0,"Snapping the raw cardinal cosine loses swept clearance");
            var natural=new ShoreSite(0,0,-1,0,0,true);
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
                    int z=(int)Math.Floor(p.Z+.5);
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
                var stand=new RidgeSite(-2,0,Hull.Depot,edge+pitch/2,y+pitch+map.Scale.Service(Hull.Worker),
                    2*pitch,pitch,0,true);
                Require(map.ExposedFrontage(stand).Any(p=>p.X==edge && p.Y==y) &&
                    map.Clear(dryX-direction,y,dryX,y) && !map.Clear(dryX-direction,y,dryX+direction,y),
                    $"Worker frontage on {map.Code} at {edge},{y}, last dry X {dryX}, blocked X {dryX+direction}");
                bool across=Math.Abs(dy)>Math.Abs(dx);
                foreach(int heading in new[]{1,437,450,1337,2750,150,3461})
                {
                    RidgeSite At(int step) => new RidgeSite(-2,0,Hull.Depot,
                        x-(across ? Math.Sign(dy)*step : 0),y+(across ? 0 : Math.Sign(dx)*step),
                        pitch/8,pitch/6,heading,true);
                    int wet=0,dry=pitch/2;
                    if(!sea.OverlapsWater(At(wet)) || sea.OverlapsWater(At(dry))) continue;
                    while(dry-wet>1)
                    {
                        int mid=(wet+dry)/2;
                        if(sea.OverlapsWater(At(mid))) wet=mid; else dry=mid;
                    }
                    var lot=At(dry);
                    if(!map.SiteObstaclesClear(lot)) continue;
                    foreach(int u in new[]{-lot.LocalHalfX,lot.LocalHalfX})
                    foreach(int v in new[]{-lot.LocalHalfY,lot.LocalHalfY})
                    {
                        var corner=lot.ToWorld(u,v);
                        if(!sea.Wet(corner.X,corner.Y)) continue;
                        var footing=lot.Foundation(map);
                        Require(footing.Low==RidgeCoast.BankHeight && footing.High==RidgeCoast.BankHeight &&
                            map.Fits(lot) && !map.Fits(At(wet)),
                            $"Rounded a legal lip into water on {map.Code} at {x},{y}, heading {heading}");
                        return;
                    }
                }
            }
            throw new InvalidOperationException("No near-tangent dry control on "+map.Code);
        }

        // Staged bearing checks on dry coastal faces. The coast falls
        // seaward. Scan the two long faces at every wire mm so no bound
        // or monotonicity assumption along a seam enters the oracle.
        private static bool ReliefCoastPlate(RidgeMap map,int seat,bool rear)
        {
            const int pitch=RidgeMap.ReliefPitch,half=2*pitch;
            var sea=map.Coast!;
            int sign=seat==0 ? -1 : 1;
            int distance=(rear ? sea.MaximumSideEnd-sea.SideStart : sea.MaximumNorthSlope)/2;
            int near=distance-pitch,far=distance+pitch;
            (int X,int Y) At(int t,int d) => rear
                ? (OriginX+sign*(sea.SideStart+d),t) : (OriginX+sign*t,map.ShelfTop-d);
            int Height(int t,int d)
            {
                var p=At(t,d);
                return sea.DryGrade(p.X,p.Y);
            }
            int first=(rear ? map.ShelfTop : Bank)+half,last=(rear ? map.Bottom : sea.SideStart)-half;
            int station=first,miss=int.MinValue;
            for(int t=first;t<=last;t+=pitch)
            {
                int high=Height(t,near)-Math.Max(Height(t-half,near),Height(t+half,near));
                int low=Math.Min(Height(t-half,far),Height(t+half,far))-Height(t,far);
                int difference=Math.Max(high,low);
                if(difference>miss) { station=t; miss=difference; }
            }
            var centre=At(station,distance);
            var lot=new RidgeSite(-2,seat,Hull.Base,centre.X,centre.Y,rear ? pitch : half,rear ? half : pitch,0,true);
            int lo=int.MaxValue,hi=int.MinValue;
            for(int t=station-half;t<=station+half;t++)
            {
                lo=Math.Min(lo,Height(t,far));
                hi=Math.Max(hi,Height(t,near));
            }
            var actual=lot.Grade(map);
            Require(!sea.OverlapsWater(lot) && actual==(lo,hi),
                $"Coast bearing {map.Code} at {centre}: expected {lo}..{hi}, found {actual}");

            // On a 45-degree square the unrounded perimeter has constant
            // Manhattan radius. Its rounded samples occupy just the two
            // adjoining integer rings, clipped at the axial tips.
            var diamond=new RidgeSite(-2,seat,Hull.Depot,centre.X,centre.Y,pitch,pitch,450,true);
            double radius=Math.Sqrt(2)*pitch;
            int tip=(int)Math.Round(radius);
            lo=int.MaxValue; hi=int.MinValue;
            for(int ring=(int)radius;ring<=Math.Ceiling(radius);ring++)
            for(int x=-tip;x<=tip;x++)
            {
                int y=ring-Math.Abs(x);
                if(y<0 || y>tip) continue;
                int a=sea.DryGrade(centre.X+x,centre.Y+y),b=sea.DryGrade(centre.X+x,centre.Y-y);
                lo=Math.Min(lo,Math.Min(a,b)); hi=Math.Max(hi,Math.Max(a,b));
            }
            actual=diamond.Grade(map);
            Require(!sea.OverlapsWater(diamond) && actual==(lo,hi),
                $"Rotated coast bearing {map.Code} at {centre}: expected {lo}..{hi}, found {actual}");
            return miss>0;
        }

        private static void ReliefBearingChecks()
        {
            const int pitch=RidgeMap.ReliefPitch;
            foreach(bool compact in new[]{false,true})
            {
                var map=RidgeMap.Generate(68231,compact).WithFrontier(true,true).WithCoast().WithRelief()
                    .AtScale().WithSites(Array.Empty<RidgeSite>());
                ReliefLipCheck(map);
                var sea=map.Coast!;
                var grid=map.ReliefSurface;
                bool missedCoast=false;
                for(int seat=0;seat<RidgeMap.Banks;seat++)
                {
                    int sign=seat==0 ? -1 : 1;
                    var plan=RidgeHomestead.Suggest(map,seat,Candidate(seat,0),RidgeConfig.Standard);
                    Require(plan.Allowed && map.Fits(plan.Site) && plan.Site.Foundation(map).Supported,
                        $"Lost surveyed home on {map.Code}, bank {seat}");
                    int peak=-1,x=0,y=0;
                    for(int j=0;j<=(grid.Bottom-grid.Top)/pitch;j++)
                    for(int i=0;i<=(grid.Right-grid.Left)/pitch;i++)
                    {
                        int px=grid.Left+i*pitch;
                        if((px-OriginX)*sign<=0 || grid.Height(i,j)<=peak) continue;
                        peak=grid.Height(i,j); x=px; y=grid.Top+j*pitch;
                    }
                    var crest=new RidgeSite(-2,seat,Hull.Base,x+pitch,y-pitch,5*pitch,4*pitch,437,true);
                    bool missed=map.Grade(crest.X,crest.Y)<peak;
                    foreach(int dx in new[]{-crest.LocalHalfX,crest.LocalHalfX})
                    foreach(int dy in new[]{-crest.LocalHalfY,crest.LocalHalfY})
                    {
                        var p=crest.ToWorld(dx,dy);
                        missed&=map.Grade(p.X,p.Y)<peak;
                    }
                    Require(missed && crest.Grade(map).High==peak,
                        $"Interior crest lost on {map.Code}, bank {seat}, at {x},{y} expected {peak}");
                    foreach(int heading in new[]{0,437,900,1337})
                    {
                        var lot=new RidgeSite(-2,seat,Hull.Base,x+3*pitch,y-pitch,pitch*4,pitch*2,heading,true);
                        var expected=ClippedBearing(map,lot);
                        var actual=lot.Grade(map);
                        Require(actual==expected,$"Rotated relief on {map.Code}, bank {seat}, heading {heading}: {actual} vs {expected}");
                    }
                    // This narrow support stays inside one cell. A
                    // diagonal crossing is its only possible mesh edge.
                    var narrow=new RidgeSite(-2,seat,Hull.Depot,x+pitch/2,y+pitch/2,pitch/4,pitch/8,437,true);
                    Require(narrow.Grade(map)==ClippedBearing(map,narrow),
                        $"Missed the interior diagonal on {map.Code}, bank {seat}, cell {x},{y}");
                    missedCoast|=ReliefCoastPlate(map,seat,true);
                    missedCoast|=ReliefCoastPlate(map,seat,false);
                    int side=OriginX+sign*sea.SideStart;
                    var seam=new RidgeSite(-2,seat,Hull.Base,side,map.ShelfTop,pitch,pitch,450,true);
                    Require(seam.Grade(map).High==map.Grade(side,map.ShelfTop) &&
                        seam.Grade(map).Low<map.Grade(side,map.ShelfTop),
                        $"Rear and north seam mismatch on {map.Code}, bank {seat}");
                    // Round an odd run outwards, so the far edge reaches
                    // the actual toe on this bank at the surveyed station.
                    int toe=sea.SideToe(side,map.MainY);
                    int span=(toe-sea.SideStart+1)/2;
                    var steep=new RidgeSite(-2,seat,Hull.Base,side+sign*span,map.MainY,span,pitch,0,true);
                    var footing=steep.Foundation(map);
                    int highest=int.MinValue;
                    for(int t=map.MainY-pitch;t<=map.MainY+pitch;t++)
                        highest=Math.Max(highest,sea.DryGrade(side,t));
                    Require(!sea.OverlapsWater(steep) && map.Grade(OriginX+sign*toe,map.MainY)==RidgeCoast.BankHeight &&
                        footing.Low==RidgeCoast.BankHeight && footing.High==highest &&
                        !footing.Supported && !map.Fits(steep),$"Unsupported return slope accepted on {map.Code}, bank {seat}");
                }
                Require(missedCoast,$"No control on {map.Code} rejected the four-corner coast estimate");
            }
        }

        // Pure geometry cases. No gameplay, fog, payments or deployment are
        // substituted here. The ordering and actor tests cover those layers.
        internal static void ScaleGeometryChecks()
        {
            const int x=OriginX+186000,y=-17500;
            var map=RidgeMap.Reference.AtScale().WithSites(Array.Empty<RidgeSite>());
            HeadingChecks(map);
            ReliefBearingChecks();
            var home=new RidgeSite(true,1,0,Hull.Base,x,y);
            var tower=new RidgeSite(true,2,0,Hull.Tower,x,y);
            var size=RidgeScale.Site(Hull.Base);
            Require(home.LocalHalfX==size.HalfX && home.LocalHalfY==size.HalfY &&
                map.Margin==RidgeMap.Reference.Margin && map.Top==RidgeMap.Reference.Top &&
                map.Bottom==RidgeMap.Reference.Bottom,"Scaled site dimensions and unchanged survey");
            var legacy=new RidgeSite(1,0,Hull.Base,x,y);
            Require(legacy.HalfX==PadHalfX && legacy.HalfY==PadHalfZ &&
                legacy.Blocks(x+PadHalfX+Clearance,y+PadHalfZ+Clearance),
                "Historical fixture retains the original home and square clearance");
            Require(!map.Fits(new RidgeSite(true,3,0,Hull.Base,int.MaxValue,int.MinValue,35)),
                "Off-map order rejected without integer overflow");
            bool invalid=false;
            try { _=new RidgeSite(true,1,0,Hull.Base,x,y,3600); }
            catch (ArgumentOutOfRangeException) { invalid=true; }
            Require(invalid,"Reject malformed heading");

            foreach (int seat in new[]{0,1})
            foreach (var kind in new[]{Hull.Base,Hull.Tower,Hull.Depot,Hull.Hall})
            {
                var axis=new RidgeSite(true,1,seat,kind,0,0);
                foreach (int heading in new[]{0,1,137,450,899,900,1427,1800,2300,2700,3599})
                {
                    var site=new RidgeSite(true,1,seat,kind,x,y,heading);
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

            var axisTower=new RidgeSite(true,2,0,Hull.Tower,x+home.HalfX+tower.HalfX,y);
            var intruding=new RidgeSite(true,2,0,Hull.Tower,axisTower.X-1,y);
            Require(!home.Overlaps(axisTower) && !axisTower.Overlaps(home) && home.Overlaps(intruding) &&
                !home.OverlapsBox(x+home.HalfX,y,x+home.HalfX+1,y+1) &&
                home.OverlapsBox(x+home.HalfX-1,y,x+home.HalfX,y+1),
                "Flush is legal and a one millimetre incursion is physical overlap");
            Require(!home.Blocks(x+home.HalfX+1000,y+home.HalfY+1000) &&
                home.Blocks(x+home.HalfX+800,y+home.HalfY+800),
                "Turning clearance follows a circular corner");
            var angled=new RidgeSite(true,1,0,Hull.Base,x,y,450);
            var free=angled.ToWorld(0,-angled.LocalHalfY-2400);
            var small=new RidgeSite(-2,1,Hull.Depot,free.X,free.Y,800,1500,316,true);
            var touch=angled.ToWorld(0,-angled.LocalHalfY-1100);
            var solid=new RidgeSite(-2,1,Hull.Depot,touch.X,touch.Y,800,1500,316,true);
            Require(!angled.Contains(free.X,free.Y) && !angled.Overlaps(small) && !small.Overlaps(angled) &&
                solid.Overlaps(angled) && angled.Overlaps(solid),"Rotated bodies separate on their local axes");
            var occupied=map.WithSites(new[]{angled});
            Require(occupied.Fits(small) && !occupied.Fits(solid) &&
                !occupied.Blocked(free.X,free.Y) && occupied.Blocked(touch.X,touch.Y),
                "No invisible rectangle around a diagonal building");
            var support=map.WithSites(Array.Empty<RidgeSite>(),new[]{angled});
            Require(support.Fits(small) && !support.Fits(solid) && !support.Blocked(free.X,free.Y) &&
                support.Blocked(touch.X,touch.Y),"Rotated equipment blocks its own body");
            var mirror=occupied.WithSites(new[]{new RidgeSite(true,1,0,Hull.Base,x,y,3150)});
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

            var north=new RidgeSite(true,3,0,Hull.Base,x,y-home.HalfY*2);
            var south=new RidgeSite(true,4,0,Hull.Base,x,y+home.HalfY*2);
            var west=new RidgeSite(true,5,0,Hull.Tower,x-home.HalfX-tower.HalfX,y);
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
            var left=new RidgeSite(-4,0,Hull.Base,x-2200,north.Y,5400,north.HalfY,0,true);
            var right=new RidgeSite(-5,0,Hull.Base,x+7400,north.Y,1400,north.HalfY,0,true);
            var opening=map.WithSites(new[]{south,west,axisTower,home},new[]{left,right});
            Require(Enumerable.Range(0,RidgeSite.Faces).Select(home.Approach).All(p=>opening.Blocked(p.X,p.Y)),
                "The service opening must miss every original stand");
            Require(!home.WorkFrontage(built).Any() && home.WorkFrontage(opening).Any(p=>
                p.X>x+4350 && p.X<x+4850 && p.Y==y-home.HalfY-RidgeScale.Service(Hull.Worker) &&
                opening.Clear(p.X,p.Y,p.X,y-home.HalfY*4)),
                "Find the remaining half-metre of usable frontage, and respect a complete seal");

            int slope=OriginX+(OuterToe+OuterCrest)/2;
            var sloping=new RidgeSite(true,1,0,Hull.Base,slope,10000,450);
            var foundation=sloping.Foundation(map);
            Require(foundation.Supported && foundation.High-foundation.Low>RidgeSite.MaxRelief &&
                foundation.Cut==foundation.High-foundation.Floor &&
                foundation.Fill==foundation.Floor-foundation.Low &&
                foundation.Floor==map.Grade(sloping.X,sloping.Y) && map.Fits(sloping),
                "A sloped site has local bearing support with real cut and fill");
            var obstructed=new RidgeSite(true,1,0,Hull.Base,slope,-24000,450);
            Require(obstructed.Foundation(map).Supported && !map.Fits(obstructed),
                "A bearing plate cannot remove the terrain obstruction");
            var tooDeep=new RidgeSite(-2,0,Hull.Base,slope,-24000,20000,5000,0,true);
            Require(!tooDeep.Foundation(map).Supported,"Reject earthwork exceeding the supported terrace step");
            var legacySlope=new RidgeSite(-2,0,Hull.Base,slope,-24000,8000,6000);
            Require(!legacySlope.Foundation(RidgeMap.Reference).Supported,"Preserve the historical relief limit");
            var terrace=RidgeMap.Generate(68231,true).AtScale();
            var hall=new RidgeSite(true,1,1,Hull.Hall,OriginX+170000,-67500,1325);
            int peak=hall.Grade(terrace).High;
            Require(peak==FirstRise+FinalRise,"The rotated edge crosses the upper lip of the north feeder");
            foreach (int dx in new[]{-hall.LocalHalfX,hall.LocalHalfX})
            foreach (int dy in new[]{-hall.LocalHalfY,hall.LocalHalfY})
            {
                var corner=hall.ToWorld(dx,dy);
                Require(terrace.Grade(corner.X,corner.Y)<peak,
                    "A four-corner estimate would miss this foundation's highest point");
            }
        }
    }
}
