#nullable enable
using System;

namespace Crossing
{
    // Native ferry sockets in millimetres. Local X is starboard, Z is the
    // bow. The first two rows are Seat0..3 in RidgeVesselGeometry. Two more
    // rows use the clear deck ahead of them when the mass limit permits.
    public static class RidgeGangway
    {
        public const int StowedAngle=84, DegreesPerSecond=120;
        // Both native plates have their hinge one metre behind the bow.
        public const int Inset=1000, PlateLength=4000;
        public const int OpenTicks=(StowedAngle*Duel.Rate+DegreesPerSecond-1)/DegreesPerSecond;
        public const int Stations=RidgeConfig.MaxFerryCapacity;
        public static int Step=>StepFor(RidgeScale.Default);
        // The ground route tests an axis-aligned square. On diagonal banks
        // its corner reaches sqrt(2) times the axis clearance. Use that dry
        // handoff within the apron for every bearing so packet and simulation
        // share the same walk length. Allow for both rounded shore stations.
        public static int StepFor(RidgeScaleSnapshot scale)=>Math.Max(RidgeCoast.StepDistance,
            (int)Math.Ceiling(Math.Sqrt(2)*scale.Wall(Hull.Heavy))+2);
        public static int Landing=>LandingFor(RidgeScale.Default);
        public static int LandingFor(RidgeScaleSnapshot scale)=>scale.Marine.FerryDistance+StepFor(scale);

        // The planner can check physical shore access against the same
        // outward steps. Only the releasing crew can claim an actual route.
        internal static bool Disperse(int gap,int waiting,Func<int,int,bool> clear)
        {
            // Three single-gap stands fit the inland semicircle. For a
            // larger unloading, fill an outer arc first. Its 30-degree
            // rays clear the preceding stand by 2*gap*sin(30°). Account
            // for the millimetres lost when projecting onto the wire.
            int distance=gap+2;
            if(waiting>=3)
            {
                if(clear(2*distance,0)) return true;
                int offset=(int)Math.Round(Math.Sqrt(3)*distance);
                if(clear(offset,distance) || clear(offset,-distance) ||
                   clear(distance,offset) || clear(distance,-offset)) return true;
            }
            if(clear(distance,0) || clear(0,distance) || clear(0,-distance)) return true;
            int diagonal=(int)Math.Ceiling(distance/Math.Sqrt(2));
            return clear(diagonal,diagonal) || clear(diagonal,-diagonal);
        }

        public static (int X,int Z) Station(Side side,int slot)=>Station(RidgeScale.Default.For(side,Hull.Ferry),slot);

        public static (int X,int Z) Station(RidgeSize ferry,int slot)
        {
            if(ferry.Kind!=Hull.Ferry) throw new ArgumentException(nameof(ferry));
            if((uint)slot>=Stations) throw new ArgumentOutOfRangeException(nameof(slot));
            int row=slot/2;
            // Leave each file enough room for two full Heavy envelopes
            // after individual riders have loaded or left the mixed roster.
            int z=row==0 ? -1400 : 1600+(row-1)*2150;
            return ((int)Math.Round(((slot&1)==0 ? -1100d : 1100d)*ferry.Width/ferry.SourceWidth),
                    (int)Math.Round((double)z*ferry.Depth/ferry.SourceDepth));
        }

        // Move along a measured polyline. Backing and advancing use the
        // same heading. Both files merge at the dry tip of the plate without
        // turning a loaded chassis against a rail or through its neighbour.
        private static (int Start,int End,int Diagonal) Merge(RidgeSize size,int landing)
        {
            var last=Station(size,Stations-1);
            int end=Math.Min(landing,(int)Math.Round((size.SourceDepth*.5-Inset+PlateLength)*
                size.Depth/size.SourceDepth));
            int dz=end-last.Z;
            return (last.Z,end,(int)Math.Ceiling(Math.Sqrt((long)last.X*last.X+(long)dz*dz)));
        }

        public static int Length(Side side,int slot)=>Length(side,slot,RidgeScale.Default);
        public static int Length(Side side,int slot,RidgeScaleSnapshot scale)
        {
            var ferry=scale.For(side,Hull.Ferry);
            var a=Station(ferry,slot);
            int landing=LandingFor(scale);
            var m=Merge(ferry,landing);
            return m.Start-a.Z+m.Diagonal+landing-m.End;
        }

