#nullable enable
using System;
using static Crossing.RidgeLayout;

namespace Crossing
{
    // Millimetres in the same frame as movement. Identity is the actor,
    // independent of the position and of any surveyed start or road.
    public readonly struct RidgeSite
    {
        public readonly int Id, Seat, X, Y, HalfX, HalfY, LocalHalfX, LocalHalfY, Heading;
        public readonly bool WorldScale;
        private readonly double cosine, sine;
        public readonly Hull Kind;
        public const int Access=1300, Faces=4*3, ExitCount=Faces;
        // The bearing plate can step down this far across the footprint.
        public const int MaxRelief=600;

        public RidgeSite(int id,int seat,Hull kind,int x,int y)
            : this(id,seat,kind,x,y,RidgeDesigns.Added(kind) ? RidgeDesigns.Get(kind).Width/2 :
                    kind==Hull.Tower ? TowerHalf : PadHalfX,
                RidgeDesigns.Added(kind) ? RidgeDesigns.Get(kind).Depth/2 :
                    kind==Hull.Tower ? TowerHalf : PadHalfZ) { }
        public RidgeSite(Contact c) : this(c.WorldScale,c.Id,c.Seat,c.Kind,c.X,c.Y,c.Heading) { }
        public RidgeSite(bool worldScale,int id,int seat,Hull kind,int x,int y,int heading=0)
            : this(id,seat,kind,x,y,
                worldScale ? RidgeScale.Site(kind).HalfX : RidgeDesigns.Added(kind) ? RidgeDesigns.Get(kind).Width/2 :
                    kind==Hull.Tower ? TowerHalf : PadHalfX,
                worldScale ? RidgeScale.Site(kind).HalfY : RidgeDesigns.Added(kind) ? RidgeDesigns.Get(kind).Depth/2 :
                    kind==Hull.Tower ? TowerHalf : PadHalfZ,heading,worldScale) { }
        public RidgeSite(int id,int seat,Hull kind,int x,int y,int halfX,int halfY,int heading=0,bool worldScale=false)
        {
            if ((uint)heading>=3600) throw new ArgumentOutOfRangeException(nameof(heading));
            Id=id; Seat=seat; Kind=kind; X=x; Y=y; Heading=heading; WorldScale=worldScale;
            LocalHalfX=halfX; LocalHalfY=halfY;
            double angle=heading*(Math.PI/1800);
            cosine=Math.Round(Math.Cos(angle),10);
            sine=Math.Round(Math.Sin(angle),10);
            HalfX=(int)Math.Ceiling(Math.Abs(cosine)*halfX+Math.Abs(sine)*halfY);
            HalfY=(int)Math.Ceiling(Math.Abs(sine)*halfX+Math.Abs(cosine)*halfY);
        }

        public (int X,int Y) ToWorld(int x,int y) =>
            (X+(int)Math.Round(cosine*x-sine*y),Y+(int)Math.Round(sine*x+cosine*y));
        public (double X,double Y) ToLocal(double x,double y) =>
            (cosine*(x-X)+sine*(y-Y),cosine*(y-Y)-sine*(x-X));

        public bool Contains(int x,int y) =>
            Math.Abs((long)x-X)<=HalfX && Math.Abs((long)y-Y)<=HalfY;
        public bool Blocks(int x,int y) =>
            Math.Abs((long)x-X)<=(long)HalfX+Clearance && Math.Abs((long)y-Y)<=(long)HalfY+Clearance;

        // On a single bank Grade is monotone in radius. At any radius the
        // terrace blend is monotone in Y, so the four corners bound the lot.
        public (int Low,int High) Grade(RidgeMap map)
        {
            int a=map.Grade(X-HalfX,Y-HalfY), b=map.Grade(X+HalfX,Y-HalfY);
            int c=map.Grade(X-HalfX,Y+HalfY), d=map.Grade(X+HalfX,Y+HalfY);
            return (Math.Min(Math.Min(a,b),Math.Min(c,d)),Math.Max(Math.Max(a,b),Math.Max(c,d)));
        }

        // Four centre stands, then two further stands on each face. Keep
        // every one within repair distance, even on a narrow watch post.
        private int Forward => Seat==0 ? 1 : -1;
        private (int X,int Y) Stand(int index,bool build)
        {
            if ((uint)index>=Faces) throw new ArgumentOutOfRangeException(nameof(index));
            int side=index%4;
            int shift=index<4 ? 0 : index<8 ? 1 : -1;
            int direction=(side&1)==0 ? 1 : -1;
            if ((side<2)!=build)
                return (X+Forward*direction*(HalfX+Access),Y+shift*Math.Min(1800,HalfY));
            int south=build && Kind==Hull.Depot ? 1 : -1;
            return (X+shift*Math.Min(1800,HalfX),Y+south*direction*(HalfY+Access));
        }
        public (int X,int Y) Approach(int index) => Stand(index,true);
        public (int X,int Y) Exit(int index) => Stand(index,false);
        public (int X,int Y) Delivery(int slot,bool north) =>
            (X+RidgeMap.Lane(Seat,slot,north),Y+(north ? -1 : 1)*(HalfY+Access));

        // Local reserve in ranks around all sides. The caller chooses an
        // unclaimed, reachable point on the actual known terrain.
        public (int X,int Y) Muster(int index)
        {
            if ((uint)index>=BerthCount) throw new ArgumentOutOfRangeException(nameof(index));
            const int pitch=2300;
            int rank=index/(4*SlotCount), slot=index/4%SlotCount;
            int shift=((slot+1)/2)*(slot%2==0 ? -pitch : pitch);
            int distance=Access+2*pitch+rank*pitch;
            int direction=index%2==0 ? 1 : -1;
            return index%4<2 ? (X+Forward*direction*(HalfX+distance),Y+shift)
                : (X+Forward*shift,Y+direction*(HalfY+distance));
        }
    }

