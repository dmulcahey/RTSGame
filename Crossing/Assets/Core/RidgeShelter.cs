#nullable enable
using System;
using System.Collections.Generic;

namespace Crossing
{
    public static class RidgeShelter
    {
        // A successful exit keeps the room and owner notice for this
        // fixed gameplay interval. Save files store its absolute deadline.
        public const int EvacuationTicks = 60;
        public static bool Post(Hull host) => RidgeStanding.Producer(host) || host==Hull.Procession;
        public static bool CanBoard(Hull guest,Hull host) =>
            RidgeFleet.Weight(guest)>0 && (host==Hull.Ferry || Post(host));

        public static bool ReadyPost(Contact host) =>
            host.Health>0 && host.BuildTicks==0 && Post(host.Kind);

        // Hold suppresses automatic departure. Admin and capture also need
        // the raw threshold, which includes neither a hold nor a rounding step.
        public static bool BelowTrigger(RidgeConfig cfg,int health,int maximum) =>
            (long)health*100 < (long)maximum*cfg.EvacPercent;

        internal static bool AutoExit(RidgeConfig cfg,int health,int maximum,bool hold) =>
            !hold && BelowTrigger(cfg,health,maximum);

        // Departing guests still occupy bunks. At arrival only the guests
        // count, since the arriving crew already reserved its own place.
        internal static int FreeBunks(RidgeConfig cfg,int guests,int inbound) =>
            Math.Max(0,cfg.Bunks-guests-inbound);

        // Only boarding needs a parked Procession. Hold and evacuation
        // stay available on the move. The private report contains work,
        // never the path. March sets Move and parking clears the route.
        internal static bool ParkedForBoarding(Hull kind,Work state,bool onRoute) =>
            kind!=Hull.Procession || Duel.Stationary(state,onRoute);

#if CROSSING_CHECKS
        internal static void CheckBoardingReport(Hull kind,Work state,bool onRoute)
        {
            if(ParkedForBoarding(kind,state,onRoute)!=ParkedForBoarding(kind,state,false))
                throw new InvalidOperationException("Idle Procession still has a route at publication.");
        }
#endif

        private static bool Accepting(DuelView view,Contact host) =>
            host.Seat==view.Seat && ReadyPost(host) && ParkedForBoarding(host.Kind,host.State,false) &&
            !AutoExit(view.Config,host.Health,host.Maximum,host.HoldPost);

        // A planner or panel that has already counted this private report
        // can quote the same capacity without walking its rows a second time.
        public static int Available(DuelView view,Contact host,int guests,int inbound) =>
            Accepting(view,host) ? FreeBunks(view.Config,guests,inbound) : 0;

        public static int Available(DuelView view,Contact host)
        {
            if(!Accepting(view,host)) return 0;
            int guests=0,inbound=0;
            foreach(var r in view.Residents) if(r.Host==host.Id) guests++;
            foreach(var u in view.Units) if(u.Seat==view.Seat && u.BoardingId==host.Id) inbound++;
            return FreeBunks(view.Config,guests,inbound);
        }

        public static bool ProvidesCover(Hull kind, Side faction, CampusReport works) =>
            RidgeStanding.Armed(kind) || kind==Hull.Worker && works.LinkedCivic(faction) && works.Arrears==0;

        // Protection affects the post, never a passenger's damage or sight.
        public static int Reduction(int guards, RidgeConfig cfg) =>
            (int)Math.Min(50L, (long)Math.Max(0, guards) * cfg.CoverPerGuard);
    }

    public sealed partial class Duel
    {
        // As in the rescue drill, store the same crew through arrival and exit.
        // Unlike the drill, a Ridge site has actual traffic on its doors. Only
        // deployed units belong in sight, fire, movement and work iteration.
        private sealed class Guest
        {
            internal readonly Unit Crew;
            internal bool Manual, Automatic, Blocked;
            internal Guest(Unit crew) { Crew = crew; }
            internal bool Leaving => Manual || Automatic;
        }

