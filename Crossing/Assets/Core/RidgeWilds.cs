#nullable enable
using System;

namespace Crossing
{
    public sealed partial class RidgeMap
    {
        // Sample choices directly. A bearing, species or tree index has
        // no spatial unit and must never be rounded to the survey lattice.
        internal int WildIndex(int key,int count)
        {
            if(count<=0) throw new ArgumentOutOfRangeException(nameof(count));
            unchecked
            {
                uint value=(uint)(Dress(0)+30000)*60001u+(uint)(Dress(1)+30000);
                value+=(uint)key*0x9e3779b9u;
                value=(value^(value>>16))*0x7feb352du;
                value=(value^(value>>15))*0x846ca68bu;
                value^=value>>16;
                return (int)(value%(uint)count);
            }
        }

        // Distances and continuous field samples on a 100-unit grid.
        private int WildRange(int key,int low,int high)
        {
            if(low>high) throw new ArgumentOutOfRangeException(nameof(high));
            return low+100*WildIndex(key,(high-low)/100+1);
        }

        public int WorkyardCount=>Expanded?3:2;
        public (int X,int Y,int Width,int Depth) Workyard(int seat,int index)
        {
            if((uint)index>=WorkyardCount) throw new ArgumentOutOfRangeException(nameof(index));
            int w=12000,d=5000,key=480+22*index;
            int radial=index switch
            {
                0=>WildRange(key,53400,58500),
                1=>WildRange(key,35700,58900),
                _=>WildRange(key,61000,161000)
            };
            var position=index switch
            {
                0=>Facing(seat,radial,WildRange(key+1,-16600,-13500)),
                1=>Facing(seat,radial,WildRange(key+1,42700,46100)),
                _=>At(seat,radial,NorthEnd-7800)
            };
            return (position.X,position.Y,w,d);
        }
        public (int X,int Y) WorkyardEntrance(int seat,int index)
        {
            var p=Workyard(seat,index);
            return (p.X,p.Y+(index==0?-1:1)*(p.Depth+2300));
        }

        private int WildForward(int seat)=>WildRange(2,30000,34000)+D(seat,6)*350;
    }
}
