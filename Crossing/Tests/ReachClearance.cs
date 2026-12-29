#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Independent surveyed clearances in mm. These are the minimum physical
        // dimensions in the FS-U01, FS-L01, CU-L01 and CU-U03 study. Changing
        // a production constant must not shrink its own acceptance test.
        internal static void ReachClearance()
        {
            ReliefClearance();
            var works=new HashSet<(int X,int Y)>();
            int packets=0;
            foreach(bool narrow in new[]{false,true})
                TraversalChecks(narrow ? 615 : 905595137,narrow);
            foreach(bool compact in new[]{true,false})
            for(int k=0;k<5;k++)
            {
                int seed=615+k;
                var m=RidgeMap.Generate(seed,compact);
                Require(m.Top==RidgeMap.LowestY && m.Bottom==MaxY &&
                    (m.Width,m.Height)==RidgeMap.SurveyDimensions(compact) &&
                    m.Width*1000==2*m.Margin && m.Height*1000==m.Bottom-m.Top &&
                    RidgeMap.TryBlueprint(m.Blueprint(),out var copy) &&
                    copy.Code==m.Code && copy.Blueprint()==m.Blueprint() &&
                    copy.WithPassages(0).Blueprint()==m.Blueprint(),"Survey bounds or persistent identity");
                var field=m.ForDeployment();
                var closed=field.WithPassages(0);
                for(int seat=0;seat<RidgeMap.Banks;seat++)
                {
                    CheckWorksites(m,seat);
                    works.Add(m.Campus(seat,0));
                    // Losing a crossing removes physical support even as
                    // the same land on either side remains unchanged.
                    foreach(int id in new[]{0,RidgeMap.Upstream})
                    {
                        var a=field.BridgeAnchor(id,seat);
                        var b=field.BridgeAnchor(id,1-seat);
                        // A shoe may extend into the bank (616 compact).
                        // Check the entire anchored span for steel, then
                        // sweep the actual body between its two landings.
                        var from=field.Approach(id,seat);
                        var to=field.Approach(id,1-seat);
                        Require(!closed.RiverClear(a.X,a.Y,b.X,b.Y,Clearance,Clearance) &&
                            field.RiverClear(a.X,a.Y,b.X,b.Y,Clearance,Clearance) &&
                            RidgeConvoy.Clear(field,Hull.Worker,from.X,from.Y,to.X,to.Y) &&
                            !RidgeConvoy.Clear(closed,Hull.Worker,from.X,from.Y,to.X,to.Y),
                            $"Broken/available crossing support {m.Code} deck {id} bank {seat}");
                    }
                    // Same serialized opening when only the remote home changes.
                    var receiver=new SeatReceiver();
                    byte[]? frame=null;
                    foreach(int other in new[]{0,1,2})
                    {
                        int assignment=seat==0?3*other:other;
                        var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,null,false,m,assignment, freePlacement:false);
                        var v=d.View(seat);
                        var packet=receiver.Read(v);
                        Require(v.HomeFor(1-v.Seat)<0 && v.Layout.Blueprint()==m.Blueprint() &&
                            (frame==null || frame.SequenceEqual(packet)),"Hidden selection altered public survey or opening");
                        frame=packet;
                        packets++;
                    }
                }
            }
            Require(works.Count>RidgeMap.Banks,"All generated campuses were identical");
            Console.WriteLine($"Reach geometry: {works.Count} distinct campuses, {packets} seat packets");
        }

        // The published physical dimensions stay the acceptance floor.
        // The bank now selects suitable open ground rather than reserving
        // an empty rectangular district or particular road coordinates.
        internal static void CheckWorksites(RidgeMap map,int seat)
        {
            var field=map.ForDeployment();
            var changed=field.WithPassages(0).WithClearings(1UL<<RidgeFeature.Grove(seat,0));
            RidgeSite Check(int i,string key,int width,int depth)
            {
                var p=map.Campus(seat,i);
                var size=map.Scale.Get(key);
                string label=$"{map.Code} {seat} {key} {p}";
                Require(size.Width>=width && size.Depth>=depth && p==changed.Campus(seat,i),
                    "Wrong or unstable campus "+label);
                var body=new RidgeSite(-1-seat,seat,Hull.Depot,p.X,p.Y,size.HalfX,size.HalfY,scale:map.Scale);
                Require(field.Fits(body) && !field.RiverWet(p.X,p.Y),"Unsupported works "+label);
                var foundation=body.Foundation(map);
                Require(foundation.Floor==map.Grade(p.X,p.Y) &&
                    foundation.Low==foundation.Floor-foundation.Fill && foundation.High==foundation.Floor+foundation.Cut,
                    "Inconsistent cut or fill "+label);
                int door=p.Y+size.HalfY+CampusReport.StandOff;
                // The river winds across the meridian. District access
                // is a property of the worker entrance on the right bank.
                Require(field.MainlandAccess(seat,p.X,door) && RidgeConvoy.Fits(field,Hull.Worker,p.X,door),
                    "Disconnected or blocked works entrance "+label);
                if(i<2)
                {
                    var a=CampusReport.DoorAt(field,Side.FarShore,p.X,p.Y,true);
                    var b=CampusReport.OreAt(field,p.X,p.Y);
                    Require(RidgeConvoy.Clear(field,Hull.Worker,a.X,a.Y,b.X,b.Y),"Blocked ore access "+label);
                }
                return body;
            }
            var main=Check(0,"FS-Anchored",35000,35000);
            var alternate=Check(1,"FS-Anchored",35000,35000);
            var district=Check(2,"CU-District",65000,18000);
            var service=Check(3,"CU-Service",26000,16000);
            Require(!main.Overlaps(alternate) && !district.Overlaps(service),"Overlapping works "+map.Code);
        }

        // Saving the public plan excludes the height cache. A cold reader
        // must reconstruct the same vertices without a generation seed.
        // Distinct surveys own separate caches. Seat-specific changes to
        // obstructions may share the immutable array, never the reverse.
        private static void ReliefRestore(RidgeMap map)
        {
            string blueprint=map.Blueprint();
            Require(RidgeMap.TryBlueprint(blueprint,out var cold) && !cold.SourceSeed.HasValue,
                $"{map.Code} cannot reload the public survey");
            int id=RidgeFeature.Grove(0,0);
            var cleared=map.WithClearings(1UL<<id);
            var closed=map.WithPassages(0);
            var placed=map.WithSites(Array.Empty<RidgeSite>());
            var grid=cleared.ReliefSurface; // Publish via a derived layer first.
            Require(!map.Cleared(id) && cleared.Cleared(id) && closed.OpenMask!=map.OpenMask &&
                placed.FreePlacement && ReferenceEquals(grid,map.ReliefSurface) &&
                ReferenceEquals(grid,closed.ReliefSurface) && ReferenceEquals(grid,placed.ReliefSurface) &&
                cleared.Blueprint()==blueprint && placed.Blueprint()==blueprint,
                "Private obstructions altered the public survey");
            Require(map.Resite(map.Station,map.CoverCount-1,map.Span!=0,out var thinner) &&
                thinner.CoverCount!=map.CoverCount,"Cover change refused");
            Require(map.Resite(map.Station,map.CoverCount,map.Span==0,out var changed) &&
                changed.LandMargin!=map.LandMargin && grid.Left!=changed.ReliefSurface.Left &&
                !ReferenceEquals(grid,changed.ReliefSurface),"A different district retained stale relief");
            foreach(var other in new[]{cold,thinner})
            {
                var rebuilt=other.ReliefSurface;
                Require(!ReferenceEquals(grid,rebuilt) && rebuilt.Maximum==grid.Maximum,
                    "Cold or resurveyed geometry reused a cache or changed peak height");
                for(int j=0;j<=(grid.Bottom-grid.Top)/RidgeMap.ReliefPitch;j++)
                for(int i=0;i<=(grid.Right-grid.Left)/RidgeMap.ReliefPitch;i++)
                    if(grid.Height(i,j)!=rebuilt.Height(i,j))
                        throw new Exception($"{map.Code} to {other.Code} changed relief at cell {i},{j}");
            }
        }

        // Read every cell independently, including signed creek beds.
        // The two real faces have a common NW-SE diagonal. The opposite
        // split and a mirrored heightfield are deliberate bad controls.
        private static void ReliefClearance()
        {
            const int pitch=RidgeMap.ReliefPitch,half=pitch/2;
            static int Rounded(int numerator,int denominator) =>
                (numerator+Math.Sign(numerator)*(denominator/2))/denominator;
            foreach(bool compact in new[]{false,true})
            foreach(int seed in new[]{0,615})
            {
                // Both test surveys must also admit the other width.
                var map=RidgeMap.Generate(seed,compact,expanded:seed==0,rich:true);
                ReliefRestore(map);
                InletClearance(map);
                var surface=map.ReliefSurface;
                int At(int seat,int r,int n)=>map.Grade(OriginX+(seat==0 ? -r : r),SouthY-n);
                int peak=0,diagonals=0,cliffs=0,submerged=0;
                long steepest=0;
                for(int y=surface.Top;y<surface.Bottom;y+=pitch)
                for(int x=surface.Left;x<surface.Right;x+=pitch)
                {
                    int i=(x-surface.Left)/pitch,j=(y-surface.Top)/pitch;
                    int nw=surface.Height(i,j),ne=surface.Height(i+1,j);
                    int sw=surface.Height(i,j+1),se=surface.Height(i+1,j+1);
                    peak=Math.Max(peak,Math.Max(Math.Max(nw,ne),Math.Max(sw,se)));
                    static long Squared(long delta)=>delta*delta;
                    long face=Math.Max(Squared(nw-ne)+Squared(ne-se),Squared(nw-sw)+Squared(sw-se));
                    steepest=Math.Max(steepest,face);
                    if(i==0 || j==0 || x+pitch==surface.Right || y+pitch==surface.Bottom) continue;
                    bool cliff=face>Squared(RidgeMap.CliffRise);
                    if(map.CliffBank(x+half,y+half)!=cliff)
                        throw new Exception($"{map.Code} cliff classification disagrees at {x},{y}");
                    if(cliff) cliffs++;
                    if(Rounded(nw+se,2)==Rounded(ne+sw,2)) continue;
                    if(nw+se<0) submerged++;
                    diagonals++;
                    bool Sample(int u,int v,int height)
                    {
                        int px=x+u,py=y+v;
                        return map.Grade(px,py)==height && surface.Sample((double)px,py)==height &&
                            Math.Abs(1000*map.Terrace((px-OriginX)*.001f,(map.MainY-py)*.001f)-height)<.01f;
                    }
                    if(!Sample(half,half,Rounded(nw+se,2)) ||
                        !Sample(half+half/2,half/2,Rounded(nw+2*ne+se,4)) ||
                        !Sample(half/2,half+half/2,Rounded(nw+2*sw+se,4)))
                        throw new Exception($"{map.Code} survey triangle, grade or world conversion at {x},{y}");
                }
                Require(diagonals>submerged && submerged>0 && cliffs>0 && peak==map.HighGround &&
                    peak>FirstRise+FinalRise &&
                    RidgeLensFit.PublicHeight(0,map.Scale,peak)>=peak*.001f+map.Scale.Site(Hull.Tower).HeightM,
                    $"{map.Code} peak {peak}, gradient {Math.Sqrt(steepest)/pitch}, cliffs {cliffs}, submerged {submerged}, triangles {diagonals}");
                for(int seat=0;seat<RidgeMap.Banks;seat++)
                {
                    int sign=seat==0 ? -1 : 1;
                    int rear=OriginX+sign*map.LandMargin;
                    int lowSide=int.MaxValue,highSide=int.MinValue;
                    int lowMouth=int.MaxValue,highMouth=int.MinValue;
                    for(int y=map.ShelfTop;y<=map.Bottom;y+=pitch)
                    {
                        int side=map.Grade(rear,y);
                        lowSide=Math.Min(lowSide,side); highSide=Math.Max(highSide,side);
                        Require(side==map.Coast.DryGrade(rear,y) && side==surface.Sample(rear,y),
                            "Rear coast split from the inland grid");
                    }
                    int south=0,north=0,asymmetric=0;
                    for(int r=RidgeMap.ReliefShoe;r<map.LandMargin;r+=pitch)
                    {
                        int x=OriginX+sign*r;
                        int lip=map.Grade(x,map.ShelfTop);
                        Require(lip==surface.Sample(x,map.ShelfTop) && lip==map.Coast.DryGrade(x,map.ShelfTop),
                            "North coast split from the inland grid");
                        lowMouth=Math.Min(lowMouth,lip); highMouth=Math.Max(highMouth,lip);
                        if(r<RidgeMap.ShelfNear || r>=map.LandMargin-RidgeMap.CompactInset) continue;
                        int Rise(int first,int last)
                        {
                            int low=int.MaxValue,high=int.MinValue;
                            for(int n=first;n<=last;n+=pitch)
                            {
                                int h=At(seat,r,n);
                                low=Math.Min(low,h); high=Math.Max(high,h);
                                asymmetric=Math.Max(asymmetric,Math.Abs(h-At(1-seat,r,n)));
                            }
                            return high-low;
                        }
                        if(Rise(SouthY-MaxY+half,RidgeMap.OldNorth-half)>=FirstRise) south++;
                        if(Rise(RidgeMap.ShelfEntry+half,map.NorthEnd-RidgeMap.ReliefCollar)>=FirstRise) north++;
                    }
                    Require(highSide-lowSide>=FirstRise && highMouth-lowMouth>=FirstRise,
                        $"{map.Code} bank {seat} flat perimeter side={highSide-lowSide}, mouth={highMouth-lowMouth}");
                    // Resource locations follow the finished relief. Every
                    // bank must retain an actual dry alloy deposit.
                    Require(Enumerable.Range(SiteCount,map.DrySites-SiteCount).Select(map.Site)
                        .Any(p=>p.Seat==seat && p.Type==3 && !map.RiverWet(p.X,p.Y) &&
                            map.Grade(p.X,p.Y)>RidgeCoast.Water),$"{map.Code} bank {seat} lost its dry alloy");
                    // At least a full anchor diameter of interior sections
                    // on both approaches must vary by one tactical rise.
                    Require(Math.Min(south,north)*pitch>=RidgeMap.RingDiameter && asymmetric>=FirstRise,
                        $"{map.Code} bank {seat} lacks cross-slopes or distinct approaches ({south}/{north}/{asymmetric})");
                    void CheckPlate((int X,int Y) p,int hx,int hy)
                    {
                        var site=new RidgeSite(0,seat,Hull.Depot,p.X,p.Y,hx,hy);
                        var grade=site.Grade(map);
                        for(int i=-hx;i<hx+pitch;i+=pitch)
                        for(int j=-hy;j<hy+pitch;j+=pitch)
                        {
                            int h=map.Grade(p.X+Math.Min(hx,i),p.Y+Math.Min(hy,j));
                            if(h<grade.Low || h>grade.High)
                                throw new Exception($"{map.Code} bank {seat} plate missed grade at {p}, offset {i},{j}");
                        }
                    }
                    for(int i=0;i<map.SurveyBasins;i++)
                    {
                        var size=map.Scale.Site(Hull.Base);
                        CheckPlate(map.Pad(Candidate(seat,i)),size.HalfX,size.HalfY);
                    }
                    for(int i=0;i<map.WorkyardCount;i++)
                    {
                        var p=map.Workyard(seat,i);
                        CheckPlate((p.X,p.Y),p.Width,p.Depth);
                    }
                    CheckPlate(map.Campus(seat,0),RidgeMap.RingDiameter/2,RidgeMap.RingDiameter/2);
                    CheckPlate(map.Campus(seat,1),RidgeMap.RingDiameter/2,RidgeMap.RingDiameter/2);
                    CheckPlate(map.Campus(seat,2),RidgeMap.CivicWidth/2,RidgeMap.CivicDepth/2);
                    CheckPlate(map.Campus(seat,3),RidgeMap.DepotWidth/2,RidgeMap.DepotDepth/2);
                    CatchmentApproaches(map,seat);
                    Console.WriteLine($"PASS {map.Code} bank {seat} peak={peak}mm cross-slope widths={south*pitch}/{north*pitch}mm bank delta={asymmetric}mm perimeter={highSide-lowSide}/{highMouth-lowMouth}mm mixed cells={diagonals}");
                }
            }
        }

        // Docks need a load-bearing apron and a navigable launch axis.
        // A ferry landing needs a passable exit at the actual shoreline
        // contact. Check both on the mouth and the long return, without
        // requiring the same centre or only axis-aligned coast segments.
        private static void InletClearance(RidgeMap survey)
        {
            var map=survey.ForDeployment();
            var sea=map.Coast;
            bool Recedes(ShoreSite p)
            {
                foreach(int side in new[]{-1,1})
                {
                    // The cut lip is closed dry. Test the water beyond it.
                    int edge=side*sea.Pier.DockHalf;
                    var lip=p.At(RidgeCoast.Draft,edge);
                    var rear=p.At(-sea.Pier.DryLength/2,edge);
                    if(!sea.Wet(lip.X,lip.Y) || !sea.Dry(rear.X,rear.Y,0,0)) return false;
                }
                return true;
            }
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            {
                string label=$"{map.Code} bank {bank}";
                bool Mouth(ShoreSite p)=>p.Y<=map.ShelfTop && Math.Abs(p.X-OriginX)<RidgeCoast.Reach;
                bool Rear(ShoreSite p)=>p.Y>map.ShelfTop && Math.Abs(p.X-OriginX)>=map.LandMargin;
                bool Dock(ShoreSite p)=>sea.TryDock(p.X,p.Y,out var dock,heading:p.Heading) &&
                    RidgeFleet.CanLaunch(map,dock,bank);
                bool Landing(ShoreSite p)=>RidgeFleet.TryLanding(map,p.X,p.Y,out var landing) &&
                    RidgeConvoy.Fits(map,Hull.Worker,landing.Landing.X,landing.Landing.Y);
                var slips=sea.Beaches(bank,OriginX,map.ShelfTop,true);
                var ramps=sea.Beaches(bank,OriginX,map.ShelfTop,false);
                Require(slips.Any(p=>Mouth(p) && Dock(p)) && ramps.Any(p=>Mouth(p) && Landing(p)),
                    "Mouth missing launch or approach "+label);
                Require(slips.Any(p=>Dock(p) && Landing(p) && Recedes(p)),
                    "No shared launch and disembarkation bearing "+label);
                // Require three independent dock-width approaches on each
                // return. Adjacent samples along one short lip count once.
                int before=map.ShelfTop-2*sea.Pier.DockHalf,count=0;
                foreach(var p in slips.Where(Rear).OrderBy(p=>p.Y))
                {
                    if(p.Y-before<2*sea.Pier.DockHalf || !Recedes(p) || !Dock(p)) continue;
                    before=p.Y;
                    count++;
                }
                Require(count>=RidgeMap.StartsPerBank && ramps.Any(p=>Rear(p) && Landing(p)),
                    $"Missing return ferry exit or independent launch bearings {count} "+label);
            }
        }

        // Test actual relief across both sides of the catchment. A
        // coastline-only change leaves flat or mirrored inland approaches.
        private static void CatchmentApproaches(RidgeMap map,int seat)
        {
            // Follow the oblique reaches back from the mouth. The bank
            // must widen and recede, with actual relief-scale displacement
            // along both axes. One straight wall or a square elbow fails.
            static bool Flared(RidgeCoast chart,int bank)
            {
                bool narrow=false,widen=false;
                int low=int.MaxValue,high=int.MinValue;
                int left=int.MaxValue,right=int.MinValue;
                foreach(var cut in chart.Cuts)
                {
                    if(cut.Region!=bank || cut.Bounds.B>chart.ShelfTop ||
                        Math.Max(Math.Abs(cut.X-OriginX),Math.Abs(cut.EndX-OriginX))>RidgeCoast.Apron+RidgeCoast.Slope) continue;
                    low=Math.Min(low,cut.Bounds.T); high=Math.Max(high,cut.Bounds.B);
                    left=Math.Min(left,cut.Bounds.L); right=Math.Max(right,cut.Bounds.R);
                    if(cut.Bounds.R-cut.Bounds.L<RidgeMap.ReliefPitch) continue;
                    bool east=(cut.EndX>cut.X)==(cut.EndY>cut.Y);
                    if(east==(bank==0)) narrow=true; else widen=true;
                }
                return narrow && widen && high-low>=RidgeCoast.DryLength && right-left>=RidgeCoast.DryLength;
            }
            Require(Flared(map.Coast!,seat),$"{map.Code} bank {seat} has a square river mouth");
            const int pitch=RidgeMap.ReliefPitch,rear=FirstRise+FinalRise;
            int upper=map.Spine-RidgeMap.RingDiameter/2-RidgeMap.GateHalf;
            int asymmetric=0,high=0,peak=0;
            for(int r=RidgeMap.ShelfNear;r<map.LandMargin-RidgeMap.CompactInset;r+=pitch)
            for(int n=SouthY-MaxY+RidgeMap.GateHalf;n<upper;n+=pitch)
            {
                var p=map.SurveyPoint(seat,r,n);
                if(map.Blocked(p.X,p.Y)) continue;
                int h=map.Grade(p.X,p.Y);
                if(Math.Abs(h-map.Grade(2*OriginX-p.X,p.Y))>=FirstRise) asymmetric++;
                if(h>=rear+FirstRise) high++;
                peak=Math.Max(peak,h);
            }
            // Measure a continuous open rise, without assuming that the
            // old feeder coordinates are still walkable after generation.
            int climb=0;
            for(int r=RidgeMap.ShelfNear;r<map.LandMargin-RidgeMap.CompactInset;r+=4*pitch)
            {
                int lo=int.MaxValue,hi=int.MinValue;
                for(int n=RidgeMap.OldNorth;n<=upper;n+=pitch)
                {
                    var p=map.SurveyPoint(seat,r,n);
                    if(!map.Clear(p.X,p.Y+pitch,p.X,p.Y)) { lo=int.MaxValue;hi=int.MinValue;continue; }
                    int h=map.Grade(p.X,p.Y);
                    lo=Math.Min(lo,h);hi=Math.Max(hi,h);
                    climb=Math.Max(climb,hi-lo);
                }
            }
            // A real area of new relief and reachable high ground, plus
            // a longitudinal climb. Isolated spikes and edge-only changes fail.
            string label=$"{map.Code} bank {seat} interior peak={peak}mm "+
                $"high/asymmetric={high}/{asymmetric} cells open rise={climb}mm";
            Require((long)asymmetric*pitch*pitch>=RidgeMap.RingDiameter*RidgeMap.RingDiameter &&
                (long)high*pitch*pitch>=RidgeMap.GateHalf*RidgeMap.GateHalf &&
                climb>=2*FirstRise,"Insufficient catchment relief "+label);
            Console.WriteLine("PASS catchment "+label);
        }
    }
}
