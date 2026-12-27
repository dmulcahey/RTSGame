#nullable enable
using System;

namespace Crossing
{
    // Shooting uses millimetres between occupied surfaces. A round body is
    // a point with radius, a ship is a keel with radius, a building is a box.
    // Only the latter's actual rotated sides participate, never its broad phase.
    internal readonly struct RidgeBody
    {
        internal readonly RidgeSite Core;
        internal readonly int Radius;
        private readonly bool slip;
        private const int DockParts=3;
        internal int Parts => slip ? DockParts : 1;
        internal static int FiringParts(Hull kind) => kind==Hull.Dock ? DockParts : 1;
        internal int X => Core.X;
        internal int Y => Core.Y;

        // A point fires and takes hits at its rounded map coordinate.
        // A size can round out to integer half extents, then again at a
        // rotated corner or capsule tip. Reserve both millimetres before
        // rejecting a candidate. Only the exact line can grant a shot.
        internal static int Bound(Hull kind,RidgeScaleSnapshot? scale=null) =>
            IsPoint(kind) ? 0 : Extent(kind,scale??RidgeScale.Default)+2;

        // A bearing sample determines an actual move. Keep its original
        // one-millimetre clearance independent of broad-phase padding.
        internal static int BearingProbe(Hull kind,RidgeScaleSnapshot scale) =>
            Extent(kind,scale)+(kind==Hull.Dock ? 0 : 1);

        private static int Extent(Hull kind,RidgeScaleSnapshot scale)
        {
            if(kind!=Hull.Dock) return scale.Sweep(kind);
            var pier=RidgePier.For(true,scale);
            return Math.Max(pier.WetLength,pier.DryLength)+pier.DockHalf;
        }

        internal RidgeBody(RidgeSite core,int radius=0,bool slip=false)
        {
            Core=core;
            Radius=radius;
            this.slip=slip;
        }

        internal static RidgeBody Point(int x,int y,int radius=0) =>
            new RidgeBody(new RidgeSite(0,0,Hull.Worker,x,y,0,0),radius);

        internal static int RoundRadius(Hull kind,int halfX,int halfY) =>
            kind is Hull.Tower or Hull.Eccentric ? Math.Min(halfX,halfY) : 0;

        internal static bool IsPoint(Hull kind) =>
            !RidgeDesigns.Added(kind) && !RidgeStats.Marine(kind) && RidgeStats.Mobile(kind);

        internal static RidgeBody From(Contact c,Side? faction=null) =>
            From(c.Kind,c.X,c.Y,c.Heading,c.FaceX,c.FaceY,faction??c.Faction,c.Scale);

        // Forward in this frame is local -Y. Moving hulls turn with their
        // travelling axes. A stationary building keeps its placed heading.
        internal static RidgeBody From(Hull kind,int x,int y,int heading,int fx,int fy,Side? faction,
            RidgeScaleSnapshot? scale=null)
        {
            scale??=RidgeScale.Default;
            if(IsPoint(kind)) return Point(x,y);
            if(RidgeStats.Mobile(kind))
            {
                if(fx==0 && fy==0) fx=1;
                heading=RidgeConvoy.Bearing(fx,fy);
            }
            var size=faction is Side side ? scale.For(side,kind) : scale.Site(kind);
            int w=size.HalfX,h=size.HalfY;
            int radius=RoundRadius(kind,w,h);
            if(radius>0) return Point(x,y,radius);
            if(RidgeStats.Marine(kind)) return new RidgeBody(new RidgeSite(0,0,kind,x,y,0,h-w,heading,true,scale),w);
            var box=new RidgeSite(0,0,kind,x,y,w,h,heading,true,scale);
            return new RidgeBody(box,slip:kind==Hull.Dock);
        }

        // Construction and network contacts give the shore anchor. The
        // water between the arms is a working slip, never a valid impact.
        internal RidgeBody Part(int index)
        {
            if(!slip) return this;
            var pier=RidgePier.For(Core.WorldScale,Core.Scale);
            int dry=pier.DryLength/2, wet=pier.WetLength/2;
            int arm=(pier.DockHalf-pier.SlipHalf)/2;
            int side=index==0 ? 0 : (index==1 ? -1 : 1)*(pier.SlipHalf+arm);
            var p=Core.ToWorld(side,index==0 ? pier.DryLength-dry : wet-pier.WetLength);
            return new RidgeBody(new RidgeSite(0,0,Hull.Dock,p.X,p.Y,
                index==0?pier.DockHalf:arm,index==0?dry:wet,Core.Heading,true,Core.Scale));
        }

        private bool Pivot => Core.LocalHalfX==0 && Core.LocalHalfY==0;

        internal (int X,int Y) Nearest(int x,int y)
        {
            if(slip)
            {
                var shot=Point(x,y).To(this);
                return (shot.TX,shot.TY);
            }
            var p=Pivot ? (X,Y) : Core.Nearest(x,y);
            return RidgeShotLine.Offset(p.X,p.Y,x,y,Radius);
        }

        internal RidgeShotLine To(RidgeBody other)
        {
            if(slip || other.slip)
            {
                var best=Part(0).To(other.Part(0));
                for(int i=0;i<Parts;i++)
                for(int j=0;j<other.Parts;j++)
                {
                    if(i==0 && j==0) continue;
                    var q=Part(i).To(other.Part(j));
                    if(q.Closer(best)) best=q;
                }
                return best;
            }
            // Point to body is the common path for ordinary field weapons.
            if(Pivot && Radius==0)
            {
                var p=other.Nearest(X,Y);
                return new RidgeShotLine(X,Y,p.X,p.Y);
            }
            if(other.Pivot && other.Radius==0)
            {
                var p=Nearest(other.X,other.Y);
                return new RidgeShotLine(p.X,p.Y,other.X,other.Y);
            }

            var line=NearestCores(other);
            if(Radius+other.Radius==0) return line;
            var a=RidgeShotLine.Offset(line.X,line.Y,line.TX,line.TY,Radius);
            var b=RidgeShotLine.Offset(line.TX,line.TY,line.X,line.Y,other.Radius);
            if(line.Square<=(long)(Radius+other.Radius)*(Radius+other.Radius))
            {
                var p=Radius==other.Radius ? (X:(a.X+b.X)/2,Y:(a.Y+b.Y)/2) : Radius>other.Radius ? b : a;
                return new RidgeShotLine(p.X,p.Y,p.X,p.Y);
            }
            return new RidgeShotLine(a.X,a.Y,b.X,b.Y);
        }

        // For two disjoint rectangles (or segments) a closest pair contains
        // a corner or an endpoint. Check both projections and both face
        // middles. The latter avoid arbitrary edge hits on parallel walls.
        private RidgeShotLine NearestCores(RidgeBody other)
        {
            if(Pivot)
            {
                var p=other.Pivot ? (other.X,other.Y) : other.Core.Nearest(X,Y);
                return new RidgeShotLine(X,Y,p.X,p.Y);
            }
            if(other.Pivot)
            {
                var p=Core.Nearest(other.X,other.Y);
                return new RidgeShotLine(p.X,p.Y,other.X,other.Y);
            }
            var best=Project(Core,other.Core,false,-1);
            var reverse=Project(other.Core,Core,true,-1);
            if(reverse.Closer(best)) best=reverse;
            var middle=best;
            for(int i=0;i<4;i++)
            {
                var a=Project(Core,other.Core,false,i);
                if(a.Closer(best)) best=a;
                var b=Project(other.Core,Core,true,i);
                if(b.Closer(best)) best=b;
            }
            return middle.Square==best.Square ? middle : best;
        }

        private static RidgeShotLine Project(RidgeSite a,RidgeSite b,bool reverse,int corner)
        {
            var p=corner<0 ? a.Nearest(b.X,b.Y) :
                a.ToWorld((corner&1)==0?-a.LocalHalfX:a.LocalHalfX,(corner&2)==0?-a.LocalHalfY:a.LocalHalfY);
            var q=b.Nearest(p.X,p.Y);
            return reverse ? new RidgeShotLine(q.X,q.Y,p.X,p.Y) : new RidgeShotLine(p.X,p.Y,q.X,q.Y);
        }
    }