        public static (int X,int Z) Point(Side side,int slot,int progress)=>Point(side,slot,progress,RidgeScale.Default);
        public static (int X,int Z) Point(Side side,int slot,int progress,RidgeScaleSnapshot scale)
        {
            var ferry=scale.For(side,Hull.Ferry);
            var a=Station(ferry,slot);
            int landing=LandingFor(scale);
            var m=Merge(ferry,landing);
            int distance=Math.Max(0,progress);
            if(distance<=m.Start-a.Z) return (a.X,a.Z+distance);
            distance-=m.Start-a.Z;
            if(distance>=m.Diagonal) return (0,Math.Min(landing,m.End+distance-m.Diagonal));
            double fraction=distance/(double)m.Diagonal;
            return ((int)Math.Round(a.X*(1-fraction)),m.Start+(int)Math.Round((m.End-m.Start)*fraction));
        }
    }

    public sealed partial class Duel
    {
        // WorkTicks is the path distance from the crew's berth, not an
        // elapsed display clock. The same stored Crew record owns cargo,
        // orders, damage and position during a seek, pause or reversal.
        private static Guest? CrossingGuest(Quarters room)
        {
            foreach(var g in room.Guests) if(g.Crew.WorkTicks>0) return g;
            return null;
        }

        private bool FerryCrossing(Unit u)
        {
            if(u.Kind==Hull.Ferry) return u.Room is Quarters room && CrossingGuest(room)!=null;
            if(u.State!=Work.Board || u.Path?.Count!=1) return false;
            var ship=Find(u.Receiver);
            if(ship==null || ship.Kind!=Hull.Ferry) return false;
            // Traffic normally sidesteps a slow neighbour. At a shared
            // ramp that can leave two arrivals inside the lip clearance,
            // each preventing the other reaching the final point. Give
            // the nearer passenger room for that last step.
            double distance=Distance2(u,u.TargetX,u.TargetY);
            if(ship.Room is Quarters ferry && CrossingGuest(ferry) is Guest rider)
            {
                // Keep the dry end free if the rider reverses mid-walk.
                int reach=Gap(u,rider.Crew)+(u.Speed+Rate-1)/Rate+2;
                if(distance<=(long)reach*reach) return true;
            }
            int link=units.Arrivals(u.Receiver);
            while(link!=0)
            {
                var other=units.TravelActor(ref link);
                if(other==u || other.Health<=0 || !Boarding(other,u.Receiver)) continue;
                int reach=2*Gap(u,other)+(u.Speed+Rate-1)/Rate+2;
                if(distance>(long)reach*reach) continue;
                double ahead=Distance2(other,u.TargetX,u.TargetY);
                if(ahead<distance || ahead==distance && other.Id<u.Id) return true;
            }
            return false;
        }

        private static Unit? RampPassenger(Quarters room) =>
            room.Host.Kind==Hull.Ferry && room.Host.Health>0 ? CrossingGuest(room)?.Crew : null;

        private bool BlocksRamp(Unit guest,Unit actor,double x,double y,bool sweep) =>
            guest!=actor && RidgeFleet.Obstructs(guest.X,guest.Y,sweep?actor.X:x,sweep?actor.Y:y,x,y,
                Scale.Gap(actor.Kind,guest.Kind));

        private Unit? RampObstruction(Unit actor,double x,double y,bool sweep)
        {
            foreach(var room in quarters)
                if(RampPassenger(room) is Unit guest && BlocksRamp(guest,actor,x,y,sweep)) return guest;
            return null;
        }

        private bool RampOccupied(Hull kind,int x,int y)
        {
            if(RidgeStats.Marine(kind)) return false;
            foreach(var room in quarters)
            {
                if(RampPassenger(room) is not Unit guest) continue;
                int gap=Scale.Gap(kind,guest.Kind);
                if(Distance2(guest,x,y)<(long)gap*gap) return true;
            }
            return false;
        }

        private static bool FileClear(Quarters room,int slot,bool stationaryOnly=false)
        {
            foreach(var g in room.Guests)
                if((!stationaryOnly || !g.Leaving) && g.Crew.Slot>slot && ((g.Crew.Slot^slot)&1)==0) return false;
            return true;
        }

