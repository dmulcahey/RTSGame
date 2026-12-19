#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        private static void SpacingChecks()
        {
            // Frozen v4/v5 vectors. These values predate variable spacing.
            string land=string.Join(",",Enumerable.Repeat("0",64));
            string legacy="4,2,"+land, standard="5,6,"+land, variable="6,6,"+land;
            Require(RidgeMap.TryBlueprint(legacy,out var migrated) &&
                migrated.LegacyCode=="80FBAE7E" && migrated.Blueprint(true)==legacy &&
                migrated.Blueprint()==standard && migrated.Code=="885E09A1" && migrated.BypassY==NorthY,
                "Original six-start v4 survey lost its save identity");
            Require(RidgeMap.TryBlueprint("5,2,"+land,out var pair) && pair.Capacity==2 &&
                pair.Code=="EDEC659D" && pair.WithGap(28).WithGap(26).Code==pair.Code,
                "V5 capacity or geometry changed after restoring 26 m");
            foreach(string bad in new[]{standard+",1",legacy+",1",variable,variable+",0",variable+",-2",
                variable+",3",variable+",+1",variable+",1,0",variable+",2147483647"})
                Require(!RidgeMap.TryBlueprint(bad,out _),"Ambiguous or out-of-range board spacing");
            foreach(int gap in new[]{24,29})
            {
                bool rejected=false;
                try { RidgeMap.Reference.WithGap(gap); }
                catch(ArgumentOutOfRangeException) { rejected=true; }
                Require(rejected,"Invalid menu spacing accepted");
            }

            foreach(bool compact in new[]{false,true})
            foreach(int station in new[]{-12000,12000})
            {
                var agreements=new HashSet<int>();
                for (int metres=25;metres<=28;metres++)
                {
                    var choice=RidgeMap.Reference.WithGap(metres).WithCapacity(compact ? 4 : 6);
                    Require(choice.Resite(station,RidgeMap.Breaks,compact,out var map),
                        $"Unplayable gap {metres}, station {station}, compact {compact}");
                    int south=4000-station;
                    int[] centres={south,south-metres*1000,south-metres*500};
                    Require(map.Width==(compact ? 398 : 478) && map.GapMetres==metres &&
                        map.BypassZ==metres && map.MiddleZ==metres*.5f &&
                        map.MainY==south && map.BypassY==centres[1] && map.MiddleY==centres[2] &&
                        agreements.Add(map.Agreement(RidgeConfig.Default)) &&
                        map.Blueprint().StartsWith(metres==26 ? "5," : "6,",StringComparison.Ordinal) &&
                        RidgeMap.TryBlueprint(map.Blueprint(),out var copy) && copy.Code==map.Code &&
                        copy.Blueprint()==map.Blueprint() && copy.GapMetres==metres,
                        "Board spacing, station, format or readiness digest drifted");

                    var duel=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,survey:map, freePlacement:false);
                    Require(duel.Apply(0,Ready) && duel.Apply(1,Ready),"Spacing fixture readiness");
                    for (int seat=0;seat<2;seat++)
                    {
                        var peer=ShelterPacket(duel,seat).Layout;
                        Require(peer.Code==map.Code && peer.GapMetres==metres &&
                            peer.BypassY==centres[1] && peer.SpanY(2)==centres[2],
                            "Seat lost bypass or middle alignment on the wire");
                        int mouth=OriginX+(seat==0 ? -13000 : 13000);
                        var roads=peer.Roads(seat).ToArray();
                        Require(roads.Any(e=>e.X==mouth && e.Y==centres[0]) &&
                            roads.Any(e=>e.X==mouth && e.Y==centres[1]) &&
                            roads.All(e=>peer.Clear(e.X,e.Y,e.U,e.V)),
                            "Bank roads did not connect both surveyed approaches");
                    }
                    var closed=map.WithPassages(0);
                    int west=OriginX-14000,east=OriginX+14000;
                    Require(closed.Route(west,south,east,south)==null,"Closed bank still connected");
                    for(int i=0;i<3;i++)
                    {
                        int y=centres[i];
                        var one=closed.WithPassages(1<<i);
                        Require(one.SpanY(i)==y && one.Fingerprint==map.Fingerprint &&
                            one.Clear(west,y-3600,east,y-3600) && one.Clear(west,y+3600,east,y+3600) &&
                            one.Blocked(OriginX,y-3601) && one.Blocked(OriginX,y+3601) &&
                            !closed.Clear(west,y,east,y),"Wrong lane edges or damage geometry");
                        for(int bank=0;bank<2;bank++)
                        {
                            var site=closed.Approach(i,bank);
                            Require(site.Y==y && closed.Clear(bank==0 ? west : east,y,site.X,site.Y),
                                "An engineer cannot reach the bank");
                        }
                        // Keep the original destination while changing the only
                        // available span. Inspect where the path crosses X=0.
                        var path=one.Route(west,south,east,south) ??
                            throw new InvalidOperationException($"No route via span {i}, spacing {metres}");
                        int x=west,z=south;
                        bool crossed=false;
                        foreach(var p in path)
                        {
                            Require(one.Clear(x,z,p.X,p.Y),"A reroute clipped a wall");
                            if(x<OriginX && p.X>=OriginX)
                            {
                                double at=z+(p.Y-z)*(double)(OriginX-x)/(p.X-x);
                                Require(Math.Abs(at-y)<=3600,"Reroute used the wrong alignment");
                                crossed=true;
                            }
                            (x,z)=p;
                        }
                        Require(crossed && x==east && z==south,"Reroute missed the destination");
                    }
                }
            }
            Console.WriteLine("PASS v4/v5 identity, v6 spacing 25–28 m, Compact and Standard at both " +
                "station extremes, two seat packets, roads, works, exact lane edges and single-span detours");
        }
    }
}
