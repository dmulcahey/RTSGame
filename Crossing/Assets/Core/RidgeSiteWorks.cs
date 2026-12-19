#nullable enable
using System;
using System.Collections.Generic;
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
        private readonly ShopTrip?[] shopTrips=new ShopTrip?[RidgeMap.Players];

        // No private obstacles enter order acceptance. A hidden unit is an
        // obstruction only on physical contact, never a remote placement probe.
        private bool WorksClear(RidgeSite lot,int skip=0,bool knownOnly=false)
        {
            foreach(var u in units)
                if(u.Id!=skip && u.Health>0 && RidgeStats.Mobile(u.Kind) &&
                    RidgeConvoy.Blocks(lot,u.Kind,u.X,u.Y) && (!knownOnly || RidgeVisible(lot.Seat,u))) return false;
            foreach(var w in wrecks)
                if(lot.Contains(w.X,w.Y) && (!knownOnly || RidgeVisible(lot.Seat,w.X,w.Y))) return false;
            return true;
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
            var lot=CampusReport.Proposed(seat,Side.FarShore,k.X,k.Y,true);
            return CampusReport.Fits(CurrentPassages,lot,Side.FarShore,true) && WorksClear(lot) &&
                (k.Phase!=SitePhase.Seating || !PadReserved(lot));
        }

        private bool SiteWorks(int seat,Directive order)
        {
            if(!layout.FreePlacement || order.Action!=Maneuver.SiteWorks) return false;
            ref var k=ref works[seat];
            if(k.Health<=0 || k.Builder!=0 || k.Committed) return false;
            bool shop=sides[seat]==Side.FarShore;
            if(k.Phase!=SitePhase.Cold && (!shop || k.Phase!=SitePhase.Moving)) return false;
            int x=order.X,y=order.Y;
            var known=TravelFor(seat);
            var lot=CampusReport.Proposed(seat,sides[seat],x,y,false);
            if(!CampusReport.Fits(known,lot,sides[seat],false) || !WorksClear(lot,order.Unit,true)) return false;
            if(shop)
            {
                if(order.Unit!=0 || k.X==x && k.Y==y || (x<OriginX)!=(k.X<OriginX) ||
                    k.Phase==SitePhase.Moving && k.TargetX==x && k.TargetY==y) return false;
                var turns=ShopRoute(known,lot,k.X,k.Y);
                if(turns==null) return false;
                shopTrips[seat]=new ShopTrip(k.X,k.Y,turns);
                k.TargetX=x;k.TargetY=y;k.Phase=SitePhase.Moving;
                return true;
            }
            var worker=Find(order.Unit);
            if(worker==null || worker.Seat!=seat || worker.Health<=0 || worker.BuildTicks>0 ||
                !CampusReport.EmptyWorker(worker.Kind,worker.Cargo,worker.Scrap,worker.AmmoPack)) return false;
            var sponsor=Sponsor(seat);
            int cost=Config.WorksBuildPrice;
            if(sponsor==null || stock[seat]<cost) return false;
            var goal=CampusReport.DoorAt(known,Side.Custodians,x,y);
            if(!NorthRoute(worker,goal.X,goal.Y)) return false;
            ReleaseTask(worker);
            worker.Duty=Duty.Off;worker.State=Work.Commission;worker.Escrow=cost;
            stock[seat]-=cost;
            previousWorks[seat]=k.Phase;worksSponsor[seat]=sponsor.Id;
            k.Builder=worker.Id;k.Left=k.Total=Config.WorksBuild;k.Quote=cost;
            k.TargetX=x;k.TargetY=y;k.Pending=true;k.Phase=SitePhase.Seating;
            return true;
        }

        private bool PlacePlant(int seat)
        {
            ref var k=ref works[seat];
            var lot=CampusReport.Proposed(seat,Side.Custodians,k.TargetX,k.TargetY,false);
            if(!CampusReport.Fits(CurrentPassages,lot,Side.Custodians,false) || !WorksClear(lot) ||
                PadReserved(lot)) return false;
            k.X=lot.X;k.Y=lot.Y;k.Radial=Math.Abs(k.X-OriginX);
            k.TargetX=k.TargetY=0;k.Pending=false;k.Independent=true;
            return true;
        }

        // Search the same public obstacle corner graph as ordinary movement.
        // Inflate every obstacle by the folded body's actual half extents.
        // A wide body cannot take a walker-sized bridge or cut across a gate.
        private static Stack<(int X,int Y)>? ShopRoute(RidgeMap known,RidgeSite target,int x,int y)
        {
            var other=Array.FindAll(known.Supports,p=>p.Id!=target.Id);
            var map=known.WithSites(known.Structures,other);
            var terrain=map.Terrain();
            var lots=map.Footprints(0);
            var walls=new (int L,int T,int R,int B)[terrain.Length+lots.Length+other.Length+5];
            int n=0;
            void Add(int l,int t,int r,int b)=>
                walls[n++]=(l-target.HalfX,t-target.HalfY,r+target.HalfX,b+target.HalfY);
            foreach(var w in terrain) Add(w.L,w.T,w.R,w.B);
            foreach(var w in lots) Add(w.L,w.T,w.R,w.B);
            foreach(var p in other) Add(p.X-p.HalfX,p.Y-p.HalfY,p.X+p.HalfX,p.Y+p.HalfY);
            int left=OriginX-map.Margin,right=OriginX+map.Margin,top=map.Top,bottom=map.Bottom;
            Add(OriginX-Bank+1,top,OriginX+Bank-1,bottom);
            Add(left-1,top,left-1,bottom);Add(right+1,top,right+1,bottom);
            Add(left,top-1,right,top-1);Add(left,bottom+1,right,bottom+1);
            return Battlefield.Route(Arena.Ridge,x,y,target.X,target.Y,null,map,walls);
        }

        private bool ReverseShop(int seat)
        {
            var trip=shopTrips[seat];
            return trip!=null && SiteWorks(seat,new Directive(Maneuver.SiteWorks,0,trip.StartX,trip.StartY));
        }

        private void StopShop(int seat)
        {
            ref var k=ref works[seat];
            k.Phase=SitePhase.Cold;k.Target=k.TargetX=k.TargetY=0;
            shopTrips[seat]?.Turns.Clear();
        }

        private void MoveShop(int seat,int distance)
        {
            ref var k=ref works[seat];
            var trip=shopTrips[seat];
            if(trip==null) { StopShop(seat);return; }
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
                var sweep=new RidgeSite(lot.Id,seat,lot.Kind,(x+k.X)/2,(y+k.Y)/2,
                    lot.HalfX+(Math.Abs(x-k.X)+1)/2,lot.HalfY+(Math.Abs(y-k.Y)+1)/2);
                if(!CampusReport.GroundFits(CurrentPassages,sweep) || !WorksClear(sweep)) { StopShop(seat);return; }
                k.X=x;k.Y=y;k.Radial=Math.Abs(x-OriginX);
                trip.X=nx;trip.Y=ny;
                if(!arrive) break;
                left-=length;trip.Turns.Pop();
            }
            if(trip.Turns.Count==0) StopShop(seat);
        }
    }
}