        private sealed class Quarters
        {
            internal readonly Unit Host;
            internal readonly List<Guest> Guests = new List<Guest>();
            internal bool Hold;
            internal int NoticeUntil;
            internal void Departed(int tick) => NoticeUntil=tick+RidgeShelter.EvacuationTicks;
            internal Quarters(Unit host)
            {
                if(host.Room!=null) throw new System.IO.InvalidDataException("Duplicate shelter host.");
                Host=host;
                host.Room=this;
            }
        }

        private readonly List<Quarters> quarters = new List<Quarters>();
        private readonly int[] evacuated, lostCrew;

        private int HousedCount(int seat, Hull? kind = null,SurveyCost? cost=null)
        {
            int total = 0;
            foreach (var q in quarters)
            {
                if(cost!=null) cost.Rooms++;
                if (q.Host.Seat != seat || q.Host.Health<=0) continue;
                if(cost!=null) cost.GuestChecks+=q.Guests.Count;
                foreach (var g in q.Guests)
                    if (kind == null || g.Crew.Kind == kind) total++;
            }
            return total;
        }

        private void ShelterRetune()
        {
            foreach (var q in quarters)
                foreach (var g in q.Guests) RidgeApplyStats(g.Crew);
        }

        private void CloseRoom(int index)
        {
            quarters[index].Host.Room=null;
            quarters.RemoveAt(index);
        }

        private int PostDamage(Unit target, int incoming)
        {
            if (incoming <= 1 || !RidgeShelter.Post(target.Kind)) return incoming;
            var q = target.Room;
            if (q == null || !q.Hold) return incoming;
            int guards = 0;
            foreach (var g in q.Guests)
                if (RidgeShelter.ProvidesCover(g.Crew.Kind, sides[target.Seat], works[target.Seat])) guards++;
            int reduction = RidgeShelter.Reduction(guards, Config);
            return Math.Max(1, (int)(((long)incoming * (100 - reduction) + 50) / 100));
        }

        private static bool ParkedForBoarding(Unit host) =>
            RidgeShelter.ParkedForBoarding(host.Kind,host.State,host.Path?.Count>0);

        private bool AutoExit(Unit host) =>
            RidgeShelter.AutoExit(Config,host.Health,host.Maximum,host.Room?.Hold==true);

        private static bool Boarding(Unit u, int host) =>
            u.State == Work.Board && u.Receiver == host;

        private static int PassengerLoad(Quarters? q)
        {
            int load=0;
            if(q!=null) foreach(var g in q.Guests) load+=RidgeFleet.Weight(g.Crew.Kind);
            return load;
        }

        private bool Ramp(Unit host,out ShoreSite shore)
        {
            shore=default;
            return host.Kind==Hull.Ferry && Stationary(host) &&
                RidgeFleet.TryRamp(TravelFor(host.Seat),host.MapX,host.MapY,out shore);
        }

        // Incoming passengers reserve weight, not a place on the map.
        // Everyone uses the same lip in turn at ordinary walking speed.
        private bool BoardFerry(Unit crew,Unit ship)
        {
            if(!Ramp(ship,out var shore)) return false;
            if(Boarding(crew,ship.Id)) return true;
            int load=PassengerLoad(ship.Room)+RidgeFleet.Weight(crew.Kind);
            foreach(var u in units)
                if(Boarding(u,ship.Id)) load+=RidgeFleet.Weight(u.Kind);
            var p=shore.Landing;
            if(load>Config.FerryCapacity || !RidgeRoute(crew,p.X,p.Y)) return false;
            ReleaseTask(crew);
            crew.State=Work.Board;crew.Receiver=ship.Id;crew.Slot=0;
            crew.Duty=Duty.Off;crew.Standby=Standby.Ready;
            if(layout.WorldScale && (Math.Sign(ship.FaceX)!=-shore.DX || Math.Sign(ship.FaceY)!=-shore.DY))
                ship.ServiceAt=Tick+RidgeGangway.OpenTicks;
            SetHull(ship,-shore.DX,-shore.DY);
            return true;
        }

        private static void CancelBoarding(Unit u)
        {
            RidgeStop(u);
            u.Receiver = u.Slot = -1;
            u.State = Work.Idle;
            u.Standby = Standby.Ready;
        }

