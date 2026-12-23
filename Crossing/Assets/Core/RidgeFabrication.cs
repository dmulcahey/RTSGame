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

        // Door zero denotes no visible work. Historical jobs use the slot
        // itself. A scaled job has a precise, immutable working position.
        public static (int X, int Y) Location(Contact producer) =>
            producer.WorldScale && producer.Bay!=0 ? (producer.PlannedX,producer.PlannedY) :
                Location(new RidgeSite(producer),producer.Bay);

        internal static (int X, int Y) Location(RidgeSite site,byte bay) =>
            RidgeConvoy.Door(site,Product(site.Kind),bay-1);

        public static byte Stage(int total,int remaining) =>
            total<=0 ? (byte)0 : (byte)(Complete*(long)(total-Math.Clamp(remaining,0,total))/total);

        public static RidgeSite Lot(Contact producer)=>producer.WorldScale && producer.Bay!=0 ?
            new RidgeSite(true,producer.Id,producer.Seat,Product(producer.Kind),
                producer.PlannedX,producer.PlannedY,producer.PlannedHeading,producer.Scale) :
            Lot(new RidgeSite(producer),producer.Bay);

        // Historical tickets reserved the entire turning circle. Modern
        // assembly occupies the body in its chosen orientation only.
        internal static RidgeSite Lot(RidgeSite producer,byte bay)
        {
            var p=Location(producer,bay);
            var product=Product(producer.Kind);
            if(producer.WorldScale)
                return new RidgeSite(true,producer.Id,producer.Seat,product,p.X,p.Y,producer.Heading,producer.Scale);
            int r=producer.Scale.Radius(product);
            return new RidgeSite(producer.Id,producer.Seat,product,p.X,p.Y,r,r);
        }

        internal static bool Intersects(RidgeSite a,RidgeSite b) =>
            a.WorldScale || b.WorldScale ? a.Overlaps(b) :
                Math.Abs((long)a.X-b.X)<=a.HalfX+b.HalfX && Math.Abs((long)a.Y-b.Y)<=a.HalfY+b.HalfY;

        public static bool Started(Contact c)=>c.Bay!=0 &&
            (!c.WorldScale || c.QueueTotal==0 || c.QueueTicks<c.QueueTotal);

        internal static bool Reserved(DuelView view,RidgeSite site) => Reserved(new RuleQuery(view),site);

        internal static bool Reserved(RuleQuery view,RidgeSite site)
        {
            foreach(var c in view.Bays)
                if(Started(c) && Intersects(Lot(c),site)) return true;
            return false;
        }

        private static bool Reaches(RidgeSite producer,RidgeSite body)=>
            producer.Kind==Hull.Crane ?
                RidgeActions.LiftReach(producer.X,producer.Y,body.X,body.Y) :
                producer.Distance(body.X,body.Y)<=producer.Scale.Service(body.Kind)+1;

        internal static string AssemblyNeed(DuelView view,Contact producer,Hull kind,Directive order) =>
            AssemblyNeed(new RuleQuery(view),producer,kind,order);

        internal static string AssemblyNeed(RuleQuery view,Contact producer,Hull kind,Directive order)
        {
            if(!view.Layout.WorldScale || !RidgeDesigns.Landmark(kind) || order.Action!=Maneuver.Train ||
                order.X!=(int)kind || order.Y!=0 || order.Unit!=producer.Id || Product(producer.Kind)!=kind ||
                !DirectiveCodec.Bearing(order.Heading) || !view.Layout.Contains(order.X2,order.Y2))
                return "Choose an assembly point on the survey.";
            var body=new RidgeSite(true,producer.Id,producer.Seat,kind,order.X2,order.Y2,order.Heading,view.Layout.Scale);
            if(!Reaches(new RidgeSite(producer),body)) return "Choose a point within reach of this producer.";
            return RidgeConvoy.Fits(view.Layout,kind,body.X,body.Y,body.Heading) ? "" :
                "The assembled body needs unobstructed ground.";
        }

        private static byte Suggest(RuleQuery view,Contact host,RidgeSite producer)
        {
            byte result=0;
            double score=double.PositiveInfinity;
            bool occupied=true;
            for(byte i=1;i<=RidgeSite.ExitCount;i++)
            {
                var area=Lot(producer,i);
                if(!Reaches(producer,area) || !RidgeConvoy.Fits(view.Layout,area.Kind,area.X,area.Y,area.Heading)) continue;
                bool busy=Reserved(view,area);
                foreach(var c in view.Visible)
                    if(c.Health>0 && Duel.IndustryOverlap(area,view.FactionOf(c.Seat),c.Kind,c.X,c.Y,c.Heading)) { busy=true;break; }
                if(busy && !occupied) continue;
                long dx=(long)host.RallyX-area.X,dy=(long)host.RallyY-area.Y;
                double cost=host.HasRally ? dx*dx+dy*dy : i;
                if(occupied==busy && cost>=score) continue;
                score=cost;result=i;occupied=busy;
                if(!occupied && !host.HasRally) break;
            }
            return result;
        }

        // Placement, the AI and payment see precisely the same surveyed map,
        // visible vehicles and own pending works. Never probe the live enemy
        // roster for a better door. Check the physical launch separately.
        internal static byte Choose(DuelView view,Contact host) => Choose(new RuleQuery(view),host);

        internal static byte Choose(RuleQuery view,Contact host)
        {
            Hull kind=Product(host.Kind);
            var site=new RidgeSite(host);
            if(view.Layout.WorldScale) return Suggest(view,host,site);
            byte choice=0;
            double best=double.PositiveInfinity;
            for(byte i=1;i<=RidgeSite.ExitCount;i++)
            {
                var area=Lot(site,i);
                if(!RidgeConvoy.Fits(view.Layout,kind,area.X,area.Y) ||
                    RidgeBridgePermit.ReservesGround(view,host.Id,area) ||
                    RidgeActions.PadReserved(view,area)) continue;
                bool free=true;
                foreach(var c in view.Visible)
                {
                    if(c.Health<=0) continue;
                    bool ours=c.Seat==view.Seat;
                    if(Duel.TargetOverlap(kind,area.X,area.Y,c.Kind,c.X,c.Y,view.Layout.Scale) ||
                        ours && Duel.TargetOverlap(kind,area.X,area.Y,c.Kind,c.TargetX,c.TargetY,view.Layout.Scale) ||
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
                var route=view.RallyRoute(kind,area.X,area.Y,host);
                if(route==null) continue;
                double length=RidgeStanding.RouteLength(area.X,area.Y,route);
                if(length<best) { choice=i; best=length; }
            }
            return choice;
        }
    }

    public sealed partial class Duel
    {
        // Cranes and substations produce one unique landmark each. The paid
        // ticket already persists its nonzero Bay marker, and its producer's
        // planned footprint persists independently of rally and stop orders.
        private bool RidgeTrain(Unit producer,Directive order,ref OrderDecision decision)
        {
            var kind=(Hull)order.X;
            bool exact=(order.Flags&OrderFlags.Exact)!=0;
            if(!layout.WorldScale || !RidgeDesigns.Landmark(kind))
                return (!layout.WorldScale || !exact) && RidgeEnqueue(producer,kind,order.Y,ref decision);
            if(order.Y!=0 || RidgeFabrication.Product(producer.Kind)!=kind) return false;
            var v=new RuleQuery(this,producer.Seat);
            var host=v.Contact(producer.Id);
            if(host==null) return false;
            RidgeSite lot;
            if(exact)
            {
                if(RidgeFabrication.AssemblyNeed(v,host,kind,order)!="") return decision.Refuse(RidgeReason.Position);
                lot=new RidgeSite(true,host.Id,host.Seat,kind,order.X2,order.Y2,order.Heading,Scale);
            }
            else
            {
                var bay=RidgeFabrication.Choose(v,host);
                if(bay==0) return decision.Refuse(RidgeReason.Position);
                lot=RidgeFabrication.Lot(new RidgeSite(host),bay);
            }
            if(!RidgeEnqueue(producer,kind,order.Y,ref decision)) return false;
            producer.PlannedX=lot.X;producer.PlannedY=lot.Y;producer.PlannedHeading=lot.Heading;
            return true;
        }

        private bool AssemblyLot(Unit producer,out RidgeSite area)
        {
            if(producer.Health>0 && producer.Training.Count!=0 && producer.Training.Peek().Bay!=0)
            {
                var job=producer.Training.Peek();
                area=layout.WorldScale ?
                    new RidgeSite(true,producer.Id,producer.Seat,job.Kind,producer.PlannedX,producer.PlannedY,producer.PlannedHeading,Scale) :
                    RidgeFabrication.Lot(SiteOf(producer),job.Bay);
                return true;
            }
            area=default;
            return false;
        }

        private bool AssemblyStarted(Unit producer,out RidgeSite area)=>
            AssemblyLot(producer,out area) && (!layout.WorldScale || producer.QueueTicks<producer.Training.Peek().Duration);

        private bool AssemblyClear(Unit producer)
        {
            if(!AssemblyLot(producer,out var area)) return false;
            if(!RidgeConvoy.Fits(CurrentPassages,area.Kind,area.X,area.Y,area.Heading) ||
                !WorksClear(area) || MeetsActiveBridge(area)) return false;
            foreach(var other in units.Sites)
                if(other!=producer && AssemblyStarted(other,out var lot) && area.Overlaps(lot)) return false;
            return true;
        }

        private void ObserveAssembly(Unit producer,ref Contact.Exposure c,int seat,MapSight sight=default)
        {
            if(!AssemblyLot(producer,out var area) ||
                producer.Seat!=seat && !SeesPoint(seat,area.X,area.Y,sight)) return;
            var job=producer.Training.Peek();
            AssemblyExposure(ref c,area,layout.WorldScale,producer.Seat==seat,job,producer.QueueTicks);
        }

        private static void AssemblyExposure(ref Contact.Exposure c,RidgeSite area,bool worldScale,
            bool own,TrainingOrder job,int left)
        {
            if(worldScale)
            {
                if(!own && left>=job.Duration) return;
                c.PlannedX=area.X;c.PlannedY=area.Y;c.PlannedHeading=area.Heading;
            }
            c.Bay=job.Bay;
            c.Fabricated=RidgeFabrication.Stage(job.Duration,left);
        }
    }
}
