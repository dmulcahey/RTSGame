#nullable enable
using System;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    // Integer command bearings are tenths of a degree. They are independent
    // of the survey and effective hull size. Only the axes can be shared.
    public static class RidgeHeading
    {
        public const int Turn=3600, HalfTurn=Turn/2, QuarterTurn=Turn/4;

        internal static bool SameAxis(int a,int b) => a%HalfTurn==b%HalfTurn;

        internal readonly struct Basis
        {
            internal readonly double Cos,Sin,SiteCos,SiteSin;

            internal Basis(int heading)
            {
                double angle=heading*(Math.PI/HalfTurn);
                Cos=Math.Cos(angle);
                Sin=Math.Sin(angle);
                // Sites and piers snap their axes. Sweeps and deck clipping
                // use the full projection, including before outward rounding.
                SiteCos=Math.Round(Cos,10);
                SiteSin=Math.Round(Sin,10);
            }
        }

        private static readonly Basis[] axes=Build();
        private static Basis[] Build()
        {
            var rows=new Basis[Turn];
            for(int i=0;i<rows.Length;i++) rows[i]=new Basis(i);
            return rows;
        }

        internal static ref readonly Basis At(int heading)
        {
            if(!DirectiveCodec.Bearing(heading)) throw new ArgumentOutOfRangeException(nameof(heading));
            return ref axes[heading];
        }
    }

    public static partial class RidgeConvoy
    {
        internal static int Bearing(double dx,double dy) =>
            ((int)Math.Round(Math.Atan2(dx,-dy)*(RidgeHeading.HalfTurn/Math.PI))+RidgeHeading.Turn)%RidgeHeading.Turn;

        // A stationary assembly only occupies its actual plan. Keep the
        // heading-free Fits query for places where a chassis must turn.
        public static bool Fits(RidgeMap map,Hull kind,int x,int y,int heading)
        {
            if (!DirectiveCodec.Bearing(heading) || !map.Contains(x,y)) return false;
            if (!Large(kind)) return Fits(map,kind,x,y);
            return map.BodyClear(new RidgeSite(0,0,kind,x,y,heading,map.Scale),x,y,x,y);
        }

        // A straight translation sweeps the whole body along its length.
        // Include the sub-mm rounding of both endpoints and the lateral
        // projection left by quantizing the bearing to a tenth of a degree.
        internal static RidgeSite SweepBody(Hull kind,double x,double y,double tx,double ty,int heading,
            RidgeScaleSnapshot? scale=null)
        {
            var size=(scale??RidgeScale.Default).Site(kind);
            ref readonly var axis=ref RidgeHeading.At(heading);
            double dx=tx-x,dy=ty-y;
            // A mathematical zero in a cardinal projection must remain
            // zero before the outward ceiling. sin(pi) alone widened a
            // reversed straight run by one mm. Keep real lateral travel,
            // the rounding margin and full precision on all other axes.
            double across,along;
            if(heading%RidgeHeading.QuarterTurn==0)
            {
                bool vertical=heading%RidgeHeading.HalfTurn==0;
                across=Math.Abs(vertical ? dx : dy);
                along=Math.Abs(vertical ? dy : dx);
            }
            else
            {
                across=Math.Abs(dx*axis.Cos+dy*axis.Sin);
                along=Math.Abs(dy*axis.Cos-dx*axis.Sin);
            }
            return new RidgeSite(0,0,kind,(int)Math.Round((x+tx)*.5),(int)Math.Round((y+ty)*.5),
                Half(size.Width)+(int)Math.Ceiling(across*.5),
                Half(size.Depth)+(int)Math.Ceiling(along*.5),heading,scale);
        }

        private static bool Aligned(RidgeMap map,Hull kind,double x,double y,double tx,double ty,int heading)
        {
            if (x==tx && y==ty)
                return heading>=0 && Fits(map,kind,(int)Math.Round(x),(int)Math.Round(y),heading);
            int line=Bearing(tx-x,ty-y);
            if (heading>=0 && !RidgeHeading.SameAxis(heading,line) && !map.TurnClear(kind,x,y,x,y)) return false;
            var sweep=SweepBody(kind,x,y,tx,ty,line,map.Scale);
            return map.BodyClear(sweep,x,y,tx,ty);
        }

        // Fit a straight run between two turning points. A vehicle stopped
        // part-way across resumes on its own line, in either direction.
        private static Stack<(int X,int Y)>? AcrossDeck(Duel? game,RidgeMap map,Hull kind,double x,double y,int tx,int ty,
            int heading,List<(int L,int T,int R,int B)>? traffic)
        {
            var portals=map.ConvoyWalls(kind).Portals!;
            var narrow=portals.Straight;
            if(narrow.IsEmpty) return null;
            int half=map.Scale.Site(kind).HalfX;
            var parked=traffic?.ToArray();
            Stack<(int X,int Y)>? best=null;
            double length=double.PositiveInfinity;
            for(int row=0;row<narrow.Length;row++)
            {
                ref readonly var lane=ref narrow[row];
                if(lane.Width<half) continue;
                int i=lane.Id;
                bool on=lane.Covers(map,x,y,half),end=lane.Covers(map,tx,ty,half);
                // The channel can bend past both endpoints of an order.
                // Enter from the traveller's bank, even if getting to the
                // surviving bridge means travelling away from the target.
                if(on && end) continue; // direct sweep already tested
                int from=RidgeBridgePermit.BankOf(map,i,x,(int)Math.Round(y));
                int to=RidgeBridgePermit.BankOf(map,i,tx,ty);
                if(!on && !end && from==to) continue;
                int dir=on ? 2*to-1 : 1-2*from;
                int entry=dir>0 ? lane.WestX : lane.EastX,exit=dir>0 ? lane.EastX : lane.WestX;
                double offset=on ? y-map.SpanYAt(i,x) : end ? ty-map.SpanYAt(i,tx) : 0;
                int approachY=(int)Math.Round((dir>0 ? lane.West : lane.East)+offset);
                int outX=end ? tx : exit,outY=end ? ty : (int)Math.Round((dir>0 ? lane.East : lane.West)+offset);
                double startX=on ? x : entry,startY=on ? y : approachY;
                if (!Aligned(map,kind,startX,startY,outX,outY,on ? heading : -1) ||
                    parked!=null && !Battlefield.Clear(parked,startX,startY,outX,outY)) continue;
                var approach=on ? null : map.TurnRoute(kind,x,y,entry,approachY,traffic,game);
                if (!on && approach==null) continue;
                var path=end ? new Stack<(int X,int Y)>() : map.TurnRoute(kind,outX,outY,tx,ty,traffic,game);
                if (path==null) continue;
                if (end || outX!=tx || outY!=ty) path.Push((outX,outY));
                if(approach!=null) Battlefield.Prepend(game,path,approach,x,y);
                double cost=RidgeStanding.RouteLength(x,y,path);
                if (cost<length) { best=path; length=cost; }
            }
            // A Shuttle can use either kind of deck. Do not divert it
            // to a distant cable just because that run fits straight.
            if (best!=null && portals.Through && map.TurnRoute(kind,x,y,tx,ty,traffic,game) is { } road &&
                RidgeStanding.RouteLength(x,y,road)<length) return road;
            return best;
        }
    }

    public sealed partial class RidgeMap
    {
        // Pass the actual width through the shared oriented obstacle graph.
        // The cached boxes are the broad phase, including the field limits.
        internal bool TurnClear(Hull kind,double x,double y,double tx,double ty)
        {
            int r=Scale.Wall(kind);
            var layer=ConvoyWalls(kind);
            return Battlefield.Clear(layer.Boxes,x,y,tx,ty,survey:this,halfX:r,halfY:r,index:layer.Index);
        }

        internal Stack<(int X,int Y)>? TurnRoute(Hull kind,double x,double y,int tx,int ty,
            List<(int L,int T,int R,int B)>? traffic,Duel? game=null) =>
            TurnLeg(kind,x,y,tx,ty,traffic,game).AsStack();

        internal Battlefield.Leg TurnLeg(Hull kind,double x,double y,int tx,int ty,
            List<(int L,int T,int R,int B)>? traffic,Duel? game)
        {
            int r=Scale.Wall(kind);
            var layer=ConvoyWalls(kind);
            return Battlefield.Resolve(x,y,tx,ty,traffic,this,layer.Boxes,sea:null,halfX:r,halfY:r,
                piers:null,index:layer.Index,game:game,batch:null,prime:null,land:layer,
                convoy:FreePlacement && RidgeConvoy.Large(kind) ? kind : null);
        }

        // A rotated rectangle needs both sets of axes. The siting checks
        // already test terrain, oriented structures, industry and deposits.
        // Only actual occupied water and closed deck intervals remain.
        internal bool BodyClear(RidgeSite swept,double x,double y,double tx,double ty)
        {
            if (swept.X<OriginX-Margin+swept.HalfX || swept.X>OriginX+Margin-swept.HalfX ||
                swept.Y<Top+swept.HalfY || swept.Y>Bottom-swept.HalfY || !SiteObstaclesClear(swept,(x,y,tx,ty)) ||
                !SupportsTravel(swept.Kind,x,y,tx,ty,swept.Heading)) return false;
            var coast=Coast;
            if (swept.Y-swept.HalfY<=coast.Bottom && coast.OverlapsWater(swept)) return false;
            if (FreePlacement)
            {
                var size=Scale.Site(swept.Kind);
                return RiverClear(x,y,tx,ty,size.HalfX,size.HalfY,swept.Heading);
            }
            // SiteObstaclesClear checked arm water at the actual bearing.
            for (int i=WaterWallEnd;i<walls.Length;++i)
            {
                var w=walls[i];
                if (swept.OverlapsBox(w.L,w.T,w.R,w.B)) return false;
            }
            return true;
        }
    }

    public sealed partial class Duel
    {
        private static int TravelHeading(Unit u) => RidgeConvoy.Large(u.Kind)
            ? RidgeConvoy.Bearing(u.FaceX,u.FaceY) : -1;

        // A worker beside a long straight convoy need not stand beyond its
        // front bumper. In the turning circle, however, the convoy cannot
        // change heading. Test the exact occupied strip for straight moves.
        private bool AlignedTrafficClear(Unit mover,double x,double y,Unit other,
            (double X,double Y) from)
        {
            bool truck=RidgeConvoy.Large(mover.Kind);
            if (!truck && !RidgeConvoy.Large(other.Kind)) return false;
            if (truck && (x!=mover.X || y!=mover.Y) &&
                !RidgeHeading.SameAxis(RidgeConvoy.Bearing(x-mover.X,y-mover.Y),TravelHeading(mover))) return false;
            if (truck)
            {
                var body=RidgeConvoy.SweepBody(mover.Kind,mover.X,mover.Y,x,y,TravelHeading(mover),Scale);
                if (RidgeConvoy.Large(other.Kind))
                    return !body.Overlaps(RidgeConvoy.SweepBody(other.Kind,from.X,from.Y,other.X,other.Y,TravelHeading(other),Scale));
                int wall=Scale.Wall(other.Kind);
                return !body.IntersectsPath(from.X,from.Y,other.X,other.Y,wall,wall,false);
            }
            var passing=RidgeConvoy.SweepBody(other.Kind,from.X,from.Y,other.X,other.Y,TravelHeading(other),Scale);
            int gap=Scale.Wall(mover.Kind);
            return !passing.IntersectsPath(mover.X,mover.Y,x,y,gap,gap,false);
        }
    }
}
