#nullable enable
using System;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class RidgeConvoy
    {
        internal static int Bearing(double dx,double dy) =>
            ((int)Math.Round(Math.Atan2(dx,-dy)*(1800/Math.PI))+3600)%3600;

        // A stationary assembly only occupies its actual plan. Keep the
        // heading-free Fits query for places where a chassis must turn.
        public static bool Fits(RidgeMap map,Hull kind,int x,int y,int heading)
        {
            if ((uint)heading>=3600 || !map.Contains(x,y)) return false;
            if (!map.WorldScale || !Large(kind)) return Fits(map,kind,x,y);
            return map.BodyClear(new RidgeSite(true,0,0,kind,x,y,heading,map.Scale),x,y,x,y);
        }

        // A straight translation sweeps the whole body along its length.
        // Include the sub-mm rounding of both endpoints and the lateral
        // projection left by quantizing the bearing to a tenth of a degree.
        internal static RidgeSite SweepBody(Hull kind,double x,double y,double tx,double ty,int heading,
            RidgeScaleSnapshot? scale=null)
        {
            var size=(scale??RidgeScale.Default).Site(kind);
            double dx=tx-x,dy=ty-y,a=heading*(Math.PI/1800);
            double across=Math.Abs(dx*Math.Cos(a)+dy*Math.Sin(a));
            double along=Math.Abs(dy*Math.Cos(a)-dx*Math.Sin(a));
            return new RidgeSite(0,0,kind,(int)Math.Round((x+tx)*.5),(int)Math.Round((y+ty)*.5),
                Half(size.Width)+(int)Math.Ceiling(across*.5),
                Half(size.Depth)+(int)Math.Ceiling(along*.5),heading,true,scale);
        }

        private static bool Aligned(RidgeMap map,Hull kind,double x,double y,double tx,double ty,int heading)
        {
            if (x==tx && y==ty)
                return heading>=0 && Fits(map,kind,(int)Math.Round(x),(int)Math.Round(y),heading);
            int line=Bearing(tx-x,ty-y);
            if (heading>=0 && heading%1800!=line%1800 && !map.TurnClear(kind,x,y,x,y)) return false;
            var sweep=SweepBody(kind,x,y,tx,ty,line,map.Scale);
            return map.BodyClear(sweep,x,y,tx,ty);
        }

        // Fit a straight run between two turning points. A vehicle stopped
        // part-way across resumes on its own line, in either direction.
        private static Stack<(int X,int Y)>? AcrossDeck(RidgeMap map,Hull kind,double x,double y,int tx,int ty,
            int heading,List<(int L,int T,int R,int B)>? traffic)
        {
            int dir=Math.Sign(tx-x),r=map.Scale.Wall(kind);
            int reach=RidgeMap.ThirdHalf+r+Corner;
            if (dir==0 || dir*(x-OriginX)>reach || dir*(tx-OriginX)< -reach) return null;
            int entry=OriginX-dir*reach,exit=OriginX+dir*reach;
            var parked=traffic?.ToArray();
            Stack<(int X,int Y)>? best=null;
            double length=double.PositiveInfinity;
            bool wide=false;
            for (int i=0;i<map.SpanCount;i++)
            {
                if (!map.Open(i)) continue;
                int lane=map.LaneClearance(i);
                if (lane>=r) { wide=true; continue; }
                if (lane<map.Scale.Site(kind).HalfX) continue;
                bool on=dir*(x-entry)>0,end=dir*(tx-exit)<0;
                double offset=on ? y-map.SpanYAt(i,x) : end ? ty-map.SpanYAt(i,tx) : 0;
                int approachY=(int)Math.Round(map.SpanYAt(i,entry)+offset);
                int outX=end ? tx : exit,outY=end ? ty : (int)Math.Round(map.SpanYAt(i,exit)+offset);
                double startX=on ? x : entry,startY=on ? y : approachY;
                if (!Aligned(map,kind,startX,startY,outX,outY,on ? heading : -1) ||
                    parked!=null && !Battlefield.Clear(parked,startX,startY,outX,outY)) continue;
                var approach=on ? null : map.TurnRoute(kind,x,y,entry,approachY,traffic);
                if (!on && approach==null) continue;
                var path=end ? new Stack<(int X,int Y)>() : map.TurnRoute(kind,outX,outY,tx,ty,traffic);
                if (path==null) continue;
                if (end || outX!=tx || outY!=ty) path.Push((outX,outY));
                if (approach!=null)
                {
                    var points=approach.ToArray();
                    for (int j=points.Length-1;j>=0;j--) path.Push(points[j]);
                }
                double cost=RidgeStanding.RouteLength(x,y,path);
                if (cost<length) { best=path; length=cost; }
            }
            // A Shuttle can use either kind of deck. Do not divert it
            // to a distant cable just because that run fits straight.
            if (best!=null && wide && map.TurnRoute(kind,x,y,tx,ty,traffic) is { } road &&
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
            List<(int L,int T,int R,int B)>? traffic)
        {
            int r=Scale.Wall(kind);
            var layer=ConvoyWalls(kind);
            return Battlefield.Route(x,y,tx,ty,traffic,this,layer.Boxes,halfX:r,halfY:r,index:layer.Index);
        }

        // A rotated rectangle needs both sets of axes. The siting checks
        // already test terrain, oriented structures, industry and deposits.
        // Only actual occupied water and closed deck intervals remain.
        internal bool BodyClear(RidgeSite swept,double x,double y,double tx,double ty)
        {
            if (swept.X<OriginX-Margin+swept.HalfX || swept.X>OriginX+Margin-swept.HalfX ||
                swept.Y<Top+swept.HalfY || swept.Y>Bottom-swept.HalfY || !SiteObstaclesClear(swept)) return false;
            if (Coast!=null && swept.Y-swept.HalfY<=Coast.Bottom)
                foreach (var water in Coast.WaterBoxes)
                    if (swept.OverlapsBox(water.L,water.T,water.R,water.B)) return false;
            if (FreeSpans)
            {
                var size=Scale.Site(swept.Kind);
                return RiverClear(x,y,tx,ty,size.HalfX,size.HalfY,swept.Heading);
            }
            int first=terrain.Length+footprints.Length+
                (FreePlacement ? Supports.Length : Extended ? Players : 0)+
                (Wilds && Coast!=null ? Coast.WaterBoxes.Length : 0);
            for (int i=first;i<walls.Length;++i)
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
                RidgeConvoy.Bearing(x-mover.X,y-mover.Y)%1800!=TravelHeading(mover)%1800) return false;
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
