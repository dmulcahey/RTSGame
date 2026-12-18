#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        public static void FreeRoads()
        {
            int count=0;
            foreach(int seed in new[]{615,68231,972,25619})
            foreach(bool compact in new[]{false,true})
            {
                var start=RidgeMap.Generate(seed,compact);
                foreach(var plan in new[]{start,start.WithFrontier(true,true).WithWilds()})
                {
                    var ground=plan.WithSites(Array.Empty<RidgeSite>());
                    int hash=plan.Fingerprint;
                    foreach(int seat in new[]{0,1})
                    {
                        var roads=ground.Roads(seat).ToArray();
                        Require(roads.Length>1 && roads.All(e=>ground.Clear(e.X,e.Y,e.U,e.V)),"Public roads crossed an obstruction.");
                        var edge=roads.OrderByDescending(e=>Math.Abs(e.X-e.U)+Math.Abs(e.Y-e.V)).First();
                        var changed=ground.WithSites(new[]{ new RidgeSite(809,seat,Hull.Tower,(edge.X+edge.U)/2,(edge.Y+edge.V)/2) });
                        Require(changed.Fingerprint==hash && changed.Roads(seat).SequenceEqual(roads),
                            "Road painting used current occupancy.");
                        count++;
                    }
                }
            }
            Console.WriteLine($"PASS {count} free road sets unchanged by buildings on both banks");
        }
    }
}
