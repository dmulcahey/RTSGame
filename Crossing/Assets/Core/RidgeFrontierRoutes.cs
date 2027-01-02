#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using static Crossing.RidgeLayout;

namespace Crossing
{
    // Reconstruct legal point visibility from one seat, including an empty
    // site. A hidden scout still requires the separate detection check.
    public static class RidgeVision
    {
        // The same authorized sources feed exact point tests and the fog
        // texture. A second report on this tick can change any of them.
        public readonly struct Source
        {
            public readonly int Id,X,Y,Radius;
            public readonly bool Elevated,Deployed;

            // Hull is a byte. Its variants across four phases fit in the
            // padding beside the two flags. Zero denotes a fixed source or
            // a contact with no disclosure of the owner's optics.
            private readonly ushort sensor;
            internal Source(int id,int x,int y,int radius)
            {
                Id=id; X=x; Y=y; Radius=radius;
                Elevated=Deployed=false;
                sensor=0;
            }

            internal Source(int id,int x,int y,RidgeAdvance.Sensor? sensor,bool deployed=false)
            {
                Id=id; X=x; Y=y; Radius=sensor?.Radius ?? 0;
                Elevated=true; Deployed=deployed;
                this.sensor=sensor==null ? (ushort)0 : checked((ushort)(sensor.Key+1));
            }

            public RidgeTactics.SightRange Range(RidgeConfig rules) =>
                sensor!=0 && rules.BoundSensor(sensor-1) is { } row && row.Radius==Radius ? row.Range :
                new RidgeTactics.SightRange(rules,Radius,Elevated);

            public bool Covers(DuelView view,int x,int y)
            {
                long dx=x-X,dy=y-Y;
                var range=Range(view.Config);
                return range.Contains(view.Layout,X,Y,x,y,dx*dx+dy*dy) &&
                    view.Layout.FireLine(X,Y,x,y);
            }
        }

        public ref struct Observers
        {
            private readonly DuelView view;
            private int cursor;
            public Observers(DuelView view) { this.view=view; cursor=0; }

            // One possible eye per authorized contact, one workshop and
            // at most one signal per surveyed station. Shared occupations
            // are one eye. Feature keys stay distinct from positive actor IDs.
            internal static int Capacity(int contacts) => checked(contacts+1+RidgeMap.MaxHomelands);

            internal int Fill(Span<Source> rows)
            {
                int count=0;
                while(Next(out var source)) rows[count++]=source;
                return count;
            }

            public bool Next(out Source source)
            {
                var units=view.Units;
                while(cursor<units.Length)
                {
                    var u=units[cursor++];
                    if((view.SightMask & (1<<u.Seat))==0 || u.Health<=0 || u.BuildTicks!=0) continue;
                    source=new Source(u.Id,u.X,u.Y,RidgeAdvance.Observe(view,u),
                        u.Kind==Hull.Scout && u.Detail.Deployed);
                    return true;
                }
                if(cursor==units.Length)
                {
                    cursor++;
                    int radius=RidgeActions.ShopVision(view.Own,view.HomeWorks,view.Config,view.Tick);
                    if(radius>0)
                    {
                        var p=view.HomeWorks.Point(view.Layout,view.Seat);
                        source=new Source(0,p.X,p.Y,radius);
                        return true;
                    }
                }
                while(cursor-units.Length-1<view.Layout.Homelands.Length)
                {
                    int id=RidgeFeature.WoodLimit+(cursor++-units.Length-1);
                    if(id>=view.Features.Length) break;
                    var signal=view.Features[id];
                    if(!signal.Seen || !signal.RelaySight || signal.Health<=0) continue;
                    var point=view.Layout.ServicePoint(id);
                    source=new Source(-id,point.X,point.Y,
                        RidgeTactics.Ambient(view.Config,view.Tick,view.Config.RelaySight));
                    return true;
                }
                source=default;
                return false;
            }
        }

