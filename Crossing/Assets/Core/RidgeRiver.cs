#nullable enable
using System;
using System.Threading;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class RidgeMap
    {
        // Public, immutable cross sections in world metres. The bridge shoes
        // bound both dry terraces. Only the closed reach between them can
        // displace the dry edge. The lower toe and mean-water line can turn
        // independently underneath. Neither a permit nor a report moves them.
        public const float RiverTaper=30;
        public readonly struct RiverEdge
        {
            public readonly float Dry, Toe, Wet, Blend;
            internal RiverEdge(float dry,float toe,float wet,float blend)
                => (Dry,Toe,Wet,Blend)=(dry,toe,wet,blend);
        }

        // Join the existing crossing wake grid at its last row. Use the same
        // two-metre line segments as the terrain, including its half-pitch
        // guard on either side of an odd-metre terrace boundary.
        private const int WakeEnd=46, RiverPitch=ReliefPitch/1000;
        private const int LastReach=(LongEnd+MaxStation)/1000+1+(int)RiverTaper;
        private RiverEdge[]? river;
        private RiverEdge[] RiverSections()
        {
            const float half=ThirdHalf*.001f;
            const int guard=ReliefPitch/2;
            var result=new RiverEdge[2*((LastReach-WakeEnd)/RiverPitch+1)];
            float phase=WildRange(3300,0,6200)*.001f;
            int sign=WildRange(3301,0,100)==0 ? -1 : 1;
            static float Ease(float t)
            {
                t=Math.Clamp(t,0,1);
                return t*t*(3-2*t);
            }
            for(int i=0;i<result.Length;i+=2)
            {
                int z=WakeEnd+i/2*RiverPitch;
                float n=z+Station*.001f;
                float up=n-(OldNorth+guard)*.001f, down=(ShelfEntry-guard)*.001f-n;
                float turn=Ease(up/20)*Ease(down/19);
                float bend=sign*turn*(6.8f+.35f*MathF.Sin(.19f*n+phase));
                float flare=turn*(1.2f+.6f*MathF.Sin(.22f*n-phase));
                float curve=.072f*n+phase+.55f*MathF.Sin(.053f*n);
                float stream=(1-turn)*(4.8f*MathF.Sin(curve)+.34f*MathF.Cos(.21f*n))+sign*turn*1.52f;
                float width=Math.Min(half-.48f-Math.Abs(stream),
                    5.85f+1.08f*MathF.Sin(1.68f*curve-.42f)+.49f*MathF.Cos(.267f*n));
                float mouth=Coastal ? Ease(((NorthEnd-guard)*.001f-n)/RiverTaper) : 1;
                // Keep the three-metre current stencil at the wake seam unchanged.
                float blend=Ease((z-WakeEnd-4)/6f)*Ease((LastReach-z)/RiverTaper);
                for(int bank=0;bank<2;bank++)
                {
                    int side=2*bank-1;
                    float dry=bend+side*(half+flare);
                    float run=mouth*(half-width-side*stream);
                    float ledge=Ease(up/14)*(.44f+.12f*MathF.Sin(.321f*n+side)+.06f*MathF.Cos(.77f*n));
                    result[i+bank]=new RiverEdge(dry,dry-side*run*ledge,dry-side*run,blend);
                }
            }
            return result;
        }

        public RiverEdge RiverAt(int side,float z)
        {
            if(!Relief || z<=WakeEnd || z>=LastReach) return default;
            var rows=Volatile.Read(ref Survey.river) ?? PublishGeometry(ref Survey.river,Survey.RiverSections());
            float row=(z-WakeEnd)/RiverPitch;
            int i=(int)row;
            int index=2*i+(side>0 ? 1 : 0);
            var a=rows[index];
            var b=rows[index+2];
            float Mix(float x,float y)=>x+(y-x)*(row-i);
            return new RiverEdge(Mix(a.Dry,b.Dry),Mix(a.Toe,b.Toe),Mix(a.Wet,b.Wet),Mix(a.Blend,b.Blend));
        }

        // Chart of the connected channel, in absolute wire millimetres. Keep
        // old charts intact. Below the surveyed reach show the reserved pool,
        // omitting small rock teeth and detached bars. This is not a route
        // predicate. The unchanged dry shoulders and deck clips decide travel.
        public bool RiverWet(int x,int y)
        {
            long offset=(long)x-OriginX;
            if(!Relief) return y>=Top && Math.Abs(offset)<=Bank;
            if(y<ShelfTop || y>Bottom || Math.Abs(offset)>=ReliefShoe) return false;
            float z=(MainY-y)*.001f;
            var west=RiverAt(-1,z);
            var east=RiverAt(1,z);
            return offset>=-ThirdHalf+west.Blend*(west.Wet*1000+ThirdHalf) &&
                   offset<= ThirdHalf+east.Blend*(east.Wet*1000-ThirdHalf);
        }
    }
}
