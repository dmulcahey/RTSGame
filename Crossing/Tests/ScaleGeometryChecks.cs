#nullable enable
using System;
using System.Linq;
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

        // Pure geometry cases. No gameplay, fog, payments or deployment are
        // substituted here. The ordering and actor tests cover those layers.
        internal static void ScaleGeometryChecks()
        {
            const int x=OriginX+186000,y=-17500;
            var map=RidgeMap.Reference.AtScale().WithSites(Array.Empty<RidgeSite>());
            HeadingChecks(map);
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