        // Reserve a door by friendly destination only. A hidden enemy near
        // a gate cannot change order acceptance. Normal traffic handles it.
        private bool ApproachDoor(Unit crew, Unit host, int avoid = -1)
        {
            int slot = -1;
            double best = double.PositiveInfinity;
            var known=TravelFor(crew.Seat);
            for (int i = 0; i < SiteExitCount; i++)
            {
                if (i == avoid) continue;
                var p = SiteExit(host,i,crew.Kind);
                double d = Distance2(crew, p.X, p.Y);
                // The stationary host's own destination is its centre, not
                // a second crew competing for a place by its side.
                if (d >= best || Assigned(crew,p.X,p.Y,layout.WorldScale ? host : null) ||
                    known.Blocked(p.X,p.Y)) continue;
                if (layout.FreePlacement)
                {
                    var route=FieldRoute(crew,p.X,p.Y);
                    if(route==null) continue;
                    double length=RidgeStanding.RouteLength(crew.X,crew.Y,route);
                    d=length*length;
                    if(d>=best) continue;
                }
                best = d;
                slot = i;
            }
            if (slot < 0) return false;
            var door = SiteExit(host,slot,crew.Kind);
            if (!RidgeRoute(crew, door.X, door.Y)) return false;
            ReleaseTask(crew);
            crew.State = Work.Board;
            crew.Receiver = host.Id;
            crew.Slot = slot;
            crew.Duty = Duty.Off;
            crew.Standby = Standby.Ready;
            return true;
        }

        // RidgeOrder has already authenticated the actor, its owner and state.
        private bool ShelterOrder(Unit u, Directive o)
        {
            if (o.Y != 0) return false;
            if (o.Action == Maneuver.Shelter)
            {
                if (RidgeFleet.Weight(u.Kind)==0) return false;
                var host = Find(o.X);
                if (host == null || host.Seat != u.Seat || host.Health <= 0 ||
                    host.BuildTicks != 0) return false;
                if(host.Kind==Hull.Ferry) return BoardFerry(u,host);
                if(!RidgeShelter.Post(host.Kind) || !ParkedForBoarding(host)) return false;
                if (AutoExit(host)) return false;
                if (Boarding(u, host.Id)) return true;
                int inbound = 0;
                foreach (var other in units)
                    if (Boarding(other, host.Id)) inbound++;
                return RidgeShelter.FreeBunks(Config,host.Room?.Guests.Count ?? 0,inbound)>0 &&
                    ApproachDoor(u, host);
            }

            if(u.Kind==Hull.Ferry)
            {
                if(o.Action!=Maneuver.Evacuate || !Ramp(u,out _)) return false;
            }
            else if (!RidgeShelter.Post(u.Kind)) return false;
            var q = u.Room;
            if (o.Action == Maneuver.HoldPost)
            {
                if ((uint)o.X > 1) return false;
                if (q == null) quarters.Add(q = new Quarters(u));
                q.Hold = o.X == 1;
                if (q.Hold)
                {
                    // Hold cancels automatic departure only. An explicit
                    // instruction to extract a specific crew still stands.
                    foreach (var g in q.Guests)
                    {
                        g.Automatic = false;
                        if (!g.Manual) g.Blocked = false;
                    }
                }
                return true;
            }

            if (o.Action != Maneuver.Evacuate || o.X < 0) return false;
            bool found = false;
            if (q != null)
                foreach (var g in q.Guests)
                    if (o.X == 0 || g.Crew.Id == o.X)
                    {
                        g.Manual = true;
                        found = true;
                    }
            if (o.X == 0)
                foreach (var incoming in units)
                    if (Boarding(incoming, u.Id))
                    {
                        CancelBoarding(incoming);
                        found = true;
                    }
            return found;
        }

