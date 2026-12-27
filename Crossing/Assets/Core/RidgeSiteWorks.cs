#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        private sealed class ShopTrip
        {
            internal readonly int StartX,StartY;
            internal double X,Y;
            internal readonly Stack<(int X,int Y)> Turns;
            internal ShopTrip(int x,int y,Stack<(int X,int Y)> turns)
            {
                StartX=x;StartY=y;X=x;Y=y;Turns=turns;
            }
        }
        private readonly ShopTrip?[] shopTrips;

        partial void EconomicBody(bool door);

        // The grid supplies rounded centres only. A rotated mobile box or
        // marine capsule fits inside the largest installed sweep, plus the
        // same two millimetres of rounding as RidgeBody.Bound. Keep dock
        // anchors on the full scan because their dry and wet centres differ.
        private CandidateRows SiteBodies(RidgeSite site,CandidateGrid? grid,Span<uint> rows)
        {
            if(grid!=null)
            {
                int extent=layout.Estuary ? Scale.MaximumFoundationExtent : Scale.MaximumBodyExtent;
                long radius=(long)Math.Max(site.HalfX,site.HalfY)+extent+2;
                grid.Targets(rows,site.X,site.Y,(int)Math.Min(radius,int.MaxValue));
            }
            return new CandidateRows(rows,units.Count);
        }

        // No private obstacles enter order acceptance. A hidden unit is an
        // obstruction only on physical contact, never a remote placement probe.
        private bool WorksClear(RidgeSite lot,int skip=0,bool knownOnly=false)
        {
            var grid=lot.WorldScale ? PositionCandidates() : null;
            // A moving shop publishes a support wall at each step. A
            // vehicle on an assembly pad only occupies its parked body.
            bool foundation=lot.WorldScale && !RidgeStats.Mobile(lot.Kind);
            Span<uint> rows=stackalloc uint[grid?.Words??0];
            var scan=SiteBodies(lot,grid,rows);
            for(int i=scan.Next();i>=0;i=scan.Next())
            {
                EconomicBody(false);
                var u=units[i];
                if(u.Id!=skip && u.Health>0 && RidgeStats.Mobile(u.Kind) &&
                    (foundation ? BlocksFoundation(layout,lot,sides[u.Seat],u.Kind,u.MapX,u.MapY,u.Heading) :
                        lot.WorldScale ? IndustryOverlap(lot,sides[u.Seat],u.Kind,u.MapX,u.MapY,u.Heading) :
                        RidgeConvoy.Blocks(lot,u.Kind,u.X,u.Y)) && (!knownOnly || RidgeVisible(lot.Seat,u))) return false;
            }
            foreach(var w in wrecks)
                if(lot.Contains(w.X,w.Y) && (!knownOnly || RidgeVisible(lot.Seat,w.X,w.Y))) return false;
            return true;
        }

        // Installation tests the solid body at its current bearing. A turn
        // or a future march needs more room, but neither owns that space.
        internal static bool IndustryOverlap(RidgeSite lot,Side side,Hull kind,int x,int y,int heading)
        {
            if(!RidgeStats.Mobile(kind) || RidgeStats.Marine(kind)) return false;
            var size=lot.Scale.For(side,kind);
            return lot.Overlaps(new RidgeSite(0,0,kind,x,y,size.HalfX,size.HalfY,heading,true,lot.Scale));
        }

        internal static bool IndustryOverlap(RidgeSite lot,DuelView view,Contact unit)=>
            IndustryOverlap(lot,view.FactionOf(unit.Seat),unit.Kind,unit.X,unit.Y,unit.Heading);

        private bool WorksRoute(Unit crew,int x,int y)
        {
            if(!layout.WorldScale) return NorthRoute(crew,x,y);
            if(!layout.Contains(x,y)) return false;
            bool safe=(crew.Flags & OrderFlags.Cautious)!=0;
            if(!(safe ? NorthRoute(crew,x,y) : RidgeRoute(crew,x,y))) return false;
            crew.RouteHeld=false;
            crew.Standby=Standby.Ready;
            return true;
        }

        private void HoldWorks(Unit crew,(int X,int Y) goal)
        {
            RidgeStop(crew);
            if(layout.Contains(goal.X,goal.Y)) (crew.TargetX,crew.TargetY)=goal;
            crew.RouteHeld=true;
            crew.Standby=(crew.Flags&OrderFlags.Cautious)==0 ? Standby.NoLane : Standby.Unsafe;
        }

        private void AssignWorksFace(Unit crew,RidgeSite lot,(int X,int Y) door)
        {
            var known=TravelFor(crew.Seat);
            var grid=PositionCandidates();
            int radius=FaceRadius(crew.Kind,grid);
            bool Try((int X,int Y) p)
            {
                if(!known.Contains(p.X,p.Y) || known.Blocked(p.X,p.Y) ||
                    lot.Distance(p.X,p.Y)>CampusReport.StandOff+1) return false;
                Span<uint> rows=stackalloc uint[grid?.Words??0];
                grid?.Targets(rows,p.X,p.Y,radius);
                var scan=new CandidateRows(rows,units.Count);
                for(int i=scan.Next();i>=0;i=scan.Next())
                {
                    EconomicBody(false);
                    var u=units[i];
                    if(u==crew || u.Health<=0 || !RidgeStats.Mobile(u.Kind) || RidgeStats.Marine(u.Kind)) continue;
                    int gap=Scale.Gap(crew.Kind,u.Kind);
                    if(Distance2(u,p.X,p.Y)<(long)gap*gap && (u.Seat==crew.Seat || RidgeVisible(crew.Seat,u))) return false;
                }
                return WorksRoute(crew,p.X,p.Y);
            }
            if(Try(door)) return;
            foreach(var p in RidgeSiting.WorkFaces(known,lot))
                if(Try(p)) return;
            HoldWorks(crew,door);
        }

        private bool WorksFaceReady(Unit crew)
        {
            var k=works[crew.Seat];
            var lot=k.Pending ? CampusReport.Proposed(crew.Seat,Side.Custodians,k.TargetX,k.TargetY,false,true,k.TargetHeading,Scale) :
                k.Footprint(crew.Seat,sides[crew.Seat]);
            double gap=lot.Distance(crew.X,crew.Y);
            if(Distance2(crew,crew.TargetX,crew.TargetY)<=1 && gap>Scale.Wall(crew.Kind) &&
                gap<=CampusReport.StandOff+1 && !CurrentPassages.Blocked(crew.TargetX,crew.TargetY))
            {
                crew.RouteHeld=false;
                crew.Standby=Standby.Ready;
                return true;
            }
            if((Tick+crew.Id)%(Rate/2)==0 && (!(crew.Path?.Count>0) || crew.Stalled>=Rate))
                AssignWorksFace(crew,lot,k.Door(layout,BankOf(crew.Seat)));
            return false;
        }

        // An interrupted trip can leave the nominal door against a wall.
        // A repair team may work from any reachable exterior face.
        private bool RouteRecovery(Unit crew)
        {
            int seat=crew.Seat;
            var lot=works[seat].Footprint(seat,sides[seat]);
            for(int i=0;i<RidgeSite.Faces;i++)
            {
                var p=lot.Approach(i);
                if(!Assigned(crew,p.X,p.Y) && NorthRoute(crew,p.X,p.Y)) return true;
            }
            return false;
        }

        private bool ShopCanSeat(int seat)
        {
            var k=works[seat];
            var lot=CampusReport.Proposed(seat,Side.FarShore,k.X,k.Y,true,layout.WorldScale,k.Heading,Scale);
            return CampusReport.Fits(CurrentPassages,lot,Side.FarShore,true) && WorksClear(lot) &&
                (!layout.WorldScale || !MeetsActiveBridge(lot)) &&
                (!layout.WorldScale && k.Phase!=SitePhase.Seating || !PadReserved(lot));
        }

        private bool SiteWorks(int seat,Directive order)
        {
            if(!InPlay(seat) || !layout.FreePlacement || order.Action!=Maneuver.SiteWorks) return false;
            ref var k=ref works[seat];
            if(k.Health<=0 || k.Builder!=0 || k.Committed) return false;
            bool shop=sides[seat]==Side.FarShore;
            if(k.Phase!=SitePhase.Cold && (!shop || k.Phase!=SitePhase.Moving)) return false;
            int x=order.X,y=order.Y;
            var known=TravelFor(seat);
            if(!DirectiveCodec.Bearing(order.Heading) || !known.Contains(x,y)) return false;
            var lot=CampusReport.Proposed(seat,sides[seat],x,y,false,layout.WorldScale,order.Heading,Scale);
            if(known.WorldScale && Config.Fog) known=RidgeSiting.ForPlacement(new RuleQuery(this,seat),lot);
            if(!CampusReport.Fits(known,lot,sides[seat],false) || !layout.WorldScale && !WorksClear(lot,order.Unit,true)) return false;
            if(shop)
            {
                bool inPlace=k.X==x && k.Y==y;
                if(order.Unit!=0 || inPlace && k.Heading==lot.Heading ||
                    (x<OriginX)!=(k.X<OriginX) && !CampusReport.CanCross(known,lot.Heading) ||
                    k.Phase==SitePhase.Moving && k.TargetX==x && k.TargetY==y && k.TargetHeading==lot.Heading) return false;
                var turns=inPlace ? new Stack<(int X,int Y)>() : ShopRoute(known,lot,k.X,k.Y);
                if(turns==null) return false;
                shopTrips[seat]=new ShopTrip(k.X,k.Y,turns);
                k.TargetX=x;k.TargetY=y;k.TargetHeading=lot.Heading;k.Phase=SitePhase.Moving;
                return true;
            }
            var worker=Find(order.Unit);
            if(worker==null || worker.Seat!=seat || worker.Health<=0 || worker.BuildTicks>0 ||
                !CampusReport.EmptyWorker(worker.Kind,worker.Cargo,worker.Scrap,worker.AmmoPack)) return false;
            var sponsor=Sponsor(seat);
            int cost=Config.WorksBuildPrice;
            if(sponsor==null || stock[seat]<cost) return false;
            var goal=CampusReport.DoorAt(known,Side.Custodians,x,y,heading:lot.Heading);
            if(!layout.WorldScale && !NorthRoute(worker,goal.X,goal.Y)) return false;
            ReleaseTask(worker);
            worker.Duty=Duty.Off;worker.State=Work.Commission;worker.Escrow=cost;
            stock[seat]-=cost;
            previousWorks[seat]=k.Phase;worksSponsor[seat]=sponsor.Id;
            k.Builder=worker.Id;k.Left=k.Total=Config.WorksBuild;k.Quote=cost;
            k.TargetX=x;k.TargetY=y;k.TargetHeading=lot.Heading;k.Pending=true;k.Phase=SitePhase.Seating;
            if(layout.WorldScale)
            {
                worker.Flags=order.Flags;
                RidgeStop(worker);
                AssignWorksFace(worker,lot,goal);
            }
            return true;
        }

        private bool PlacePlant(int seat)
        {
            ref var k=ref works[seat];
            var lot=CampusReport.Proposed(seat,Side.Custodians,k.TargetX,k.TargetY,false,layout.WorldScale,k.TargetHeading,Scale);
            if(!CampusReport.Fits(CurrentPassages,lot,Side.Custodians,false) || !WorksClear(lot) ||
                layout.WorldScale && MeetsActiveBridge(lot) ||
                PadReserved(lot)) return false;
            k.X=lot.X;k.Y=lot.Y;k.Heading=lot.Heading;k.Radial=Math.Abs(k.X-OriginX);
            k.TargetX=k.TargetY=k.TargetHeading=0;k.Pending=false;k.Independent=true;
            return true;
        }

        // Search the same public obstacle corner graph as ordinary movement.
        // Inflate every obstacle by the folded body's actual half extents.
        // A wide body cannot take a walker-sized bridge or cut across a gate.
        private Stack<(int X,int Y)>? ShopRoute(RidgeMap known,RidgeSite target,int x,int y)
        {
            var other=known.Supports.Where(p=>p.Id!=target.Id).ToArray();
            var map=known.WithSites(known.Structures,other);
            // A rotated rig can fit beside an obstacle even when its broad
            // box cannot. Try the exact straight sweep before routing around.
            if(map.WorldScale && CampusReport.GroundFits(map,ShopSweep(target,x,y)))
            {
                var direct=new Stack<(int X,int Y)>();
                direct.Push((target.X,target.Y));
                return direct;
            }
            var terrain=map.TerrainRows;
            var lots=map.LotRows;
            // The folded shop builds its own obstacle rows. Include the
            // same water as its execution checks on relief surveys.
            var water=map.TravelCuts is { } coast ? coast.WaterBoxes : default;
            var walls=new (int L,int T,int R,int B)[terrain.Length+lots.Length+other.Length+water.Length+5];
            int n=0;
            void Add(int l,int t,int r,int b)=>
                walls[n++]=(l-target.HalfX,t-target.HalfY,r+target.HalfX,b+target.HalfY);
            foreach(var w in terrain) Add(w.L,w.T,w.R,w.B);
            foreach(var w in lots) Add(w.L,w.T,w.R,w.B);
            foreach(var p in other) Add(p.X-p.HalfX,p.Y-p.HalfY,p.X+p.HalfX,p.Y+p.HalfY);
            foreach(var w in water) Add(w.L,w.T,w.R,w.B);
            int left=OriginX-map.Margin,right=OriginX+map.Margin,top=map.Top,bottom=map.Bottom;
            // Modern travel delegates to the same rated, oriented crossing
            // geometry as mobile units. Only old maps close the whole river.
            if(!map.FreeSpans) Add(OriginX-Bank+1,top,OriginX+Bank-1,bottom);
            Add(left-1,top,left-1,bottom);Add(right+1,top,right+1,bottom);
            Add(left,top-1,right,top-1);Add(left,bottom+1,right,bottom+1);
            if(n!=walls.Length) Array.Resize(ref walls,n);
            return Battlefield.Route(x,y,target.X,target.Y,null,map,walls,
                halfX:target.HalfX,halfY:target.HalfY,game:this);
        }

        private bool ReverseShop(int seat)
        {
            var trip=shopTrips[seat];
            return trip!=null && SiteWorks(seat,new Directive(Maneuver.SiteWorks,0,trip.StartX,trip.StartY,works[seat].Heading));
        }

        private void StopShop(int seat)
        {
            ref var k=ref works[seat];
            k.Phase=SitePhase.Cold;k.Target=k.TargetX=k.TargetY=k.TargetHeading=0;
            shopTrips[seat]?.Turns.Clear();
        }

        // Charge the outer corner's arc against this tick's drive budget.
        // Inspect each bearing and retain the last clear one on interruption.
        private bool TurnShop(int seat,ref int distance)
        {
            ref var k=ref works[seat];
            int turn=(k.TargetHeading-k.Heading+RidgeHeading.Turn+RidgeHeading.HalfTurn)
                %RidgeHeading.Turn-RidgeHeading.HalfTurn;
            int cost=(int)Math.Ceiling(RidgeScale.Sweep(Scale.Get("FS-Travelling"))*Math.PI/RidgeHeading.HalfTurn);
            while(turn!=0)
            {
                if(distance<cost) { driveCarry[seat]+=distance*Rate;return false; }
                int step=Math.Sign(turn),next=(k.Heading+step+RidgeHeading.Turn)%RidgeHeading.Turn;
                var body=CampusReport.Proposed(seat,Side.FarShore,k.X,k.Y,false,true,next,Scale);
                if(!CampusReport.GroundFits(CurrentPassages,body) || !WorksClear(body) ||
                    PadReserved(body) || MeetsActiveBridge(body))
                    return false;
                k.Heading=next;distance-=cost;turn-=step;
            }
            return true;
        }

        private static RidgeSite ShopSweep(RidgeSite lot,int x,int y)
        {
            var moved=lot.ToLocal(x,y);
            return new RidgeSite(lot.Id,lot.Seat,lot.Kind,(x+lot.X)/2,(y+lot.Y)/2,
                lot.LocalHalfX+(int)Math.Ceiling(Math.Abs(moved.X)/2),
                lot.LocalHalfY+(int)Math.Ceiling(Math.Abs(moved.Y)/2),lot.Heading,true,lot.Scale);
        }

        private void MoveShop(int seat,int distance)
        {
            ref var k=ref works[seat];
            var trip=shopTrips[seat];
            if(trip==null) { StopShop(seat);return; }
            if(layout.WorldScale && k.Heading!=k.TargetHeading && !TurnShop(seat,ref distance)) return;
            double left=distance;
            while(left>0 && trip.Turns.Count!=0)
            {
                var p=trip.Turns.Peek();
                double dx=p.X-trip.X,dy=p.Y-trip.Y,length=Math.Sqrt(dx*dx+dy*dy);
                bool arrive=left>=length;
                double nx=arrive?p.X:trip.X+dx*left/length,ny=arrive?p.Y:trip.Y+dy*left/length;
                int x=Round(nx),y=Round(ny);
                // Enclose both ends of this short straight move. Check each
                // turn separately so the swept bounds never skip a corner.
                var lot=k.Footprint(seat,Side.FarShore);
                var sweep=layout.WorldScale ? ShopSweep(lot,x,y) : new RidgeSite(lot.Id,seat,lot.Kind,(x+k.X)/2,(y+k.Y)/2,
                    lot.HalfX+(Math.Abs(x-k.X)+1)/2,lot.HalfY+(Math.Abs(y-k.Y)+1)/2);
                if(!CampusReport.GroundFits(CurrentPassages,sweep) || !WorksClear(sweep) ||
                    layout.WorldScale && (PadReserved(sweep) || MeetsActiveBridge(sweep)))
                {
                    if(!layout.WorldScale) StopShop(seat);
                    return;
                }
                k.X=x;k.Y=y;k.Radial=Math.Abs(x-OriginX);
                trip.X=nx;trip.Y=ny;
                if(!arrive) break;
                left-=length;trip.Turns.Pop();
            }
            if(trip.Turns.Count==0) StopShop(seat);
        }
    }
}