    internal readonly struct RidgeShotLine
    {
        internal readonly int X,Y,TX,TY;
        internal long Square => (long)(X-TX)*(X-TX)+(long)(Y-TY)*(Y-TY);
        internal RidgeShotLine(int x,int y,int tx,int ty) { X=x; Y=y; TX=tx; TY=ty; }
        internal bool Within(RidgeMap map,int reach) =>
            reach>0 && Square<=(long)reach*reach && map.FireLine(X,Y,TX,TY);

        // A tie must resolve to the same segment whichever end is firing.
        internal bool Closer(RidgeShotLine b) => Square<b.Square || Square==b.Square &&
            (X+TX<b.X+b.TX || X+TX==b.X+b.TX && Y+TY<b.Y+b.TY);

        internal static (int X,int Y) Offset(int x,int y,int tx,int ty,int distance)
        {
            if(distance==0) return (x,y);
            double dx=tx-x,dy=ty-y;
            double length=Math.Sqrt(dx*dx+dy*dy);
            if(length<=distance) return (tx,ty);
            return (x+(int)Math.Round(dx*distance/length),y+(int)Math.Round(dy*distance/length));
        }
    }

    public static partial class RidgeTargeting
    {
        internal static RidgeShotLine Line(Contact source,Contact target)
        {
            if(source.WorldScale || target.WorldScale)
            {
                if(RidgeBody.IsPoint(source.Kind) && RidgeBody.IsPoint(target.Kind))
                    return new RidgeShotLine(source.X,source.Y,target.X,target.Y);
                return RidgeBody.From(source).To(RidgeBody.From(target));
            }
            var p=Point(target.Kind,target.X,target.Y,target.FaceX,target.FaceY,source.X,source.Y,target.Scale);
            return new RidgeShotLine(source.X,source.Y,p.X,p.Y);
        }

