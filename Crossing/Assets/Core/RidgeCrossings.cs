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
        public const int SouthSite=PassageCount, NorthSite=SouthSite+1, MaxPassages=NorthSite+1;
        public static bool IsOuter(int span) => span==SouthSite || span==NorthSite;
        private static readonly int[] RiverOrder={NorthSite,1,2,0,SouthSite};
        private readonly RidgeMap? original;
        public RidgeMap Survey=>original??this;
        public int SpanCount=>Wilds?MaxPassages:PassageCount;
        public ulong ClearedMask { get; }
        public int BuiltMask { get; }=OriginalPassages;
        // The rating belongs to the physical footing and survives a breach.
        // It is sent only after a seat observes the span or finishes the job.
        public const int CableHalfWidth=1500;
        public int CableMask { get; }
        public bool Cable(int i) => (uint)i<SpanCount && (CableMask&(1<<i))!=0;
        public int LaneClearance(int i) => Cable(i) ? CableHalfWidth : LaneHalfWidth;
        private readonly int[]? deckSites;
        public const int SouthReach=24000, NorthReach=53000;
        // The high shelf and the lower river have independent foundations.
        // Decommissioning a deck never moves its abutments.
        public (int Min,int Max) NorthBand => (MainY-217000,MainY-210000);
        public (int Min,int Max) NorthLip => (NorthBand.Min-6000,NorthBand.Max+6000);
        public bool UpperBank(int y)=>FreeBanks ? y>=ShelfTop && y<=SouthY-ShelfEntry :
            Wilds && y>=NorthLip.Min && y<=NorthLip.Max;
        public int DeckHeight(int y)=>UpperBank(y)?ShelfRise:0;
        // Legacy placement and the unbuilt coordinates required by older
        // reports. New permits use BridgeRanges and never target these values.
        public (int Min,int Max) BridgeBand(int i) => i switch
        {
            2 when Wilds => (BypassY+9000,MainY-9000),
            SouthSite when Wilds => (MainY+10000,MainY+20000),
            NorthSite when Wilds => NorthBand,
            _ => throw new ArgumentOutOfRangeException(nameof(i))
        };
        private int BandCentre(int i)
        {
            var band=BridgeBand(i);
            return (band.Min+band.Max)/2;
        }
        public bool CanBridge(int i,int y)
        {
            if(!Wilds || i<2 || i>=SpanCount) return false;
            if(FreePlacement) return FreeBridgeFits(i,y);
            var band=BridgeBand(i);
            if(y<band.Min || y>band.Max) return false;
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
        public bool Cleared(int id)=>RidgeFeature.IsGrove(id) && (ClearedMask&(1UL<<id))!=0;
        // Slot positions are indexed like the contacts on a seat report.
        // Retain an immutable copy only when the physical geometry changes.
        public RidgeMap WithWorks(int mask, ReadOnlySpan<int> sites, int built, ulong cleared, int? cables=null)
        {
            int rating=cables??(CableMask&built);
            if (sites.Length!=SpanCount || (uint)built>=(1u<<SpanCount) ||
                (mask&~built)!=0 || (built&OriginalPassages)!=OriginalPassages ||
                (rating&(~built|OriginalPassages))!=0 || rating!=0 && !FreeBanks)
                throw new ArgumentException("Unknown crossing");
            if (FreeBanks && built!=BuiltMask) ValidateFootings(sites,built);
            bool moved=false;
            for(int i=0;i<SpanCount;i++)
            {
                if(sites[i]==SpanY(i)) continue;
                if(!CanBridge(i,sites[i]) || ((built & (1<<i))==0 && sites[i]!=Survey.SpanY(i)))
                    throw new ArgumentException("Unsupported landing");
                moved=true;
            }
            if(!moved && mask==OpenMask && built==BuiltMask && cleared==ClearedMask && rating==CableMask) return this;
            ulong valid=0;
            if(Wilds)
                for(int s=0;s<Players;s++) for(int g=0;g<GroveCount;g++) valid|=1UL<<RidgeFeature.Grove(s,g);
            if((cleared & ~valid)!=0) throw new ArgumentException("Unknown obstruction");
            return new RidgeMap(this,mask,moved?sites.ToArray():deckSites,built,cleared,cables:rating);
        }

        // Seeing the near lip can reveal a bridge before a remembered tower
        // on the opposite shore is scouted again. Validate that discovery on
        // public terrain and known footings. Keep the old obstacle until the
        // seat actually sees it go. Physical handoff always uses WithWorks.
        internal RidgeMap WithReportedWorks(int mask,ReadOnlySpan<int> sites,int built,ulong cleared,int? cables=null)
        {
            if (!FreeBanks || built==BuiltMask || Structures.Length==0 && Supports.Length==0)
                return WithWorks(mask,sites,built,cleared,cables);
            var ground=WithSites(Array.Empty<RidgeSite>());
            return ground.WithWorks(mask,sites,built,cleared,cables).WithSites(Structures,Supports);
        }
        // Old survey callers use an int bit pattern. Never sign-extend bit 31.
        public RidgeMap WithClearings(int cleared)=>WithClearings((ulong)(uint)cleared);
        public RidgeMap WithClearings(ulong cleared)=>WithGround(OpenMask,-1,0,cleared);
        internal RidgeMap WithGround(int mask,int id,int y,ulong cleared,bool cable=false)
        {
            Span<int> positions=stackalloc int[SpanCount];
            for(int i=0;i<positions.Length;i++) positions[i]=id==i?y:SpanY(i);
            return WithWorks(mask,positions,BuiltMask|(id>=0?1<<id:0),cleared,CableMask|(cable?1<<id:0));
        }
        // The dry banks stay continuous. Water is a movement obstacle, not
        // a sight wall. Closed intervals leave the exact two lane edges dry.
        private (int,int,int,int)[] RiverWalls((int,int,int,int)[] inflated)
        {
            var list=new List<(int,int,int,int)>(terrain.Length+inflated.Length+2*SpanCount+1);
            list.AddRange(terrain);list.AddRange(inflated);
            Coast?.AddWaterWalls(list);
            int cursor=ShelfTop;
            void Water(int half,int top,int bottom)
            {
                if(top<=bottom) list.Add((OriginX-half,top,OriginX+half,bottom));
            }
            // A permit is an accounting slot. Its number says nothing
            // about its position along the channel on a free survey.
            Span<int> ordered=stackalloc int[MaxPassages];
            int count=0;
            if (FreePlacement)
            {
                for (int i=0;i<SpanCount;i++)
                {
                    // A field gap blocks the same width as open water.
                    if (i>=2 && (!Open(i) || (BuiltMask & (1<<i))==0)) continue;
                    int j=count++;
                    while (j>0 && SpanY(ordered[j-1])>SpanY(i))
                    {
                        ordered[j]=ordered[j-1];
                        j--;
                    }
                    ordered[j]=i;
                }
            }
            else
            {
                RiverOrder.AsSpan().CopyTo(ordered);
                count=RiverOrder.Length;
            }
            for(int index=0;index<count;index++)
            {
                int i=ordered[index];
                int y=SpanY(i),half=LaneClearance(i);
                Water(ThirdHalf,cursor,y-half-1);
                if(!Open(i)) Water(GapHalf(i),y-half,y+half);
                cursor=y+half+1;
            }
            Water(ThirdHalf,cursor,MaxY);
            return list.ToArray();
        }
    }
}