        private static int FreeBerth(Quarters room)
        {
            int occupied=0;
            foreach(var g in room.Guests) occupied|=1<<g.Crew.Slot;
            for(int i=0;i<RidgeGangway.Stations;i++)
                if((occupied & (1<<i))==0 && FileClear(room,i)) return i;
            return -1;
        }

        private void PositionRider(Unit ship,Unit crew)
        {
            var point=RidgeGangway.Point(sides[ship.Seat],crew.Slot,crew.WorkTicks,Scale);
            double dx=ship.FaceX,dy=ship.FaceY;
            double length=Math.Sqrt(dx*dx+dy*dy);
            if(length==0) return;
            crew.X=ship.X+(dx*point.Z-dy*point.X)/length;
            crew.Y=ship.Y+(dy*point.Z+dx*point.X)/length;
            crew.FaceX=ship.FaceX;
            crew.FaceY=ship.FaceY;
        }

        private void StartBoarding(Quarters room,Unit crew)
        {
            var ship=room.Host;
            if(Tick<ship.ServiceAt || CrossingGuest(room)!=null) return;
            int slot=FreeBerth(room);
            if(slot<0) { crew.Standby=Standby.NoLane; return; }
            CancelBoarding(crew);
            crew.FiringAt=-1;
            crew.Slot=slot;
            crew.WorkTicks=RidgeGangway.Length(sides[ship.Seat],slot,Scale);
            // RidgeTravel already spent this tick's movement reaching
            // the dry end. Start backing aboard on the next tick.
            crew.ServiceAt=Tick+1;
            PositionRider(ship,crew);
            units.Remove(crew);
            room.Guests.Add(new Guest(crew));
        }

        // Sailing can be ordered at any time. A rider already on the open
        // gate backs to the reserved place before the hull actually moves.
        private void CancelRamp(Unit ship)
        {
            if(ship.Kind!=Hull.Ferry) return;
            foreach(var u in units)
                if(Boarding(u,ship.Id)) CancelBoarding(u);
            var room=ship.Room;
            if(room==null) return;
            foreach(var g in room.Guests)
            {
                g.Manual=g.Automatic=g.Blocked=false;
                g.Crew.State=Work.Idle;
                RidgeStop(g.Crew);
            }
        }

        // A passenger can reverse a transfer or choose the onward march
        // while on the gate. A stowed guest cannot act independently.
        private bool RampOrder(int seat,Directive order)
        {
            if(order.Unit<=0 || order.Action is not (Maneuver.Stop or Maneuver.March or Maneuver.Shelter)) return false;
            foreach(var room in quarters)
            {
                var ship=room.Host;
                if(ship.Seat!=seat || ship.Kind!=Hull.Ferry || ship.Health<=0 || !Ramp(ship,out var shore)) continue;
                var g=CrossingGuest(room);
                if(g==null || g.Crew.Id!=order.Unit || g.Crew.Health<=0) continue;
                var crew=g.Crew;
                if(order.Action==Maneuver.March)
                {
                    var p=shore.Landing;
                    var map=TravelFor(seat);
                    if(!map.Contains(order.X,order.Y) || !RidgeConvoy.Fits(map,crew.Kind,order.X,order.Y) ||
                       FieldRoute(p.X,p.Y,order.X,order.Y,map,crew.Kind,this)==null) return false;
                    crew.TargetX=order.X;
                    crew.TargetY=order.Y;
                    crew.State=Work.Move;
                    crew.Flags=order.Flags;
                    g.Manual=true;
                }
                else
                {
                    bool stop=order.Action==Maneuver.Stop;
                    if(order.Y!=0 || order.X!=(stop?0:ship.Id)) return false;
                    g.Manual=stop && !g.Leaving;
                    crew.State=Work.Idle;
                    RidgeStop(crew);
                }
                crew.Orders=null;
                g.Automatic=g.Blocked=false;
                return true;
            }
            return false;
        }

