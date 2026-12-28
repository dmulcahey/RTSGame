#nullable enable
using System;

namespace Crossing
{
    public sealed partial class RidgeMap
    {
        // An arm's chart box covers both shoulders. Treat it as a broad
        // phase. Only the wet part of the two surveyed triangles blocks a
        // turn or a translation. A parked vehicle, wall or closed deck
        // never gets this exception, even in a custom route layer.
        internal bool DryTidalMargin(int i,(int L,int T,int R,int B) wall,
            double x,double y,double tx,double ty,int hx,int hy,double enter,double leave)
        {
            int row=i-TidalWallStart;
            var water=TidalWalls;
            if((uint)row>=(uint)water.Length) return false;
            var bank=water[row];
            if(wall!=(bank.L-hx,bank.T-hy,bank.R+hx,bank.B+hy)) return false;

            const int step=ReliefPitch;
            var grid=ReliefSurface;
            double dx=tx-x,dy=ty-y;
            static int Cell(double at,int origin)=>Math.Max(0,(int)((at-origin)/step));
            int first=Cell(y+Math.Min(dy*enter,dy*leave)-hy-.5,grid.Top);
            double last=Math.Min(grid.Bottom-1,y+Math.Max(dy*enter,dy*leave)+hy+.5);
            for(int j=first;grid.Top+j*step<=last;j++)
            {
                int top=grid.Top+j*step;
                double start=enter,end=leave;
                if(!Battlefield.Clip(y,dy,top-hy,top+step+hy,ref start,ref end)) continue;
                int left=Cell(x+Math.Min(dx*start,dx*end)-hx-.5,grid.Left);
                double right=Math.Min(grid.Right-1,x+Math.Max(dx*start,dx*end)+hx+.5);
                for(int k=left;grid.Left+k*step<=right;k++)
                {
                    int nw=grid.Height(k,j),ne=grid.Height(k+1,j);
                    int sw=grid.Height(k,j+1),se=grid.Height(k+1,j+1);
                    double a=x-grid.Left-k*step,b=y-top;
                    if(WetSweep(nw,ne,se,true,a,b,dx,dy,hx,hy,start,end) ||
                       WetSweep(nw,sw,se,false,a,b,dx,dy,hx,hy,start,end)) return false;
                }
            }
            return true;
        }

        // Clip the triangle at the wire's rounded waterline, leaving at
        // most four vertices. Separate the moving box on both box axes
        // and each wet edge normal, using a single shared time interval.
        private static bool WetSweep(int nw,int mid,int se,bool upper,double x,double y,
            double dx,double dy,int hx,int hy,double enter,double leave)
        {
            const int water=RidgeCoast.Water,pitch=ReliefPitch;
            if(nw>water && mid>water && se>water) return false;
            ReadOnlySpan<(int X,int Y,int Z)> face=stackalloc (int,int,int)[]
                { (0,0,nw),(upper ? pitch : 0,upper ? 0 : pitch,mid),(pitch,pitch,se) };
            Span<(double X,double Y)> wet=stackalloc (double,double)[4];
            int count=0;
            var prev=face[2];
            foreach(var next in face)
            {
                if((prev.Z<=water)!=(next.Z<=water))
                {
                    double t=(water+.5-prev.Z)/(next.Z-prev.Z);
                    wet[count++]=(prev.X+t*(next.X-prev.X),prev.Y+t*(next.Y-prev.Y));
                }
                if(next.Z<=water) wet[count++]=(next.X,next.Y);
                prev=next;
            }
            var edge=wet[count-1];
            for(int i=-2;i<count;i++)
            {
                double u=i==-2 ? 1 : 0,v=i==-1 ? 1 : 0;
                if(i>=0)
                {
                    u=edge.Y-wet[i].Y;v=wet[i].X-edge.X;edge=wet[i];
                    if(u==0 || v==0) continue;
                    // Clip adds .5 mm in projected coordinates. Preserve
                    // that allowance independently on both world axes.
                    double scale=Math.Abs(u)+Math.Abs(v);
                    u/=scale;v/=scale;
                }
                double low=double.PositiveInfinity,high=double.NegativeInfinity;
                for(int k=0;k<count;k++)
                {
                    double at=u*wet[k].X+v*wet[k].Y;
                    low=Math.Min(low,at);high=Math.Max(high,at);
                }
                double pad=Math.Abs(u)*hx+Math.Abs(v)*hy;
                if(!Battlefield.Clip(u*x+v*y,u*dx+v*dy,low-pad,high+pad,ref enter,ref leave)) return false;
            }
            return true;
        }
    }
}
