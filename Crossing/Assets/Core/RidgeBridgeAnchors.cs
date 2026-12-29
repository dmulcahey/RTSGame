#nullable enable
using System;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class RidgeMap
    {
        // Slot order and the two surveyed X coordinates belong to the
        // immutable map. A field order can choose each landing latitude.
        public int SpanX(int i)=>Spans[i].X+SpanHalfLength(i);
        public int SpanHalfLength(int i)=>(Spans[i].TX-Spans[i].X)/2;
        public int SpanNearY(int i)=>deckSites==null ? Spans[i].Y :
            (uint)i<SpanCount ? deckSites[i] : throw new ArgumentOutOfRangeException(nameof(i));
        public int SpanFarY(int i)=>deckSites==null ? Spans[i].TY :
            (uint)i<SpanCount ? deckSites[SpanCount+i] : throw new ArgumentOutOfRangeException(nameof(i));
        public (int X,int Y) BridgeAnchor(int i,int end)=>end switch
        {
            0 => (Spans[i].X,SpanNearY(i)),
            1 => (Spans[i].TX,SpanFarY(i)),
            _ => throw new ArgumentOutOfRangeException(nameof(end))
        };
        public double SpanYAt(int i,double x)
        {
            int first=SpanNearY(i);
            ref readonly var reach=ref Spans[i];
            return first+(SpanFarY(i)-first)*((x-reach.X)/(reach.TX-reach.X));
        }
        public int SpanDeckHeight(int i,int x)
        {
            var deck=IsField(i) && BuiltMask.Contains(i) ? Deck(i) : Spans[i];
            return deck.Height(x,(int)Math.Round(SpanYAt(i,x)));
        }

        // Keep an exact half-millimetre midpoint for odd endpoint pairs.
        // The steel, the service surface and the traffic lane have distinct
        // widths. Use the outer footprint here, including after a breach.
        private readonly struct BridgeBody
        {
            public readonly double CentreX,Centre,Half,Cos,Sin,Width;
            private const double Epsilon=.00001;
            public BridgeBody(int x,int y,int tx,int ty,int width)
            {
                double dx=((double)tx-x)*.5,dy=((double)ty-y)*.5;
                CentreX=x+dx;
                Centre=y+dy;
                Half=Math.Sqrt(dx*dx+dy*dy);
                if(Half<=0 || width<=0) throw new ArgumentException("Empty crossing footprint.");
                Cos=dx/Half;
                Sin=dy/Half;
                Width=width;
            }
            public BridgeBody(in TidalSpan deck,int width):this(deck.X,deck.Y,deck.TX,deck.TY,width) { }
            public double ExtentY=>Math.Abs(Sin)*Half+Math.Abs(Cos)*Width;
            public double ExtentX=>Math.Abs(Cos)*Half+Math.Abs(Sin)*Width;

            // Positive overlap on both pairs of local axes. Flush contact
            // is legal. An occupied work face is a separate order check.
            private bool Overlap(double dx,double dy,double c,double s,double hx,double hy)
            {
                double a=Math.Abs(Cos*c+Sin*s),b=Math.Abs(Cos*s-Sin*c);
                return Math.Abs(Cos*dx+Sin*dy)+Epsilon<Half+a*hx+b*hy &&
                    Math.Abs(Cos*dy-Sin*dx)+Epsilon<Width+b*hx+a*hy &&
                    Math.Abs(c*dx+s*dy)+Epsilon<hx+a*Half+b*Width &&
                    Math.Abs(c*dy-s*dx)+Epsilon<hy+b*Half+a*Width;
            }
            public bool Meets(BridgeBody other)=>Overlap(other.CentreX-CentreX,other.Centre-Centre,
                other.Cos,other.Sin,other.Half,other.Width);
            public bool Meets(RidgeSite site)
            {
                double dx=site.X-CentreX,dy=site.Y-Centre;
                if(Math.Abs(dx)>=ExtentX+site.HalfX || Math.Abs(dy)>=ExtentY+site.HalfY) return false;
                var local=site.ToLocal(site.X+1d,site.Y);
                return Overlap(dx,dy,local.X,-local.Y,site.LocalHalfX,site.LocalHalfY);
            }
            public bool Meets((int L,int T,int R,int B) wall)
            {
                if(wall.L>=CentreX+ExtentX || wall.R<=CentreX-ExtentX ||
                    wall.T>=Centre+ExtentY || wall.B<=Centre-ExtentY) return false;
                return Overlap((wall.L+(double)wall.R)*.5-CentreX,(wall.T+(double)wall.B)*.5-Centre,1,0,
                    (wall.R-(double)wall.L)*.5,(wall.B-(double)wall.T)*.5);
            }
            public bool Touches(int x,int y,int radius)
            {
                double dx=x-CentreX,dy=y-Centre;
                double u=Math.Max(0,Math.Abs(dx*Cos+dy*Sin)-Half);
                double v=Math.Max(0,Math.Abs(dy*Cos-dx*Sin)-Width);
                return u*u+v*v<=(double)radius*radius;
            }
        }

        private BridgeBody DeckBody(int i,int y,int farY)=>
            new BridgeBody(Spans[i].X,y,Spans[i].TX,farY,FullHalfWidth(i));
        private BridgeBody DeckBody(int i)=>DeckBody(i,SpanNearY(i),SpanFarY(i));
        public bool DecksOverlap(int a,int y,int farY,int b,int otherY,int otherFarY)=>
            DeckBody(a,y,farY).Meets(DeckBody(b,otherY,otherFarY));
        internal bool MeetsLanding(int i,int y,int farY,RidgeSite site)=>DeckBody(i,y,farY).Meets(site);

        internal bool DeckMeetsStem(int i,int x,int y,int radius)
        {
            if((uint)i>=SpanCount || !BuiltMask.Contains(i)) return false;
            if(Open(i)) return DeckBody(i).Touches(x,y,radius);
            foreach(ref readonly var section in TidalSpans)
                if(DeckSection(section)==i && new BridgeBody(section,FullHalfWidth(i)).Touches(x,y,radius))
                    return true;
            return false;
        }

        public bool BridgeOverlap(RidgeSite site)
        {
            foreach(var road in CrossingApproaches)
                if(site.IntersectsPath(road.X,road.Y,road.TX,road.TY,road.HalfWidth,road.HalfWidth,false)) return true;
            foreach(ref readonly var section in TidalSpans)
            {
                int i=DeckSection(section);
                int width=i<0 ? section.HalfWidth : FullHalfWidth(i);
                if(new BridgeBody(section,width).Meets(site)) return true;
            }
            return false;
        }

        private string AnchorIssue(int span,int y,int farY)
        {
            if((uint)span>=SpanCount) return "Choose a surveyed crossing.";
            if(PublicSpan(span)) return y==SpanNearY(span) && farY==SpanFarY(span) ?
                "" : "Repair at the existing footings.";
            var limits=BridgeBand(span);
            if(y<limits.Min || farY<limits.Min || y>limits.Max || farY>limits.Max)
                return "Keep both ends in the surveyed reach.";
            var body=DeckBody(span,y,farY);
            if(body.Centre-body.ExtentY<ShelfTop || body.Centre+body.ExtentY>Bottom ||
                body.CentreX-body.ExtentX<OriginX-LandMargin || body.CentreX+body.ExtentX>OriginX+LandMargin)
                return "Keep the entire deck inside surveyed ground.";
            var deck=FieldDeck(span,y,farY,LaneHalfWidth);
            if(MeetsWorkyard(deck)) return "A workyard occupies the crossing.";
            if(!SupportedPair(deck))
                return "Choose supported dry footings across water with a clear deck and usable landings.";
            foreach(ref readonly var other in Survey.tidalSpans.AsSpan())
                if(body.Meets(new BridgeBody(other,Math.Max(other.HalfWidth,BridgeHalfWidth))))
                    return "The span overlaps an existing crossing.";
            return "";
        }

        public bool BridgeCoordinate(int span,int y,int farY)=>Survey.AnchorIssue(span,y,farY).Length==0;
        public bool CanBridge(int span,int y,int farY)=>BridgeIssue(span,y,farY).Length==0;
        public string BridgeIssue(int span,int y,int farY,DuelView? report=null)=>
            BridgeIssueFor(span,y,farY,report==null ? null : new RuleQuery(report));

        internal string BridgeIssueFor(int span,int y,int farY,RuleQuery? report)
        {
            if(!IsField(span)) return "Select a field crossing.";
            if(BuiltMask.Contains(span))
                return y==SpanNearY(span) && farY==SpanFarY(span) ? "" : "Repair at the existing footings.";
            string problem=Survey.AnchorIssue(span,y,farY);
            if(problem.Length!=0) return problem;
            var deck=DeckBody(span,y,farY);
            for(int i=PublicCount;i<SpanCount;i++)
                if(BuiltMask.Contains(i) && deck.Meets(DeckBody(i)))
                    return "The span overlaps another crossing.";
            foreach(var box in terrain)
                if(deck.Meets(box)) return "The ramp intersects solid terrain.";
            for(int i=Structures.Length;i<footprints.Length;i++)
                if(deck.Meets(footprints[i])) return "The ramp intersects an outcrop or workyard.";
            foreach(var site in Structures)
            {
                if(!deck.Meets(site)) continue;
                if(report==null || report.Value.Seat==site.Seat || report.Value.Contact(site.Id)?.Health>0)
                    return "A building occupies the footing.";
            }
            foreach(var site in Supports)
                if(deck.Meets(site)) return "Equipment occupies the footing.";
            return "";
        }

        // A report can introduce several new, already broken decks. Test
        // every new pair against the old layer and against its peers.
        private bool ValidateAnchors(ReadOnlySpan<int> first,ReadOnlySpan<int> second,PassageSet built)
        {
            if(!BuiltMask.IsSubsetOf(built)) throw new ArgumentException("Missing bridge footing.");
            if(second.IsEmpty) second=first;
            bool moved=false;
            for(int i=0;i<SpanCount;i++)
            {
                bool changed=first[i]!=SpanNearY(i) || second[i]!=SpanFarY(i);
                if(BuiltMask.Contains(i) || !built.Contains(i))
                {
                    if(changed) throw new ArgumentException("Moved or undeclared bridge footing.");
                    continue;
                }
                if(!CanBridge(i,first[i],second[i])) throw new ArgumentException("Unsupported bridge footing.");
                for(int j=PublicCount;j<i;j++)
                    if(built.Contains(j) && DecksOverlap(i,first[i],second[i],j,first[j],second[j]))
                        throw new ArgumentException("Overlapping bridge footings.");
                moved|=changed;
            }
            return moved;
        }
    }
}