        private void RampStep(Quarters room)
        {
            var ship=room.Host;
            foreach(var rider in room.Guests)
            {
                if(rider.Crew.WorkTicks==0) PositionRider(ship,rider.Crew);
                rider.Blocked=false;
            }
            var active=CrossingGuest(room);
            if(active==null)
            {
                if(!Ramp(ship,out var shore) || Tick<ship.ServiceAt) return;
                // Tackle the outermost requested berth of a file first.
                // An unrequested passenger never gets dumped ashore to
                // release someone behind an occupied station.
                foreach(var g in room.Guests)
                {
                    if(!g.Leaving) continue;
                    if(!FileClear(room,g.Crew.Slot))
                    {
                        g.Blocked=!FileClear(room,g.Crew.Slot,stationaryOnly:true);
                        continue;
                    }
                    if(active==null || g.Crew.Slot/2>active.Crew.Slot/2) active=g;
                }
                if(active==null) return;
                var p=shore.Landing;
                if(!RidgeOpen(active.Crew,p.X,p.Y)) { active.Blocked=true;return; }
            }
            var crew=active.Crew;
            if(Tick<crew.ServiceAt) return;
            var side=sides[ship.Seat];
            int length=RidgeGangway.Length(side,crew.Slot,Scale);
            int step=(int)(((long)Tick*crew.Speed)/Rate-((long)(Tick-1)*crew.Speed)/Rate);
            int prior=crew.WorkTicks;
            crew.WorkTicks=active.Leaving ? Math.Min(length,prior+step) : Math.Max(0,prior-step);
            PositionRider(ship,crew);
            if(!active.Leaving) return;
            if(!Ramp(ship,out var landing)) { active.Manual=false; return; }
            var lip=landing.Landing;
            // The integer berth and dry socket were both measured from
            // the shore. Adding the full walk to a rounded oblique berth
            // can miss the validated handoff by a millimetre.
            if(crew.WorkTicks==length) (crew.X,crew.Y)=lip;
            if(Conflict(crew,crew.MapX,crew.MapY,false)!=null ||
               crew.WorkTicks==length && !RidgeOpen(crew,lip.X,lip.Y))
            {
                crew.WorkTicks=prior;
                PositionRider(ship,crew);
                active.Blocked=true;
                return;
            }
            if(crew.WorkTicks==length) ReleaseRider(room,active,landing);
        }

        private void ReleaseRider(Quarters room,Guest guest,ShoreSite shore)
        {
            var crew=guest.Crew;
            bool march=crew.State==Work.Move;
            int tx=crew.TargetX,ty=crew.TargetY;
            room.Guests.Remove(guest);
            RidgeApplyStats(crew);
            crew.WorkTicks=crew.ServiceAt=0;
            crew.Slot=-1;
            crew.State=Work.Idle;
            RidgeStop(crew);
            units.Add(crew);
            evacuated[crew.Seat]++;
            room.Departed(Tick);
            if(march)
            {
                if(RidgeRoute(crew,tx,ty)) crew.State=Work.Move;
                else crew.Standby=Standby.NoLane;
                return;
            }

            int gap=Scale.Gap(crew.Kind,crew.Kind);
            foreach(var next in room.Guests)
                gap=Math.Max(gap,Scale.Gap(crew.Kind,next.Crew.Kind));
            var known=TravelFor(crew.Seat);
            bool ClearTo(int along,int across)
            {
                var p=shore.At(-shore.Step-along,across);
                if(!RidgeConvoy.Clear(known,crew.Kind,crew.X,crew.Y,p.X,p.Y) || Assigned(crew,p.X,p.Y)) return false;
                foreach(var other in units)
                {
                    if(other==crew || other.Health<=0 || other.Speed<=0 || RidgeStats.Marine(other.Kind) ||
                       other.Seat!=crew.Seat && !RidgeVisible(crew.Seat,other)) continue;
                    if(RidgeFleet.Obstructs(other.X,other.Y,crew.X,crew.Y,p.X,p.Y,
                       Scale.Gap(crew.Kind,other.Kind))) return false;
                }
                if(!RidgeRoute(crew,p.X,p.Y)) return false;
                crew.State=Work.Move;
                return true;
            }
            int waiting=0;
            foreach(var next in room.Guests) if(next.Leaving) waiting++;
            RidgeGangway.Disperse(gap,waiting,ClearTo);
        }
    }
}
