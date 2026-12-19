#nullable enable
using System;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    // Use one swept envelope from the production bay through a field order.
    // A turn can present either end and its outer corner to a nearby wall.
    // The packed building occupies the mover's existing freight cradle.
    public static partial class RidgeConvoy
    {
        // Two millimetres allow independently rounded centres in reports.
        private const int Rounding = 2;
        private static readonly int[] radii = TurningCircles();
        private static int[] TurningCircles()
        {
            var sizes = new int[(int)RidgeDesigns.Last + 1];
            foreach (var design in RidgeDesigns.All)
            {
                if (design.Speed == 0) continue;
                long square = (long)design.Width * design.Width + (long)design.Depth * design.Depth;
                sizes[(int)design.Kind] = (int)Math.Ceiling(Math.Sqrt(square) / 2) + Rounding;
            }
            return sizes;
        }

        public static bool Large(Hull kind) => RidgeDesigns.Added(kind) && radii[(int)kind] > 0;
        public static int Radius(Hull kind) => Large(kind) ? radii[(int)kind] : Clearance;

        // Keep the usual site allowance on the worker, and test the exposed
        // corners of a large machine before a foundation or a plant can seat.
        public static bool Blocks(RidgeSite site, Hull kind, double x, double y)
        {
            if (site.WorldScale)
                return site.Blocks((int)Math.Round(x),(int)Math.Round(y),RidgeScale.Wall(kind));
            int radius = Radius(kind);
            return Math.Abs(Math.Round(x) - site.X) <= site.HalfX + radius &&
                Math.Abs(Math.Round(y) - site.Y) <= site.HalfY + radius;
        }

        // Board a stopped mobile host at its actual side. It will have
        // to wait for the guest to leave before turning across that side.
        public static (int X, int Y) Door(RidgeSite site, Hull occupant, int index)
        {
            if ((uint)index>=RidgeSite.ExitCount) throw new ArgumentOutOfRangeException(nameof(index));
            if (site.WorldScale && !Large(occupant)) return site.ExitAt(index,RidgeScale.Service(occupant));
            if (!Large(site.Kind) && !Large(occupant)) return site.Exit(index);
            bool legacyHost = !site.WorldScale && Large(site.Kind);
            int hx = legacyHost ? Radius(site.Kind) : site.LocalHalfX;
            int hy = legacyHost ? Radius(site.Kind) : site.LocalHalfY;
            int distance = site.WorldScale ? RidgeScale.Service(occupant) :
                Radius(occupant) + (RidgeSite.Access - Clearance);
            int side = index % 4, along = index < 4 ? 0 : index < 8 ? 1 : -1;
            int sign = (side & 1) == 0 ? 1 : -1;
            return side < 2
                ? site.ToWorld((site.Seat == 0 ? sign : -sign) * (hx + distance),along * hy)
                : site.ToWorld(along * hx,-sign * (hy + distance));
        }

        public static bool Fits(RidgeMap map, Hull kind, int x, int y) =>
            map.WorldScale ? map.Contains(x,y) && map.TurnClear(kind,x,y,x,y) :
            !map.Blocked(x,y) && (!Large(kind) || Battlefield.Clear(map.ConvoyWalls(kind),x,y,x,y));

        // The two feeder roads are straight but too narrow to turn a long
        // chassis around. Enter and leave in line. An interrupted trip can
        // continue or back out, never turn broadside against a hillside.
        private const int Corner = 8;
        internal static int Half(int size) => (size+1)/2 + Rounding;
        private static bool InGate(RidgeMap map,Hull kind,double x,double y,double ty)
        {
            if (!map.Extended || !RidgeDesigns.Landmark(kind)) return false;
            int pad = Radius(kind)+Corner;
            if (Math.Min(y,ty)<SouthY-RidgeMap.ShelfEntry-pad || Math.Max(y,ty)>MinY+pad) return false;
            int room = RidgeMap.GateHalf-Half(RidgeDesigns.Get(kind).Width);
            double r = Math.Abs(x-OriginX);
            return Math.Abs(r-map.GateRadius(0))<=room || Math.Abs(r-map.GateRadius(1))<=room;
        }

        internal static bool Clear(RidgeMap map,Hull kind,double x,double y,double tx,double ty,int heading=-1) =>
            map.WorldScale ? map.TurnClear(kind,x,y,tx,ty) || Large(kind) && Aligned(map,kind,x,y,tx,ty,heading) :
            !Large(kind) ? map.Clear(x,y,tx,ty) :
            Battlefield.Clear(map.ConvoyWalls(kind),x,y,tx,ty) ||
            x==tx && InGate(map,kind,x,y,ty) && Battlefield.Clear(map.ConvoyWalls(kind,true),x,y,tx,ty);

        // The caller supplies the same map it uses for ordinary orders.
        // Optional known traffic boxes already include both vehicles' radii.
        public static Stack<(int X,int Y)>? Plan(RidgeMap map, Hull kind, double x, double y, int tx, int ty,
            List<(int L,int T,int R,int B)>? traffic=null, int heading=-1)
        {
            if (map.WorldScale)
            {
                if (!map.Contains(tx,ty)) return null;
                if (!Large(kind)) return map.TurnRoute(kind,x,y,tx,ty,traffic);
                if (Aligned(map,kind,x,y,tx,ty,heading) &&
                    (traffic==null || Battlefield.Clear(traffic.ToArray(),x,y,tx,ty)))
                {
                    var straight = new Stack<(int,int)>();
                    straight.Push((tx,ty));
                    return straight;
                }
                // The ordinary corner graph has no nodes on a deck
                // narrower than the turning disc. Align on dry ground.
                if (map.FreeSpans && AcrossDeck(map,kind,x,y,tx,ty,heading,traffic) is { } deck) return deck;
            }
            if (!Large(kind)) return map.Route(x,y,tx,ty,traffic);
            if (!Fits(map,kind,tx,ty)) return null;
            var walls = map.ConvoyWalls(kind);
            bool turning = map.WorldScale ? map.TurnClear(kind,x,y,x,y) : Battlefield.Clear(walls,x,y,x,y);
            if (turning)
            {
                var route = map.WorldScale ? map.TurnRoute(kind,x,y,tx,ty,traffic) :
                    Battlefield.Route(Arena.Ridge,x,y,tx,ty,traffic,map,walls);
                if (route != null) return route;
            }
            if (!map.Extended || !RidgeDesigns.Landmark(kind) || Math.Sign(x-OriginX)!=Math.Sign(tx-OriginX))
                return null;
            int radius = Radius(kind), north = SouthY-RidgeMap.ShelfEntry-radius-Corner, south = MinY+radius+Corner;
            if (ty>north && ty<south || turning && (ty<=north)==(y<=(north+south)/2)) return null;
            int enter = ty<=north ? south : north, leave = ty<=north ? north : south;
            var parked = traffic?.ToArray();
            Stack<(int X,int Y)>? best = null;
            double distance = double.PositiveInfinity;
            void Lane(int at)
            {
                double from = turning ? enter : y;
                if (!InGate(map,kind,at,from,leave) || !Fits(map,kind,at,leave) ||
                    !(map.WorldScale ? Aligned(map,kind,at,from,at,leave,turning ? -1 : heading) :
                        Battlefield.Clear(map.ConvoyWalls(kind,true),at,from,at,leave)) ||
                    parked != null && !Battlefield.Clear(parked,at,from,at,leave)) return;
                var approach = !turning ? null : map.WorldScale ? map.TurnRoute(kind,x,y,at,enter,traffic) :
                    Battlefield.Route(Arena.Ridge,x,y,at,enter,traffic,map,walls);
                if (turning && approach == null) return;
                var route = map.WorldScale ? map.TurnRoute(kind,at,leave,tx,ty,traffic) :
                    Battlefield.Route(Arena.Ridge,at,leave,tx,ty,traffic,map,walls);
                if (route == null) return;
                if (at!=tx || leave!=ty) route.Push((at,leave));
                if (approach != null)
                {
                    var points = approach.ToArray();
                    for (int i=points.Length-1; i>=0; --i)
                        if (i>0 || points[i].X!=x || points[i].Y!=y) route.Push(points[i]);
                }
                double length = RidgeStanding.RouteLength(x,y,route);
                if (length < distance) { distance=length; best=route; }
            }
            if (!turning)
            {
                if (x==Math.Round(x)) Lane((int)x);
                return best;
            }
            int room = RidgeMap.GateHalf-Half(RidgeDesigns.Get(kind).Width);
            for (int gate=0; gate<2; ++gate)
            {
                int centre = OriginX+Math.Sign(tx-OriginX)*map.GateRadius(gate);
                Lane(centre);
                Lane(centre-room);
                Lane(centre+room);
            }
            return best;
        }
    }

    public sealed partial class RidgeMap
    {
        // The map snapshot is immutable. Never share the geometry cache
        // across a clearance change, sight change or new bridge alignment.
        private (int L,int T,int R,int B)[][]? convoyWalls;
        internal (int L,int T,int R,int B)[] ConvoyWalls(Hull kind,bool aligned=false)
        {
            int index = (int)kind*2 + (aligned ? 1 : 0);
            var cache = convoyWalls ??= new (int,int,int,int)[((int)RidgeDesigns.Last + 1)*2][];
            if (cache[index] is { } prior) return prior;
            int hx = WorldScale ? RidgeScale.Wall(kind) : RidgeConvoy.Radius(kind), hy = hx;
            if (aligned)
            {
                var design=RidgeDesigns.Get(kind);
                hx=RidgeConvoy.Half(design.Width);
                hy=RidgeConvoy.Half(design.Depth);
            }
            var result = new (int,int,int,int)[walls.Length + 4];
            // MovementWalls places already inflated foundations, deposits
            // and supports between bare terrain and water/deck closures.
            int lotsEnd = terrain.Length + footprints.Length +
                (FreePlacement ? Supports.Length : Extended ? Players : 0);
            int bufferedEnd = lotsEnd + (WorldScale && Wilds && Coast!=null ? Coast.WaterBoxes.Length : 0);
            int i = 0;
            foreach (var w in walls)
            {
                int buffer = i >= terrain.Length && i < bufferedEnd ? Clearance : 0;
                result[i++] = (w.L-hx+buffer,w.T-hy+buffer,w.R+hx-buffer,w.B+hy-buffer);
            }
            int left = OriginX - Margin, right = OriginX + Margin;
            result[i++] = (left,Top,left + hx - 1,Bottom);
            result[i++] = (right - hx + 1,Top,right,Bottom);
            result[i++] = (left,Top,right,Top + hy - 1);
            result[i] = (left,Bottom - hy + 1,right,Bottom);
            cache[index] = result;
            return result;
        }
    }

    public sealed partial class Duel
    {
        // A paid child may have no Unit yet. Its host and any donor have
        // different bodies. Only the child determines the required space.
        private bool GroundDoorOpen(Unit host,Unit occupant,Hull kind,(int X,int Y) door,bool protect)
        {
            if (!RidgeConvoy.Fits(CurrentPassages,kind,door.X,door.Y) || RampOccupied(kind,door.X,door.Y) ||
                protect && Threat(host.Seat,door.X,door.Y)) return false;
            foreach (var other in units)
            {
                if (other==occupant || other.Health<=0 || other.Speed<=0 || RidgeStats.Marine(other.Kind)) continue;
                int gap = layout.WorldScale ? RidgeScale.Gap(kind,other.Kind) : Gap(kind,other.Kind);
                if (!layout.WorldScale && other.Seat==host.Seat &&
                    TargetOverlap(kind,door.X,door.Y,other.Kind,other.TargetX,other.TargetY)) return false;
                if (Distance2(other,door.X,door.Y)>=(long)gap*gap &&
                    (!layout.WorldScale || RidgeSpan(door.X,door.Y,Round(other.X),Round(other.Y))>=(long)gap*gap))
                    continue;
                if (!layout.WorldScale || !RidgeConvoy.Large(other.Kind)) return false;
                var body=new RidgeSite(true,other.Id,other.Seat,other.Kind,Round(other.X),Round(other.Y),TravelHeading(other));
                if (body.Blocks(door.X,door.Y,RidgeScale.Wall(kind))) return false;
            }
            return true;
        }

        // A new order still belongs to the producer until release. Use the
        // child's envelope even when the waiting ticket has no donor actor.
        private bool ConvoyDoor(Unit host, Unit occupant, Hull kind, bool protect, out (int X,int Y) exit,byte bay=0)
        {
            exit = default;
            var site = SiteOf(host);
            bool free = false;
            double best = double.PositiveInfinity;
            for (int i=0; i<RidgeSite.ExitCount; ++i)
            {
                if (bay!=0 && i!=bay-1) continue;
                var door = RidgeConvoy.Door(site,kind,i);
                if (!GroundDoorOpen(host,occupant,kind,door,protect)) continue;
                if (!free) { exit = door; free = true; }
                if (bay!=0 || !host.HasRally || RidgeConvoy.Large(host.Kind)) return true;
                double dx = host.RallyX - door.X, dy = host.RallyY - door.Y;
                if (dx * dx + dy * dy >= best * best) continue;
                var map = PassagePlan(host.Seat,door.X,door.Y);
                var route = RidgeConvoy.Plan(map,kind,door.X,door.Y,host.RallyX,host.RallyY);
                if (route == null) continue;
                double length = RidgeStanding.RouteLength(door.X,door.Y,route);
                if (length < best) { best = length; exit = door; }
            }
            return free;
        }
    }
}