    public sealed partial class RidgeMap
    {
        public bool FreePlacement { get; }
        // Published arrays follow the same read-only convention as DuelView.
        public RidgeSite[] Structures { get; }=Array.Empty<RidgeSite>();
        public RidgeSite[] Supports { get; }=Array.Empty<RidgeSite>();

        // An order, a seat report and a physical collision check can each
        // have different knowledge. Never attach occupants to Survey itself.
        public RidgeMap WithSites(RidgeSite[] structures,RidgeSite[]? supports=null)
        {
            if (structures==null) throw new ArgumentNullException(nameof(structures));
            var buildings=Snapshot(Structures,structures);
            var equipment=Snapshot(Supports,supports??Array.Empty<RidgeSite>());
            if (FreePlacement && ReferenceEquals(Structures,buildings) && ReferenceEquals(Supports,equipment))
                return this;
            return new RidgeMap(this,OpenMask,deckSites,BuiltMask,ClearedMask,buildings,equipment);
        }

        private static RidgeSite[] Snapshot(RidgeSite[] prior,RidgeSite[] next)
        {
            if (ReferenceEquals(prior,next)) return prior;
            if (next.Length==0) return Array.Empty<RidgeSite>();
            if (prior.Length==next.Length)
            {
                int i=0;
                for (;i<next.Length;i++)
                {
                    ref readonly var a=ref prior[i];
                    ref readonly var b=ref next[i];
                    if (a.Id!=b.Id || a.Seat!=b.Seat || a.Kind!=b.Kind || a.X!=b.X || a.Y!=b.Y ||
                        a.HalfX!=b.HalfX || a.HalfY!=b.HalfY) break;
                }
                if (i==next.Length) return prior;
            }
            return (RidgeSite[])next.Clone();
        }

        // Test physical rectangles, not a movement-clearance sample at the
        // cursor. Worker access and mobile obstruction are separate decisions.
        public bool Fits(RidgeSite candidate)
        {
            if (candidate.Kind==Hull.Dock) return RidgeSiting.FitsDock(this,candidate);
            int x=candidate.X,y=candidate.Y,hx=candidate.HalfX,hy=candidate.HalfY;
            if ((uint)candidate.Seat>=Players ||
                (candidate.Id>=0 && !RidgeDesigns.Building(candidate.Kind)) ||
                hx<=0 || hy<=0 || hx>Margin || hy>(Bottom-Top)/2 ||
                x<OriginX-Margin+hx || x>OriginX+Margin-hx || y<Top+hy || y>Bottom-hy ||
                y+hy>=ShelfTop && Math.Abs(x-OriginX)<Bank+hx) return false;
            if (Coast is RidgeCoast sea && !sea.Dry(x,y,hx,hy)) return false;
            if (FreePlacement && BridgeOverlap(x,y,hx,hy)) return false;
            if (!SiteObstaclesClear(candidate)) return false;
            var grade=candidate.Grade(this);
            return grade.High-grade.Low<=RidgeSite.MaxRelief;
        }

        // Dry lots and shoreline slips share the same observed or physical
        // obstacles. Their bearing surfaces have different requirements.
        internal bool SiteObstaclesClear(RidgeSite candidate)
        {
            int x=candidate.X,y=candidate.Y,hx=candidate.HalfX,hy=candidate.HalfY;
            int l=x-hx,r=x+hx,t=y-hy,b=y+hy;
            bool Touches((int L,int T,int R,int B) box) =>
                l<=box.R && r>=box.L && t<=box.B && b>=box.T;
            foreach (var box in terrain) if (Touches(box)) return false;
            // The public survey retains its historical pad boxes only for
            // certification. Empty pad locations carry no siting restrictions.
            for (int i=FreePlacement ? 0 : PadCount;i<footprints.Length;i++)
                if (Touches(footprints[i])) return false;
            foreach (var site in Supports)
            {
                // A moving workshop replaces its own prior bounds. Other
                // equipment, including its separate service wing, still counts.
                if (candidate.Id<0 && candidate.Id==site.Id && candidate.Seat==site.Seat) continue;
                if (Touches((site.X-site.HalfX,site.Y-site.HalfY,site.X+site.HalfX,site.Y+site.HalfY))) return false;
            }
            return true;
        }
    }
}
