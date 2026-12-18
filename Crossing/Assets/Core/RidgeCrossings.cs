#nullable enable
using System;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class RidgeMap
    {
        // The public blueprint describes unchanged terrain. These values
        // belong to a match, or to one seat's report of that match.
        public const int MaxPassages=4, SouthSite=3;
        private readonly RidgeMap? original;
        public RidgeMap Survey=>original??this;
        public int SpanCount=>Wilds?MaxPassages:PassageCount;
        public int ClearedMask { get; }
        public int BuiltMask { get; }=OriginalPassages;
        private readonly int? chosenMiddle, chosenSouth;
        public const int SouthReach=24000, NorthReach=53000;
        // The same field permit can bypass the whole existing cluster at
        // either end. Recommissioning reuses its original foundations.
        public (int Min,int Max) NorthBand => (MainY-217000,MainY-210000);
        public (int Min,int Max) NorthLip => (NorthBand.Min-6000,NorthBand.Max+6000);
        public bool UpperBank(int y)=>Wilds && y>=NorthLip.Min && y<=NorthLip.Max;
        public int DeckHeight(int y)=>UpperBank(y)?ShelfRise:0;
        public (int Min,int Max) BridgeBand(int i) => i switch
        {
            2 when Wilds => (BypassY+9000,MainY-9000),
            3 when Wilds => (MainY+10000,MainY+20000),
            _ => throw new ArgumentOutOfRangeException(nameof(i))
        };
        public bool CanBridge(int i,int y)
        {
            if(!Wilds || i<2 || i>=SpanCount) return false;
            var band=BridgeBand(i);
            if((y<band.Min || y>band.Max) && (i!=SouthSite || y<NorthBand.Min || y>NorthBand.Max))return false;
            // Check each full-width access strip from shore to construction
            // stand. An occupied deck is checked against the seat's report.
            for(int d=-1;d<=1;d+=2)
            for(int k=-1;k<=1;k++)
            {
                int at=y+LaneHalfWidth*k;
                if(!Clear(OriginX+d*ApproachOffset,at,OriginX+d*(Bank+Clearance),at))return false;
            }
            return true;
        }
        public bool Cleared(int id)=>RidgeFeature.IsGrove(id) && (ClearedMask&(1<<id))!=0;
        public RidgeMap WithWorks(int mask,int middle,int south,int built,int cleared)
        {
            if((uint)mask>=(1u<<SpanCount) || (uint)built>=(1u<<SpanCount) || (built&OriginalPassages)!=OriginalPassages)
                throw new ArgumentException("Unknown crossing");
            if(mask==OpenMask && built==BuiltMask && middle==SpanY(2) &&
                (Wilds?south==SpanY(3):south==0) && cleared==ClearedMask) return this;
            if(!Wilds)
            {
                if(middle!=MiddleY || south!=0 || cleared!=0) throw new ArgumentException("Unexpected ground changes");
            }
            else if(!CanBridge(2,middle) || !CanBridge(3,south))
                throw new ArgumentException("Unsupported landing");
            int valid=0;
            if(Wilds)
                for(int s=0;s<Players;s++) for(int g=0;g<GroveCount;g++) valid|=1<<RidgeFeature.Grove(s,g);
            if((cleared & ~valid)!=0) throw new ArgumentException("Unknown obstruction");
            return new RidgeMap(this,mask,middle,south,built,cleared);
        }
        internal RidgeMap WithGround(int mask,int id,int y,int cleared)
        {
            return WithWorks(mask,id==2?y:SpanY(2),!Wilds?0:id==3?y:SpanY(3),
                BuiltMask|(id>=0?1<<id:0),cleared);
        }
        // The dry banks stay continuous. Water is a movement obstacle, not
        // a sight wall. Closed intervals leave the exact two lane edges dry.
        private (int,int,int,int)[] RiverWalls((int,int,int,int)[] inflated)
        {
            var list=new List<(int,int,int,int)>(terrain.Length+inflated.Length+9);
            list.AddRange(terrain);list.AddRange(inflated);
            int cursor=Top;
            void Water(int half,int top,int bottom)
            {
                if(top<=bottom) list.Add((OriginX-half,top,OriginX+half,bottom));
            }
            foreach(int i in (SpanY(3)<BypassY ? new[]{3,1,2,0}:new[]{1,2,0,3}))
            {
                int y=SpanY(i);
                Water(ThirdHalf,cursor,y-LaneHalfWidth-1);
                if(!Open(i)) Water(GapHalf(i),y-LaneHalfWidth,y+LaneHalfWidth);
                cursor=y+LaneHalfWidth+1;
            }
            Water(ThirdHalf,cursor,MaxY);
            return list.ToArray();
        }
    }
}