        // Both the firing solution and the approach bearings need this
        // exact visible support. It does not replace the obstacle footprint.
        internal static RidgeFlightPlate? AimPlate(RidgeCombatRules rules,Hull gun,Hull kind,
            Side side,bool building,in RidgeBody target) =>
            rules==RidgeCombatRules.Transit && gun==Hull.Patrol && kind==Hull.Dock
                ? target.Core.Scale.DockPlate(side,building) : null;

        internal static RidgeShotLine PlateLine(RidgeFlightPlate plate,in RidgeBody target,
            int x,int y,out int up) =>
            plate.Aim(new RidgeSite.Projection(target.Core),target.X,target.Y,x,y,out up);

        // Occupancy and a legal material hit can have different nearest
        // points. Use the visible construction stage and faction from this
        // report, including when the AI traverses its prepared body index.
        internal static RidgeShotLine AimSurface(RidgeCombatRules rules,Hull gun,in RidgeBody origin,
            Hull kind,Side side,bool building,in RidgeBody target,out int up)
        {
            var plate=AimPlate(rules,gun,kind,side,building,target);
            if(plate!=null) return PlateLine(plate,target,origin.X,origin.Y,out up);
            up=0;
            return origin.To(target);
        }

        internal static RidgeShotLine FireLine(DuelView view,Contact source,Contact target,
            in RidgeBody gun,in RidgeBody body)
        {
            Side side=target.Kind==Hull.Dock ? target.Faction??view.FactionOf(target.Seat) : default;
            return AimSurface(view.CombatRules,source.Kind,gun,target.Kind,side,target.BuildTicks!=0,body,out _);
        }

        internal static RidgeShotLine FireLine(DuelView view,Contact source,Contact target)
        {
            if(!source.WorldScale || !target.WorldScale ||
                (RidgeBody.IsPoint(source.Kind) && RidgeBody.IsPoint(target.Kind)))
                return Line(source,target);
            return FireLine(view,source,target,RidgeBody.From(source),RidgeBody.From(target));
        }

        public static (int X,int Y,int TX,int TY,bool InReach) Shot(DuelView view,Contact source,Contact target)
        {
            var p=FireLine(view,source,target);
            return (p.X,p.Y,p.TX,p.TY,p.Within(view.Layout,source.Reach));
        }

        public static bool Within(RidgeMap map,Contact source,Contact target,int reach) =>
            Line(source,target).Within(map,reach);

        public static bool Within(RidgeMap map,Contact source,int x,int y,int reach) =>
            PointLine(source,x,y).Within(map,reach);

        internal static RidgeShotLine PointLine(Contact source,int x,int y,Side? faction=null) =>
            source.WorldScale && !RidgeBody.IsPoint(source.Kind) ? RidgeBody.From(source,faction).To(RidgeBody.Point(x,y)) :
                new RidgeShotLine(source.X,source.Y,x,y);

