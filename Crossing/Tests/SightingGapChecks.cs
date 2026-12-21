#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        private sealed partial class CandidateGrid
        {
            internal int Resumed;
            partial void CheckResumedHint(int id,int observer)
            {
                if(hints[id%hints.Length].Slot!=observer || observer<=0)
                    throw new InvalidOperationException("Viewer hint was not restored.");
                ++Resumed;
            }
        }

        // Drop every shared ray and origin. An unpublished same-tick edit
        // needs the same validation as the next command or clock boundary.
        internal int CheckUnpublished(bool scan=false,bool edit=false)
        {
            if(edit) ++Operation;
            var grid=candidates=new CandidateGrid { Sensors=!scan };
            try { CheckSkippedSightings(); }
            finally { grid.Sensors=true; }
            return grid.Resumed;
        }
    }

    public static partial class DuelChecks
    {
        internal static void SightingGapChecks()
        {
            var live=Duel.RidgeVolleyFixture(repair:true,scaled:true);
            var plain=Duel.RidgeVolleyFixture(repair:true,scaled:true);
            for(int seat=0;seat<live.SeatCount;seat++)
            {
                live.View(seat);
                plain.View(seat);
            }
            // An omitted volley may be the first disclosure of either
            // endpoint. Keep the private streams separate through two gaps.
            for(int gap=0;gap<2;gap++)
            {
                live.Step(); plain.Step();
                plain.CheckUnpublished(scan:true);
                int reused=live.CheckUnpublished();
                Require(gap==0 || reused>0,"No per-viewer observer survived a shared grid reset.");
            }
            Require(live.SaveState().SequenceEqual(plain.SaveState()),"Gap changed committed state.");
            for(int seat=0;seat<live.SeatCount;seat++)
            {
                var a=live.View(seat);
                var b=plain.View(seat);
                Require(a.Events.Length>0 && a.Events.SequenceEqual(b.Events) &&
                    SeatPacket(a).SequenceEqual(SeatPacket(b)) &&
                    a.Units.Zip(b.Units,(x,y)=>x.SameSighting(y)).All(x=>x),
                    $"Skipped volley differed from ordered sight for seat {seat}.");
            }

            // Make a scout visible as an ordinary point first. On concealment
            // a jammer invalidates the long scan without moving either end.
            var rules=CapacityRules(("fog",1),("weatherTicks",300),("nightSight",50),("highSight",50));
            var edge=CapacityGame(rules,false);
            CapacityStart(edge);
            edge.StageScaleDuel();
            edge.StageSensorReserve();
            edge.AtScreen(0,0,Hull.Scout,13500,0);
            int hidden=edge.AtScreen(0,1,Hull.Scout,rules.EdgeDepth,0);
            int jammer=edge.AtScreen(0,1,Hull.Scout,1000,3000);
            Order(edge,1,Maneuver.Signal,hidden,1);
            var before=Actor(edge,0,hidden);
            edge.CheckUnpublished(edit:true);
            Order(edge,1,Maneuver.Signal,hidden,0);
            Order(edge,1,Maneuver.Signal,jammer,1);
            Order(edge,1,Maneuver.Signal,jammer,0);
            var after=Actor(edge,0,hidden);
            Require(before.Sighting>0 && !before.SameSighting(after),
                "A stale observer bridged a jammed scan.");

            // Returning to the original owner must still break continuity
            // when both transfers occurred between publications.
            const int count=RidgeCapacity.Participants, owner=3, other=5;
            var game=MatchFixtures.Create(count,teamSize:count/2,sight:true);
            CommitRoster(game);
            int id=game.StageObservedTransfer(owner);
            var first=Actor(game,0,id);
            game.CheckUnpublished(edit:true);
            game.StageObservedTransfer(other,id);
            game.CheckUnpublished(edit:true);
            game.StageObservedTransfer(owner,id);
            Require(!first.SameSighting(Actor(game,0,id)),"Transferred contact retained its private history.");
            Console.WriteLine("PASS skipped sightings, private volleys, cold origins, jammed scanner and transfer");
        }
    }
}
