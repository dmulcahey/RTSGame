#nullable enable
using System;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class RidgeMap
    {
        public readonly partial struct TidalSpan
        {
            internal bool Overlap(int l,int t,int r,int b) =>
                l<=Right && r>=Left && t<=Bottom && b>=Top;

            // Unclamped plane in survey millimetres for clipping oblique rays.
            // Occupancy and sensor origins use the integer support below.
            public double Elevation(double x,double y) => StartHeight+(EndHeight-StartHeight)*
                (X==TX ? (y-Y)/(TY-Y) : (x-X)/(TX-X));
        }

        // Keep the land survey and the channel floor intact. Only physical
        // occupants and rays see the public deck above those triangles.
        public bool TidalSupport(int x,int y,out int height)
        {
            foreach(ref readonly var span in TidalSpans)
                if(span.Contains(x,y)) { height=span.Height(x,y); return true; }
            height=0;
            return false;
        }

        public int SupportGrade(int x,int y)=>TidalSupport(x,y,out int height) ? height : Grade(x,y);

        // The public blueprint describes unchanged terrain. These values
        // belong to a match, or to one seat's report of that match.
        public const int SouthSite=PassageCount, NorthSite=SouthSite+1;
        // Slots identify independent projects and sightings, not legal
        // installation locations. The surveyed reach and steel set capacity.
        // Keep the top two bits out of all signed masks.
        public const int MaxPassages=30;
        public static bool IsOuter(int span) => span>=SouthSite && span<MaxPassages;
        private static readonly int[] RiverOrder={NorthSite,2,0,SouthSite};
        private readonly RidgeMap? original;
        public RidgeMap Survey=>original??this;
        public int SpanCount=>MaxPassages;
        // The immutable survey and every derived layer share this storage size.
        public int DeckSiteCount=>SpanCount*2;
        public ulong ClearedMask { get; }
        public int BuiltMask { get; }=OriginalPassages;
        // The rating belongs to the physical footing and survives a breach.
        // It is sent only after a seat observes the span or finishes the job.
        public const int CableHalfWidth=1500;
        public int CableMask { get; }
        public bool Cable(int i) => (uint)i<SpanCount && (CableMask&(1<<i))!=0;
        public int LaneClearance(int i) => Cable(i) ? CableHalfWidth : LaneHalfWidth;
        private readonly int[]? deckSites;
        public const int SouthReach=24000, NorthReach=DrainageStart-1;
        // Keep every service edge inside the surveyed reach and outside
        // both existing decks. A footing retains its height after a breach.
        public (int Min,int Max) NorthBand => (MainY-NorthReach+BridgeHalfWidth,MainY-4*BridgeHalfWidth);
        public int DeckHeight(int y)=>Grade(OriginX,y);
        // The public survey has fixed reaches. Deployed maps can place
        // every field permit at a physical pair of supported footings.
        private static bool HasBand(int span) => span is 2 or SouthSite or NorthSite;
        internal bool HasBridgeSite(int span) => RidgeBridgePermit.IsField(span) && (FreePlacement || HasBand(span));
        public (int Min,int Max) BridgeBand(int i) => i switch
        {
            2 => (MainY-3*BridgeHalfWidth,MainY-2*BridgeHalfWidth),
            SouthSite => (MainY+2*BridgeHalfWidth,MainY+SouthReach-BridgeHalfWidth),
            NorthSite => NorthBand,
            _ => throw new ArgumentOutOfRangeException(nameof(i))
        };
        private int BandCentre(int i)
        {
            if (!HasBand(i)) return BandCentre(2);
            var band=BridgeBand(i);
            return (band.Min+band.Max)/2;
        }
        public bool CanBridge(int i,int y)
        {
            if(!HasBridgeSite(i)) return false;
            if(FreePlacement) return CanBridge(i,y,y);
            var band=BridgeBand(i);
            if(y<band.Min || y>band.Max) return false;
            // Check the fixed public walls and grade. Installation trims
            // roots under the ramps. Approaching crews still need a real
            // route and can be held by timber outside the occupied steel.
            for(int d=-1;d<=1;d+=2)
            for(int k=-1;k<=1;k++)
            {
                int at=y+LaneHalfWidth*k;
                int a=RidgeBridgePermit.StandX(this,i,d<0 ? 0 : 1,Hull.Worker);
                int b=OriginX+d*(Bank+Clearance);
                if(!Battlefield.Clear(walls,a,at,b,at,index:movementIndex) ||
                    !SupportsTravel(Hull.Worker,a,at,b,at)) return false;
            }
            return true;
        }
        // A fixed screen can lose its crowns while the stone still
        // obstructs travel and ground fire. Only a grove opens the ground.
        private bool CrownLost(int id)=>(ClearedMask&(1UL<<id))!=0;
        public bool Cleared(int id)=>RidgeFeature.IsGrove(id) && CrownLost(id);
        // Slot positions are indexed like the contacts on a seat report.
        // Retain an immutable copy only when the physical geometry changes.
        public RidgeMap WithWorks(int mask, ReadOnlySpan<int> sites, int built, ulong cleared, int? cables=null,
            ReadOnlySpan<int> farSites=default)
        {
            int rating=cables??(CableMask&built);
            if (sites.Length!=SpanCount || (uint)built>=(1u<<SpanCount) ||
                (mask&~built)!=0 || (built&OriginalPassages)!=OriginalPassages ||
                (rating&(~built|OriginalPassages))!=0 || rating!=0 && !FreePlacement)
                throw new ArgumentException("Unknown crossing");
            if (!farSites.IsEmpty && (farSites.Length!=SpanCount || !FreePlacement && !farSites.SequenceEqual(sites)))
                throw new ArgumentException("Invalid opposite bank.");
            bool moved=false;
            if(FreePlacement) moved=ValidateAnchors(sites,farSites,built);
            else for(int i=0;i<SpanCount;i++)
            {
                if((built&(1<<i))!=0 && i>=2 && !HasBand(i))
                    throw new ArgumentException("No surveyed landing for this crossing.");
                if(sites[i]==SpanY(i)) continue;
                if(!CanBridge(i,sites[i]) || ((built & (1<<i))==0 && sites[i]!=Survey.SpanY(i)))
                    throw new ArgumentException("Unsupported landing");
                moved=true;
            }
            if(!moved && mask==OpenMask && built==BuiltMask && cleared==ClearedMask && rating==CableMask) return this;
            ulong valid=0;
            foreach(int id in woodOrder) valid|=1UL<<id;
            if((cleared & ~valid)!=0) throw new ArgumentException("Unknown obstruction");
            int[]? next=deckSites;
            if(moved)
            {
                next=new int[DeckSiteCount];
                sites.CopyTo(next);
                (farSites.IsEmpty?sites:farSites).CopyTo(next.AsSpan(SpanCount));
            }
            return new RidgeMap(this,mask,next,built,cleared,cables:rating);
        }

        // Seeing the near lip can reveal a bridge before a remembered tower
        // on the opposite shore is scouted again. Validate that discovery on
        // public terrain and known footings. Keep the old obstacle until the
        // seat actually sees it go. Physical handoff always uses WithWorks.
        internal RidgeMap WithReportedWorks(int mask,ReadOnlySpan<int> sites,int built,ulong cleared,int? cables=null,
            ReadOnlySpan<int> farSites=default)
        {
            if (!FreePlacement || built==BuiltMask || Structures.Length==0 && Supports.Length==0)
                return WithWorks(mask,sites,built,cleared,cables,farSites);
            var ground=WithSites(Array.Empty<RidgeSite>());
            return ground.WithWorks(mask,sites,built,cleared,cables,farSites).WithSites(Structures,Supports);
        }
        public RidgeMap WithClearings(ulong cleared)=>WithGround(OpenMask,-1,0,cleared);
        internal RidgeMap WithGround(int mask,int id,int y,ulong cleared,bool cable=false,int? farY=null)
        {
            Span<int> positions=stackalloc int[SpanCount];
            Span<int> other=stackalloc int[FreePlacement ? SpanCount : 0];
            for(int i=0;i<positions.Length;i++)
            {
                positions[i]=id==i?y:SpanNearY(i);
                if(FreePlacement) other[i]=id==i?farY??y:SpanFarY(i);
            }
            return WithWorks(mask,positions,BuiltMask|(id>=0?1<<id:0),cleared,CableMask|(cable?1<<id:0),other);
        }
        // The dry banks stay continuous. Water is a movement obstacle, not
        // a sight wall. Closed intervals leave the exact two lane edges dry.
        private (int,int,int,int)[] RiverWalls((int,int,int,int)[] inflated)
        {
            var tidal=TidalWalls;
            var list=new List<(int,int,int,int)>(terrain.Length+inflated.Length+tidal.Length+2*SpanCount+1);
            list.AddRange(terrain);list.AddRange(inflated);
            Coast.AddWaterWalls(list);
            // Keep the chart prefix intact for shoreline corner replacement.
            // Inland arms have their own obstacle corners and never block rays.
            foreach(var w in tidal) list.Add((w.L-Clearance,w.T-Clearance,w.R+Clearance,w.B+Clearance));
            // A rotated corridor cannot be represented by an axis-aligned
            // hole. RiverClear clips each movement against its actual banks.
            if(FreePlacement) return list.ToArray();
            // The channel above the wake already follows TidalWalls.
            // A straight second wall would close real meander necks.
            int cursor=MainY-DrainageStart;
            void Water(int half,int top,int bottom)
            {
                if(top<=bottom) list.Add((OriginX-half,top,OriginX+half,bottom));
            }
            foreach(int i in RiverOrder)
            {
                int y=SpanY(i),half=LaneClearance(i);
                if(y+half<cursor) continue;
                Water(ThirdHalf,cursor,y-half-1);
                if(!Open(i)) Water(GapHalf(i),y-half,y+half);
                cursor=y+half+1;
            }
            Water(ThirdHalf,cursor,MaxY);
            return list.ToArray();
        }
    }
}