        internal static RidgeShotLine WorksLine(RidgeMap map,RidgeBody gun,CampusReport works,int seat,Side side)
        {
            var shot=gun.To(new RidgeBody(works.Footprint(seat,side)));
            if(side==Side.FarShore || works.Independent) return shot;
            var wing=gun.To(new RidgeBody(CampusReport.Service(seat,map)));
            return wing.Closer(shot) ? wing : shot;
        }

        public static bool WithinWorks(DuelView view,Contact gun)
        {
            for(int owner=0;owner<view.SeatCount;owner++)
            {
                if(!view.Hostile(owner)) continue;
                var campus=view.WorksFor(owner);
                if(campus.Health<=0) continue;
                var side=view.FactionOf(owner);
                if(view.Layout.WorldScale)
                {
                    if(WorksLine(view.Layout,RidgeBody.From(gun),campus,owner,side)
                        .Within(view.Layout,gun.Reach)) return true;
                    continue;
                }
                var p=campus.Face(view.Layout,owner,side,gun.X,gun.Y);
                if(Within(view.Layout,gun,p.X,p.Y,gun.Reach)) return true;
            }
            return false;
        }
    }

    // Ordered geometry only. Each caller supplies its own view of the
    // target and decides clearance, visibility and destination claims.
    internal ref struct RidgeSurfaceSearch
    {
        internal const int Spokes=16;
        private readonly Span<(int X,int Y,double DX,double DY)> rays;
        private readonly RidgeBody body;
        private readonly RidgeFlightPlate? plate;
        private readonly (int X,int Y) near;
        private readonly double bearing;
        private readonly int outer,inset,pitch,extent;
        internal int Ring { get; private set; }
        internal int Slot { get; private set; }
        internal bool Projected { get; private set; }

        private static (int X,int Y) Anchor(in RidgeBody target,RidgeFlightPlate? plate,int x,int y)
        {
            if(plate==null) return target.Nearest(x,y);
            var q=RidgeTargeting.PlateLine(plate,target,x,y,out _);
            return (q.TX,q.TY);
        }

        internal RidgeSurfaceSearch(int sx,int sy,RidgeBody target,int reach,int edge,int room,int probe,
            Span<(int X,int Y,double DX,double DY)> rays,RidgeFlightPlate? plate=null)
        {
            if(rays.Length!=Spokes) throw new ArgumentException("Incomplete approach directions.",nameof(rays));
            this.rays=rays;
            body=target;
            this.plate=plate;
            near=Anchor(target,plate,sx,sy);
            bearing=Math.Atan2(sy-near.Y,sx-near.X);
            outer=reach+edge;
            inset=Math.Min(500,Math.Max(0,(outer-room)/2));
            pitch=Math.Max(2200,reach/4);
            extent=(plate==null ? probe : Math.Max(probe,plate.Radius))+outer;
            Ring=outer;
            Slot=-1;
            Projected=false;
        }

        // A point's nearest surface is its centre for every bearing.
        // Neither an aiming radius nor an extra bearing probe is needed.
        internal static RidgeSurfaceSearch Points(Hull gun,int sx,int sy,int tx,int ty,int reach,
            RidgeScaleSnapshot scale,Span<(int X,int Y,double DX,double DY)> rays)
        {
            if(!RidgeBody.IsPoint(gun)) throw new ArgumentException("Expected a point weapon.",nameof(gun));
            return new RidgeSurfaceSearch(sx,sy,RidgeBody.Point(tx,ty),reach,0,scale.Wall(gun),0,rays);
        }

        internal bool Next(out int x,out int y)
        {
            if(++Slot==Spokes)
            {
                Slot=0;
                Ring-=inset>0 && Ring==outer ? inset : pitch;
            }
            if(Ring<=0) { x=y=0; return false; }
            // A first-slot success computes only one direction. Reaching
            // an inner ring proves every outer direction was initialized.
            ref var ray=ref rays[Slot];
            if(Ring==outer)
            {
                int step=(Slot&1)==0 ? Slot/2 : -(Slot+1)/2;
                double angle=bearing+step*Math.PI/(Spokes/2);
                double dx=Math.Cos(angle),dy=Math.Sin(angle);
                var p=Slot==0 ? near : Anchor(body,plate,
                    body.X+(int)Math.Round(extent*dx),body.Y+(int)Math.Round(extent*dy));
                ray=(p.X,p.Y,dx,dy);
                Projected=true;
            }
            else Projected=false;
            x=ray.X+(int)Math.Round(Ring*ray.DX);
            y=ray.Y+(int)Math.Round(Ring*ray.DY);
            return true;
        }
    }

