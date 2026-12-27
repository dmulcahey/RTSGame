#nullable enable
using System;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    // A shoreline segment partitions the rectangle between its endpoints.
    // X runs east and Y south. The closed dry triangle is on the right as
    // one walks from start to end. Only the open opposite half is water.
    public readonly struct ShoreCut
    {
        public readonly int X,Y,EndX,EndY,Region;
        internal ShoreCut(int x,int y,int endX,int endY,int region)
        {
            if(x==endX || y==endY) throw new ArgumentException("Straight working faces use ShoreEdge.");
            X=x; Y=y; EndX=endX; EndY=endY; Region=region;
        }
        private int DX=>EndX-X;
        private int DY=>EndY-Y;
        public (int L,int T,int R,int B) Bounds=>
            (Math.Min(X,EndX),Math.Min(Y,EndY),Math.Max(X,EndX),Math.Max(Y,EndY));
        public long Cross(int x,int y)=>(long)DX*(y-(long)Y)-(long)DY*(x-(long)X);
        private (int X,int Y) Corner(bool dry)=>
            ((DX>0)==(DY>0))==dry ? (X,EndY) : (EndX,Y);
        private long Offset(int x,int y)=>(long)Math.Abs(DY)*x+(long)Math.Abs(DX)*y;

        internal bool Meets(int l,int t,int r,int b,bool dry)
        {
            var p=Bounds;
            l=Math.Max(p.L,l); r=Math.Min(p.R,r);
            t=Math.Max(p.T,t); b=Math.Min(p.B,b);
            if(l>r || t>b) return false;
            return dry ? Cross(DY>0?l:r,DX>0?b:t)>=0 : Cross(DY>0?r:l,DX>0?t:b)<0;
        }

        // The least integer Chebyshev radius touching the dry triangle.
        // A growing square must pass X, Y and the diagonal separating axis.
        internal int Distance(int x,int y)
        {
            var p=Bounds;
            int box=Math.Max(Math.Max(p.L-x,x-p.R),Math.Max(p.T-y,y-p.B));
            int slope=Math.Abs(DX)+Math.Abs(DY);
            return Math.Max(box,(int)((Math.Max(0L,-Cross(x,y))+slope-1)/slope));
        }

        // An upwind or reflection ray sees the actual lip without the
        // movement margin. Direction need not be normalized.
        public bool ClipRay(int x,int y,double dx,double dy,ref double first,ref double last)=>
            ClipAxes(x,y,dx,dy,0,0,true,ref first,ref last);

        // The same half-mm envelope as Battlefield.Clip protects rounded
        // snapshots. Apply it to stationary clearance too so every accepted
        // turn has the same margin as the segments that meet it.
        internal bool Clip(double x,double y,double dx,double dy,int halfX,int halfY,bool sailing,
            ref double first,ref double last)
        {
            return ClipAxes(x,y,dx,dy,halfX+.5,halfY+.5,sailing,ref first,ref last);
        }

        private bool ClipAxes(double x,double y,double dx,double dy,double halfX,double halfY,bool sailing,
            ref double first,ref double last)
        {
            var p=Bounds;
            static bool Plane(double start,double delta,ref double a,ref double b)
            {
                if(delta==0) return start>=0;
                if(delta>0) a=Math.Max(a,-start/delta);
                else b=Math.Min(b,-start/delta);
                return a<=b;
            }
            if(!Plane(x-p.L+halfX,dx,ref first,ref last) ||
               !Plane(p.R-x+halfX,-dx,ref first,ref last) ||
               !Plane(y-p.T+halfY,dy,ref first,ref last) ||
               !Plane(p.B-y+halfY,-dy,ref first,ref last)) return false;
            int side=sailing ? 1 : -1;
            double u=side*(DX*(y-Y)-DY*(x-X))+Math.Abs(DY)*halfX+Math.Abs(DX)*halfY;
            double v=side*(DX*dy-DY*dx);
            if(!sailing && u+v*(v>0 ? last : first)<=0) return false;
            return Plane(u,v,ref first,ref last);
        }

        // The first navigable lattice point beyond the offset diagonal,
        // before applying the other obstacles. Walk its longer axis so a
        // one-mm increment never skips a possible row on the shorter axis.
        internal int Outside(int station,bool alongX,int gap)
        {
            int run=alongX ? DX : -DY,rise=alongX ? DY : -DX;
            int start=alongX ? X : Y,other=alongX ? Y : X;
            // Cross is integral. The hull exclusion includes the same
            // half-mm snapshot margin as Clip, rounded down in dot space.
            long support=Offset(gap,gap)+Offset(1,1)/2;
            long n=(long)rise*(station-start)-support-1;
            int d=Math.Abs(run);
            long floor=n/d-(n%d<0 ? 1 : 0);
            return other+Math.Sign(run)*(int)floor;
        }

        // The actual footprint supplies two more separating axes. Keep
        // half-millimetre centres and the site's original unrounded basis.
        internal bool Overlaps(in RidgeSite site,bool dry,int setback)
        {
            var p=Bounds;
            if(!site.OverlapsBox(p.L-setback,p.T-setback,p.R+setback,p.B+setback)) return false;
            ref readonly var axis=ref RidgeHeading.At(site.Heading);
            double c=axis.SiteCos,s=axis.SiteSin;
            double support=Math.Abs(DX*s-DY*c)*site.LocalHalfX+Math.Abs(DX*c+DY*s)*site.LocalHalfY;
            const double epsilon=.00001;
            if((dry ? 1 : -1)*Cross(site.X,site.Y)+support+Offset(setback,setback)<=
                epsilon*(Math.Abs(DX)+Math.Abs(DY))) return false;
            var q=Corner(dry);
            var a=site.ToLocal(X,Y);
            var b=site.ToLocal(EndX,EndY);
            var h=site.ToLocal(q.X,q.Y);
            double margin=setback*(Math.Abs(c)+Math.Abs(s))-epsilon;
            static bool Overlap(double x,double y,double z,double r)=>
                Math.Min(x,Math.Min(y,z))<r && Math.Max(x,Math.Max(y,z))>-r;
            return Overlap(a.X,b.X,h.X,site.LocalHalfX+margin) &&
                Overlap(a.Y,b.Y,h.Y,site.LocalHalfY+margin);
        }

        // The sight line contributes one additional separating axis.
        internal bool Hits(in ShoreRay ray)
        {
            if(!ray.Meets(Bounds)) return false;
            var q=Corner(true);
            long side=ray.Side(q.X,q.Y);
            long a=ray.Side(X,Y),b=ray.Side(EndX,EndY);
            if(a>0 && b>0 && side>0 || a<0 && b<0 && side<0) return false;
            long origin=Cross(ray.X,ray.Y);
            return origin>=0 || ray.End(origin,Cross(ray.TX,ray.TY))>=0;
        }
    }

    // A closed prefix of a wire segment, never rounded to the next mm.
    // In particular a grazing ray must hit the same lip in both directions.
    internal readonly struct ShoreRay
    {
        internal readonly int X,Y,TX,TY;
        private readonly int n,d;
        private readonly long endX,endY;
        internal ShoreRay(int x,int y,int tx,int ty,int numerator,int denominator)
        {
            if(denominator<=0 || numerator<0 || numerator>denominator)
                throw new ArgumentOutOfRangeException(nameof(numerator));
            X=x; Y=y; TX=tx; TY=ty;
            n=numerator; d=denominator;
            endX=(long)x*(d-n)+(long)tx*n;
            endY=(long)y*(d-n)+(long)ty*n;
        }
        internal decimal End(long a,long b)=>(decimal)a*(d-n)+(decimal)b*n;
        internal long Side(int x,int y)=>(long)(TX-X)*(y-Y)-(long)(TY-Y)*(x-X);
        internal bool Meets((int L,int T,int R,int B) p)
        {
            if(X<p.L && endX<(long)d*p.L || X>p.R && endX>(long)d*p.R ||
               Y<p.T && endY<(long)d*p.T || Y>p.B && endY>(long)d*p.B) return false;
            return Side(TY>Y ? p.R : p.L,TX>X ? p.T : p.B)<=0 &&
                Side(TY>Y ? p.L : p.R,TX>X ? p.B : p.T)>=0;
        }
    }

    public sealed partial class RidgeCoast
    {
        private readonly Shoulder? northern,western,eastern;
        private const long Unit=1000000;

        private const int SideRun=42000, ExtraRun=30000;
        public int MaximumNorthSlope=>spurs==null ? Slope+(relief!=null ? ExtraRun : 0) :
            Math.Max(northern!.Maximum,ShelfTop-Math.Min(spurs[0].Top,spurs[1].Top));
        public int MaximumSideEnd=>western==null ? SideEnd :
            SideStart+Math.Max(western.Maximum,eastern!.Maximum);
        internal int SideToe(int x,int y)=>relief==null ? SideEnd :
            SideStart+(x<OriginX ? western : eastern)!.At(y);

        // Public strike measured across the bank per unit alongshore.
        // In world X,Z the bedding runs parallel to (RockStrike,1).
        public const int RockStrike=3;

        // V18. Two mineral beds can emerge on each level approach. Each
        // crosses a different part of the public foreshore. No site, unit,
        // clearing or private start can create, hide or move a ridge.
        private readonly ForeshoreBed[]? beds;
        private readonly (int X,int Y)[]? outcropPeaks;
        public ReadOnlySpan<(int X,int Y)> OutcropPeaks=>outcropPeaks;

        private enum BedFace { Apron, Bluff, Hollow }

        private (ForeshoreBed[],(int X,int Y)[]) CompileBeds(int wind,RidgeMap map)
        {
            var formed=new List<ForeshoreBed>();
            var peaks=new List<(int X,int Y)>();
            const int half=RidgeMap.ReliefPitch/2;
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            {
                int sign=bank==0 ? -1 : 1;
                int corner=OriginX+sign*SideStart;
                if(!map.Foreland)
                {
                    Add(half,ServiceDistance-half,bank==wind,BedFace.Apron);
                    Add(3*DryLength,3*DryLength+DockHalf,bank!=wind,BedFace.Apron);
                }
                else
                {
                    // V19 follows the two sides of the public saddle.
                    // Widen at the woodlot then fold around the working
                    // approach, opening again towards the sheltered quay.
                    const int axis=(ServiceDistance+3*DryLength)/2;
                    const int wing=axis-2*RidgeMap.ReliefPitch-half;
                    Add(half,half+wing,bank==wind,BedFace.Bluff);
                    Add(axis,axis+wing,bank!=wind,BedFace.Hollow);
                }

                void Add(int near,int far,bool windward,BedFace face)
                {
                    int width=(far-near)/2;
                    int axis=corner-sign*(near+width);
                    // The old shoulder changes slope only at half-pitch
                    // stations. Begin beyond its furthest toe across this
                    // whole strip, then stop two dock depths short of
                    // the nearest actual tide cut, even on a short cove.
                    int origin=ShelfTop-Slope;
                    for(int x=axis-width;x<=axis+width;x+=half)
                        origin=Math.Min(origin,ShelfTop-northern!.At(x));
                    int lip=spurs![bank].Top-2*RidgeMap.ReliefPitch;
                    int length=Math.Min(origin-lip-2*DryLength,ForeshoreBed.Limit(face));
                    while(length>=ForeshoreBed.Minimum)
                    {
                        int depth=(length+2*DryLength+1)/2;
                        if(Dry(axis,origin-depth,width,depth)) break;
                        length-=half;
                    }
                    if(length<ForeshoreBed.Minimum) return;
                    var bed=new ForeshoreBed(axis,width,origin,length,windward,sign,face,map.Terraces,map.Folded);
                    formed.Add(bed);
                    bed.AddPeaks(peaks);
                }
            }
            return (formed.ToArray(),peaks.ToArray());
        }

        private int OutcropRise(int x,int y)
        {
            if(beds!=null)
                foreach(var bed in beds)
                    if(bed.Intersects(x,y,x,y))return bed.Rise(x,y);
            return 0;
        }

        // Conservative support for a dry cell or shared edge. Survey
        // mm, inclusive ordered bounds. Both endpoint heights can be
        // level while the interval crosses an elevated bed.
        public bool CrossesOutcrop(int l,int t,int r,int b)
        {
            if(beds!=null && t<ShelfTop-Slope)
                foreach(var bed in beds)
                    if(bed.Intersects(l,t,r,b))return true;
            return false;
        }

        private sealed class ForeshoreBed
        {
            // Lateral drift and crest relief, in thousandths of the
            // available half-width or longitudinal stride, whichever is
            // smaller. The saddle separates two unequal resistant peaks.
            private static readonly (int Drift,int Height)[] shape=
                { (-350,0),(-180,430),(70,705),(348,380),(-90,610),(-345,320),(20,0) };
            // Inward drift and rise per thousand mm of stride. Two
            // resistant crowns shelter a low col on the windward bluff.
            // The hollow climbs later and ends before the dock work face.
            private static readonly (int Drift,int Height)[] bluff=
                { (150,0),(350,346),(100,620),(410,441),(65,566),(-80,480),(-190,0) };
            private static readonly (int Drift,int Height)[] hollow=
                { (530,0),(340,390),(350,497),(145,359),(8,630),(-330,377),(-450,0) };
            // Runs are capped in survey mm, not scaled with a building.
            // At these spans the flank clears its lateral bed boundary by
            // at least 0.85 m at every knot, hence between knots as well.
            internal static int Limit(BedFace face)=>face switch
            {
                BedFace.Bluff=>39000,
                BedFace.Hollow=>32000,
                _=>int.MaxValue
            };
            internal static int Minimum=>(shape.Length-1)*RidgeMap.ReliefPitch;
            // V20. Along each strike, independent setbacks from the crown
            // (thousandths of span) describe the inland and outer edges
            // of a resistant stratum. Where the notch drops below it,
            // the tread disappears and exposes the original toe.
            private static readonly (int Inner,int Outer)[] bench=
                { (281,197),(185,289),(373,186),(578,229),(219,493),(140,421),(206,344) };
            private static readonly (int Inner,int Outer)[] fold=
                { (200,292),(448,165),(156,427),(303,287),(437,154),(274,296),(170,210) };

            // V21. The two banks expose different sides of one fault.
            // Signed motion of the secondary joint in thousandths of
            // span, one per run. The shoulder face parts from the lip.
            private static readonly (int Bend,int Lip)[] shear=
                { (-155,90),(182,-140),(-166,120),(147,128),(-226,-134),(184,72) };

            private struct Section
            {
                public int X,H;
                public int West,East,WestToe,EastToe;
            }

            private readonly Section[] knots;
            private readonly bool terraces;
            private const int Tip=RidgeMap.ReliefPitch/5;
            private readonly int left,right,start,end,stride,segments;

            internal ForeshoreBed(int axis,int width,int origin,int length,bool windward,int sign,BedFace face,bool terraces,bool folded)
            {
                left=axis-width; right=axis+width; start=origin;
                var profile=face==BedFace.Bluff ? bluff : face==BedFace.Hollow ? hollow : shape;
                stride=length/(profile.Length-1);
                end=start-stride*(profile.Length-1);
                int span=Math.Min(stride,width);
                bool reverse=!windward;
                if(face!=BedFace.Apron)
                {
                    // A short cove pulls the hollow back from the build
                    // site. Exposed bluffs reverse strike. Both weather down
                    // six percent on that bank, keeping the same saddle.
                    if(face==BedFace.Hollow) axis-=sign*(Limit(face)/(profile.Length-1)-stride);
                    if((face==BedFace.Bluff)==windward) span=span*94/100;
                    reverse=face==BedFace.Bluff && windward;
                    sign=-sign;
                }
                this.terraces=terraces;
                segments=folded ? 2 : 1;
                knots=new Section[segments*(profile.Length-1)+1];
                for(int i=0;i<profile.Length;i++)
                {
                    int index=reverse ? profile.Length-1-i : i;
                    var p=profile[index];
                    ref Section k=ref knots[segments*i];
                    k.X=axis+sign*span*p.Drift/1000;
                    k.H=span*p.Height/1000;
                    if(!terraces) continue;

                    // Drain the low col without moving either summit.
                    if(index==profile.Length/2) k.H=span*(face==BedFace.Bluff ? 287 : 221)/1000;
                    var step=(face==BedFace.Bluff ? bench : fold)[index];
                    k.West=Math.Max(Tip,span*(sign>0 ? step.Outer : step.Inner)/1000);
                    k.East=Math.Max(Tip,span*(sign>0 ? step.Inner : step.Outer)/1000);
                    Fit(ref k,i*stride,0);

                    if(!folded || i==0) continue;
                    var a=knots[2*i-2];
                    ref Section turn=ref knots[2*i-1];
                    turn.X=(a.X+k.X)/2;
                    turn.H=(a.H+k.H)/2;
                    var fault=shear[reverse ? index : index-1];
                    int dip=sign*span*fault.Lip/1000;
                    turn.West=Math.Max(Tip,(a.West+k.West)/2+dip);
                    turn.East=Math.Max(Tip,(a.East+k.East)/2-dip);
                    // Across a half-run the added horizontal travel must
                    // leave both adjacent faces below unit grade.
                    int slack=15*stride/16-Math.Abs(k.H-a.H);
                    int bend=Math.Max(0,slack*4/7-Math.Abs(k.X-a.X)/2);
                    int offset=(face==BedFace.Bluff ? sign : -sign)*span*fault.Bend/1000;
                    Fit(ref turn,i*stride-stride/2,Math.Clamp(offset,-bend,bend));
                }

                void Fit(ref Section k,int distance,int offset)
                {
                    // Leave a three-pitch half-span at the depot, tapering
                    // to the original two-pitch work lane beyond the pad.
                    const int pad=3*RidgeMap.ReliefPitch,lane=2*RidgeMap.ReliefPitch;
                    int room=Math.Max(lane,pad-Math.Max(0,distance-2*pad)/3);
                    int inner=face==BedFace.Bluff ? room-lane : 0;
                    int outer=face==BedFace.Hollow ? room : 0;
                    int west=left+(sign>0 ? outer : inner);
                    int east=right-(sign<0 ? outer : inner);
                    int half=Tip+(8*k.H+6)/7;
                    if(offset!=0)
                        k.X+=Math.Clamp(offset,Math.Min(0,west+half-k.X),Math.Max(0,east-half-k.X));
                    k.WestToe=Spread(k.X-west,k.H,span);
                    k.EastToe=Spread(east-k.X,k.H,span);
                }
            }

            // Keep a quarter of the spare shoulder clear, including
            // the rounded tip allowance. All limits are affine between
            // knots, so the toe stays inside the public strip throughout.
            private static int Spread(int room,int h,int span)
            {
                int spare=room-Tip/2-(8*h+6)/7;
                return Math.Clamp(3*spare/4,0,3*span/8);
            }

            internal void AddPeaks(List<(int X,int Y)> peaks)
            {
                for(int i=1;i+1<knots.Length;i++)
                    if(knots[i].H>knots[i-1].H && knots[i].H>knots[i+1].H)
                        peaks.Add((knots[i].X,start-i*stride/segments));
            }

            internal bool Intersects(int l,int t,int r,int b)=>
                l<right && r>left && t<start && b>end;

            // Smooth transverse shoulders with a 7:8 limit. Smoothstep
            // has a maximum derivative of 1.5. The largest successive
            // height plus drift contribution is (320+365*7/8)/1000,
            // keeping the other axial derivative below 0.96 as well.
            private static int Height(int crest,int distance)
            {
                int fall=distance<Tip ? distance*distance/(2*Tip) : distance-Tip/2;
                int h=crest-fall*7/8;
                return h<=0 ? 0 : h>=Tip/2 ? h-Tip/4 : h*h/Tip;
            }

            private Section Station(int y)
            {
                int d=(start-Math.Clamp(y,end,start))*segments;
                int i=Math.Min(d/stride,knots.Length-2);
                long t=(d-i*stride)*Unit/stride;
                // Older surveys keep their exact smooth interpolation.
                long w=segments==1 ? t*t*(3*Unit-2*t)/(Unit*Unit) : t;
                var a=knots[i]; var b=knots[i+1];
                int Blend(int first,int last)=>first+(int)((last-first)*w/Unit);
                var p=new Section{ X=Blend(a.X,b.X),H=Blend(a.H,b.H) };
                if(terraces)
                {
                    p.West=Blend(a.West,b.West); p.East=Blend(a.East,b.East);
                    p.WestToe=Blend(a.WestToe,b.WestToe); p.EastToe=Blend(a.EastToe,b.EastToe);
                }
                return p;
            }

            // Carry one eighth of the flank gradient over the landing
            // for drainage. The upper face keeps its slope below the lip.
            // The two planes along each run share their edge. Changes
            // of strike do not smooth over the fault or lift the crest.
            private static int Traverse(int d,int start,int shift)=>
                d-Math.Clamp((d-start)*7/8,0,shift);

            internal int Rise(int x,int y)
            {
                var p=Station(y);
                int d=Math.Abs(x-p.X);
                if(terraces) d=x<p.X ? Traverse(d,p.West,p.WestToe) : Traverse(d,p.East,p.EastToe);
                return Height(p.H,d);
            }

            // Bound crest drift and rise independently. Each component
            // is monotone between knots. Enclose a whole site or ray,
            // becoming exact at a single integer station.
            internal (int Low,int High) Bounds(int l,int t,int r,int b)
            {
                var first=Station(t);
                int x0=first.X,x1=x0,h0=first.H,h1=h0;
                var min=first; var max=first;
                void Include(Section p)
                {
                    x0=Math.Min(x0,p.X); x1=Math.Max(x1,p.X);
                    h0=Math.Min(h0,p.H); h1=Math.Max(h1,p.H);
                    if(!terraces) return;
                    min.West=Math.Min(min.West,p.West); max.West=Math.Max(max.West,p.West);
                    min.East=Math.Min(min.East,p.East); max.East=Math.Max(max.East,p.East);
                    min.WestToe=Math.Min(min.WestToe,p.WestToe); max.WestToe=Math.Max(max.WestToe,p.WestToe);
                    min.EastToe=Math.Min(min.EastToe,p.EastToe); max.EastToe=Math.Max(max.EastToe,p.EastToe);
                }
                Include(Station(b));
                // Count half-millimetres on a split run. The joint can
                // lie between adjacent integer coordinates on a short bed.
                int low=(start-Math.Clamp(b,end,start))*segments;
                int high=(start-Math.Clamp(t,end,start))*segments;
                for(int i=low/stride+1;i*stride<high;i++) Include(knots[i]);
                int far=Math.Max(x1-l,r-x0);
                int near=Math.Max(0,Math.Max(x0-r,l-x1));
                // Traverse increases with distance and setback, decreases
                // with spread. Across the crest the original far limit is
                // conservative since a landing can only add height.
                if(terraces && r<x0)
                {
                    near=Traverse(near,min.West,max.WestToe);
                    far=Traverse(far,max.West,min.WestToe);
                }
                else if(terraces && l>x1)
                {
                    near=Traverse(near,min.East,max.EastToe);
                    far=Traverse(far,max.East,min.EastToe);
                }
                return (Height(h0,far),Height(h1,near));
            }
        }

        // V16. Continue the first return inland as a folded spur. Its
        // centre follows the surveyed point and recess. Its flanks die at
        // the quay and the turn into the outer beach. The front stays two
        // full terrain cells behind the oblique lip. End at the actual
        // northern toe, which is constant outside each clamped corner.
        private readonly Spur[]? spurs;
        public (int X,int Y) SpurPeak(int bank)
        {
            if((uint)bank>=RidgeMap.Banks) throw new ArgumentOutOfRangeException(nameof(bank));
            if(spurs==null) throw new InvalidOperationException("No surveyed headland on this coast.");
            var point=spurs[bank].Peak;
            return (OriginX+(bank==0 ? -1 : 1)*(SideStart+point.R),point.Y);
        }

        // Additional height in public survey mm on the cape and woodland.
        // Planting and dry contact use exactly the same envelope as Grade.
        public int RockRise(int x,int y)
        {
            int corner=SideStart-Math.Abs(x-OriginX);
            if(spurs==null || y>=ShelfTop) return 0;
            var spur=spurs[x<OriginX ? 0 : 1];
            if(corner<0) return spur.Rise(-corner,y,ShelfTop-northern!.At(x));
            if(y<=ShelfTop-Slope) return OutcropRise(x,y);
            long fold=spur.Woodland(corner,ShelfTop-y);
            if(fold==0) return 0;
            int h=relief!.InlandGrade(x,y);
            long baseWeight=Weight(ShelfTop-y,northern!.At(x));
            return Elevation(h,Lift(baseWeight,fold),Unit)-Elevation(h,baseWeight,Unit);
        }

        // Broad phase for rays crossing either raised face. Reject only
        // boxes disjoint from the support of both Rise and Woodland.
        public bool MayCrossRock(int x,int y,int tx,int ty)
        {
            if(spurs==null || Math.Min(y,ty)>=ShelfTop) return false;
            int west=OriginX-SideStart,east=OriginX+SideStart;
            int l=Math.Min(x,tx),r=Math.Max(x,tx),b=Math.Max(y,ty);
            return spurs[0].Overlaps(west-r,west-l,b,ShelfTop) ||
                spurs[1].Overlaps(l-east,r-east,b,ShelfTop) ||
                CrossesOutcrop(l,Math.Min(y,ty),r,b);
        }

        private static long Lift(long initial,long fold)=>initial+(Unit-initial)*fold/Unit;

        private readonly struct Spur
        {
            internal readonly int Top;
            private readonly int crest,width;
            private readonly long tilt,erosion;

            internal Spur(int front,long tilt,int crest,int width,bool gullies)
            {
                Top=front+2*RidgeMap.ReliefPitch;
                this.tilt=tilt;
                this.crest=crest;
                this.width=width;
                // On gully profiles reserve slope for the slant of the
                // foot. A channel adds at most 0.34 × 0.949 < 1/3 to it.
                // Clamp per bank during construction. The old grades
                // and interval tests never pass through a displacement.
                erosion=gullies ? Math.Clamp(3*(96*Unit/100-tilt),0,Unit) : 0;
            }

            // The wider point carries a longer face. In both cases the
            // two ledges turn up before reaching the former shallow crest.
            private int Run=>2*crest/3;
            internal (int R,int Y) Peak=>(crest,Foot(crest)+Run);
            private int Foot(int r)=>Top+(int)((r*tilt+Unit-1)/Unit);
            private static long Ramp(int rise,int run)=>
                rise<=0 ? 0 : rise>=run ? Unit : rise*Unit/run;
            private long Across(int r)=>r<=crest ? Ramp(r,crest) : Ramp(width-r,width-crest);
            private long Along(int y,int foot,int toe)=>y<=foot+Run ?
                Ramp(y-foot,Run) : Ramp(toe-y,toe-foot-Run);

            // The side, face and oblique bedding are three intersecting
            // planes. The oblique run extends a fifth farther, throwing the
            // ledge towards the exposed end. Bevel their corner with the
            // fourth plane. Each advancing coordinate can only lift the
            // result, so the interval tests below enclose every junction.
            private static int Bedding(int across,int inland,int run)=>
                6*RockStrike*run+5*(across+RockStrike*inland);

            private static long Facet(long side,long face,int across,int inland,int run)
            {
                long bed=Ramp(Bedding(across,inland,run),6*RockStrike*run);
                long cut=Math.Min(bed,Math.Min(face,side));
                long bevel=Math.Max(0,side+face-Unit);
                // Sixteenths of a run. Round the first and last eighths
                // to zero slope, leaving two planar faces with a bench
                // between. The steeper face rises at most 27:32 on the cape.
                long t=4*(3*cut+bevel);
                if(t<2*Unit) return t*t/(64*Unit);
                if(t<6*Unit) return Unit/16+3*(t-2*Unit)/32;
                if(t<9*Unit) return 7*Unit/16+(t-6*Unit)/48;
                if(t<14*Unit) return Unit/2+7*(t-9*Unit)/80;
                long top=16*Unit-t;
                return Unit-top*top/(64*Unit);
            }

            private int Height(long x,long y,int r,int station)=>
                (int)(((3*crest/8)*Facet(x,y,r-crest,station-Peak.Y,Run)+Unit/2)/Unit);

            // V17. Two channels between resistant beds on the forward
            // face. Sample farther seaward along the same radial column.
            // All distances below are survey mm. Strike projects onto
            // (3,1)/sqrt(10) plus 0.18 of the seaward run, in millionths.
            // The dry lip, summit, inland toe and working quay stay fixed.
            private static long Strike(int radial,int run)=>948683L*radial+496228L*run;

            // Rounded minimum, monotone in either argument. Squaring is
            // confined to the joining width even for a long ray interval.
            private static long Join(long a,long b,int width)
            {
                long v=Math.Max(0,width-Math.Abs(a-b));
                return Math.Min(a,b)-v*v/(4*width);
            }

            // Each slot has a long windward side and a steeper lee side.
            // Separate endpoints let Bounds enclose both flanks even
            // where a rectangle straddles a channel centre or both beds.
            private static long Slot(long left,long right,int centre)=>
                Join(340*(left+(2400-centre)*Unit)/(1000*Unit),
                    500*((1640+centre)*Unit-right)/(1000*Unit),134);

            // Keep one eighth of a survey cell above both lower edges.
            // The oblique bed can end before the face. A shift right up to
            // either edge erases the first raised mm after quantization.
            private int Clearance(int r,int run,int depth)=>
                Math.Min(depth,Bedding(r-crest,-run,Run)/(5*RockStrike))-RidgeMap.ReliefPitch/8;

            private int Shift(int advance,int depth,long left,long right)
            {
                if(advance<=0 || depth<=0) return 0;
                long cut=Math.Max(Slot(left,right,160),Slot(left,right,5320));
                if(cut<=0) return 0;
                // The rise gains at most 27/32 per mm. A 17% stretch
                // stays below unit pitch. The return shortens by at most
                // 65%, so station order cannot reverse. Round the last
                // 164 mm into the undisturbed slope.
                long ends=Join(17L*advance/100,65L*depth/100,145);
                long v=Join(ends,cut,124);
                const int blend=82;
                long eased=v<=0 ? 0 : v>=2*blend ? v-blend : v*v/(4*blend);
                return (int)(erosion*eased/Unit);
            }

            internal int Rise(int r,int y,int toe)
            {
                if(r<=0 || r>=width || y<=Top || y>=toe) return 0;
                int foot=Foot(r);
                if(erosion>0 && y<Peak.Y)
                {
                    int run=Peak.Y-y,depth=y-foot;
                    long q=Strike(r-crest,run);
                    y-=Shift(Math.Min(run,Run-depth),Clearance(r,run,depth),q,q);
                }
                return Height(Across(r),Along(y,foot,toe),r,y);
            }

            // The woodland reaches farther laterally. Preserve the service
            // lane and start below the working apron. Its inward face and
            // its blend with the current ground are both monotone along Y.
            private int BeltWidth=>crest+2*RidgeMap.ReliefPitch;
            private int WoodCrest=>ServiceDistance+BeltWidth;
            private long Belt(int d)=>Ramp(BeltWidth-Math.Abs(d-WoodCrest),BeltWidth);
            private long Forest(long across,int d,int outward)
            {
                int reach=2*Run,climb=Slope-2*RidgeMap.ReliefPitch-outward;
                return Facet(across,Ramp(climb,reach),WoodCrest-d,climb-reach,reach);
            }
            internal bool Overlaps(int l,int r,int bottom,int shelfTop)=>
                bottom>Top && l<width && r>0 ||
                bottom>shelfTop-Slope && r>-(WoodCrest+BeltWidth) && l< -ServiceDistance;
            internal long Woodland(int d,int outward)=>
                d<=ServiceDistance || d>=WoodCrest+BeltWidth ? 0 : Forest(Belt(d),d,outward);

            internal (long Low,long High) WoodlandBounds(int l,int r,int near,int far)
            {
                if(r<=ServiceDistance || l>=WoodCrest+BeltWidth) return default;
                long low=Math.Min(Belt(l),Belt(r));
                long high=Belt(Math.Clamp(WoodCrest,l,r));
                // Across increases towards the sea, opposite to d.
                return (Forest(low,r,far),Forest(high,l,near));
            }

            // Bound all three planes independently. The crest sweeps a
            // monotonic interval as the slanting foot moves inland. Both
            // corner minima and an enclosed maximum survive subdivision.
            internal (int Low,int High) Bounds(int l,int t,int r,int b,int toe)
            {
                if(r<=0 || l>=width || b<=Top || t>=toe) return default;
                int first=Foot(Math.Max(0,l)),last=Foot(Math.Min(r,width));
                if(erosion>0 && t<Peak.Y)
                {
                    // Enclose every displaced station before bounding the
                    // original planes. Strike increases in both coordinates.
                    // A point collapses to its exact shift, so ray and site
                    // subdivision still terminate at a wire sample.
                    int far=Peak.Y-t,near=Peak.Y-b;
                    int minDepth=t-last,maxDepth=b-first;
                    long lo=Strike(l-crest,near),hi=Strike(r-crest,far);
                    int most=Shift(Math.Min(far,Run-minDepth),Clearance(r,near,maxDepth),hi,lo);
                    int least=Shift(Math.Min(near,Run-maxDepth),Clearance(l,far,minDepth),lo,hi);
                    t-=most;
                    b-=least;
                }
                long x0=Math.Min(Across(l),Across(r)),x1=Across(Math.Clamp(crest,l,r));
                long y0=Math.Min(Along(t,last,toe),Along(b,first,toe));
                long y1=b<first+Run ? Along(b,first,toe) : t>last+Run ? Along(t,last,toe) : Unit;
                return (Height(x0,y0,l,t),Height(x1,y1,r,b));
            }
        }

        // Erode the surveyed front by the dry working apron. A slope at
        // any along-shore coordinate uses the minimum clearance across the
        // full local strip, including headlands shorter than a terrain cell.
        // Anchor the inlet and mineral stations before smoothing the run.
        private sealed class Shoulder
        {
            private const int Pitch=RidgeMap.ReliefPitch;
            private const int ApronWidth=2*DryLength;
            private readonly int origin;
            private readonly int[] knots;
            private readonly bool estuary;
            private int[] front;
            internal int Maximum { get; private set; }
            internal Shoulder(int first,int last,bool estuary)
            {
                // Share the interior relief grid's half-pitch ghost rows.
                this.estuary=estuary;
                origin=first-Pitch/2;
                knots=new int[(last-first+Pitch-1)/Pitch+2];
                Array.Fill(knots,int.MaxValue);
                front=new int[knots.Length];
            }
            internal void Trace(int start,int from,int end,int to)
            {
                if(end<start) { (start,end)=(end,start); (from,to)=(to,from); }
                // The extra pitch covers both knots interpolated at a
                // query. Round the nearer clipped endpoint down to dry mm.
                // Keep full apron depth and swept clearance on every
                // working face. Between them leave room for contact and
                // the tide lip, allowing the hillside to meet the shore.
                int margin=estuary && from!=to ? 2*Pitch : ApronWidth;
                int pad=margin+Pitch;
                int first=Math.Max(0,(start-pad-origin+Pitch-1)/Pitch);
                for(int i=first;i<knots.Length && origin+i*Pitch<=end+pad;i++)
                {
                    int at=origin+i*Pitch+(from<to ? -pad : pad);
                    int dx=Math.Clamp(at,start,end)-start;
                    int sample=from+(int)((long)(to-from)*dx/(end-start));
                    knots[i]=Math.Min(knots[i],sample-margin-1);
                    int offset=origin+i*Pitch-start;
                    if(offset>=0 && offset<=end-start)
                        front[i]=from+(int)((long)(to-from)*offset/(end-start));
                }
            }
            private static int Tent(int[] samples,int i,int radius)
            {
                long total=0;
                for(int j=-radius;j<=radius;j++)
                    total+=(long)(radius+1-Math.Abs(j))*samples[Math.Clamp(i+j,0,samples.Length-1)];
                return (int)(total/((radius+1)*(radius+1)));
            }

            internal void Finish(RidgeCoast chart,int direction,int wind)
            {
                bool north=direction==0;
                int standard=north ? Slope : SideRun;
                Maximum=standard+ExtraRun;
                var rise=new int[knots.Length];
                var min=new int[knots.Length];
                var max=new int[knots.Length];
                int Corner(int p)=>north ? chart.SideStart-Math.Abs(p-OriginX) : p-chart.ShelfTop;
                for(int i=0;i<knots.Length;i++)
                {
                    int p=origin+i*Pitch;
                    int x=north ? p : OriginX+direction*chart.SideStart;
                    int y=north ? chart.ShelfTop : p;
                    int free=north ? Math.Min(Math.Abs(x-OriginX)-RidgeMap.ReliefShoe,
                        Math.Min(Math.Abs(x-chart.seams[0].X),Math.Abs(x-chart.seams[1].X))-DockHalf)
                        : Math.Abs(p-chart.seams[direction<0 ? 2 : 3].Y)-DockHalf;
                    int adjust=Math.Max(0,free-Pitch);
                    int outer=estuary ? (north ? Apron+Slope : ReturnWidth) : Maximum;
                    int room=Math.Clamp(knots[i],standard,outer);
                    max[i]=Math.Min(room,standard+Math.Min(adjust,Math.Max(0,Corner(p)-ApronWidth)));
                    rise[i]=chart.relief!.InlandGrade(x,y)-BankHeight;
                    int bench=Math.Min(standard,Math.Max(north ? 19000 : 17000,rise[i]*49/10));
                    min[i]=Math.Max(bench,standard-adjust);
                    if(front[i]==0) front[i]=north ? Apron : SideRun;
                }

                // Propagate both run limits at 0.46 m per metre along the
                // shore. A fixed station still pins its immediate neighbours.
                const int step=Pitch*46/100;
                void Limit(int i,int from)
                {
                    min[i]=Math.Max(min[i],min[from]-step);
                    max[i]=Math.Min(max[i],max[from]+step);
                }
                for(int i=1;i<knots.Length;i++) Limit(i,i-1);
                for(int i=knots.Length-2;i>=0;i--) Limit(i,i+1);

                // Vary the wet foot with both terrain mass and exposure.
                // Round off the windward corner on a different axis from
                // the lee one before smoothing within the certified limits.
                const int radius=DockHalf/Pitch;
                for(int i=0;i<knots.Length;i++)
                {
                    int p=origin+i*Pitch;
                    bool exposed=(north ? p<OriginX : direction<0)==(wind==0);
                    int span=north ? exposed ? 100000 : 48000 : exposed ? 48000 : 92000;
                    int terminal=north ? exposed ? 20000 : 43000 : exposed ? 32000 : 17000;
                    long u=(long)Math.Clamp(Corner(p),0,span)*Unit/span;
                    long blend=u*u*(3*Unit-2*u)/(Unit*Unit);
                    int mass=Tent(rise,i,radius)-6500;
                    int face=Tent(front,i,radius)-(north ? 107000 : 76000);
                    int head=Math.Min(max[i],standard+8000+mass*15/2+face*85/100);
                    int run=terminal+(int)((head-terminal)*blend/Unit);
                    if(estuary)
                    {
                        // Continue each divide down to the exposed foot.
                        // A sheltered low shoulder drains to a wider beach.
                        // Keep the working and mineral pins above, including
                        // the river toe and the two clamped corner joins.
                        int beach=Math.Clamp((exposed ? 2 : 5)*Pitch-mass*2,0,ApronWidth);
                        int foot=Tent(front,i,radius)-beach;
                        int ledge=Math.Min(standard,terminal+Pitch*4);
                        run=ledge+(int)((Math.Min(max[i],foot)-ledge)*Math.Min(Unit,3*blend)/Unit);
                    }
                    knots[i]=Math.Clamp(run,min[i],max[i]);
                }
                front=Array.Empty<int>();
                var raw=(int[])knots.Clone();
                for(int i=0;i<knots.Length;i++)
                {
                    knots[i]=Math.Clamp(Tent(raw,i,radius+1),min[i],max[i]);
                    Maximum=Math.Max(Maximum,knots[i]);
                }
            }
            internal int At(int x)
            {
                int q=Math.Clamp(x-origin,Pitch/2,(knots.Length-1)*Pitch-Pitch/2);
                int i=q/Pitch;
                return knots[i]+(int)((long)(knots[i+1]-knots[i])*(q%Pitch)/Pitch);
            }
        }

        // A steady main grade with quadratic joins over the first and last
        // 16 percent. Both endpoints have zero slope. Increasing the run
        // can only raise this weight at a fixed outward distance.
        private static long Weight(int outward,int length)
        {
            if(outward<=0) return Unit;
            if(outward>=length) return 0;
            const long ease=Unit*16/100;
            long t=Unit-outward*Unit/length;
            long h=t<ease ? t*t/(2*ease) : t>Unit-ease ?
                Unit-ease-(Unit-t)*(Unit-t)/(2*ease) : t-ease/2;
            return h*Unit/(Unit-ease);
        }

        private static int Elevation(int ground,long north,long side)=>
            BankHeight+(int)(((long)(ground-BankHeight)*north*side+Unit*Unit/2)/(Unit*Unit));

        // A footprint bisection supplies a box on one side of the grid.
        // Project it onto the edge. Both the clamped terrain triangles and
        // the slope lengths are linear between half-pitch stations. Bound
        // these factors independently before multiplying the two slopes.
        internal (int Low,int High) DryBounds(int l,int t,int r,int b)
        {
            int left=OriginX-SideStart,right=OriginX+SideStart;
            bool north=b<=ShelfTop;
            int axis=north ? ShelfTop : r<=left ? left : right;
            int start=north ? Math.Clamp(l,left,right) : Math.Max(t,ShelfTop);
            int end=north ? Math.Clamp(r,left,right) : Math.Max(b,ShelfTop);
            var side=(r<=OriginX ? western : eastern)!;
            int min=int.MaxValue,max=int.MinValue,minN=int.MaxValue,maxN=int.MinValue;
            int minS=int.MaxValue,maxS=int.MinValue;
            void Include(int offset)
            {
                int x=north ? offset : axis,y=north ? axis : offset;
                int height=relief!.InlandGrade(x,y);
                int n=northern!.At(x),s=side.At(y);
                min=Math.Min(min,height); max=Math.Max(max,height);
                minN=Math.Min(minN,n); maxN=Math.Max(maxN,n);
                minS=Math.Min(minS,s); maxS=Math.Max(maxS,s);
            }
            Include(start);
            const int half=RidgeMap.ReliefPitch/2;
            for(int q=start+(half-start%half)%half;q<end;q+=half)
                if(q>start) Include(q);
            if(end!=start) Include(end);
            int near=Math.Abs(Math.Clamp(OriginX,l,r)-OriginX);
            int far=Math.Max(Math.Abs(l-OriginX),Math.Abs(r-OriginX));
            long lowN=Weight(ShelfTop-t,minN),highN=Weight(ShelfTop-b,maxN);
            if(spurs!=null && t<ShelfTop && b>ShelfTop-Slope && near<SideStart)
            {
                var west=spurs[0].WoodlandBounds(l-left,r-left,ShelfTop-b,ShelfTop-t);
                var east=spurs[1].WoodlandBounds(right-r,right-l,ShelfTop-b,ShelfTop-t);
                lowN=Lift(lowN,Math.Max(west.Low,east.Low));
                highN=Lift(highN,Math.Max(west.High,east.High));
            }
            int low=Elevation(min,lowN,Weight(far-SideStart,minS));
            int high=Elevation(max,highN,Weight(near-SideStart,maxS));
            if(spurs!=null && t<ShelfTop && far>SideStart)
            {
                var west=spurs[0].Bounds(left-r,t,left-l,b,ShelfTop-northern!.At(left));
                var east=spurs[1].Bounds(l-right,t,r-right,b,ShelfTop-northern.At(right));
                low+=Math.Max(west.Low,east.Low);
                high+=Math.Max(west.High,east.High);
            }
            if(beds!=null && t<ShelfTop-Slope)
            {
                int floor=0,ceiling=0;
                foreach(var bed in beds)
                    if(bed.Intersects(l,t,r,b))
                    {
                        var range=bed.Bounds(l,t,r,b);
                        floor=Math.Max(floor,range.Low);
                        ceiling=Math.Max(ceiling,range.High);
                    }
                low+=floor; high+=ceiling;
            }
            return (low,high);
        }

        private readonly ShoreCut[] cuts;
        private readonly RidgeTileRanges? cutIndex;
        public ReadOnlySpan<ShoreCut> Cuts=>cuts;

        private bool IntersectsCut(int l,int t,int r,int b,bool dry)
        {
            if(cutIndex==null) return false;
            foreach(int id in new RidgeTileRanges.Candidates(cutIndex,l,t,r,b))
                if(cuts[id].Meets(l,t,r,b,dry)) return true;
            return false;
        }

        private bool OverlapsCut(in RidgeSite site,bool dry,int setback=0)
        {
            if(cutIndex==null) return false;
            int hx=site.HalfX+setback,hy=site.HalfY+setback;
            foreach(int id in new RidgeTileRanges.Candidates(cutIndex,site.X-hx,site.Y-hy,site.X+hx,site.Y+hy))
                if(cuts[id].Overlaps(site,dry,setback)) return true;
            return false;
        }

        internal bool CutsClear(double x,double y,double tx,double ty,int halfX,int halfY,bool sailing=false)
        {
            if(cutIndex==null) return true;
            int l=(int)Math.Floor(Math.Min(x,tx)-.5)-halfX,r=(int)Math.Ceiling(Math.Max(x,tx)+.5)+halfX;
            int t=(int)Math.Floor(Math.Min(y,ty)-.5)-halfY,b=(int)Math.Ceiling(Math.Max(y,ty)+.5)+halfY;
            if(t>ShelfTop-Slope && l>=OriginX-SideEnd && r<=OriginX+SideEnd) return true;
            foreach(int id in new RidgeTileRanges.Candidates(cutIndex,l,t,r,b))
            {
                double first=0,last=1;
                if(cuts[id].Clip(x,y,tx-x,ty-y,halfX,halfY,sailing,ref first,ref last)) return false;
            }
            return true;
        }

        internal bool IntersectsDry(int x,int y,int tx,int ty)=>IntersectsDry(x,y,tx,ty,1,1);
        internal bool IntersectsDry(int x,int y,int tx,int ty,int numerator,int denominator)
        {
            var ray=new ShoreRay(x,y,tx,ty,numerator,denominator);
            int l=Math.Min(x,tx),r=Math.Max(x,tx),t=Math.Min(y,ty),b=Math.Max(y,ty);
            foreach(int id in new RidgeTileRanges.Candidates(LandIndex,l,t,r,b))
                if(ray.Meets(land[id])) return true;
            if(cutIndex!=null)
                foreach(int id in new RidgeTileRanges.Candidates(cutIndex,l,t,r,b))
                    if(cuts[id].Hits(ray)) return true;
            return false;
        }
    }
}
