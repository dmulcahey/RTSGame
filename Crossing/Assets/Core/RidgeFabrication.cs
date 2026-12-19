#nullable enable
using System;

namespace Crossing
{
    public static class RidgeFabrication
    {
        public const byte Complete = 4;

        public static Hull Product(Hull producer) => producer switch
        {
            Hull.Substation => Hull.Procession,
            Hull.Crane => Hull.Mover,
            _ => default
        };

        // Door zero in a report denotes no visible work. All other reports
        // use the same one-based slot as the producer's paid assembly.
        public static (int X, int Y) Location(Contact producer) =>
            Location(new RidgeSite(producer),producer.Bay);

        internal static (int X, int Y) Location(RidgeSite site,byte bay) =>
            RidgeConvoy.Door(site,Product(site.Kind),bay-1);

        public static byte Stage(int total,int remaining) =>
            total<=0 ? (byte)0 : (byte)(Complete*(long)(total-Math.Clamp(remaining,0,total))/total);

        // Keep the entire turning circle free of permanent works, even at a
        // diagonal. Temporary traffic can obstruct the launch and move away.
        internal static RidgeSite Lot(RidgeSite producer,byte bay)
        {
            var p=Location(producer,bay);
            var product=Product(producer.Kind);
            int r=RidgeConvoy.Radius(product);
            return new RidgeSite(producer.Id,producer.Seat,product,p.X,p.Y,r,r);
        }

        internal static bool Intersects(RidgeSite a,RidgeSite b) =>
            Math.Abs((long)a.X-b.X)<=a.HalfX+b.HalfX && Math.Abs((long)a.Y-b.Y)<=a.HalfY+b.HalfY;

        internal static bool Reserved(DuelView view,RidgeSite site)
        {
            foreach(var c in view.Units)
                if(c.Bay!=0 && Intersects(Lot(new RidgeSite(c),c.Bay),site)) return true;
            return false;
        }

        // Placement, the AI and payment see precisely the same surveyed map,
        // visible vehicles and own pending works. Never probe the live enemy
        // roster for a better door. Check the physical launch separately.
        internal static byte Choose(DuelView view,Contact host)
        {
            Hull kind=Product(host.Kind);
            var site=new RidgeSite(host);
            byte choice=0;
            double best=double.PositiveInfinity;
            for(byte i=1;i<=RidgeSite.ExitCount;i++)
            {
                var area=Lot(site,i);
                if(!RidgeConvoy.Fits(view.Layout,kind,area.X,area.Y) ||
                    RidgeBridgePermit.ReservesGround(view,host.Id,area) ||
                    RidgeActions.PadReserved(view,area)) continue;
                bool free=true;
                foreach(var c in view.Units)
                {
                    if(c.Health<=0) continue;
                    bool ours=c.Seat==view.Seat;
                    if(Duel.TargetOverlap(kind,area.X,area.Y,c.Kind,c.X,c.Y) ||
                        ours && Duel.TargetOverlap(kind,area.X,area.Y,c.Kind,c.TargetX,c.TargetY) ||
                        ours && c.Placement && c.FoundationId==0 && Intersects(area,
                            RidgeSiting.Site(view.Layout,c.Id,c.Seat,c.PlannedKind,c.PlannedX,c.PlannedY)))
                    {
                        free=false;
                        break;
                    }
                }
                if(!free) continue;
                if(choice==0) choice=i;
                if(!host.HasRally) break;
                var route=RidgeConvoy.Plan(view.Layout,kind,area.X,area.Y,host.RallyX,host.RallyY);
                if(route==null) continue;
                double length=RidgeStanding.RouteLength(area.X,area.Y,route);
                if(length<best) { choice=i; best=length; }
            }
            return choice;
        }
    }

    public sealed partial class Duel
    {
        private bool AssemblyLot(Unit producer,out RidgeSite area)
        {
            if(producer.Health>0 && producer.Training.Count!=0 && producer.Training.Peek().Bay!=0)
            {
                area=RidgeFabrication.Lot(SiteOf(producer),producer.Training.Peek().Bay);
                return true;
            }
            area=default;
            return false;
        }

        private void ObserveAssembly(Unit producer,Contact c,int seat,bool all)
        {
            if(!AssemblyLot(producer,out var area) ||
                !all && producer.Seat!=seat && !RidgeVisible(seat,area.X,area.Y)) return;
            var job=producer.Training.Peek();
            c.Bay=job.Bay;
            c.Fabricated=RidgeFabrication.Stage(job.Duration,producer.QueueTicks);
        }
    }
}
