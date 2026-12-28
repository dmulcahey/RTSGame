#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    // Stage positions only. Movement, extraction and disclosure use normal fog.
    public static partial class DuelChecks
    {
        internal static void HiddenOre()
        {
            for(int seat=0;seat<2;seat++)
            {
                var quiet=Match();
                var raid=Match();
                int other=1-seat;
                var start=raid.View(seat);
                var map=start.Layout;
                // A hidden seam can have a pickup in HQ sight. Gather may
                // assign a different lane from the worker's initial position.
                bool BlindReserve(int i)
                {
                    var site=map.Site(i);
                    if(site.Seat!=start.BankOf(seat) || site.Type==0 || RidgeLayout.IsRare(site.Type) ||
                        start.Observed(i) || start.Remaining[i]<=0) return false;
                    for(int slot=0;slot<RidgeLayout.SlotCount;slot++)
                    {
                        var p=map.PickupAt(i,slot);
                        if(RidgeVision.Current(start,p.X,p.Y)) return false;
                    }
                    return true;
                }
                int node=Enumerable.Range(0,map.DrySites).Where(BlindReserve).DefaultIfEmpty(-1).First();
                Require(start.Config.Fog && node>=0,$"Seat {seat} needs an unseen alloy reserve and pickup lanes");
                var pick=map.PickupAt(node,0);
                int raider=Own(raid,other,Hull.Worker).Id;
                int before=start.Remaining[node];
                void Hidden(DuelView view)
                {
                    Require(!view.Observed(node) && !view.Units.Any(c=>c.Id==raider),
                        $"Seat {seat} saw reserve {node} or raider {raider} before scouting at tick {view.Tick}");
                    Require(view.Remaining[node]==before,"Hidden reserve lost its public survey amount");
                }
                foreach(var d in new[]{quiet,raid})
                {
                    d.SetObserverFixture(raider,pick);
                    Hidden(d.View(seat));
                    var thief=d.View(other);
                    Require(thief.Observed(node) && thief.Remaining[node]==before,"Raider needs sight of a full reserve");
                }
                Order(raid,other,Maneuver.Gather,raider,node);
                Until(raid,30*Duel.Rate,()=>
                {
                    Hidden(raid.View(seat));
                    return Actor(raid,other,raider).Cargo>0;
                },"Raid did not extract");
                Advance(quiet,raid.Tick);
                int stolen=Actor(raid,other,raider).Cargo;
                var actual=raid.View(other);
                Require(stolen>0 && actual.Observed(node) && actual.Remaining[node]==before-stolen,"No real difference in ore");
                var control=SeatPacket(quiet.View(seat),out var a);
                var taken=SeatPacket(raid.View(seat),out var b);
                Hidden(a);
                Hidden(b);
                Require(control.SequenceEqual(taken),"Opponent extraction disclosed outside sight on the observer's bank");
                int scout=Own(raid,seat,Hull.Patrol).Id;
                foreach(var d in new[]{quiet,raid})
                {
                    d.SetObserverFixture(scout,map.PickupAt(node,RidgeLayout.SlotCount/2));
                    d.Step();
                    SeatPacket(d.View(seat),out var seen);
                    Require(seen.Observed(node) && seen.Units.Any(c=>c.Id==raider) &&
                        seen.Remaining[node]==(d==quiet ? before : before-stolen),"Scouting failed to reveal the extraction");
                }
            }
            Console.WriteLine("PASS both banks: hidden real ore theft preserves observer bytes until legal scouting");
        }
    }
}