        public static bool Current(DuelView view,int x,int y)
        {
            if(!view.Config.Fog) return true;
            var observers=new Observers(view);
            while(observers.Next(out var source))
                if(source.Covers(view,x,y)) return true;
            return false;
        }
    }

    public sealed partial class RidgeMap
    {
        // A remote dock crew can reconsider four worker pickups per plan.
        // An industrial rig can test every face of each seam. Keep those
        // two working sets separate on the seat's immutable map. Eviction
        // only costs another search. A new foundation, scale, cleared stand
        // or passage gets a new map. Never retain a live order or a path.
        private const int RecentPickups=4;
        private sealed class FailedPickup
        {
            internal readonly (Hull Kind,int Heading,double X,double Y,int TX,int TY) Trip;
            internal FailedPickup((Hull,int,double,double,int,int) trip)=>Trip=trip;
        }
        private FailedPickup?[]? failedPickups,failedFaces;
        private int pickupCursor,faceCursor;
        partial void PickupMiss(bool reused);

        // Only an exact static failure can be reused. Traffic, stand
        // reservations, threats and access rules remain with the caller.
        internal Stack<(int X,int Y)>? PickupApproach(Duel? game,Hull kind,double x,double y,
            int tx,int ty,int heading=-1) => PickupLeg(game,kind,x,y,tx,ty,heading).AsStack();

        internal Battlefield.Leg PickupLeg(Duel? game,Hull kind,double x,double y,int tx,int ty,int heading=-1)
        {
            var trip=(kind,heading,x,y,tx,ty);
            bool worker=kind==Hull.Worker;
            ref var owner=ref (worker ? ref failedPickups : ref failedFaces);
            var slots=Volatile.Read(ref owner);
            if(slots!=null)
                for(int i=0;i<slots.Length;i++)
                    if(Volatile.Read(ref slots[i]) is { } miss && miss.Trip==trip)
                    {
                        PickupMiss(true);
                        return default;
                    }
            var leg=RidgeConvoy.PlanLeg(game,this,kind,x,y,tx,ty,heading:heading);
            if(leg.Resolution==Battlefield.RouteResolution.Found) return leg;
            PickupMiss(false);
            if(leg.Resolution==Battlefield.RouteResolution.Incomplete) return leg;

            // Reports can be read concurrently. Publish the whole key at once.
            slots??=PublishGeometry(ref owner,new FailedPickup?[worker ? RecentPickups : RecentPickups*RidgeSite.Faces]);
            int next=worker ? Interlocked.Increment(ref pickupCursor) : Interlocked.Increment(ref faceCursor);
            int slot=(int)(unchecked((uint)next)%slots.Length);
            Volatile.Write(ref slots[slot],new FailedPickup(trip));
            return leg;
        }
    }

    // Public route geometry plus the reporting seat's weapon sightings only.
    // A disclosed firing position can close a route anywhere in the survey.
    // Keep terrain, turning points and live traffic in the ordinary solver.
    internal static class FrontierCampus
    {
        internal const int ReactionSeconds=2;
        internal static bool Applies(double x,double y,int tx,int ty) => x!=tx || y!=ty;

        // The route solver consumes the same terrain and threat
        // selection from an authorized report or directly from the host.
        internal readonly struct Survey
        {
            internal readonly RidgeMap Layout;
            internal readonly RidgeConfig Config;
            internal readonly int Hostiles;
            internal readonly DuelView.ContactList Units;
            internal Survey(RidgeMap layout,RidgeConfig config,int hostiles,DuelView.ContactList units)
            { Layout=layout; Config=config; Hostiles=hostiles; Units=units; }
            internal Survey(DuelView v):this(v.Layout,v.Config,v.HostileMask,v.Units) { }
            internal bool Safe(int speed,double x,double y,RouteSteps path) =>
                FrontierCampus.Safe(Layout,Config,Hostiles,Units,speed,x,y,path);
        }

