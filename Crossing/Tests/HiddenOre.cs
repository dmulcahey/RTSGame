#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    // Depends on StandingInteractions.SetObserverFixture for the opening
    // position only. The raider must actually gather under normal fog.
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
                int node=Enumerable.Range(0,RidgeLayout.SiteCount).Single(i=>
                    start.Layout.Site(i).Seat==seat && start.Layout.Site(i).Type==1);
                var pick=start.Layout.PickupAt(node,0);
                int raider=Own(raid,other,Hull.Worker).Id;
                foreach(var d in new[]{quiet,raid})
                {
                    d.SetObserverFixture(raider,pick);
                    Require(!d.View(seat).Units.Any(c=>c.Id==raider) &&
                        d.View(other).Remaining[node]>0,"Raider needs sight and the home bank must be blind");
                }
                Order(raid,other,Maneuver.Gather,raider,node);
                int before=quiet.View(other).Remaining[node];
                Until(raid,30*Duel.Rate,()=>Actor(raid,other,raider).Cargo>0,"Raid did not extract");
                Advance(quiet,raid.Tick);
                int stolen=Actor(raid,other,raider).Cargo;
                Require(raid.View(other).Remaining[node]==before-stolen && stolen>0,"No real difference in ore");
                Require(SeatPacket(quiet.View(seat)).SequenceEqual(SeatPacket(raid.View(seat))),
                    "Opponent extraction disclosed outside sight on the observer's bank");
                int scout=Own(raid,seat,Hull.Patrol).Id;
                foreach(var d in new[]{quiet,raid})
                {
                    d.SetObserverFixture(scout,start.Layout.PickupAt(node,RidgeLayout.SlotCount-1));
                    d.Step();
                }
                Require(quiet.View(seat).Remaining[node]==before && raid.View(seat).Remaining[node]==before-stolen &&
                        raid.View(seat).Units.Any(c=>c.Id==raider),"Scouting failed to reveal the extraction");
            }
            Console.WriteLine("PASS both banks: hidden real ore theft preserves observer bytes until legal scouting");
        }
    }
}