        private void Admit(Unit crew)
        {
            var host = Find(crew.Receiver);
            if (host == null || host.Health <= 0 || host.BuildTicks != 0 || host.Seat != crew.Seat ||
                !RidgeShelter.CanBoard(crew.Kind,host.Kind) || !ParkedForBoarding(host) || (uint)crew.Slot >= SiteExitCount)
            {
                CancelBoarding(crew);
                return;
            }
            var q = host.Room;
            bool ship=host.Kind==Hull.Ferry;
            (int X,int Y) p;
            if(ship)
            {
                if(!Ramp(host,out var shore) || PassengerLoad(q)+RidgeFleet.Weight(crew.Kind)>Config.FerryCapacity ||
                    (crew.TargetX,crew.TargetY)!=shore.Landing)
                { CancelBoarding(crew);return; }
                p=shore.Landing;
            }
            else if (AutoExit(host) || RidgeShelter.FreeBunks(Config,q?.Guests.Count ?? 0,0)==0)
            {
                CancelBoarding(crew);
                return;
            }
            else p=SiteExit(host,crew.Slot,crew.Kind);
            if (crew.Path?.Count > 0)
            {
                if (crew.Stalled >= Rate)
                {
                    crew.Standby = Standby.Stalled;
                    if (!ship && crew.ServiceAt <= Tick)
                    {
                        crew.ServiceAt = Tick + Rate;
                        ApproachDoor(crew, host, crew.Slot);
                    }
                }
                else crew.Standby = Standby.Ready;
                return;
            }
            // A cleared route or an intervening stop is never an arrival.
            if (Distance2(crew, p.X, p.Y) > 1)
            {
                CancelBoarding(crew);
                return;
            }
            if (q == null) quarters.Add(q = new Quarters(host));
            if(ship && layout.WorldScale)
            {
                StartBoarding(q,crew);
                return;
            }
            CancelBoarding(crew);
            crew.FiringAt = -1;
            units.Remove(crew);
            q.Guests.Add(new Guest(crew));
        }

        private bool TryLeave(Quarters q, Unit crew)
        {
            bool ship=q.Host.Kind==Hull.Ferry;
            ShoreSite landing=default;
            (int X,int Y) p;
            if(ship)
            {
                if(!Ramp(q.Host,out landing)) return false;
                p=landing.Landing;
                if(!RidgeOpen(crew,p.X,p.Y)) return false;
            }
            else if(!ReleaseDoor(q.Host,crew,crew.Kind,false,out p)) return false;
            RidgeApplyStats(crew);
            crew.X = p.X;
            crew.Y = p.Y;
            RidgeStop(crew);
            units.Add(crew);
            // Clear one footprint beyond the actual side used, at normal
            // speed. A resident never takes on a production rally or job.
            var site=ship || !layout.FreePlacement ? default : SiteOf(q.Host);
            bool vertical=ship ? landing.DY!=0 : layout.FreePlacement && Math.Abs(p.Y-q.Host.Y)>site.HalfY;
            int direction=vertical ? Math.Sign(p.Y-q.Host.Y) : Math.Sign(p.X-q.Host.X);
            if (layout.WorldScale && !ship)
            {
                var local=site.ToLocal(p.X,p.Y);
                vertical=Math.Abs(local.Y)-site.LocalHalfY>Math.Abs(local.X)-site.LocalHalfX;
                direction=Math.Sign(vertical ? local.Y : local.X);
            }
            var known=TravelFor(crew.Seat);
            bool ClearTo(int forward,int across)
            {
                int dx=vertical ? across : direction*forward;
                int dy=vertical ? direction*forward : across;
                if (layout.WorldScale && !ship)
                {
                    var shift=site.ToWorld(dx,dy);
                    dx=shift.X-site.X;
                    dy=shift.Y-site.Y;
                }
                int x=p.X+dx,y=p.Y+dy;
                return RidgeConvoy.Clear(known,crew.Kind,p.X,p.Y,x,y) &&
                    !Assigned(crew,x,y,layout.WorldScale ? q.Host : null) &&
                    (ship || !Threat(crew.Seat,x,y)) && RidgeRoute(crew,x,y);
            }
            // The next guest may be a second Heavy. Clear its real gap,
            // including the millimetre lost when the vector is rotated.
            int distance=(layout.WorldScale ? Scale.Gap(crew.Kind,Hull.Heavy) : MixedGap)+1;
            int diagonal = (int)Math.Ceiling(distance / Math.Sqrt(2));
            if (ClearTo(distance,0) || ClearTo(diagonal,diagonal) ||
                ClearTo(diagonal,-diagonal)) crew.State = Work.Move;
            evacuated[crew.Seat]++;
            q.Departed(Tick);
            return true;
        }

