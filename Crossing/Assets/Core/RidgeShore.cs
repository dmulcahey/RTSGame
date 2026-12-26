#nullable enable
using System;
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
        public int MaximumNorthSlope=>Slope+(relief!=null ? ExtraRun : 0);
        public int MaximumSideEnd=>SideEnd+(relief!=null ? ExtraRun : 0);
        internal int SideToe(int x,int y)=>relief==null ? SideEnd :
            SideStart+(x<OriginX ? western : eastern)!.At(y);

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
            private int[] front;
            internal Shoulder(int first,int last)
            {
                // Share the interior relief grid's half-pitch ghost rows.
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
                const int pad=ApronWidth+Pitch;
                int first=Math.Max(0,(start-pad-origin+Pitch-1)/Pitch);
                for(int i=first;i<knots.Length && origin+i*Pitch<=end+pad;i++)
                {
                    int at=origin+i*Pitch+(from<to ? -pad : pad);
                    int dx=Math.Clamp(at,start,end)-start;
                    int sample=from+(int)((long)(to-from)*dx/(end-start));
                    knots[i]=Math.Min(knots[i],sample-ApronWidth-1);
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
                    int room=Math.Clamp(knots[i],standard,standard+ExtraRun);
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
                    knots[i]=Math.Clamp(run,min[i],max[i]);
                }
                front=Array.Empty<int>();
                var raw=(int[])knots.Clone();
                for(int i=0;i<knots.Length;i++)
                    knots[i]=Math.Clamp(Tent(raw,i,radius+1),min[i],max[i]);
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
            return (Elevation(min,Weight(ShelfTop-t,minN),Weight(far-SideStart,minS)),
                Elevation(max,Weight(ShelfTop-b,maxN),Weight(near-SideStart,maxS)));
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