        internal static bool Safe(DuelView view,int speed,double x,double y,Stack<(int X,int Y)> path) =>
            new Survey(view).Safe(speed,x,y,path);

        internal static bool Safe(RidgeMap layout,RidgeConfig config,int hostiles,DuelView.ContactList contacts,
            int speed,double x,double y,RouteSteps path,Duel? harvest=null) =>
            Threat(layout,config,hostiles,contacts,speed,x,y,path,harvest)==null;

        private static int Reach(RidgeConfig config,Contact enemy,int speed) =>
            config.Range(enemy.Kind)+speed*ReactionSeconds;

        private static Contact? Threat(RidgeMap layout,RidgeConfig config,int hostiles,DuelView.ContactList contacts,
            int speed,double x,double y,RouteSteps path,Duel? harvest)
        {
            foreach(var p in path)
            {
                double dx=p.X-x,dy=p.Y-y;
                foreach(var enemy in contacts)
                {
                    if((hostiles & (1<<enemy.Seat))==0 || enemy.BuildTicks!=0 || enemy.Health<=0 ||
                        config.Damage(enemy.Kind)<=0) continue;
                    double a=enemy.X-x,b=enemy.Y-y;
                    double fraction=Math.Clamp((a*dx+b*dy)/Math.Max(1,dx*dx+dy*dy),0,1);
                    int px=(int)Math.Round(x+fraction*dx),py=(int)Math.Round(y+fraction*dy);
                    // The shared threat cut deliberately has no faction.
                    // Industrial trips retain the firing body used by their
                    // seat preview without mutating a borrowed contact.
                    var line=RidgeTargeting.PointLine(enemy,px,py,harvest?.RuleSide(enemy.Seat));
                    if(line.Within(layout,Reach(config,enemy,speed))) return enemy;
                }
                x=p.X; y=p.Y;
            }
            return null;
        }

        internal static Stack<(int X,int Y)>? TryPlan(DuelView view,Contact worker,(int X,int Y) goal) =>
            Plan(view,worker.Speed,worker.X,worker.Y,goal.X,goal.Y);

        internal static Stack<(int X,int Y)>? Plan(DuelView view,int speed,double x,double y,int tx,int ty) =>
            Plan(new Survey(view),speed,x,y,tx,ty);

        internal static Stack<(int X,int Y)>? Plan(Survey view,int speed,double x,double y,int tx,int ty,
            List<(int L,int T,int R,int B)>? traffic=null,Duel? game=null)
        {
            var board=view.Layout;
            // Use the worker's swept footprint on the initial leg and every
            // detour. A bare survey route can graze a tree or rock that
            // physical movement rejects, leaving the load stuck in place.
            // Traffic and every live threat retry are outside the static cut.
            var leg=traffic==null ? board.PickupLeg(game,Hull.Worker,x,y,tx,ty) :
                RidgeConvoy.PlanLeg(game,board,Hull.Worker,x,y,tx,ty,traffic);
            return AvoidThreats(view,speed,x,y,tx,ty,leg,traffic,game).AsStack();
        }

        // A receiving stand can reuse a failed terrain search. No disclosed
        // weapon, including one that blocks the origin, is a terrain miss.
        // Unreachable here covers the present weapons and traffic. A detour
        // search that stopped early remains Incomplete.
        internal static Battlefield.Leg AvoidThreats(Survey view,int speed,double x,double y,int tx,int ty,
            Battlefield.Leg leg,List<(int L,int T,int R,int B)>? traffic=null,Duel? game=null)
        {
            var board=view.Layout;
            List<(int L,int T,int R,int B)>? blocked=null;
            while(true)
            {
                var path=leg.AsStack();
                if(path==null) return leg;
                if(Threat(board,view.Config,view.Hostiles,view.Units,speed,x,y,path,null) is not { } gun)
                    return new Battlefield.Leg(path);
                // Only a weapon that actually threatens this polyline contributes
                // a temporary exclusion. Recheck the alternative against every
                // disclosed weapon. Never alter the caller's traffic snapshot.
                int reach=Reach(view.Config,gun,speed);
                if(RidgeTargeting.Within(board,gun,(int)Math.Round(x),(int)Math.Round(y),reach) ||
                    RidgeTargeting.Within(board,gun,tx,ty,reach)) return default;
                int r=reach+RidgeBody.Bound(gun.Kind,gun.Scale);
                var bounds=(gun.X-r,gun.Y-r,gun.X+r,gun.Y+r);
                blocked??=traffic==null ? new List<(int,int,int,int)>() : new List<(int,int,int,int)>(traffic);
                // Each retry removes at least one new firing envelope. No
                // stationary weapon can force an unbounded replanning loop.
                if(blocked.Contains(bounds)) return default;
                blocked.Add(bounds);
                leg=RidgeConvoy.PlanLeg(game,board,Hull.Worker,x,y,tx,ty,blocked);
            }
        }
    }

