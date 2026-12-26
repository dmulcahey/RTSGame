#nullable enable
using System;
using System.Threading;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class RidgeMap
    {
        // V14 surveys store no private deployment information. Derive one
        // immutable heightfield for all placements, coverings and viewers.
        // Dimensions are wire mm. The 2 m terrain pitch divides StationStep.
        public const int ReliefPitch=StationStep, ReliefShoe=22000, ReliefCollar=3000;
        private const int RearHeight=FirstRise+FinalRise;
        // Round the protected civic, depot and outboard anchor footprints
        // outwards to full terrain cells. The two intervening access ramps
        // share the same gradient and set the steepest single-axis grade.
        private const int CivicEnd=(CivicCentre+CivicWidth/2+ReliefPitch-1)/ReliefPitch*ReliefPitch;
        private const int DepotStart=(DepotCentre-DepotWidth/2)/ReliefPitch*ReliefPitch;
        private const int DepotEnd=(DepotCentre+DepotWidth/2+ReliefPitch-1)/ReliefPitch*ReliefPitch;
        private const int AnchorStart=(BayOuter-RingDiameter/2)/ReliefPitch*ReliefPitch;
        private const int AccessRun=DepotStart-CivicEnd+AnchorStart-DepotEnd;
        private const int CellRise=(RearHeight-ShelfRise)*ReliefPitch/AccessRun;
        private ReliefGrid? reliefSurface;
        internal ReliefGrid ReliefSurface=>Volatile.Read(ref Survey.reliefSurface) ??
            PublishGeometry(ref Survey.reliefSurface,new ReliefGrid(Survey));
        public int HighGround=>Relief ? ReliefSurface.Maximum : RearHeight;

        internal sealed class ReliefGrid
        {
            internal const int Pitch=ReliefPitch;
            private const int Guard=Pitch/2;
            internal readonly int Left,Top,Right,Bottom,Maximum;
            private readonly int columns;
            private readonly short[] samples;

            internal ReliefGrid(RidgeMap map)
            {
                if(!map.Relief) throw new InvalidOperationException("This survey has no relief grid.");
                // Odd metre extents land midway through the outside cell.
                // One ghost row keeps all terrain triangles the same size.
                Left=OriginX-map.LandMargin-Guard;
                Right=OriginX+map.LandMargin+Guard;
                Top=map.ShelfTop-Guard;
                Bottom=map.Bottom+Guard;
                columns=(Right-Left)/Pitch+1;
                int rows=(Bottom-Top)/Pitch+1;
                samples=new short[rows*columns];
                var support=new short[samples.Length];
                for(int seat=0;seat<Banks;seat++)
                {
                    var bank=new Landform(map,seat);
                    int sign=BankSign(seat);
                    for(int j=0;j<rows;j++)
                    for(int i=seat;i<=columns/2;i++)
                    {
                        int h=bank.Elevation(i*Pitch,SouthY-(Top+j*Pitch),out bool fixedSite);
                        int index=j*columns+columns/2+sign*i;
                        samples[index]=checked((short)h);
                        support[index]=fixedSite ? (short)-h : Free;
                    }
                }
                // Clip steep shoulders, round their joins over one pitch,
                // then restore the exact bearing of every protected plot.
                // Both temporary buffers die with this cold survey build.
                Limit(samples,rows);
                var rounded=new short[samples.Length];
                for(int i=0;i<samples.Length;i++)
                    rounded[i]=Round(samples,i,1,i%columns,columns);
                for(int i=0;i<samples.Length;i++)
                {
                    if(support[i]==Free)
                    {
                        samples[i]=Round(rounded,i,columns,i/columns,rows);
                        support[i]=0;
                    }
                    else samples[i]=(short)-support[i];
                }
                // Separable min-plus distance transforms. A cell cannot
                // climb faster than the access ramps from any lower point,
                // or descend faster than that from a fixed bearing. The
                // maximum of those two bounded fields obeys the same bound.
                Limit(samples,rows);
                Limit(support,rows);
                for(int i=0;i<samples.Length;i++)
                {
                    int h=Math.Max(samples[i],-support[i]);
                    samples[i]=(short)h;
                    Maximum=Math.Max(Maximum,h);
                }
            }

            private const short Free=1; // Protected heights are stored negated.
            private static short Round(short[] h,int i,int step,int p,int count)
            {
                // Separable 1 4 6 4 1 binomial kernel, clamped endpoints.
                int lo=i-Math.Min(2,p)*step,hi=i+Math.Min(2,count-1-p)*step;
                return (short)((h[lo]+4*h[Math.Max(lo,i-step)]+6*h[i]+
                    4*h[Math.Min(hi,i+step)]+h[hi]+8)/16);
            }

            // A three-metre normal collar continues a varying coastal profile.
            // The rows straddling each odd-metre feeder lip share its grade.
            private const int CollarCells=(ReliefCollar+Guard)/Pitch;
            private static int Rise(int edge,int count)=>
                edge<=CollarCells || edge>=count-CollarCells ? 0 : CellRise;
            private void Limit(short[] h,int rows)
            {
                for(int j=0;j<rows;j++)
                {
                    int start=j*columns;
                    for(int i=1;i<columns;i++) Cap(h,start+i,1,Rise(i,columns));
                    for(int i=columns-2;i>=0;i--) Cap(h,start+i,-1,Rise(i+1,columns));
                }
                for(int j=1;j<rows;j++) LimitRow(h,j,columns,j,rows);
                for(int j=rows-2;j>=0;j--) LimitRow(h,j,-columns,j+1,rows);
            }
            private void LimitRow(short[] h,int row,int offset,int next,int rows)
            {
                int lip=SouthY-(Top+next*Pitch-Guard);
                int rise=lip==OldNorth || lip==ShelfEntry ? 0 : Rise(next,rows);
                for(int i=row*columns;i<(row+1)*columns;i++) Cap(h,i,offset,rise);
            }
            private static void Cap(short[] h,int i,int offset,int rise)
            {
                int bound=h[i-offset]+rise;
                if(h[i]>bound) h[i]=(short)bound;
            }
            internal int Height(int col,int row)=>samples[row*columns+col];

            // Both banks split NW to SE. Integral barycentric numerators
            // keep ground samples deterministic through replay and transfer.
            internal int Sample(int x,int y)
            {
                int u=Math.Clamp(x,Left+Guard,Right-Guard)-Left;
                int v=Math.Clamp(y,Top+Guard,Bottom-Guard)-Top;
                int row=v/Pitch,col=u/Pitch;
                int i=row*columns+col;
                int a=u-col*Pitch,b=v-row*Pitch;
                int h=a>b ? (Pitch-a)*samples[i]+(a-b)*samples[i+1]+b*samples[i+columns+1] :
                    (Pitch-b)*samples[i]+(b-a)*samples[i+columns]+a*samples[i+columns+1];
                return (h+Pitch/2)/Pitch;
            }

            // Rotated plate corners and their intersections need sub-mm
            // coordinates. Round the final elevation just as on the wire.
            internal int Sample(double x,double y)
            {
                double u=Math.Clamp(x,Left+Guard,Right-Guard)-Left;
                double v=Math.Clamp(y,Top+Guard,Bottom-Guard)-Top;
                int row=(int)v/Pitch,col=(int)u/Pitch;
                int i=row*columns+col;
                double a=u-col*Pitch,b=v-row*Pitch;
                double h=a>b ? (Pitch-a)*samples[i]+(a-b)*samples[i+1]+b*samples[i+columns+1] :
                    (Pitch-b)*samples[i]+(b-a)*samples[i+columns]+a*samples[i+columns+1];
                return (int)((h+Pitch/2)/Pitch);
            }
        }

        // Authored landforms in the same radial and north coordinates as
        // SurveyPoint. Keyed offsets translate connected spurs and gullies,
        // never individual vertices. Grade every prospective home, occupied
        // or not, and the public service courts into the natural slopes.
        private sealed class Landform
        {
            private const int One=4096;
            private readonly int margin,end,spine,bend,inner,turn;
            private readonly (int R,int N,int W,int D) south,north,yard,far,alloy;
            private readonly (int R,int N,int W,int D)[] homes=new (int,int,int,int)[StartsPerBank];

            internal Landform(RidgeMap map,int seat)
            {
                margin=map.LandMargin;
                end=map.NorthEnd;
                spine=map.Spine;
                // Keep each landing and its dispatch lane separately level.
                for(int i=0;i<StartsPerBank;i++)
                {
                    var p=map.Pad(Candidate(seat,i));
                    homes[i]=(Math.Abs(p.X-OriginX),SouthY-p.Y,9800,11300);
                }
                yard=(map.Inland(seat)-2500,map.YardZ(seat)+4500,10500,9800);
                (int,int,int,int) Court(int i)
                {
                    var p=map.Workyard(seat,i);
                    return (Math.Abs(p.X-OriginX),SouthY-p.Y,p.Width,p.Depth);
                }
                south=Court(0); north=Court(1);
                if(map.Expanded) far=Court(2);
                alloy=map.WildPocket(seat,map.HighAlloyRegion,false,reserveHigh:true);
                // The long arm of one ridge faces the other bank's saddle.
                int key=3200+seat*10;
                turn=BankSign(seat)*(map.WildRange(3199,0,100)==0 ? -1 : 1);
                bend=map.WildRange(key,-8000,8000);
                inner=map.WildRange(key+2,-11000,11000);
            }

            // Cubic easing and compact, oblique elliptical shoulders.
            // All products are bounded by 4,096 squared after normalising.
            private static int Ramp(int value,int low,int high)
            {
                if(value<=low) return 0;
                if(value>=high) return One;
                int t=(int)((long)(value-low)*One/(high-low));
                return (int)((long)t*t*(3*One-2*t)/(One*One));
            }
            private static int Blend(int a,int b,int t)=>(a*(One-t)+b*t+One/2)/One;
            private static int Spur(int r,int n,int width,int length,int skew,int rise)
            {
                if(Math.Abs(r)>=width) return 0;
                n-=skew*r/100;
                if(Math.Abs(n)>=length) return 0;
                int u=r*One/width,v=n*One/length;
                int w=Math.Max(0,One-(u*u+v*v)/One);
                return (int)((long)rise*w*w/(One*One));
            }

            private static int Lobe(int displacement,int width,int depth)
            {
                if(Math.Abs(displacement)>=width) return 0;
                int u=displacement*One/width,w=One-u*u/One;
                return (int)((long)depth*w*w/(One*One));
            }

            // Bend broad divides across both axes before cutting valleys.
            // Coordinates are millimetres on a common 210 m reference bank.
            // Only these landforms stretch with width. Roads, foundations
            // and shoreline distances remain at their surveyed world scale.
            private int Uplands(int r,int n)
            {
                int radial=r*210/(margin/1000);
                int x=radial+inner+Spur(radial-113000,n-102000,113000,54000,40,17000)
                    -Spur(radial-104000,n-245000,140000,76000,-37,19000);
                int z=n+bend+Spur(radial-131000,n-158000,56000,161000,40,16500)
                    -Spur(radial-188000,n-106000,38000,138000,40,11000);
                int h=2900+Blend(0,1550,Ramp(radial,57000,183000));
                if(turn>0)
                {
                    // Outboard headland, riverward spur and branching inlet.
                    h+=Spur(x-193000,z-114000,128000,97000,-38,5800);
                    h+=Spur(z-127000,x-127000,132000,41000,-30,3300);
                    h+=Spur(x-86000,z-41000,62000,54000,72,2650);
                    h-=Spur(x-111000,z-83000,56000,42000,-33,3700);
                    h-=Spur(x-112000,z-172000,96000,29000,-52,2350);
                    h+=Spur(x-155000,z-249000,113000,59000,32,5450);
                    h+=Spur(z-268000,x-60000,88000,49000,35,4100);
                    h-=Spur(x-123000,z-294000,81000,34000,64,2900);
                    h+=Spur(x-147000,z+22000,98000,43000,51,3900);
                }
                else
                {
                    // Inland divide and south-running drainage valley.
                    h+=Spur(x-128000,z-61000,109000,54000,68,6600);
                    h+=Spur(x-74000,z-125000,87000,65000,-31,6500);
                    h-=Spur(x-111000,z-123000,81000,42000,71,3000);
                    h+=Spur(z-185000,x-183000,127000,51000,32,5730);
                    h-=Spur(x-175000,z-159000,78000,44000,-71,3800);
                    h+=Spur(z-285000,x-90000,93000,70500,-85,6900);
                    h+=Spur(x-147000,z-277000,104000,52000,31,4350);
                    h-=Spur(z-292000,x-123000,104000,42000,-66,3200);
                    h+=Spur(x-65000,z+24000,92000,47000,-45,3200);
                    h-=Spur(x-132000,z-31000,94000,33000,78,2850);
                }
                // Cut alternating saddles through both outer boundaries.
                int side=Lobe(z-113000-turn*31000,90000,28000)+Lobe(z-253000-turn*30000,65000,24000);
                int head=Lobe(x-127000-turn*41000,74000,31000);
                h=Blend(h,h*(47000-side)/62000,Ramp(r,margin-23000-side,margin-ReliefCollar));
                h=Blend(h,h*(43000-head)/54000,Ramp(n,end-21000-head,end-ReliefCollar));
                return h-Spur(margin-r,end-n,85000,79000,23,3400);
            }

            // Chamfered distance to the protected plate, including the
            // vertices of every full cell touched by its footprint.
            private static int Gap(int r,int n,(int R,int N,int W,int D) p)
            {
                int x=Math.Max(0,Math.Abs(r-p.R)-p.W-ReliefPitch);
                int z=Math.Max(0,Math.Abs(n-p.N)-p.D-ReliefPitch);
                return Math.Max(x,z)+Math.Min(x,z)*3/8;
            }

            internal int Elevation(int r,int n,out bool fixedSite)
            {
                r=Math.Min(r,margin-ReliefCollar);
                n=Math.Clamp(n,SouthY-MaxY+ReliefCollar,end-ReliefCollar);
                if(Math.Abs(n-OldNorth)<=ReliefPitch/2) n=OldNorth;
                if(Math.Abs(n-ShelfEntry)<=ReliefPitch/2) n=ShelfEntry;
                int shore=Blend(0,ShelfRise,Ramp(n,OldNorth,ShelfEntry));
                fixedSite=r<=ReliefShoe;
                if(fixedSite) return shore;
                int h=Blend(shore,Uplands(r,n),Ramp(r,ReliefShoe,57000));

                bool seated=false;
                void Lot((int R,int N,int W,int D) p,int level,int feather)
                {
                    if(seated) return;
                    int distance=Gap(r,n,p);
                    if(distance>=feather) return;
                    seated=distance==0;
                    h=Blend(level,h,Ramp(distance,0,feather));
                }
                Lot(south,FirstRise,16500);
                Lot(north,Blend(0,FirstRise,Ramp(north.R,43000,53000)),18500);
                Lot(yard,FirstRise,19000);
                foreach(var home in homes) Lot(home,RearHeight,25000);
                if(end==LongEnd) Lot(far,far.R<110000 ? ShelfRise : 5100,22000);
                Lot(alloy,RearHeight,33000);
                fixedSite=seated;
                if(seated) return h;

                // Fit the civic road and its two circular-anchor foundations
                // locally. Let the high and low shoulders turn past their ends.
                int run=Math.Clamp(r-CivicEnd,0,DepotStart-CivicEnd)+Math.Clamp(r-DepotEnd,0,AnchorStart-DepotEnd);
                int apron=ShelfRise+(RearHeight-ShelfRise)*run/AccessRun;
                const int first=(CivicCentre-CivicWidth/2)/ReliefPitch*ReliefPitch;
                const int last=(BayOuter+RingDiameter/2+ReliefPitch-1)/ReliefPitch*ReliefPitch;
                int gapRoad=Math.Max(Math.Max(first-r,r-last),Math.Abs(n-spine)-CivicDepth/2-ReliefPitch);
                int gap=Math.Max(0,Math.Min(gapRoad,Math.Min(
                    Gap(r,n,(BayInner,spine,RingDiameter/2,RingDiameter/2)),
                    Gap(r,n,(BayOuter,spine,RingDiameter/2,RingDiameter/2)))));
                fixedSite=gap==0;
                return Math.Max(0,Blend(apron,h,Ramp(gap,0,24000)));
            }
        }
    }
}
