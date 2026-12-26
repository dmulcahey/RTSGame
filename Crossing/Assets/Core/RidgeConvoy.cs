#nullable enable
using System;
using System.Threading;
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
        internal static int TurningRadius(int width,int depth) =>
            (int)Math.Ceiling(Math.Sqrt((long)width * width + (long)depth * depth) / 2) + Rounding;

        public static bool Large(Hull kind) => RidgeDesigns.Added(kind) && RidgeStats.Mobile(kind);
        public static int Radius(Hull kind) => RidgeScale.Default.Radius(kind);

        // Keep the usual site allowance on the worker, and test the exposed
        // corners of a large machine before a foundation or a plant can seat.
        public static bool Blocks(RidgeSite site, Hull kind, double x, double y)
        {
            if (site.WorldScale)
                return site.Blocks((int)Math.Round(x),(int)Math.Round(y),site.Scale.Wall(kind));
            int radius = site.Scale.Radius(kind);
            return Math.Abs(Math.Round(x) - site.X) <= site.HalfX + radius &&
                Math.Abs(Math.Round(y) - site.Y) <= site.HalfY + radius;
        }

        // Board a stopped mobile host at its actual side. It will have
        // to wait for the guest to leave before turning across that side.
        public static (int X, int Y) Door(RidgeSite site, Hull occupant, int index)
        {
            if ((uint)index>=RidgeSite.ExitCount) throw new ArgumentOutOfRangeException(nameof(index));
            if (site.WorldScale && !Large(occupant)) return site.ExitAt(index,site.Scale.Service(occupant));
            if (!Large(site.Kind) && !Large(occupant)) return site.Exit(index);
            bool legacyHost = !site.WorldScale && Large(site.Kind);
            int hx = legacyHost ? site.Scale.Radius(site.Kind) : site.LocalHalfX;
            int hy = legacyHost ? site.Scale.Radius(site.Kind) : site.LocalHalfY;
            int distance = site.WorldScale ? site.Scale.Service(occupant) :
                site.Scale.Radius(occupant) + (RidgeSite.Access - Clearance);
            int side = index % 4, along = index < 4 ? 0 : index < 8 ? 1 : -1;
            int sign = (side & 1) == 0 ? 1 : -1;
            return side < 2
                ? site.ToWorld((site.Bank == 0 ? sign : -sign) * (hx + distance),along * hy)
                : site.ToWorld(along * hx,-sign * (hy + distance));
        }

        // Single-writer cache for adjacent land orders. The immutable
        // clearance layer belongs to one authorized survey and resolved
        // hull extent. Never infer reachability or occupancy from a fit.
        internal struct Endpoint
        {
            private RidgeMap.ClearanceLayer? layer;
            private int x,y;
            private bool clear;

            internal bool Fits(RidgeMap map,Hull kind,int tx,int ty,out bool reused)
            {
                var current=map.ConvoyWalls(kind);
                reused=current==layer && tx==x && ty==y;
                if(!reused)
                {
                    bool result=RidgeConvoy.Fits(map,kind,tx,ty);
                    layer=current; x=tx; y=ty; clear=result;
                }
                return clear;
            }
        }

        public static bool Fits(RidgeMap map, Hull kind, int x, int y) =>
            map.WorldScale ? map.Contains(x,y) && map.TurnClear(kind,x,y,x,y) :
            !map.Blocked(x,y) && (!Large(kind) || map.ConvoyWalls(kind).Clear(x,y,x,y));

        // The two feeder roads are straight but too narrow to turn a long
        // chassis around. Enter and leave in line. An interrupted trip can
        // continue or back out, never turn broadside against a hillside.
        internal static int Half(int size) => (size+1)/2 + Rounding;
        private static bool InGate(RidgeMap map,Hull kind,double x,double y,double ty)
        {
            if (!map.Extended || !RidgeDesigns.Landmark(kind)) return false;
            int pad = map.Scale.Radius(kind)+Battlefield.CornerPad;
            if (Math.Min(y,ty)<SouthY-RidgeMap.ShelfEntry-pad || Math.Max(y,ty)>MinY+pad) return false;
            int room = RidgeMap.GateHalf-Half(map.Scale.Site(kind).Width);
            double r = Math.Abs(x-OriginX);
            return Math.Abs(r-map.GateRadius(0))<=room || Math.Abs(r-map.GateRadius(1))<=room;
        }

        internal static bool Clear(RidgeMap map,Hull kind,double x,double y,double tx,double ty,int heading=-1) =>
            map.WorldScale ? map.TurnClear(kind,x,y,tx,ty) || Large(kind) && Aligned(map,kind,x,y,tx,ty,heading) :
            !Large(kind) ? map.Clear(x,y,tx,ty) :
            map.ConvoyWalls(kind).Clear(x,y,tx,ty) ||
            x==tx && InGate(map,kind,x,y,ty) && map.ConvoyWalls(kind,true).Clear(x,y,tx,ty);

        // The caller supplies the same map it uses for ordinary orders.
        // Optional known traffic boxes already include both vehicles' radii.
        public static Stack<(int X,int Y)>? Plan(RidgeMap map, Hull kind, double x, double y, int tx, int ty,
            List<(int L,int T,int R,int B)>? traffic=null, int heading=-1) =>
            Plan(null,map,kind,x,y,tx,ty,traffic,heading);

        internal static Stack<(int X,int Y)>? Plan(Duel? game,RidgeMap map,Hull kind,double x,double y,int tx,int ty,
            List<(int L,int T,int R,int B)>? traffic=null,int heading=-1)
        {
            if (map.WorldScale)
            {
                if (!map.Contains(tx,ty)) return null;
                if (!Large(kind)) return map.TurnRoute(kind,x,y,tx,ty,traffic,game);
                if (Aligned(map,kind,x,y,tx,ty,heading) &&
                    (traffic==null || Battlefield.Clear(traffic.ToArray(),x,y,tx,ty)))
                {
                    var straight = new Stack<(int,int)>();
                    straight.Push((tx,ty));
                    return straight;
                }
                // The ordinary corner graph has no nodes on a deck
                // narrower than the turning disc. Align on dry ground.
                if (map.FreeSpans && AcrossDeck(game,map,kind,x,y,tx,ty,heading,traffic) is { } deck) return deck;
            }
            if (!Large(kind)) return map.Route(x,y,tx,ty,traffic,game);
            if (!Fits(map,kind,tx,ty)) return null;
            var walls = map.ConvoyWalls(kind);
            bool turning = map.WorldScale ? map.TurnClear(kind,x,y,x,y) : walls.Clear(x,y,x,y);
            if (turning)
            {
                var route = map.WorldScale ? map.TurnRoute(kind,x,y,tx,ty,traffic,game) :
                    Battlefield.Route(x,y,tx,ty,traffic,map,walls.Boxes,index:walls.Index,game:game,land:walls);
                if (route != null) return route;
            }
            if (!map.Extended || !RidgeDesigns.Landmark(kind) || Math.Sign(x-OriginX)!=Math.Sign(tx-OriginX))
                return null;
            int pad=map.Scale.Radius(kind)+Battlefield.CornerPad;
            int north=SouthY-RidgeMap.ShelfEntry-pad,south=MinY+pad;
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
                        map.ConvoyWalls(kind,true).Clear(at,from,at,leave)) ||
                    parked != null && !Battlefield.Clear(parked,at,from,at,leave)) return;
                var approach = !turning ? null : map.WorldScale ? map.TurnRoute(kind,x,y,at,enter,traffic,game) :
                    Battlefield.Route(x,y,at,enter,traffic,map,walls.Boxes,index:walls.Index,game:game,land:walls);
                if (turning && approach == null) return;
                var route = map.WorldScale ? map.TurnRoute(kind,at,leave,tx,ty,traffic,game) :
                    Battlefield.Route(at,leave,tx,ty,traffic,map,walls.Boxes,index:walls.Index,game:game,land:walls);
                if (route == null) return;
                if (at!=tx || leave!=ty) route.Push((at,leave));
                if(approach!=null) Battlefield.Prepend(game,route,approach,x,y);
                double length = RidgeStanding.RouteLength(x,y,route);
                if (length < distance) { distance=length; best=route; }
            }
            if (!turning)
            {
                if (x==Math.Round(x)) Lane((int)x);
                return best;
            }
            int room = RidgeMap.GateHalf-Half(map.Scale.Site(kind).Width);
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

    public sealed partial class RidgeCoast
    {
        // The shoreline is a directed polygon, dry on its positive-cross
        // side. Rectangles and triangle bounds are collision partitions.
        // Their internal seams are not turns in a visibility graph.
        private (int X,int Y,int SX,int SY,int Side)[]? routeTurns;

        internal ReadOnlySpan<(int X,int Y,int SX,int SY,int Side)> RouteTurns
        {
            get
            {
                var saved=Volatile.Read(ref routeTurns);
                if(saved!=null) return saved;
                var rows=BuildTurns();
                return Interlocked.CompareExchange(ref routeTurns,rows,null) ?? rows;
            }
        }

        private (int,int,int,int,int)[] BuildTurns()
        {
            var order=new List<(int X,int Y)>();
            var joins=new Dictionary<(int,int),(int AX,int AY,int BX,int BY,bool Split)>();
            void End(int x,int y,int dx,int dy,bool incoming)
            {
                if(!joins.TryGetValue((x,y),out var j)) order.Add((x,y));
                if(incoming)
                {
                    j.Split|=j.AX!=0 || j.AY!=0;
                    j.AX=dx; j.AY=dy;
                }
                else
                {
                    j.Split|=j.BX!=0 || j.BY!=0;
                    j.BX=dx; j.BY=dy;
                }
                joins[(x,y)]=j;
            }
            void Segment(int x,int y,int dx,int dy)
            {
                End(x,y,dx,dy,false);
                End(x+dx,y+dy,dx,dy,true);
            }
            foreach(var p in Cuts) Segment(p.X,p.Y,p.EndX-p.X,p.EndY-p.Y);
            foreach(var p in Shores) Segment(p.X,p.Y,-p.DY*p.Length,p.DX*p.Length);

            // Expanding the obstacle by the turning rectangle adds the
            // rectangle corner supported by each outward normal. A quadrant
            // contributes exactly when a positive combination of the two
            // normals lies inside it. This retains both sides of sharp tips.
            static bool Supports(long x,long y,long u,long v)
            {
                if(x<=0 && u<=0 || y<=0 && v<=0) return false;
                if(x>0 && y>0 || u>0 && v>0) return true;
                return x>0 ? x*v>u*y : u*y>x*v;
            }
            var turns=new List<(int,int,int,int,int)>();
            foreach(var p in order)
            {
                var j=joins[p];
                // Keep all four candidates at a clipped boundary or a
                // junction. The real sweep decides which are reachable.
                bool open=j.Split || j.AX==0 && j.AY==0 || j.BX==0 && j.BY==0;
                int side=open ? 0 : Math.Sign((long)j.AX*j.BY-(long)j.AY*j.BX);
                if(!open && side==0) continue;
                for(int sx=-1;sx<=1;sx+=2)
                for(int sy=-1;sy<=1;sy+=2)
                    if(open || Supports(side*j.AY*sx,-side*j.AX*sy,side*j.BY*sx,-side*j.BX*sy))
                        turns.Add((p.X,p.Y,sx,sy,side));
            }
            return turns.ToArray();
        }

        // Partial obstacle lists are legal. Only replace an actual chart
        // row, never a structure, synthetic wall, pier or parked vehicle.
        internal bool ChartRow(int i,(int L,int T,int R,int B) wall,int hx,int hy,bool sailing)
        {
            var rows=sailing ? Land : WaterBoxes;
            if((uint)i>=(uint)rows.Length) return false;
            var p=rows[i];
            return wall==(p.L-hx,p.T-hy,p.R+hx,p.B+hy);
        }
    }

    public sealed partial class RidgeMap
    {
        // The map snapshot is immutable. Never share the geometry cache
        // across a clearance change, sight change or new bridge alignment.
        internal sealed class ClearanceLayer
        {
            internal readonly int HalfX,HalfY,Slot;
            internal readonly int WaterHalfX,WaterHalfY;
            private readonly RidgeCoast? cuts;
            internal readonly (int L,int T,int R,int B)[] Boxes;
            internal readonly Battlefield.WallIndex? Index;
            internal readonly BridgePortals? Portals;
            internal ClearanceLayer(RidgeMap map,int slot,int hx,int hy,(int,int,int,int)[] boxes)
            {
                Slot=slot; HalfX=hx; HalfY=hy;
                cuts=map.TravelCuts;
                // Legacy unscaled convoys retain the pedestrian allowance
                // already baked into the rectangular water walls below.
                int pad=map.ReplaceWaterAllowance ? 0 : Clearance;
                WaterHalfX=hx+pad; WaterHalfY=hy+pad;
                if(hx==hy) Portals=map.CompilePortals(hx);
                Boxes=boxes;
                Index=Battlefield.WallIndex.Build(boxes);
            }

            // Unscaled travel. World-scale sweeps need TurnClear's survey
            // and oriented site tests. Battlefield retains fractional fallback.
            internal bool Clear(double x,double y,double tx,double ty) =>
                (cuts==null || cuts.CutsClear(x,y,tx,ty,WaterHalfX,WaterHalfY)) &&
                Battlefield.Clear(Boxes,x,y,tx,ty,index:Index);
        }

        private const int ClearanceSlots=RidgeConfig.RoleCount*2;
        private ClearanceLayer?[]? convoyWalls;
        // A subset of walls (for example a shop approach) does not prove
        // land connectivity. Certify the exact published surface, including
        // its water walls, not just a matching clearance or bridge report.
        internal BridgePortals? LandPortals((int,int,int,int)[] geometry,int hx,int hy,ClearanceLayer? layer)
        {
            if(lanes==null || hx!=hy) return null;
            if(layer==null) return geometry==walls && hx==Clearance ? CompilePortals(hx) : null;
            var installed=Volatile.Read(ref convoyWalls);
            return layer.Boxes==geometry && layer.Portals is { } p && p.Matches(this,hx,hy) &&
                installed!=null && (uint)layer.Slot<(uint)installed.Length &&
                Volatile.Read(ref installed[layer.Slot])==layer ? p : null;
        }

        private bool ReplaceWaterAllowance=>WorldScale && Wilds;
        internal int WaterWallStart=>terrain.Length+footprints.Length+
            (FreePlacement ? Supports.Length : Extended ? Banks : 0);

        internal ClearanceLayer ConvoyWalls(Hull kind,bool aligned=false)
        {
            int index = (int)kind*2 + (aligned ? 1 : 0);
            var cache = Volatile.Read(ref convoyWalls) ??
                PublishGeometry(ref convoyWalls,new ClearanceLayer?[ClearanceSlots]);
            if (Volatile.Read(ref cache[index]) is { } prior) return prior;
            int hx = WorldScale ? Scale.Wall(kind) : Scale.Radius(kind), hy = hx;
            if (aligned)
            {
                var design=Scale.Site(kind);
                hx=RidgeConvoy.Half(design.Width);
                hy=RidgeConvoy.Half(design.Depth);
            }
            // Hulls with the same resolved clearance share an immutable
            // layer of this map. A new survey, site or deck gets a new cache.
            for(int slot=0;slot<cache.Length;slot++)
                if(Volatile.Read(ref cache[slot]) is { } layer && layer.HalfX==hx && layer.HalfY==hy)
                    return PublishGeometry(ref cache[index],layer);
            var result = new (int,int,int,int)[walls.Length + 4];
            // MovementWalls places already inflated foundations, deposits
            // and supports between bare terrain and water/deck closures.
            int bufferedEnd = WaterWallStart + (ReplaceWaterAllowance && Coast!=null ? Coast.WaterBoxes.Length : 0);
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
            return PublishGeometry(ref cache[index],new ClearanceLayer(this,index,hx,hy,result));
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
            // Historical boards also check remote target reservations, so
            // keep the ordered scan there. A scaled exit checks bodies only.
            var grid=PositionCandidates();
            Span<uint> rows=stackalloc uint[grid?.Words??0];
            grid?.Targets(rows,door.X,door.Y,FaceRadius(kind,grid));
            var scan=new CandidateRows(rows,units.Count);
            for(int i=scan.Next();i>=0;i=scan.Next())
            {
                EconomicBody(true);
                var other=units[i];
                if (other==occupant || other.Health<=0 || other.Speed<=0 || RidgeStats.Marine(other.Kind)) continue;
                int gap = layout.WorldScale ? Scale.Gap(kind,other.Kind) : Gap(kind,other.Kind,Scale);
                if (!layout.WorldScale && other.Seat==host.Seat &&
                    TargetOverlap(kind,door.X,door.Y,other.Kind,other.TargetX,other.TargetY,Scale)) return false;
                if (Distance2(other,door.X,door.Y)>=(long)gap*gap &&
                    (!layout.WorldScale || RidgeSpan(door.X,door.Y,other.MapX,other.MapY)>=(long)gap*gap))
                    continue;
                if (!layout.WorldScale || !RidgeConvoy.Large(other.Kind)) return false;
                var body=new RidgeSite(true,other.Id,other.Seat,other.Kind,other.MapX,other.MapY,TravelHeading(other),Scale);
                if (body.Blocks(door.X,door.Y,Scale.Wall(kind))) return false;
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
                var route = RidgeConvoy.Plan(this,map,kind,door.X,door.Y,host.RallyX,host.RallyY);
                if (route == null) continue;
                double length = RidgeStanding.RouteLength(door.X,door.Y,route);
                if (length < best) { best = length; exit = door; }
            }
            return free;
        }
    }
}
