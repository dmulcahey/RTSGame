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
            var spines=new HashSet<int>();
            int alternatives=0,packets=0;
            foreach(bool compact in new[]{true,false})
            for(int k=0;k<5;k++)
            {
                int seed=615+k;
                int gap=(k&1)==0 ? 25 : 28;
                var m=RidgeMap.Generate(seed,compact).WithGap(gap);
                var old=RidgeMap.Generate(seed,compact,extended:false).WithGap(gap);
                Require(old.Top==MinY && old.Bottom==MaxY && !old.Extended && old.Blocked(OriginX-98000,MinY-1) &&
                    RidgeMap.TryBlueprint(old.Blueprint(),out var previous) && previous.Blueprint()==old.Blueprint() &&
                    !previous.Extended,"A legacy board acquired the northern works");
                Require(m.Extended && m.Top==SouthY-237000 && m.Bottom==MaxY && m.Code!=old.Code &&
                    m.Width==(compact?398:478) && RidgeMap.TryBlueprint(m.Blueprint(),out var copy) &&
                    copy.Extended && copy.Code==m.Code && copy.Blueprint()==m.Blueprint() &&
                    copy.WithPassages(0).Blueprint()==m.Blueprint(),"Survey lost the extension or included live passage changes");
                var closed=m.WithPassages(0);
                var ground=m.Terrain();
                bool touches((int X,int Y) p,int dx,int dy) =>
                    ground.Any(w=>p.X+dx>=w.L && p.X-dx<=w.R && p.Y+dy>=w.T && p.Y-dy<=w.B);
                for(int seat=0;seat<2;seat++)
                {
                    int sgn=seat==0?-1:1;
                    int spine=SouthY-m.Campus(seat,0).Y;
                    spines.Add(spine);
                    (int X,int Y) Point(int r,int n)=>(OriginX+sgn*r,SouthY-n);
                    void Envelope(int r,int n,int width,int depth,string label)
                    {
                        var p=Point(r,n);
                        int dx=width/2,dy=depth/2;
                        if (r-dx<32000 || r+dx>196000 || n-dy<109000 || n+dy>237000 || touches(p,dx,dy))
                            throw new Exception($"{m.Code} bank {seat} terrain enters {label}");
                        foreach(int x in new[]{p.X-dx,p.X,p.X+dx})
                        foreach(int y in new[]{p.Y-dy,p.Y,p.Y+dy})
                            Require(m.Grade(x,y)==3250,"Sloping work or transfer envelope");
                    }
                    Require(spine>=199000 && spine<=201000,"Industrial lane outside the reserved plot");
                    Require(m.Campus(seat,0)==Point(169000,spine) && m.Campus(seat,1)==Point(59000,spine) &&
                        m.Campus(seat,2)==Point(68000,spine) && m.Campus(seat,3)==Point(122000,spine) &&
                        m.Campus(seat,4)==Point(169000,spine),"Campus anchor drift");
                    // Test the full swept rectangle against terrain. Ordinary infantry
                    // separately reserve the union of the FS and CU occupied strips.
                    foreach(int r in new[]{59000,169000})
                    {
                        Envelope(r,spine,44000,44000,"FS-U01 ring with service rim");
                        Envelope(r,124000,25000,25000,"FS-L01 apron");
                    }
                    Envelope(114000,spine,136000,34000,"FS-U01 folded transit");
                    Envelope(114000,149000,129000,18000,"FS-U05 mover and stands");
                    Envelope(68000,spine,65000,18000,"CU terrace");
                    Envelope(122000,spine,26000,16000,"CU service");
                    Envelope(169000,spine,32000,24000,"CU independent works");
                    Envelope(94000,149000,110000,18000,"CU-L01 fabrication and runout");
                    Envelope(160000,149000,60000,60000,"CU-U03 turning allowance");
                    foreach(int r in new[]{54000,113000}) Envelope(r,124000,14000,14000,"CU substation");
                    foreach(var (r,half) in new[]{(35500,9000),(100500,9000),(109000,8000),(135000,8000),
                        (41500,17500),(186500,17500),(153000,12000),(185000,12000)})
                    foreach(int n in new[]{spine-half,spine+half})
                    {
                        var p=Point(r,n);
                        Require(m.Blocked(p.X,p.Y),$"{m.Code} ordinary path enters rated plot at {r},{n}");
                    }
                    // Test navigation with one lane physically occluded by a
                    // parked line, then both. Closed spans rule out a detour
                    // through the other bank. No assumed centreline shortcut.
                    var from=m.ExitAt(Yard(seat),0);
                    var to=Point(114000,spine-22500);
                    Require(!m.Blocked(from.X,from.Y) && !m.Blocked(to.X,to.Y),"Service approach buried");
                    var both=new List<(int L,int T,int R,int B)>();
                    foreach(int open in new[]{98000,183000})
                    {
                        int other=open==98000?183000:98000;
                        var here=Point(open,88000);
                        var stop=Point(other,88000);
                        var bar=(L:stop.X-9500,T:stop.Y-500,R:stop.X+9500,B:stop.Y+500);
                        both.Add(bar);
                        foreach(int sign in new[]{-1,1})
                        {
                            int edge=here.X+sign*9000;
                            Require(!closed.Blocked(edge,here.Y) && closed.Blocked(edge+sign,here.Y),
                                "Road edge and impassable bank disagreed by a millimetre");
                        }
                        for(int n=67000;n<=109000;n+=1000)
                        {
                            var p=Point(open,n);
                            int a=m.Grade(p.X,MinY);
                            double expected=a+(3250-a)*(n-67000)/42000.0;
                            float z=(m.MainY-p.Y)*.001f;
                            float groundHeight=RidgeMap.NorthShelf(m.Station,(p.X-OriginX)*.001f,z);
                            Require(!closed.Blocked(p.X,p.Y) && Math.Abs(expected-m.Grade(p.X,p.Y))<=.51 &&
                                Math.Abs(1000*groundHeight-m.Grade(p.X,p.Y))<=1.1,"Disconnected or mismatched feeder grade");
                        }
                        foreach(bool back in new[]{false,true})
                        {
                            var a=back?to:from;
                            var b=back?from:to;
                            var route=closed.Route(a.X,a.Y,b.X,b.Y,new List<(int,int,int,int)>{bar}) ??
                                throw new Exception($"{m.Code} bank {seat} cannot use {open} from {a} to {b}");
                            bool used=false;
                            foreach(var p in route)
                            {
                                Require(closed.Clear(a.X,a.Y,p.X,p.Y) &&
                                    Battlefield.Clear(new[]{bar},a.X,a.Y,p.X,p.Y),"Route crossed blockade or wall");
                                if((a.Y<here.Y)!=(p.Y<here.Y))
                                {
                                    double x=a.X+(p.X-a.X)*(double)(here.Y-a.Y)/(p.Y-a.Y);
                                    Require(Math.Abs(x-here.X)<=9000,"Route took a path outside the remaining gate");
                                    used=true;
                                }
                                a=p;
                            }
                            Require(used && a==b,"Alternate ended away from the service lane");
                            alternatives++;
                        }
                    }
                    Require(closed.Route(from.X,from.Y,to.X,to.Y,both)==null,"Both feeders closed but a route remained");
                    var far=Point(114000,149000);
                    Require(closed.Route(far.X,far.Y,2*OriginX-far.X,far.Y)==null,"Extension bypassed the river");
                    // Same serialized opening when only the remote home changes.
                    byte[]? frame=null;
                    foreach(int other in new[]{0,1,2})
                    {
                        int assignment=seat==0?3*other:other;
                        var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,null,false,m,assignment, freePlacement:false);
                        var v=d.View(seat);
                        var packet=SeatPacket(v);
                        Require(v.HomeFor(1-v.Seat)<0 && v.Layout.Blueprint()==m.Blueprint() &&
                            (frame==null || frame.SequenceEqual(packet)),"Hidden selection altered public survey or opening");
                        frame=packet;
                        packets++;
                    }
                }
            }
            Require(spines.Count>1,"All generated works lanes were identical");
            Console.WriteLine($"Reach geometry: {spines.Count} offsets, {alternatives} alternate routes, {packets} seat packets");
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
            var changed=map.WithFrontier(!map.Expanded,map.Rich);
            Require(changed.ShelfTop!=map.ShelfTop && grid.Top!=changed.ReliefSurface.Top &&
                !ReferenceEquals(grid,changed.ReliefSurface),"A different district retained stale relief");
            foreach(var other in new[]{cold,thinner,map.AtScale()})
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

        // Public survey contract. A one-axis or mirrored field once left
        // whole playable strips level. Use the old board as that negative
        // control. Scan only the fixed terrain cells, independently of the
        // expensive legal movement and assembly checks. Revisit if the
        // terrain pitch, rated industrial envelopes or bridge sites change.
        private static void ReliefClearance()
        {
            const int pitch=RidgeMap.ReliefPitch,half=pitch/2;
            foreach(bool compact in new[]{false,true})
            foreach(int seed in new[]{68231,615})
            foreach(bool estuary in new[]{false,true})
            {
                var inland=RidgeMap.Generate(seed,compact).WithFrontier(seed==68231,true).WithWilds();
                var original=inland.WithCoast().WithBights();
                var map=estuary ? original.WithEstuary() : original.WithRelief();
                ReliefRestore(map);
                var dry=inland.WithRelief();
                var folded=estuary ? original.WithFolds() : null;
                var surface=map.ReliefSurface;
                int At(int seat,int r,int n)=>map.Grade(OriginX+(seat==0 ? -r : r),SouthY-n);
                int peak=0,steepest=0,diagonals=0;
                for(int y=surface.Top;y<surface.Bottom;y+=pitch)
                for(int x=surface.Left;x<surface.Right;x+=pitch)
                {
                    int i=(x-surface.Left)/pitch,j=(y-surface.Top)/pitch;
                    int nw=surface.Height(i,j),ne=surface.Height(i+1,j);
                    int sw=surface.Height(i,j+1),se=surface.Height(i+1,j+1);
                    peak=Math.Max(peak,Math.Max(Math.Max(nw,ne),Math.Max(sw,se)));
                    int dx=Math.Max(Math.Abs(nw-ne),Math.Abs(sw-se));
                    int dy=Math.Max(Math.Abs(nw-sw),Math.Abs(ne-se));
                    steepest=Math.Max(steepest,dx*dx+dy*dy);
                    // The opposite diagonal is a deliberate bad control.
                    // Sample both halves of a distinguishable nonplanar cell.
                    if((nw+se+1)/2==(ne+sw+1)/2 || Math.Abs(x-OriginX)<=RidgeMap.ReliefShoe ||
                        i==0 || j==0 || x+pitch==surface.Right || y+pitch==surface.Bottom) continue;
                    diagonals++;
                    bool Sample(int u,int v,int height)
                    {
                        int px=x+u,py=y+v;
                        return map.Grade(px,py)==height && surface.Sample((double)px,py)==height &&
                            (estuary || dry.Grade(px,py)==height) &&
                            Math.Abs(1000*map.Terrace((px-OriginX)*.001f,(map.MainY-py)*.001f)-height)<.01f;
                    }
                    if(!Sample(half,half,(nw+se+1)/2) ||
                        !Sample(half+half/2,half/2,(nw+2*ne+se+2)/4) ||
                        !Sample(half/2,half+half/2,(nw+2*sw+se+2)/4))
                        throw new Exception($"{map.Code} survey triangle, grade or world conversion at {x},{y}");
                }
                // Even along the diagonal keep every facet at or below
                // the former 9.75 m dry rise over the 42 m return approach.
                Require(diagonals>0 && peak==map.HighGround && peak>FirstRise+FinalRise &&
                    Math.Sqrt(steepest)/pitch<=9.75/42 &&
                    RidgeLensFit.PublicHeight(0,map.Scale,peak)>=peak*.001f+map.Scale.Site(Hull.Tower).HeightM,
                    $"{map.Code} invalid relief peak {peak}, gradient {Math.Sqrt(steepest)/pitch}, triangles {diagonals}");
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
                        Require(side==map.Grade(rear-sign*RidgeMap.ReliefCollar,y) && side==map.Grade(rear+sign,y),
                            "Rear coast split from the inland grid");
                        if(y<=SouthY-RidgeMap.ShelfEntry || y>=MinY)
                            Require(map.Grade(OriginX+sign*RidgeMap.ReliefShoe,y)==(y>=MinY ? 0 : RidgeMap.ShelfRise),
                                "Sloping bridge approach");
                    }
                    int south=0,north=0,asymmetric=0;
                    for(int r=RidgeMap.ReliefShoe;r<map.LandMargin;r+=pitch)
                    {
                        int x=OriginX+sign*r;
                        int lip=map.Grade(x,map.ShelfTop);
                        Require(lip==map.Grade(x,map.ShelfTop-1) && lip==map.Grade(x,map.ShelfTop+RidgeMap.ReliefCollar),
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
                        foreach(int y in new[]{MinY,SouthY-RidgeMap.ShelfEntry})
                            Require(map.Grade(x,y-half)==map.Grade(x,y+half),"Odd-metre feeder seam");
                        Require(original.Grade(x,MinY)==original.Grade(x,MaxY) &&
                            original.Grade(x,SouthY-RidgeMap.ShelfEntry)==original.Grade(x,original.ShelfTop+1),
                            "Old save acquired longitudinal relief");
                    }
                    // Interior peaks alone left a rectangular rim. Require
                    // relief through both boundaries on every bank, even
                    // where the alloy bench itself must stay exactly level.
                    Require(highSide-lowSide>=FirstRise && highMouth-lowMouth>=FirstRise,
                        $"{map.Code} bank {seat} flat perimeter side={highSide-lowSide}, mouth={highMouth-lowMouth}");
                    var alloy=Enumerable.Range(SiteCount,dry.DrySites-SiteCount)
                        .Where(i=>map.Site(i).Seat==seat && map.Site(i)!=dry.Site(i))
                        .Select(i=>map.Site(i)).Single();
                    Require(alloy.Type==3 && map.Grade(alloy.X,alloy.Y)==FirstRise+FinalRise,
                        $"{map.Code} bank {seat} lost the high alloy bench");
                    // At least a full anchor diameter of interior sections
                    // on both approaches must vary by one tactical rise.
                    Require(Math.Min(south,north)*pitch>=RidgeMap.RingDiameter && asymmetric>=FirstRise,
                        $"{map.Code} bank {seat} lacks cross-slopes or distinct approaches ({south}/{north}/{asymmetric})");
                    void Level((int X,int Y) p,int hx,int hy)
                    {
                        int centre=map.Grade(p.X,p.Y);
                        for(int i=-hx;i<hx+pitch;i+=pitch)
                        for(int j=-hy;j<hy+pitch;j+=pitch)
                            if(map.Grade(p.X+Math.Min(hx,i),p.Y+Math.Min(hy,j))!=centre)
                                throw new Exception($"{map.Code} bank {seat} unlevel lot at {p}, offset {i},{j}");
                    }
                    for(int i=0;i<RidgeMap.StartsPerBank;i++)
                    {
                        var size=map.Scale.Site(Hull.Base);
                        Level(map.Pad(Candidate(seat,i)),size.HalfX,size.HalfY);
                    }
                    for(int i=0;i<map.WorkyardCount;i++)
                    {
                        var p=map.Workyard(seat,i);
                        Level((p.X,p.Y),p.Width,p.Depth);
                    }
                    Level(map.Campus(seat,0),RidgeMap.RingDiameter/2,RidgeMap.RingDiameter/2);
                    Level(map.Campus(seat,1),RidgeMap.RingDiameter/2,RidgeMap.RingDiameter/2);
                    Level(map.Campus(seat,2),RidgeMap.CivicWidth/2,RidgeMap.CivicDepth/2);
                    Level(map.Campus(seat,3),RidgeMap.DepotWidth/2,RidgeMap.DepotDepth/2);
                    if(folded!=null) EstuaryApproaches(map,folded,dry,seat);
                    Console.WriteLine($"PASS {map.Code} bank {seat} peak={peak}mm cross-slope widths={south*pitch}/{north*pitch}mm bank delta={asymmetric}mm perimeter={highSide-lowSide}/{highMouth-lowMouth}mm mixed cells={diagonals}");
                }
            }
        }

        // The v21 tidal outline already looked different while the playable
        // approaches retained v14 heights. Reject that shortcut. Sample only
        // passable ground, apart from the shore, the civic works and the
        // inaccessible shoulders between the two gates. This small survey
        // check depends on the two feeder corridors and the rear plate datum.
        private static void EstuaryApproaches(RidgeMap map,RidgeMap folded,RidgeMap dry,int seat)
        {
            // A straight working berth is intentional. Its inner end must
            // turn downriver over a real distance, not end at the old
            // square lip with only a sub-metre change in the waterline.
            static bool Flared(RidgeCoast chart,int bank)
            {
                int near=int.MaxValue,height=0;
                foreach(var edge in chart.Shores)
                {
                    if(edge.Region!=bank || edge.DY>=0 || edge.Length<2*RidgeCoast.DockHalf) continue;
                    int r=Math.Min(Math.Abs(edge.X-OriginX),Math.Abs(edge.X+edge.Length-OriginX));
                    if(r>=near) continue;
                    near=r;
                    height=edge.Y;
                }
                if(near==int.MaxValue) return false;
                int sample=OriginX+(bank==0 ? -1 : 1)*(near-RidgeCoast.DryLength/2);
                return chart.Dry(sample,height+RidgeCoast.DryLength*2,0,0) &&
                    !chart.Dry(sample,height+RidgeCoast.Draft,0,0);
            }
            Require(Flared(map.Coast!,seat),$"{map.Code} bank {seat} has a square river mouth");
            const int pitch=RidgeMap.ReliefPitch,rear=FirstRise+FinalRise;
            int upper=map.Spine-RidgeMap.RingDiameter/2-RidgeMap.GateHalf;
            int changed=0,high=0,peak=0,oldPeak=0;
            for(int r=RidgeMap.ShelfNear;r<map.LandMargin-RidgeMap.CompactInset;r+=pitch)
            for(int n=SouthY-MaxY+RidgeMap.GateHalf;n<upper;n+=pitch)
            {
                var p=map.SurveyPoint(seat,r,n);
                if(map.Blocked(p.X,p.Y)) continue;
                int h=map.Grade(p.X,p.Y),old=folded.Grade(p.X,p.Y);
                if(old!=dry.Grade(p.X,p.Y))
                    throw new Exception($"Changed v21 inland grade {folded.Code} at {p}");
                if(Math.Abs(h-old)>=FirstRise) changed++;
                if(h>=rear+FirstRise) high++;
                peak=Math.Max(peak,h);
                oldPeak=Math.Max(oldPeak,old);
            }
            int climb=0;
            for(int gate=0;gate<2;gate++)
            {
                int lo=int.MaxValue,hi=int.MinValue;
                for(int n=RidgeMap.OldNorth;n<=upper;n+=pitch)
                {
                    var p=map.SurveyPoint(seat,map.GateRadius(gate),n);
                    if(map.Blocked(p.X,p.Y)) continue;
                    int h=map.Grade(p.X,p.Y);
                    lo=Math.Min(lo,h); hi=Math.Max(hi,h);
                }
                if(hi>=lo) climb=Math.Max(climb,hi-lo);
            }
            // A real area of new relief and reachable high ground, plus
            // a longitudinal climb. Isolated spikes and edge-only changes fail.
            string label=$"{map.Code} bank {seat} interior peak={oldPeak}->{peak}mm "+
                $"high/changed={high}/{changed} cells gate relief={climb}mm";
            Require(map.Estuary && !folded.Estuary && folded.Folded &&
                (long)changed*pitch*pitch>=RidgeMap.RingDiameter*RidgeMap.RingDiameter &&
                (long)high*pitch*pitch>=RidgeMap.GateHalf*RidgeMap.GateHalf &&
                climb>=2*FirstRise,"Insufficient estuary relief "+label);
            Console.WriteLine("PASS Estuary "+label);
        }
    }
}