        // After the entire volley and before production. Even a pending
        // evacuation cannot outrun lethal fire or release a casualty twice.
        private void ShelterStep()
        {
#if CROSSING_CHECKS
            if(dueWork.Scan)
            {
                for(int i=units.Count-1;i>=0;i--)
                {
                    DueVisit(RidgePhase.Shelter);
                    if(units[i].State==Work.Board) Admit(units[i]);
                }
            }
            else
#endif
            {
                var incoming=dueWork.Select(this,RidgePhase.Shelter);
                for(int i=incoming.Previous();i>=0;i=incoming.Previous())
                {
                    DueVisit(RidgePhase.Shelter);
                    var actor=units[i];
                    if(actor.State==Work.Board) Admit(actor);
                }
            }
            for (int i = quarters.Count - 1; i >= 0; i--)
            {
                var q = quarters[i];
                if (q.Host.Health <= 0 || Find(q.Host.Id) != q.Host)
                {
                    foreach(var g in q.Guests) CrewLost(g.Crew);
                    lostCrew[q.Host.Seat] += q.Guests.Count;
                    CloseRoom(i);
                    continue;
                }
                if(layout.WorldScale && q.Host.Kind==Hull.Ferry)
                {
                    RampStep(q);
                    if(q.Guests.Count==0 && Tick>=q.NoticeUntil) CloseRoom(i);
                    continue;
                }
                bool danger = q.Host.Kind!=Hull.Ferry && AutoExit(q.Host);
                for (int j = 0; j < q.Guests.Count;)
                {
                    var g = q.Guests[j];
                    if (danger) g.Automatic = true;
                    if (g.Leaving && TryLeave(q, g.Crew))
                    {
                        q.Guests.RemoveAt(j);
                        continue;
                    }
                    g.Blocked = g.Leaving;
                    j++;
                }
                if (!q.Hold && q.Guests.Count == 0 && Tick >= q.NoticeUntil) CloseRoom(i);
            }
        }

        // Boarding and exit flags belong to the owner view. Set them once
        // before Full and the private lens share that row.
        private void DescribeShelter(Unit actor,ref Contact.OwnerValues c)
        {
#if CROSSING_CHECKS
            if(actor.Kind==Hull.Procession)
                RidgeShelter.CheckBoardingReport(actor.Kind,c.State,actor.Path?.Count>0);
#endif
            if(actor.State==Work.Board) c.BoardingId=actor.Receiver;
            if(actor.Room is not Quarters q) return;
            c.HoldPost=q.Hold;
            c.Evacuating=Tick<q.NoticeUntil;
            foreach(var guest in q.Guests)
            {
                c.BlockedExit|=guest.Blocked;
                c.Evacuating|=guest.Leaving;
            }
        }

        private Resident[] ShelterRows(int seat,bool all,SurveyCost? cost=null)
        {
            int count=HousedCount(seat,cost:cost);
            if(all)
                for(int owner=0;owner<SeatCount;owner++)
                    if(owner!=seat) count+=HousedCount(owner,cost:cost);
            if(count==0) return Array.Empty<Resident>();
            var rows=new Resident[count];
            int index = 0;
            // Residents follow report order, even if hosts filled in reverse.
            System.Collections.Generic.IReadOnlyList<Unit> hosts=all ? units : units.ForSeat(seat).Actors;
            for(int i=0;i<hosts.Count;i++)
            {
                if(cost!=null) cost.Hosts++;
                var c=hosts[i];
                if(!(RidgeShelter.Post(c.Kind) || c.Kind==Hull.Ferry) || c.Room is not Quarters q || q.Host.Health<=0) continue;
                foreach(var g in q.Guests)
                {
                    var p = g.Crew;
                    if(cost!=null) cost.Residents++;
                    rows[index++] = new Resident
                    {
                        Id = p.Id, Kind = p.Kind, Host = c.Id, Veteran = p.Veteran, Crew=CrewStatus(p),
                        DeckSlot = layout.WorldScale && c.Kind==Hull.Ferry ? p.Slot+1 : 0,
                        Ramp = layout.WorldScale && c.Kind==Hull.Ferry ? p.WorkTicks : 0,
                        Health = p.Health, Maximum = p.Maximum, Leaving = g.Leaving
                    };
                }
            }
            return rows;
        }
    }
}
