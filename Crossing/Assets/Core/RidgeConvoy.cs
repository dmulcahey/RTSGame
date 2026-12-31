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
        internal static bool LandMobile(Hull kind) =>
            kind<=RidgeDesigns.Last && RidgeStats.Mobile(kind) && !RidgeStats.Marine(kind);
        public static int Radius(Hull kind) => RidgeScale.Default.Radius(kind);

        // Keep the usual site allowance on the worker, and test the exposed
        // corners of a large machine before a foundation or a plant can seat.
        public static bool Blocks(RidgeSite site, Hull kind, double x, double y) =>
            site.Blocks((int)Math.Round(x),(int)Math.Round(y),site.Scale.Wall(kind));

        // Board a stopped mobile host at its actual side. It will have
        // to wait for the guest to leave before turning across that side.
        public static (int X, int Y) Door(RidgeSite site, Hull occupant, int index)
        {
            if ((uint)index>=RidgeSite.ExitCount) throw new ArgumentOutOfRangeException(nameof(index));
            int distance = site.Scale.Service(occupant);
            if (!Large(occupant)) return site.ExitAt(index,distance);
            int hx = site.LocalHalfX, hy = site.LocalHalfY;
            int side = index % 4, along = index < 4 ? 0 : index < 8 ? 1 : -1;
            int sign = (side & 1) == 0 ? 1 : -1;
            return side < 2
                ? site.ToWorld(sign * (hx + distance),along * hy)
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
            map.Contains(x,y) && map.TurnClear(kind,x,y,x,y);

        internal static int Half(int size) => (size+1)/2 + Rounding;
        internal static bool Clear(RidgeMap map,Hull kind,double x,double y,double tx,double ty,int heading=-1) =>
            map.TurnClear(kind,x,y,tx,ty) || Large(kind) && Aligned(map,kind,x,y,tx,ty,heading);

        // The caller supplies the same map it uses for ordinary orders.
        // Optional known traffic boxes already include both vehicles' radii.
        public static Stack<(int X,int Y)>? Plan(RidgeMap map, Hull kind, double x, double y, int tx, int ty,
            List<(int L,int T,int R,int B)>? traffic=null, int heading=-1) =>
            Plan(null,map,kind,x,y,tx,ty,traffic,heading);

        internal static Stack<(int X,int Y)>? Plan(Duel? game,RidgeMap map,Hull kind,double x,double y,int tx,int ty,
            List<(int L,int T,int R,int B)>? traffic=null,int heading=-1) =>
            PlanLeg(game,map,kind,x,y,tx,ty,traffic,heading).AsStack();

        internal static Battlefield.Leg PlanLeg(Duel? game,RidgeMap map,Hull kind,double x,double y,int tx,int ty,
            List<(int L,int T,int R,int B)>? traffic=null,int heading=-1)
        {
            if (!map.Contains(tx,ty)) return default;
            if (!Large(kind)) return map.TurnLeg(kind,x,y,tx,ty,traffic,game);
            if (Aligned(map,kind,x,y,tx,ty,heading) &&
                (traffic==null || Battlefield.Clear(traffic.ToArray(),x,y,tx,ty)))
                return new Battlefield.Leg(tx,ty);

            // The ordinary corner graph has no nodes on a deck
            // narrower than the turning disc. Align on dry ground.
            var deck=map.ConvoyWalls(kind).Portals!=null
                ? AcrossDeck(game,map,kind,x,y,tx,ty,heading,traffic) : default;
            if(deck.Resolution==Battlefield.RouteResolution.Found) return deck;
            if(!Fits(map,kind,tx,ty) || !map.TurnClear(kind,x,y,x,y)) return deck;
            var road=map.TurnLeg(kind,x,y,tx,ty,traffic,game);
            return road.Resolution==Battlefield.RouteResolution.Unreachable ? deck : road;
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
        internal enum LandPassage : byte { Invalid, StartBlocked, ExitBlocked, Obstructed, Clear }

        // A directed, straight transit with room to turn at both ends. Use
        // the calling seat's current geometry (or the host's physical layer)
        // and this survey's scale. No future infrastructure or traffic is
        // inferred. A site, cut, passage or scale replacement needs a new
        // query. Held readers retain the old immutable map and its walls.
        internal LandPassage CheckLandPassage(Hull kind,int x,int y,int tx,int ty)
        {
            if(!RidgeConvoy.LandMobile(kind) || !Contains(x,y) || !Contains(tx,ty) || x==tx && y==ty)
                return LandPassage.Invalid;
            if(!RidgeConvoy.Fits(this,kind,x,y)) return LandPassage.StartBlocked;
            if(!RidgeConvoy.Fits(this,kind,tx,ty)) return LandPassage.ExitBlocked;
            return RidgeConvoy.Clear(this,kind,x,y,tx,ty,RidgeConvoy.Bearing(tx-x,ty-y)) ?
                LandPassage.Clear : LandPassage.Obstructed;
        }

        // The map snapshot is immutable. Never share the geometry cache
        // across a clearance change, sight change or new bridge alignment.
        internal sealed class ClearanceLayer
        {
            internal readonly int HalfX,HalfY,Slot,Grade;
            internal readonly (int L,int T,int R,int B)[] Boxes;
            internal readonly Battlefield.WallIndex? Index;
            internal readonly BridgePortals? Portals;
            private Battlefield.ForwardCorners? forward;
            internal Battlefield.ForwardCorners? Forward=>Volatile.Read(ref forward);
            internal void PublishForward(ReadOnlySpan<Battlefield.Turn> turns,double extent,int terrain,int water,int coast) =>
                PublishGeometry(ref forward,new Battlefield.ForwardCorners(turns,extent,terrain,water,coast));
            internal ClearanceLayer(RidgeMap map,int slot,int hx,int hy,(int,int,int,int)[] boxes)
            {
                Slot=slot; HalfX=hx; HalfY=hy;
                if(hx==hy) Portals=map.CompilePortals(hx);
                Boxes=boxes;
                Grade=map.TurnGrade((Hull)slot);
                Index=Battlefield.WallIndex.Build(boxes,Grade);
            }
        }

        private const int ClearanceSlots=RidgeConfig.RoleCount;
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

        // Footprints(Clearance) appends the observed supports only.
        // A bare survey has no structures or occupied campus supports.
        internal int WaterWallStart=>terrain.Length+footprints.Length+Supports.Length;
        private int TidalWallStart=>WaterWallStart+Coast.WaterBoxes.Length;
        private int WaterWallEnd=>TidalWallStart+TidalWalls.Length;

        internal ClearanceLayer ConvoyWalls(Hull kind)
        {
            int index = (int)kind;
            var cache = Volatile.Read(ref convoyWalls) ??
                PublishGeometry(ref convoyWalls,new ClearanceLayer?[ClearanceSlots]);
            if (Volatile.Read(ref cache[index]) is { } prior) return prior;
            int hx = Scale.Wall(kind), hy = hx,grade=TurnGrade(kind);
            // Hulls with the same resolved clearance share an immutable
            // layer of this map. A new survey, site or deck gets a new cache.
            for(int slot=0;slot<cache.Length;slot++)
                if(Volatile.Read(ref cache[slot]) is { } layer && layer.HalfX==hx && layer.HalfY==hy && layer.Grade==grade)
                    return PublishGeometry(ref cache[index],layer);
            var result = new (int,int,int,int)[walls.Length + 4];
            // MovementWalls places already inflated foundations, deposits
            // and supports between bare terrain and water/deck closures.
            int bufferedEnd = WaterWallEnd;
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
        private bool GroundDoorOpen(Unit host,Unit occupant,Hull kind,(int X,int Y) door,bool protect,
            RidgeMap? placement=null)
        {
            if (!RidgeConvoy.Fits(placement??CurrentPassages,kind,door.X,door.Y) || RampOccupied(kind,door.X,door.Y) ||
                protect && Threat(host.Seat,door.X,door.Y)) return false;
            // Check present bodies only. A future target is not occupied.
            var grid=PositionCandidates();
            using var queryStorage=new RidgeCapacity.Scratch<uint>(grid?.Words ?? 0);
            Span<uint> rows=queryStorage.Items;
            grid?.Targets(rows,door.X,door.Y,FaceRadius(kind,grid));
            var scan=new CandidateRows(rows,units.Count);
            for(int i=scan.Next();i>=0;i=scan.Next())
            {
                EconomicBody(true);
                var other=units[i];
                if (other==occupant || other.Health<=0 || other.Speed<=0 || RidgeStats.Marine(other.Kind)) continue;
                int gap = Scale.Gap(kind,other.Kind);
                if (Distance2(other,door.X,door.Y)>=(long)gap*gap &&
                    RidgeSpan(door.X,door.Y,other.MapX,other.MapY)>=(long)gap*gap)
                    continue;
                if (!RidgeConvoy.Large(other.Kind)) return false;
                var body=new RidgeSite(other.Id,other.Seat,other.Kind,other.MapX,other.MapY,TravelHeading(other),Scale);
                if (body.Blocks(door.X,door.Y,Scale.Wall(kind))) return false;
            }
            return true;
        }

        // A new order still belongs to the producer until release. Use the
        // child's envelope even when the waiting ticket has no donor actor.
        private bool ConvoyDoor(Unit host, Unit occupant, Hull kind, bool protect, out (int X,int Y) exit)
        {
            exit = default;
            var site = SiteOf(host);
            bool free = false;
            double best = double.PositiveInfinity;
            for (int i=0; i<RidgeSite.ExitCount; ++i)
            {
                var door = RidgeConvoy.Door(site,kind,i);
                if (!GroundDoorOpen(host,occupant,kind,door,protect)) continue;
                if (!free) { exit = door; free = true; }
                if (!host.HasRally || RidgeConvoy.Large(host.Kind)) return true;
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