    public sealed partial class Duel
    {
        private RidgeBody CombatBody(Unit u) =>
            RidgeBody.From(u.Kind,u.MapX,u.MapY,u.Heading,u.FaceX,u.FaceY,sides[u.Seat],Scale);

        // The support projected for range, movement and parallel ranking must
        // also be the launch point's intended target. A construction rack is
        // the only material present before a Transit dock is commissioned.
        private RidgeShotLine AimSurface(Hull gun,in RidgeBody origin,Unit other,
            in RidgeBody target,out int up) =>
            RidgeTargeting.AimSurface(CombatRules,gun,origin,other.Kind,sides[other.Seat],
                other.BuildTicks!=0,target,out up);

        private bool InWorksRange(Unit u,int seat) =>
            Hostile(u.Seat,seat) && RidgeTargeting.WorksLine(layout,CombatBody(u),works[seat],seat,sides[seat])
                .Within(CurrentPassages,LiveReach(u));

        private bool CoversFrom(Unit u,Unit other,in RidgeBody target,int x,int y,int reach,RidgeMap known)
        {
            int dx=u.FaceX,dy=u.FaceY;
            if(RidgeStats.Marine(u.Kind) && (x!=u.MapX || y!=u.MapY))
                (dx,dy)=(x-u.MapX,y-u.MapY);
            var origin=RidgeBody.From(u.Kind,x,y,u.Heading,dx,dy,sides[u.Seat],Scale);
            return AimSurface(u.Kind,origin,other,target,out _).Within(known,reach);
        }

        partial void ProjectedSurface(Unit gun);
        partial void SampledSurface(Unit gun,int ring,int x,int y);

        // Search from the near wall itself, then sample each side. A long
        // Hall can expose a clear wall even though its pivot is behind cover.
        // Project back onto both real bodies before committing a route.
        private void ApproachSurface(Unit u,Unit target,int reach,CandidateGrid? bookings)
        {
            using var scratch=new RidgeCapacity.Scratch<uint>(bookings?.Words ?? 0);
            var rows=scratch.Items;
            var known=TravelFor(u.Seat);
            var body=CombatBody(target);
            bool ship=RidgeStats.Marine(u.Kind);
            int room=ship ? known.Marine.HullRadius : Scale.Wall(u.Kind);
            int edge=ship ? Scale.For(sides[u.Seat],u.Kind).HalfY : CombatBody(u).Radius;
            int clearance=Gap(u,target);
            Span<(int X,int Y,double DX,double DY)> rays=stackalloc (int,int,double,double)[global::Crossing.RidgeSurfaceSearch.Spokes];
            var plate=RidgeTargeting.AimPlate(CombatRules,u.Kind,target.Kind,sides[target.Seat],
                target.BuildTicks!=0,body);
            var search=new RidgeSurfaceSearch(u.MapX,u.MapY,body,reach,edge,room,
                RidgeBody.BearingProbe(target.Kind,Scale),rays,plate);
            while(search.Next(out int x,out int y))
            {
                if(search.Projected) ProjectedSurface(u);
                SampledSurface(u,search.Ring,x,y);
                if(target.Speed>0 && !ship && !RidgeStats.Marine(target.Kind) &&
                    RidgeSpan(body.X,body.Y,x,y)<=(long)clearance*clearance) continue;
                if(bookings!=null)
                {
                    bookings.Obstructions(rows,this,u,x,y,false);
                    bool taken=Assigned(u,x,y,rows:rows);
#if CROSSING_SPATIAL_SHADOW
                    if(taken!=Assigned(u,x,y))
                        throw new InvalidOperationException($"Pursuit assignment mismatch for {u.Id} at {Tick}.");
#endif
                    if(taken) continue;
                }
                if(ship ? !RidgeFleet.Navigable(known,x,y,u.Seat) : !RidgeConvoy.Fits(known,u.Kind,x,y)) continue;
                if(!CoversFrom(u,target,body,x,y,reach,known) || bookings==null && Assigned(u,x,y)) continue;
                if(RidgeRoute(u,x,y)) return;
            }
        }
    }
}