    public sealed partial class Duel
    {
        // Each seat retains only its own disclosed weapons in roster order.
        // These arrays never change behind a route solver that borrowed one.
        // The road map, worker speed and parked traffic belong to each request.
        private readonly struct WeaponProjection
        {
            private readonly SensorStamp sensors;
            private readonly ulong concealment, signals;
            private readonly ulong? economy;
            private readonly int viewer, sight, hostile;
            internal readonly Contact[] Units;

            internal WeaponProjection(Duel game,int seat,Contact[] contacts)
            {
                sensors=new SensorStamp(game);
                concealment=game.dependencies.Concealment;
                signals=game.units.SignalVersion;
                economy=game.Phase==RidgePhase.Economy ? game.units.Hot.KnowledgeVersion : null;
                viewer=seat;
                sight=game.SightMask(seat);
                hostile=game.HostileMask(seat);
                Units=contacts;
            }

            internal bool Matches(Duel game,int seat) => viewer==seat && sensors.Matches(game) &&
                concealment==game.dependencies.Concealment && signals==game.units.SignalVersion &&
                sight==game.SightMask(seat) && hostile==game.HostileMask(seat) &&
                (game.Phase==RidgePhase.Economy ? economy==game.units.Hot.KnowledgeVersion : !economy.HasValue);
        }

        partial void BuiltNorthWeapons(int seat);

        // Movement is committed in live roster order (rotated at the first
        // mover). Queue only changes since the first request in this pass.
        // A seat consumes its own suffix when it next needs a survey.
        private readonly struct NorthShift
        {
            internal readonly int Index, X, Y;
            internal readonly bool Observer;
            internal NorthShift(int index,int x,int y,bool observer)
            { Index=index; X=x; Y=y; Observer=observer; }
        }

        private sealed partial class CandidateGrid
        {
            private int[] touchedCells=Array.Empty<int>();
            private int touched;

            internal void BeginNorth(Duel game)
            {
                // Use a fresh centre-only graph. A previous pass may have
                // appended conservative extra entries to the static ranges.
                indexedOrigins=-1;
                BuildSensors(game,null);
                if(touchedCells.Length<width*height) touchedCells=new int[width*height];
            }

            internal void PublishOrigin(int index,int x,int y)
            {
                int a=Column(x),b=Row(y);
                if(a!=Column(sensorX[index]) || b!=Row(sensorY[index])) Mark(index,a,b,a,b);
                // An old cell can only nominate a candidate. Exact checks
                // read these current coordinates and the live actor.
                sensorX[index]=x;
                sensorY[index]=y;
                indexedOrigins=-1;
            }

