#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        [ThreadStatic] private static int northConstructions;
        partial void BuiltNorthWeapons(int seat) => ++northConstructions;
        [ThreadStatic] private static int northOriginBuilds;
        [ThreadStatic] private static Action<Unit>? interleaved;
        partial void BuiltNorthOrigins() => ++northOriginBuilds;
        partial void CheckNorthMove(Unit actor) => interleaved?.Invoke(actor);

        // Independent of the indexed path, its prior contacts and its row masks.
        private Contact[] DirectNorth(int seat) => units.Where(u=>Hostile(seat,u.Seat) &&
            u.Health>0 && u.BuildTicks==0 && Config.Damage(u.Kind)>0 && RidgeVisible(seat,u))
            .Select(WeaponContact).ToArray();

        internal void CheckInterleavedTravel()
        {
            int distance=StageActiveRoster();
            foreach(var worker in units.Where(u=>u.Kind==Hull.Worker).ToArray())
            {
                int tx=worker.MapX+(worker.Seat==0 ? -distance : distance);
                if(!Apply(worker.Seat,new Directive(Maneuver.March,worker.Id,tx,worker.MapY,flags:OrderFlags.Direct)))
                    throw new InvalidOperationException("Interleaved travel could not dispatch a worker");
            }
            int requests=0;
            interleaved=mover=>
            {
                if(mover.Kind!=Hull.Worker) return;
                var guns=NorthReport(mover).Units;
                if(!SameWeapons(guns,DirectNorth(mover.Seat)))
                    throw new InvalidOperationException($"Interleaved movement changed sight for {mover.Id}");
                ++requests;
            };
            try
            {
                northConstructions=northOriginBuilds=0;
                EnterPhase(RidgePhase.Travel);
                RidgeTravel();
                if(requests!=SeatCount*Config.Capacity || northOriginBuilds!=1 || northConstructions!=SeatCount)
                    throw new InvalidOperationException($"Travel made {requests} requests, {northOriginBuilds} grids and {northConstructions} surveys");
                Console.WriteLine($"PASS {requests} interleaved worker moves and direct scans, {northOriginBuilds} sensor build, {northConstructions} seat surveys");
            }
            finally { interleaved=null; EnterPhase(RidgePhase.Idle); }
        }

        private static bool SameWeapons(DuelView.ContactList a,DuelView.ContactList b)
        {
            if(a.Length!=b.Length) return false;
            for(int i=0;i<a.Length;i++)
            {
                var left=a[i]; var right=b[i];
                if((left.Seat,left.Kind,left.X,left.Y,left.Health,left.Heading,left.FaceX,left.FaceY)!=
                    (right.Seat,right.Kind,right.X,right.Y,right.Health,right.Heading,right.FaceX,right.FaceY))
                    return false;
            }
            return true;
        }

        internal void CheckNorthOrders()
        {
            var worker=units.First(a=>a.Seat==0 && a.Kind==Hull.Worker);
            var baseUnit=units.First(a=>a.Seat==0 && a.Kind==Hull.Base);
            var original=NorthReport(worker);
            var origins=new SensorStamp(this);
            if(original.Units.Length==0) throw new InvalidOperationException("Missing armed control");
            void Unchanged(Directive order,bool expected=true)
            {
                int count=northConstructions;
                if(Apply(0,order)!=expected || !origins.Matches(this) ||
                    !original.Units.Equals(NorthReport(worker).Units) || northConstructions!=count ||
                    !SameWeapons(original.Units,NorthWeapons(0,null)))
                    throw new InvalidOperationException($"Unrelated weapon reconstruction for {order.Action}");
            }
            Unchanged(new Directive(Maneuver.Reserve,0,1));
            Unchanged(new Directive(Maneuver.Stance,baseUnit.Id,(int)FirePolicy.Hold));
            Unchanged(new Directive(Maneuver.Gather,worker.Id,-1),false);
            Unchanged(new Directive(Maneuver.March,worker.Id,worker.MapX,worker.MapY));
            Unchanged(new Directive(Maneuver.Stop,worker.Id));
            Unchanged(new Directive(Maneuver.Gather,worker.Id,HomeNode(homePads[0]),flags:OrderFlags.Direct));
            Step();
            var after=NorthReport(worker);
            if(origins.Matches(this) || original.Units.Equals(after.Units) ||
                !SameWeapons(after.Units,NorthWeapons(0,null)))
                throw new InvalidOperationException("Weapon projection survived the next clock boundary");
        }

        internal void CheckNorthReport(bool shared)
        {
            // Only the ally can see the bridge. Co-locate the guns there
            // to keep cover and range independent of the participant grant.
            const int viewer=2,ally=3,enemy=1;
            EnterPhase(RidgePhase.Command);
            units.Clear();
            var bridge=(X:OriginX,Y:layout.MainY);
            var remote=(OriginX-layout.Margin/2,layout.MainY);
            var worker=RidgeAdd(viewer,Hull.Worker,remote);
            var peer=RidgeAdd(viewer,Hull.Worker,remote);
            var other=RidgeAdd(ally,Hull.Worker,remote);
            var eye=RidgeAdd(ally,Hull.Patrol,bridge);
            var gun=RidgeAdd(enemy,Hull.Patrol,bridge);
            RidgeAdd(enemy,Hull.Patrol,bridge).BuildTicks=1;
            RidgeAdd(enemy,Hull.Heavy,bridge);
            RidgeAdd(enemy,Hull.Heavy,bridge).Health=0;
            RidgeAdd(enemy,Hull.Patrol,(OriginX+layout.Margin/2,layout.MainY));
            while(units.Count<CandidateGrid.MinRoster) RidgeAdd(viewer,Hull.Worker,remote);
            var grid=candidates??=new CandidateGrid();
            var path=new Stack<(int X,int Y)>();
            path.Push(bridge);

            void Check(bool threatened)
            {
                grid.Sensors=false;
                var scan=NorthReport(worker);
                grid.Sensors=true;
                var report=NorthReport(worker);
                if(grid.SharedOrigins(this)!=(Phase==RidgePhase.Command) ||
                    report.Layout!=TravelFor(viewer) || report.Bank!=BankOf(viewer) ||
                    report.Hostiles!=HostileMask(viewer) || report.Units.Length!=(threatened ? 2 : 0) ||
                    !SameWeapons(report.Units,scan.Units) ||
                    report.Safe(worker.Speed,bridge.X,bridge.Y,path)==threatened)
                    throw new InvalidOperationException($"Northern survey changed during {Phase}, shared sight {shared}");
            }

            northConstructions=0;
            var original=NorthReport(worker);
            for(int i=1;i<1000;i++)
            {
                var roads=i%2==0 ? layout : TravelFor(viewer);
                var survey=NorthReport(i%2==0 ? worker : peer,roads);
                if(!original.Units.Equals(survey.Units) || survey.Layout!=roads)
                    throw new InvalidOperationException("Per-worker route replaced the common weapon cut");
            }
            if(northConstructions!=1) throw new InvalidOperationException("Repeated northern weapon projection");
            var allyView=NorthReport(other);
            if(allyView.Units.Length!=2 || original.Units.Equals(allyView.Units) ||
                !original.Units.Equals(NorthReport(worker).Units) || northConstructions!=2)
                throw new InvalidOperationException("Northern survey crossed a seat or evicted another reader");
            Check(shared);
            int hp=gun.Health;
            gun.Health--;
            Check(shared);
            if(shared && (original.Units[0].Health!=hp || SameWeapons(original.Units,NorthReport(worker).Units)))
                throw new InvalidOperationException("Stale weapon health or mutated borrowed survey");
            gun.Health=hp;
            eye.BuildTicks=1;
            Check(false);
            eye.BuildTicks=0;
            Check(shared);
            eye.X=worker.X;
            Check(false);
            if(shared && SameWeapons(original.Units,NorthReport(worker).Units))
                throw new InvalidOperationException("Stale weapons survived loss of the only observer");
            eye.X=bridge.X;
            Check(shared);
            // Replace the eye in an otherwise unchanged roster. Same count,
            // ID and pose must never transfer a former ally's observation.
            units.Remove(eye);
            var hostile=new Unit(eye.Id,enemy,eye.Kind,eye.MapX,eye.MapY,sides[enemy]);
            units.Add(hostile);
            Check(false);
            units.Remove(hostile);
            units.Add(eye);
            Check(shared);
            EnterPhase(RidgePhase.Travel);
            grid.Build(this,RidgePhase.Travel);
            Check(shared);
            var prior=NorthReport(worker).Units;
            northConstructions=northOriginBuilds=0;
            void Move(Unit actor,double x)
            {
                int index=0;
                while(units[index]!=actor) ++index;
                double previous=actor.X;
                ulong before=units.Hot.PositionVersion;
                actor.X=x;
                if(actor==gun) SetHull(actor,x-previous,0);
                PublishNorthMove(index,actor,previous,actor.Y,before,false);
                var current=NorthReport(worker);
                if(!SameWeapons(current.Units,DirectNorth(viewer)))
                    throw new InvalidOperationException("Incremental gun order, disclosure or pose changed");
            }
            Move(eye,worker.X);
            if(shared && NorthReport(worker).Units.Length!=0)
                throw new InvalidOperationException("Lost observer still granted weapon sight");
            Move(eye,bridge.X);
            Move(gun,OriginX+layout.Margin/2);
            if(shared && NorthReport(worker).Units.Length!=1)
                throw new InvalidOperationException("Escaped gun stayed in the survey");
            Move(gun,bridge.X);
            Move(gun,bridge.X+0.25);
            if(northConstructions!=0 || northOriginBuilds!=0 || shared && prior[0].X!=bridge.X)
                throw new InvalidOperationException("A movement rebuilt or mutated the previous survey");
            // The caller bypasses publication deliberately. No incremental
            // reader can claim coverage of this position edit.
            eye.X=worker.X;
            Check(false);
            if(northOriginBuilds!=1) throw new InvalidOperationException("Missed an untracked position edit");
            if(!grid.Ready(this,RidgePhase.Travel))
                throw new InvalidOperationException("Northern survey invalidated the movement index");
            EnterPhase(RidgePhase.Idle);
        }
    }

    public static partial class DuelChecks
    {
        internal static void NorthReportChecks()
        {
            Scenario.Isolated(()=>
            {
                var game=CapacityGame(CapacityRules(("fog",0)),solo:false);
                CapacityStart(game);
                game.CheckNorthOrders();
            });
            Scenario.Isolated(()=>
            {
                const int requests=1000;
                int count=Math.Min(RidgeCapacity.Mobile,requests/RidgeCapacity.PairedSeats);
                var game=CapacityGame(CapacityRules(("fog",1),("capacity",count)),solo:false);
                CapacityStart(game);
                game.CheckInterleavedTravel();
            });
            foreach(bool shared in new[]{false,true})
                Scenario.Isolated(()=>
                {
                    var game=MatchFixtures.Create(4,teamSize:2,sight:shared);
                    CommitRoster(game);
                    game.CheckNorthReport(shared);
                });
            Console.WriteLine("PASS 1000 requests per cut, one northern projection, command and scan parity, private sight, transfer and travel");
        }
    }
}
