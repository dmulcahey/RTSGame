#nullable enable
using System;

namespace Crossing
{
    // Public survey rectangles in signed wire millimetres. The survey owns
    // immutable source rows. Tiles are half-open and the last one is clipped
    // to the closed survey. Only membership is quantized. Clip before shifting
    // so cells on either side of zero have identical boundary ownership.
    internal sealed class RidgeTileRanges
    {
        internal const int Shift=14; // 16,384 mm
        private readonly int minX,minY,maxX,maxY;
        internal ReadOnlySpan<(int L,int T,int R,int B)> Boxes=>boxes;
        private readonly (int L,int T,int R,int B)[] boxes;
        private readonly int stride;
        private readonly int[] offsets,ids;
        internal ReadOnlySpan<int> Offsets=>offsets;
        internal ReadOnlySpan<int> Ids=>ids;

        internal RidgeTileRanges(int left,int top,int right,int bottom,(int L,int T,int R,int B)[] source)
        {
            minX=left; minY=top; maxX=right; maxY=bottom;
            boxes=source;
            stride=((maxX-minX)>>Shift)+1;
            int cells=checked(stride*(((maxY-minY)>>Shift)+1));
            offsets=new int[cells+1];
            // Count and prefix sum, then fill from each end in reverse
            // source order. The last offset remains the exact ID count.
            Fill(null);
            for(int i=1;i<=cells;i++) offsets[i]=checked(offsets[i]+offsets[i-1]);
            ids=new int[offsets[cells]];
            Fill(ids);
        }

        private void Fill(int[]? rows)
        {
            for(int i=boxes.Length-1;i>=0;i--)
            {
                var p=boxes[i];
                int l=(Math.Max(minX,p.L)-minX)>>Shift, r=(Math.Min(maxX,p.R)-minX)>>Shift;
                int t=(Math.Max(minY,p.T)-minY)>>Shift, b=(Math.Min(maxY,p.B)-minY)>>Shift;
                for(int j=t;j<=b;j++)
                    for(int k=j*stride+l;k<=j*stride+r;k++)
                        if(rows==null) offsets[k]++;
                        else rows[--offsets[k]]=i;
            }
        }

        internal bool Covers(int l,int t,int r,int b)=>
            l<=r && t<=b && l>=minX && r<=maxX && t>=minY && b<=maxY;

        internal bool Contains(int x,int y)
        {
            if(!Covers(x,y,x,y)) return false;
            int k=(((y-minY)>>Shift)*stride)+((x-minX)>>Shift);
            for(int i=offsets[k];i<offsets[k+1];i++)
            {
                var p=boxes[ids[i]];
                if(x>=p.L && x<=p.R && y>=p.T && y<=p.B) return true;
            }
            return false;
        }

        internal static bool Meets((int L,int T,int R,int B) p,(int L,int T,int R,int B) q)=>
            p.L<=q.R && p.R>=q.L && p.T<=q.B && p.B>=q.T;

        internal bool Intersects((int L,int T,int R,int B) box)
        {
            foreach(int id in new Candidates(this,box.L,box.T,box.R,box.B))
                if(Meets(boxes[id],box)) return true;
            return false;
        }

        // Only the first shared cell emits a given feature, so even a
        // full-chart query tests each source row once without scratch.
        internal struct Candidates
        {
            private readonly RidgeTileRanges index;
            private readonly int l,t,r,b;
            private int x,y,next,end;
            public int Current { get; private set; }
            public Candidates(RidgeTileRanges index,int left,int top,int right,int bottom)
            {
                this.index=index;
                if(left>right || top>bottom || left>index.maxX || right<index.minX ||
                   top>index.maxY || bottom<index.minY)
                {
                    l=t=x=y=next=end=0; r=b=-1; Current=0;
                    return;
                }
                l=(Math.Max(index.minX,left)-index.minX)>>Shift;
                t=(Math.Max(index.minY,top)-index.minY)>>Shift;
                r=(Math.Min(index.maxX,right)-index.minX)>>Shift;
                b=(Math.Min(index.maxY,bottom)-index.minY)>>Shift;
                x=l-1; y=t; next=end=0; Current=0;
            }
            public Candidates GetEnumerator()=>this;
            public bool MoveNext()
            {
                while(true)
                {
                    while(next<end)
                    {
                        int id=index.ids[next++];
                        var p=index.boxes[id];
                        if(x>l && p.L<index.minX+(x<<Shift) ||
                           y>t && p.T<index.minY+(y<<Shift)) continue;
                        Current=id;
                        return true;
                    }
                    if(++x>r) { x=l; y++; }
                    if(y>b || l>r) return false;
                    int k=y*index.stride+x;
                    next=index.offsets[k];
                    end=index.offsets[k+1];
                }
            }
        }
    }
}
