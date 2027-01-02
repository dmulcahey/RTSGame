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

        internal static int TravelHeading(Hull kind,int faceX,int faceY) =>
            Large(kind) ? Bearing(faceX,faceY) : -1;

        internal static int TravelHeading(Contact actor) =>
            TravelHeading(actor.Kind,actor.FaceX,actor.FaceY);

        // A worker beside a long straight convoy need not stand beyond its
        // front bumper. In the turning circle, however, the convoy cannot
        // change heading. Test the exact occupied strip for straight moves.
        internal static bool AlignedTrafficClear(RidgeScaleSnapshot scale,
            Hull moverKind,double moverX,double moverY,double x,double y,int moverHeading,
            Hull otherKind,double fromX,double fromY,double otherX,double otherY,int otherHeading)
        {
            bool truck=Large(moverKind);
            if (!truck && !Large(otherKind)) return false;
            if (truck && !DirectiveCodec.Bearing(moverHeading) ||
                Large(otherKind) && !DirectiveCodec.Bearing(otherHeading)) return false;
            if (truck && (x!=moverX || y!=moverY) &&
                !RidgeHeading.SameAxis(Bearing(x-moverX,y-moverY),moverHeading)) return false;
            if (truck)
            {
                var body=SweepBody(moverKind,moverX,moverY,x,y,moverHeading,scale);
                if (Large(otherKind))
                    return !body.Overlaps(SweepBody(otherKind,fromX,fromY,otherX,otherY,otherHeading,scale));
                int wall=scale.Wall(otherKind);
                return !body.IntersectsPath(fromX,fromY,otherX,otherY,wall,wall,false);
            }
            var passing=SweepBody(otherKind,fromX,fromY,otherX,otherY,otherHeading,scale);
            int gap=scale.Wall(moverKind);
            return !passing.IntersectsPath(moverX,moverY,x,y,gap,gap,false);
        }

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

        // The directed landing is the search state. Unrounded displacements
        // are resolved once for an order beginning or ending on the steel.
        // Traffic, approach paths and denials never live on shared geometry.
        private struct DeckStep
        {
            internal (int X,int Y) Entry,Exit;
            internal bool Starts,Ends,Closed;
            internal double Length,Remaining,Cost;
            internal int Previous;
            internal Stack<(int X,int Y)>? Approach;
        }

        private static Battlefield.Leg AcrossDeck(Duel? game,RidgeMap map,Hull kind,double x,double y,int tx,int ty,
            int heading,List<(int L,int T,int R,int B)>? traffic)
        {
            var portals=map.ConvoyWalls(kind).Portals!;
            var narrow=portals.Straight;
            if(narrow.IsEmpty) return default;
            int half=map.Scale.Site(kind).HalfX;
            var parked=traffic?.ToArray();
            var steps=new DeckStep[portals.NarrowDirections];
            bool usable=false;
            for(int i=0;i<steps.Length;i++)
            {
                ref readonly var lane=ref narrow[i/2];
                if(lane.Width<half) continue;
                ref readonly var leg=ref portals.NarrowDirection(i);
                bool on=lane.Covers(map,x,y,half),end=lane.Covers(map,tx,ty,half);
                if(on && end) continue; // direct sweep already tested
                var entry=leg.From.Turn;
                var exit=leg.To.Turn;
                if(on || end)
                {
                    double offset=on ? y-map.SpanYAt(lane.Id,x) : ty-map.SpanYAt(lane.Id,tx);
                    if(on) exit.Y=(int)Math.Round(map.SpanYAt(lane.Id,exit.X)+offset);
                    else
                    {
                        entry.Y=(int)Math.Round(map.SpanYAt(lane.Id,entry.X)+offset);
                        exit=(tx,ty);
                    }
                    if(!Aligned(map,kind,on ? x : entry.X,on ? y : entry.Y,exit.X,exit.Y,on ? heading : -1))
                        continue;
                }
                else if(leg.Check(map,kind)!=RidgeMap.LandPassage.Clear) continue;
                double sx=on ? x : entry.X,sy=on ? y : entry.Y;
                if(parked!=null && !Battlefield.Clear(parked,sx,sy,exit.X,exit.Y)) continue;
                steps[i]=new DeckStep {
                    Entry=entry, Exit=exit, Starts=on, Ends=end, Cost=double.PositiveInfinity,
                    Length=Battlefield.Length(sx-exit.X,sy-exit.Y),
                    Remaining=Battlefield.Length(tx-exit.X,ty-exit.Y)
                };
                usable=true;
            }
            if(!usable) return default;

            // A bank name cannot prove that either shore connects. Search
            // each fitted direction at most once, using the real turn graph
            // between spans. Straight distance only supplies a lower bound.
            Stack<(int X,int Y)>? best=null;
            double limit=double.PositiveInfinity;
            int winner=-1,current=-1;
            bool incomplete=false;
            do
            {
                double sx=x,sy=y,cost=0;
                if(current>=0)
                {
                    ref var step=ref steps[current];
                    step.Closed=true;
                    sx=step.Exit.X; sy=step.Exit.Y; cost=step.Cost;
                    var finish=step.Ends ? new Stack<(int X,int Y)>() :
                        PlanTurn(sx,sy,tx,ty);
                    if(finish!=null)
                    {
                        double total=cost+RidgeStanding.RouteLength(sx,sy,finish);
                        if(total<limit) { limit=total; best=finish; winner=current; }
                    }
                }
                int next=-1;
                double bound=limit;
                for(int i=0;i<steps.Length;i++)
                {
                    ref var leg=ref steps[i];
                    if(leg.Closed || leg.Length==0) continue;
                    if(current<0 || !leg.Starts && current/2!=i/2)
                    {
                        var (a,b)=leg.Entry;
                        double approach=leg.Starts ? 0 : Battlefield.Length(sx-a,sy-b);
                        double least=cost+approach+leg.Length;
                        if(least<leg.Cost && least+leg.Remaining<limit)
                        {
                            var path=leg.Starts ? null : PlanTurn(sx,sy,a,b);
                            if(path!=null || leg.Starts)
                            {
                                double actual=cost+leg.Length+(path==null ? 0 : RidgeStanding.RouteLength(sx,sy,path));
                                if(actual<leg.Cost)
                                {
                                    leg.Cost=actual;
                                    leg.Previous=current;
                                    leg.Approach=path;
                                }
                            }
                        }
                    }
                    double estimate=leg.Cost+leg.Remaining;
                    if(estimate<bound) { bound=estimate; next=i; }
                }
                current=next;
            } while(current>=0);
            if(best==null) return incomplete ? Battlefield.Leg.Incomplete : default;

            // A viable trip over steel need not beat an ordinary road.
            if(map.TurnClear(kind,x,y,x,y) && PlanTurn(x,y,tx,ty) is { } road &&
                RidgeStanding.RouteLength(x,y,road)<limit) return new Battlefield.Leg(road);
            for(int i=winner;i>=0;i=steps[i].Previous)
            {
                ref readonly var step=ref steps[i];
                if(best.Count==0 || best.Peek()!=step.Exit) best.Push(step.Exit);
                if(step.Approach!=null)
                {
                    int before=step.Previous;
                    Battlefield.Prepend(game,best,step.Approach,before<0 ? x : steps[before].Exit.X,
                        before<0 ? y : steps[before].Exit.Y);
                }
            }
            return new Battlefield.Leg(best);

            Stack<(int X,int Y)>? PlanTurn(double sx,double sy,int goalX,int goalY)
            {
                var result=map.TurnLeg(kind,sx,sy,goalX,goalY,traffic,game);
                incomplete|=result.Resolution==Battlefield.RouteResolution.Incomplete;
                return result.AsStack();
            }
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
                convoy:RidgeConvoy.Large(kind) ? kind : null);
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
            var size=Scale.Site(swept.Kind);
            return RiverClear(x,y,tx,ty,size.HalfX,size.HalfY,swept.Heading);
        }
    }

    public sealed partial class Duel
    {
        private static int TravelHeading(Unit u) => RidgeConvoy.TravelHeading(u.Kind,u.FaceX,u.FaceY);

        private bool AlignedTrafficClear(Unit mover,double x,double y,Unit other,
            (double X,double Y) from) =>
            RidgeConvoy.AlignedTrafficClear(Scale,
                mover.Kind,mover.X,mover.Y,x,y,TravelHeading(mover),
                other.Kind,from.X,from.Y,other.X,other.Y,TravelHeading(other));
    }
}