            // Collect each touched cell once even for a formation. Both
            // outgoing and incoming fields can change disclosure. Include a
            // rotated target's full extent around the maximum elevated sight.
            internal Span<uint> NorthChanges(Duel game,int seat,List<NorthShift> shifts,int start,int rim)
            {
                Span<uint> rows=Selection();
                rows.Slice(0,roots==0 ? summary : roots).Clear();
                if(touched==int.MaxValue)
                {
                    Array.Clear(touchedCells,0,touchedCells.Length);
                    touched=0;
                }
                ++touched;
                for(int i=start;i<shifts.Count;i++)
                {
                    var move=shifts[i];
                    int index=move.Index;
                    var u=game.units[index];
                    if(game.Hostile(seat,u.Seat)) Include(rows,index>>5,1u<<(index&31));
                    if(!move.Observer || !game.Config.Fog || !game.CanSeeThrough(seat,u.Seat) || sensorKeys[index]<0)
                        continue;
                    int reach=game.Config.SensorAt(sensorKeys[index]).Range.Limit+rim;
                    int x=sensorX[index],y=sensorY[index];
                    int first=Row(Math.Min(y,move.Y)-reach),last=Row(Math.Max(y,move.Y)+reach);
                    int a=Column(Math.Min(x,move.X)-reach),b=Column(Math.Max(x,move.X)+reach);
                    for(int r=first;r<=last;r++)
                    for(int c=a;c<=b;c++)
                    {
                        int cell=r*width+c;
                        if(touchedCells[cell]==touched) continue;
                        touchedCells[cell]=touched;
                        ReadCells(rows,heads,width,c,r,c,r);
                    }
                }
                return rows;
            }
        }

        private sealed class NorthTravel
        {
            private readonly List<NorthShift> shifts=new();
            private readonly NorthView?[] readers;
            private SensorStamp sensors;
            private ulong initial,through,signals;
            private bool active;

            internal NorthTravel(int count) => readers=new NorthView?[count];

            internal void End()
            {
                if(!active) return;
                active=false;
                shifts.Clear();
                foreach(var reader in readers) reader?.Reset();
            }

            internal void Commit(Duel game,int index,Unit actor,double x,double y,ulong before,bool scan)
            {
                if(!active) return;
                // Never silently absorb a write by a different actor, an
                // editor change or an extra pose update during this move.
                ulong expected=before+(actor.X!=x ? 1UL : 0UL)+(actor.Y!=y ? 1UL : 0UL);
                if(through!=before || expected!=game.units.Hot.PositionVersion ||
                    !sensors.Matches(game,initial) || signals!=game.units.SignalVersion)
                {
                    End();
                    return;
                }
                through=expected;
                int ox=Round(x),oy=Round(y),nx=actor.MapX,ny=actor.MapY;
                bool moved=ox!=nx || oy!=ny;
                if(moved) game.focusOrigins!.PublishOrigin(index,nx,ny);
                // A submillimetre move can still rotate an armed hull.
                if(moved || scan || game.Config.Damage(actor.Kind)>0)
                    shifts.Add(new NorthShift(index,ox,oy,moved || scan));
            }

            internal Contact[] Read(Duel game,int seat)
            {
                var grid=game.focusOrigins??=new CandidateGrid();
                if(!active || through!=game.units.Hot.PositionVersion ||
                    !sensors.Matches(game,initial) || signals!=game.units.SignalVersion)
                {
                    End();
                    grid.BeginNorth(game);
                    game.BuiltNorthOrigins();
                    sensors=new SensorStamp(game);
                    initial=through=game.units.Hot.PositionVersion;
                    signals=game.units.SignalVersion;
                    active=true;
                }
                var reader=readers[seat]??=new NorthView();
                return reader.Read(game,seat,grid,shifts);
            }
        }

        // Keep the sorted row numbers alongside the immutable disclosed
        // contacts. A changed weapon never mutates a prior survey. When the
        // selected contacts are unchanged the original array is reused.
        private sealed class NorthView
        {
            private List<int> indices=new(), next=new();
            private readonly List<Contact> pending=new();
            private Contact[]? published;
            // The candidate list and the observer query must never alias.
            // This seat alone owns its observer scratch until the pass ends.
            private readonly PhaseColumn<uint> observers=new(ColumnUse.Threats,bits:true);
            private int through, rim;

