#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // The instrumented expiry comparison counts individual grid links.
        // Keep its non-atomic counters on the owner in both comparison arms.
        partial void SerialEngagements(ref bool serial)
        {
            if(candidates?.AimStats!=null) serial=true;
        }

        internal void CheckEngagementPreparation()
        {
            using var edit=new Scenario.Edit(this);
            StageSensorReserve();
            int reach=Config.Reach(Hull.Patrol);
            int shooter=StageRosterGun(0,0,automatic:true);
            int old=StageRosterGun(3,reach);
            int entrant=StageRosterGun(2,reach/2);
            var gun=Find(shooter)!;
            gun.FiringAt=old;
            var rival=Find(entrant)!;
            EnterPhase(RidgePhase.Combat);
            var batch=new Engagements();
            try
            {
                PrepareCandidates(Phase);
                var index=candidates!;
                if(!batch.Prepare(this,index,false) || !batch.Current(this))
                    throw new InvalidOperationException("Live engagement cut rejected");
                var eyes=new MapSight(index,new uint[index.Words]);
                int prepared=0;
                for(int i=0;i<units.Count;i++)
                {
                    if(!batch.Selection(i,out _)) continue;
                    var actor=units[i];
                    var exact=AimRows(actor,false,null);
                    if(RidgeAim(actor,index:i,eyes:eyes,prepared:batch)!=exact || actor==gun && exact!=rival)
                        throw new InvalidOperationException($"Geometric ranking missed actor {actor.Id}");
                    ++prepared;
                }
                if(prepared<=CandidateGrid.MinRoster)
                    throw new InvalidOperationException("The volley did not span multiple preparation blocks");

                void Stale(string change)
                {
                    if(batch.Current(this)) throw new InvalidOperationException("Accepted stale " + change);
                }
                rival.X++;
                Stale("position");
                rival.X--;
                rival.Health=0;
                Stale("casualty");
                rival.Health=rival.Maximum;
                gun.Range--;
                Stale("weapon reach");
                gun.Range++;
                units.Remove(rival);
                var replacement=new Unit(rival.Id,gun.Seat,rival.Kind,rival.MapX,rival.MapY,sides[gun.Seat]);
                units.Add(replacement);
                Stale("owner");
                units.Remove(replacement);
                units.Add(rival);
                if(!batch.Current(this)) throw new InvalidOperationException("Restored cut rejected");
                InvalidateDerived();
                Stale("revision");
            }
            finally
            {
                batch.Release();
                EnterPhase(RidgePhase.Idle);
            }
            if(batch.Selection(0,out _)) throw new InvalidOperationException("Released choice survived");
        }

        internal void CheckBlockedEngagement()
        {
            using var edit=new Scenario.Edit(this);
            StageSensorReserve();
            // A ray across a corner hits the wood. A farther point on the
            // firer's side stays clear, beyond the previous target's bound.
            int offset=RidgeLayout.Clearance+1, reach=Config.Reach(Hull.Patrol);
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            for(int i=0;i<layout.CoverCount;i++)
            for(int sx=-1;sx<=1;sx+=2)
            for(int sy=-1;sy<=1;sy+=2)
            {
                var edge=layout.Cover(bank,i);
                int cx=edge.X+sx*edge.Width, cy=edge.Y+sy*edge.Depth;
                int x=cx+sx*offset,y=cy-sy*2*offset;
                int ox=cx-sx*2*offset,oy=cy+sy*offset,clear=x+sx*reach;
                if(CurrentPassages.Blocked(x,y) || CurrentPassages.Blocked(ox,oy) ||
                    CurrentPassages.Blocked(clear,y) || CurrentPassages.FireLine(x,y,ox,oy) ||
                    !CurrentPassages.FireLine(x,y,clear,y) || RidgeSpan(x,y,ox,oy)>=SquaredReach(reach) ||
                    units.Any(u=>RidgeSpan(x,y,u.MapX,u.MapY)<=SquaredReach(2*reach))) continue;
                int slot=units.Count;
                var gun=RidgeAdd(0,Hull.Patrol,(x,y));
                var old=RidgeAdd(1,Hull.Patrol,(ox,oy));
                var other=RidgeAdd(2,Hull.Patrol,(clear,y));
                gun.FiringAt=old.Id;
                EnterPhase(RidgePhase.Combat);
                var batch=new Engagements();
                try
                {
                    PrepareCandidates(Phase);
                    var index=candidates!;
                    if(!batch.Prepare(this,index,false) || !batch.Selection(slot,out var pick) ||
                        pick.Target<0 || units[pick.Target]!=old || AimRows(gun,false,null)!=other ||
                        RidgeAim(gun,index:slot,prepared:batch)!=other)
                        throw new InvalidOperationException("Blocked prior winner hid a legal shot");
                    return;
                }
                finally { batch.Release(); EnterPhase(RidgePhase.Idle); }
            }
            throw new InvalidOperationException("No covered corner for the firing control");
        }

        internal (int Gun,int Target) StageEngagementComparison(bool reference)
        {
            using var edit=new Scenario.Edit(this);
            StageSensorReserve();
            int reach=Config.Reach(Hull.Patrol),gap=Scale.Gap(Hull.Patrol,Hull.Patrol);
            int gun=StageRosterGun(0,0,automatic:true);
            int target=StageRosterGun(2,reach/2);
            int distant=StageRosterGun(3,reach+gap);
            int first=StageRosterGun(0,-gap);
            int second=StageRosterGun(0,-2*gap);
            Find(target)!.Health=1;
            Find(gun)!.FiringAt=target;
            UseCandidateScans(reference,reference);
            candidates!.Sensors=!reference;
            foreach(int id in new[]{first,second})
                if(!Apply(0,new Directive(Maneuver.Attack,id,distant)))
                    throw new InvalidOperationException("Staged pursuit lacks a visible target");
            return (gun,target);
        }
    }

    internal static class EngagementChecks
    {
        internal static void Run() => DuelChecks.EngagementComparison();
    }

    public static partial class DuelChecks
    {
        internal static void EngagementComparison()
        {
            static Duel Start()
            {
                var game=MatchFixtures.Create(4);
                CommitRoster(game);
                return game;
            }

            Start().CheckEngagementPreparation();
            Start().CheckBlockedEngagement();
            Start().CheckBookingChanges();
            var sight=Start();
            sight.StageSensorReserve();
            int eye=sight.StageRosterGun(0,0);
            int target=sight.StageRosterGun(3,sight.Config.Reach(Hull.Patrol));
            sight.CheckFocusSight(target,eye);

            var game=Start();
            var baseline=Start();
            var shot=game.StageEngagementComparison(false);
            baseline.StageEngagementComparison(true);
            for(int tick=0;tick<2;tick++)
            {
                game.Step();
                baseline.Step();
                Require(game.SaveState().SequenceEqual(baseline.SaveState()),"Prepared volley changed state or death order");
                for(int seat=0;seat<game.SeatCount;seat++)
                    Require(SeatPacket(game.View(seat)).SequenceEqual(SeatPacket(baseline.View(seat))),
                        $"Prepared shots changed seat {seat} disclosure");
            }
            Require(game.View(0).Events.Count(e=>e.Lethal && e.Source==shot.Gun && e.Target==shot.Target)==1,
                "The prepared volley must credit exactly one lethal hit");
            Console.WriteLine("PASS Prepared engagement ranks, stale cuts, pursuit reservations, deaths and private impacts");
        }
    }
}
