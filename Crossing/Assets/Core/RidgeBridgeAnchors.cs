#nullable enable
using System;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class RidgeMap
    {
        // The public survey owns the upstream footings. A match or seat
        // changes only its known open state. Positions and heights are mm.
        public const int Upstream=1;
        private TidalSpan upstream;
        public TidalSpan UpstreamDeck=>Survey.upstream;
        public int SpanX(int i)=>(uint)i>=SpanCount ? throw new ArgumentOutOfRangeException(nameof(i)) :
            i==Upstream ? (UpstreamDeck.X+UpstreamDeck.TX)/2 : OriginX;
        public int SpanHalfLength(int i)=>(uint)i>=SpanCount ? throw new ArgumentOutOfRangeException(nameof(i)) :
            i==Upstream ? (UpstreamDeck.TX-UpstreamDeck.X)/2 : Bank;
        public int SpanDeckHeight(int i,int x)=>i==Upstream ? UpstreamDeck.Height(x,UpstreamDeck.Y) :
            DeckHeight((int)Math.Round(SpanYAt(i,x)));

        // West and east are geographical. Neither depends on who issued the
        // order, which bank their rig is on, or the direction of travel.
        private int SpanCentre(int i) => deckSites![i] + (deckSites[SpanCount+i]-deckSites[i])/2;
        public int SpanNearY(int i) => deckSites==null ? SpanY(i) :
            (uint)i<SpanCount ? deckSites[i] : throw new ArgumentOutOfRangeException(nameof(i));
        public int SpanFarY(int i) => deckSites==null ? SpanY(i) :
            (uint)i<SpanCount ? deckSites[SpanCount+i] : throw new ArgumentOutOfRangeException(nameof(i));
        public (int X,int Y) BridgeAnchor(int i,int bank) => bank switch
        {
            0 => (SpanX(i)-SpanHalfLength(i),SpanNearY(i)),
            1 => (SpanX(i)+SpanHalfLength(i),SpanFarY(i)),
            _ => throw new ArgumentOutOfRangeException(nameof(bank))
        };
        public double SpanYAt(int i,double x)
        {
            int west=SpanNearY(i);
            if(i==Upstream) return west;
            return west+(SpanFarY(i)-west)*((x-OriginX+Bank)/(2*Bank));
        }

        // A rigid, square-ended installation. Do not round its angle to a
        // heading or round the half-millimetre midpoint of odd endpoint pairs.
        private readonly struct BridgeBody
        {
            public readonly double Centre,Half,Cos,Sin;
            private const double Epsilon=.00001;
            public BridgeBody(int west,int east)
            {
                double rise=((double)east-west)*.5;
                Centre=west+rise;
                Half=Math.Sqrt((double)Bank*Bank+rise*rise);
                Cos=Bank/Half;
                Sin=rise/Half;
            }
            public bool Supported => Bank-Math.Abs(Sin)*BridgeHalfWidth>=ThirdHalf;
            public double ExtentY => Math.Abs(Sin)*Half+Cos*BridgeHalfWidth;
            private double ExtentX => Bank+Math.Abs(Sin)*BridgeHalfWidth;

            // Positive projection overlap on both pairs of local axes.
            // A structure may sit flush against steel or block a work face.
            private bool Overlap(double dx,double dy,double c,double s,double hx,double hy,double length)
            {
                double a=Math.Abs(Cos*c+Sin*s), b=Math.Abs(Cos*s-Sin*c);
                return Math.Abs(Cos*dx+Sin*dy)+Epsilon<length+a*hx+b*hy &&
                    Math.Abs(Cos*dy-Sin*dx)+Epsilon<BridgeHalfWidth+b*hx+a*hy &&
                    Math.Abs(c*dx+s*dy)+Epsilon<hx+a*length+b*BridgeHalfWidth &&
                    Math.Abs(c*dy-s*dx)+Epsilon<hy+b*length+a*BridgeHalfWidth;
            }
            public bool Meets(BridgeBody other) => Overlap(0,other.Centre-Centre,
                other.Cos,other.Sin,other.Half,BridgeHalfWidth,Half);
            public bool Meets(RidgeSite site,int gap=0)
            {
                if (Math.Abs((long)site.X-OriginX)>=ExtentX+site.HalfX ||
                    Math.Abs(site.Y-Centre)>=ExtentY+site.HalfY) return false;
                if (Sin==0)
                {
                    int top=(int)Centre-BridgeHalfWidth,bottom=(int)Centre+BridgeHalfWidth;
                    if(gap==0) return site.OverlapsBox(OriginX-Bank,top,OriginX+Bank,bottom);
                    return site.OverlapsBox(OriginX-Bank,top,OriginX-gap,bottom) ||
                        site.OverlapsBox(OriginX+gap,top,OriginX+Bank,bottom);
                }
                var local=site.ToLocal(site.X+1d,site.Y);
                double dx=(double)site.X-OriginX,dy=site.Y-Centre;
                if(gap==0) return Overlap(dx,dy,local.X,-local.Y,site.LocalHalfX,site.LocalHalfY,Half);
                // Split the rotated installation at the missing section.
                // Keep the two surviving shoes without reserving open water.
                double end=(Half-gap/Cos)*.5,shift=Half-end;
                return Overlap(dx-Cos*shift,dy-Sin*shift,local.X,-local.Y,site.LocalHalfX,site.LocalHalfY,end) ||
                    Overlap(dx+Cos*shift,dy+Sin*shift,local.X,-local.Y,site.LocalHalfX,site.LocalHalfY,end);
            }
            public bool Meets((int L,int T,int R,int B) wall)
            {
                if (wall.L>=OriginX+ExtentX || wall.R<=OriginX-ExtentX ||
                    wall.T>=Centre+ExtentY || wall.B<=Centre-ExtentY) return false;
                return Overlap((wall.L+wall.R)*.5-OriginX,(wall.T+wall.B)*.5-Centre,1,0,
                    (wall.R-wall.L)*.5,(wall.B-wall.T)*.5,Half);
            }
        }

        public static bool DecksOverlap(int westA,int eastA,int westB,int eastB) =>
            new BridgeBody(westA,eastA).Meets(new BridgeBody(westB,eastB));
        internal static bool MeetsLanding(int west,int east,RidgeSite site) =>
            new BridgeBody(west,east).Meets(site);

        // A stem is a circle, not a square reservation. Rotate into the
        // same steel frame used for lots and clip the surviving ramps at
        // the same failure planes, including the half-mm midpoint.
        internal bool DeckMeetsStem(int i,int x,int y,int radius)
        {
            if ((uint)i>=SpanCount || (BuiltMask&(1<<i))==0) return false;
            if(i==Upstream)
            {
                int alongBank=Math.Abs(x-SpanX(i));
                int off=Math.Max(0,Math.Max(alongBank-SpanHalfLength(i),Open(i) ? 0 : GapHalf(i)-alongBank));
                int beside=Math.Max(0,Math.Abs(y-SpanY(i))-UpstreamDeck.HalfWidth);
                return (long)off*off+(long)beside*beside<=(long)radius*radius;
            }
            var deck=new BridgeBody(SpanNearY(i),SpanFarY(i));
            double dx=(double)x-OriginX,dy=y-deck.Centre;
            double along=Math.Abs(dx*deck.Cos+dy*deck.Sin);
            double side=Math.Abs(dy*deck.Cos-dx*deck.Sin);
            double end=Math.Max(along-deck.Half,Open(i) ? 0 : GapHalf(i)/deck.Cos-along);
            double u=Math.Max(0,end),v=Math.Max(0,side-BridgeHalfWidth);
            return u*u+v*v<=(double)radius*radius;
        }

        public bool BridgeOverlap(RidgeSite site)
        {
            foreach(var road in CrossingApproaches)
                if(site.IntersectsPath(road.X,road.Y,road.TX,road.TY,road.HalfWidth,road.HalfWidth,false)) return true;
            foreach(ref readonly var span in TidalSpans)
                if(site.OverlapsBox(span.Left,span.Top,span.Right,span.Bottom)) return true;
            if (!FreePlacement) return BridgeOverlap(site.X,site.Y,site.HalfX,site.HalfY);
            for(int i=0;i<SpanCount;i++)
                if (i!=Upstream && (BuiltMask&(1<<i))!=0 &&
                    new BridgeBody(SpanNearY(i),SpanFarY(i)).Meets(site,Open(i) ? 0 : GapHalf(i))) return true;
            return false;
        }

        private string AnchorIssue(int span,int west,int east)
        {
            if ((uint)span>=SpanCount) return "Choose an existing crossing or a new field span.";
            if (span<2) return west==SpanY(span) && east==west ? "" : "The original footings are fixed.";
            var bank=BankLimits;
            if (west<bank.Min || east<bank.Min || west>bank.Max || east>bank.Max)
                return "Keep both ends on the river banks.";
            var deck=new BridgeBody(west,east);
            // At a sharp angle the inner corner of the shoe hangs over the
            // water. A valid pair also needs the whole ramp on one terrace.
            if (!deck.Supported) return "Reduce the angle until both ends rest fully on shore.";
            double top=deck.Centre-deck.ExtentY, bottom=deck.Centre+deck.ExtentY;
            if (top<bank.Min || bottom>bank.Max)
                return "Keep both ramps on the level river reach.";
            if (deck.Meets(new BridgeBody(MainY,MainY)))
                return "The span would overlap an original crossing.";
            foreach (var box in TidalWalls)
                if (deck.Meets(box)) return "Keep both ramps on dry ground clear of the inlet.";
            foreach (var box in terrain)
                if (deck.Meets(box)) return "The ramp intersects solid terrain.";
            for (int i=Structures.Length;i<footprints.Length;i++)
                if (deck.Meets(footprints[i])) return "The ramp intersects an outcrop or workyard.";
            return "";
        }

        public bool BridgeCoordinate(int span,int westY,int eastY) => FreePlacement ?
            AnchorIssue(span,westY,eastY).Length==0 : westY==eastY && BridgeCoordinate(span,westY);
        public bool CanBridge(int span,int westY,int eastY) => BridgeIssue(span,westY,eastY).Length==0;
        public string BridgeIssue(int span,int westY,int eastY,DuelView? report=null) =>
            BridgeIssueFor(span,westY,eastY,report==null ? null : new RuleQuery(report));

        internal string BridgeIssueFor(int span,int westY,int eastY,RuleQuery? report)
        {
            if(!FreePlacement) return westY==eastY && CanBridge(span,westY) ? "" : "Choose a supported landing.";
            if(span<2 || span>=SpanCount) return "Select a field crossing.";
            if((BuiltMask&(1<<span))!=0)
                return westY==SpanNearY(span) && eastY==SpanFarY(span) ? "" : "Repair at the existing footings.";
            string problem=AnchorIssue(span,westY,eastY);
            if(problem.Length!=0) return problem;
            var deck=new BridgeBody(westY,eastY);
            for(int i=2;i<SpanCount;i++)
                if((BuiltMask&(1<<i))!=0 && deck.Meets(new BridgeBody(SpanNearY(i),SpanFarY(i))))
                    return "The span overlaps another crossing.";
            foreach(var site in Structures)
            {
                if(!deck.Meets(site)) continue;
                // A remembered address can outlive a destroyed or moved
                // building. Only current contacts can veto a new order.
                if(report==null || report.Value.Seat==site.Seat ||
                    report.Value.Contact(site.Id)?.Health>0)
                    return "A building occupies the footing.";
            }
            foreach(var site in Supports)
                if(deck.Meets(site)) return "Equipment occupies the footing.";
            return "";
        }

        // Validate a full report at once. A single packet can introduce
        // several previously unobserved decks, even ones that are now broken.
        private bool ValidateAnchors(ReadOnlySpan<int> west,ReadOnlySpan<int> east,int built)
        {
            if ((built&BuiltMask)!=BuiltMask) throw new ArgumentException("Missing bridge footing.");
            if(east.IsEmpty) east=west;
            bool moved=false;
            for(int i=0;i<SpanCount;i++)
            {
                bool changed=west[i]!=SpanNearY(i) || east[i]!=SpanFarY(i);
                int bit=1<<i;
                if((BuiltMask&bit)!=0 || (built&bit)==0)
                {
                    if(changed) throw new ArgumentException("Moved or undeclared bridge footing.");
                    continue;
                }
                if(!CanBridge(i,west[i],east[i])) throw new ArgumentException("Unsupported bridge footing.");
                for(int j=2;j<i;j++)
                    if((built&(1<<j))!=0 && DecksOverlap(west[i],east[i],west[j],east[j]))
                        throw new ArgumentException("Overlapping bridge footings.");
                moved|=changed;
            }
            return moved;
        }
    }
}