            internal void Reset()
            {
                published=null;
                through=rim=0;
                indices.Clear();
                next.Clear();
                pending.Clear();
            }

            internal void Include(int index,Contact? contact,int radius)
            {
                rim=Math.Max(rim,radius);
                if(contact!=null) indices.Add(index);
            }

            internal Contact[] Read(Duel game,int seat,CandidateGrid grid,List<NorthShift> shifts)
            {
                if(published==null)
                {
                    published=game.NorthWeapons(seat,grid,this);
                    through=shifts.Count;
                }
                if(through==shifts.Count) return published;
                var rows=grid.NorthChanges(game,seat,shifts,through,rim);
                var changed=new CandidateRows(rows,game.units.Count,grid.ExcludeNonHostile(seat));
                var eyes=new MapSight(grid,observers.Reserve(game,grid.Words));
                int copied=0;
                bool edited=false;
                for(int i=changed.Next();i>=0;i=changed.Next())
                {
                    var u=game.units[i];
                    if(!game.WeaponEligible(seat,u)) continue;
                    int at=indices.BinarySearch(i);
                    bool seen=game.Disclosed(seat,u,eyes);
                    if(!seen && at<0) continue;
                    if(seen && at>=0)
                    {
                        var old=published[at];
                        if(old.X==u.MapX && old.Y==u.MapY && old.Heading==u.Heading &&
                            old.FaceX==u.FaceX && old.FaceY==u.FaceY && old.Health==u.Health) continue;
                    }
                    edited=true;
                    int end=at>=0 ? at : ~at;
                    while(copied<end)
                    {
                        next.Add(indices[copied]);
                        pending.Add(published[copied++]);
                    }
                    if(at>=0) ++copied;
                    if(seen)
                    {
                        next.Add(i);
                        pending.Add(game.WeaponContact(u));
                    }
                }
                if(edited)
                {
                    while(copied<indices.Count)
                    {
                        next.Add(indices[copied]);
                        pending.Add(published[copied++]);
                    }
                    published=pending.ToArray();
                    pending.Clear();
                    (indices,next)=(next,indices);
                    next.Clear();
                }
                through=shifts.Count;
                return published;
            }
        }

        partial void BuiltNorthOrigins();

        private bool WeaponEligible(int seat,Unit u) =>
            RidgeStanding.ArmedThreat(Hostile(seat,u.Seat),Config,u.Kind,u.Health,u.BuildTicks);

        private Contact WeaponContact(Unit u) =>
            new Contact { Seat=u.Seat,Kind=u.Kind,Health=u.Health,X=u.MapX,Y=u.MapY,
                Scale=Scale,Heading=u.Heading,FaceX=u.FaceX,FaceY=u.FaceY };

        private Contact[] NorthWeapons(int seat,CandidateGrid? sensors,NorthView? moving=null)
        {
            using var queryStorage=new RidgeCapacity.Scratch<uint>(sensors?.Words ?? 0);
            var sight=new MapSight(sensors,queryStorage.Items);
            List<Contact>? guns=null;
            for(int i=0;i<units.Count;i++)
            {
                var u=units[i];
                if(!WeaponEligible(seat,u)) continue;
                var contact=Disclosed(seat,u,sight) ? WeaponContact(u) : null;
                moving?.Include(i,contact,RidgeBody.Bound(u.Kind,Scale));
                if(contact!=null) (guns??=new List<Contact>()).Add(contact);
            }
            BuiltNorthWeapons(seat);
            return guns?.ToArray() ?? Array.Empty<Contact>();
        }

        private Contact[] AuthorizedWeapons(int seat)
        {
            if(!AllActiveSeatsReady || candidates?.Sensors==false ||
                Phase is not (RidgePhase.Command or RidgePhase.Work or RidgePhase.Travel or RidgePhase.Economy or
                    RidgePhase.Intents or RidgePhase.Idle)) return NorthWeapons(seat,null);
            // Borrow the idle pursuit grid. The collision grid still owns the
            // sequential swept pass, including parked traffic and ramps.
            if(Phase==RidgePhase.Travel && units.Count>=CandidateGrid.MinRoster &&
                FitsCandidateGrid(units.Count))
                return (dependencies.Moving??=new NorthTravel(SeatCount)).Read(this,seat);
            var views=dependencies.North??=new WeaponProjection[SeatCount];
            ref var entry=ref views[seat];
            if(!entry.Matches(this,seat))
            {
                // Economy can turn a hull in place between settlement and
                // collection. Rebuild observer geometry on a changed cut.
                var sensors=Phase==RidgePhase.Travel ? null : PrepareSensors(redirect:Phase!=RidgePhase.Economy);
                entry=new WeaponProjection(this,seat,NorthWeapons(seat,sensors));
            }
            return entry.Units;
        }

        internal bool HarvestSafe(int seat,RidgeMap roads,int speed,int x,int y,Stack<(int X,int Y)> path) =>
            layout.FreePlacement && !AllActiveSeatsReady ||
            FrontierCampus.Safe(roads,Config,HostileMask(seat),AuthorizedWeapons(seat),speed,x,y,path,this);

        private FrontierCampus.Survey NorthReport(Unit worker,RidgeMap? roads=null) =>
            new FrontierCampus.Survey(roads ?? TravelFor(worker.Seat),Config,
                HostileMask(worker.Seat),AuthorizedWeapons(worker.Seat));

        private bool NorthernJob(Unit u) => u.Kind==Hull.Worker && u.Duty==Duty.Off && !Committed(u) &&
            (u.State==Work.Commission || u.State==Work.Gather || u.State==Work.Return) &&
            FrontierCampus.Applies(u.X,u.Y,u.TargetX,u.TargetY);

        // Committed work takes the ordinary route on both legs. The safety
        // margin remains available to a delegated trip.
        private bool NorthRoute(Unit worker,int tx,int ty)
        {
            // A standing worker has already checked every sample on its fully
            // observed FieldRoute. Never substitute an unexplored alternative.
            if(Committed(worker) || worker.Duty!=Duty.Off ||
                !FrontierCampus.Applies(worker.X,worker.Y,tx,ty))
                return RidgeRoute(worker,tx,ty);
            if(worker.Speed<=0) return false;
            var path=FrontierCampus.Plan(NorthReport(worker),worker.Speed,worker.X,worker.Y,tx,ty,game:this);
            if(path==null) return false;
            worker.TargetX=tx; worker.TargetY=ty;
            ResumeNorth(worker,path);
            return true;
        }

        private static void WaitNorth(Unit worker,int tx,int ty)
        {
            worker.Path?.Clear();
            worker.TargetX=tx; worker.TargetY=ty;
            worker.RouteHeld=true; worker.Standby=Standby.Unsafe;
        }

        private static void ResumeNorth(Unit worker,Stack<(int X,int Y)> path)
        {
            worker.SetPath(path);
            worker.Retry=worker.Stalled=worker.AvoidId=worker.Turn=0;
            worker.RouteHeld=false; worker.Standby=Standby.Ready;
        }

        // A threat appearing after dispatch can invalidate a leg. Keep the
        // quoted escrow, crew, destination and load while waiting for sight
        // to clear, using the existing half-second duty cadence.
        private void ReviewNorth(Unit worker)
        {
            if((Tick+worker.Id)%(Rate/2)!=0 || !NorthernJob(worker) ||
               !worker.RouteHeld && !(worker.Path?.Count>0)) return;
            var report=NorthReport(worker);
            if(!worker.RouteHeld && worker.Path!.SafeNorth(report)) return;
            var alternate=FrontierCampus.Plan(report,worker.Speed,worker.X,worker.Y,worker.TargetX,worker.TargetY,game:this);
            if(alternate!=null) ResumeNorth(worker,alternate);
            else WaitNorth(worker,worker.TargetX,worker.TargetY);
        }
    }
}
