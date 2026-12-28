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
            var pair=RidgeMap.Reference.WithCapacity(RidgeMap.Banks).WithGap(RidgeMap.DefaultGapMetres);
            string text=pair.Blueprint();
            Require(RidgeMap.TryBlueprint(text,out var decoded) && decoded.Capacity==RidgeMap.Banks &&
                decoded.BypassY==decoded.MainY-RidgeMap.CrossingInterval && decoded.Code==pair.Code &&
                decoded.WithGap(RidgeMap.MaxGapMetres).WithGap(RidgeMap.DefaultGapMetres).Code==pair.Code,
                "Restoring the crossing interval changed the survey");
            // Exercise the saved spacing field itself. Stale versions and
            // omitted survey fields must fail before a map can be deployed.
            string[] fields=text.Split(',');
            string Field(int index,string value)
            {
                var edited=(string[])fields.Clone();
                edited[index]=value;
                return string.Join(",",edited);
            }
            Require(!RidgeMap.TryBlueprint(Field(0,(RidgeMap.Version-1).ToString()),out _) &&
                !RidgeMap.TryBlueprint(text+",1",out _) &&
                !RidgeMap.TryBlueprint(text[..text.LastIndexOf(',')],out _) &&
                !RidgeMap.TryBlueprint(Field(fields.Length-1,"0"),out _),"Invalid survey framing");
            foreach(string bad in new[]{"-2","3","+1","1,0","2147483647",""})
                Require(!RidgeMap.TryBlueprint(Field(fields.Length-2,bad),out _),
                    "Ambiguous or out-of-range board spacing "+bad);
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
                    Require((map.Width,map.Height)==RidgeMap.SurveyDimensions(compact) && map.GapMetres==metres &&
                        map.BypassZ==metres && map.MiddleZ==metres*.5f &&
                        map.MainY==south && map.BypassY==centres[1] && map.MiddleY==centres[2] &&
                        agreements.Add(map.Agreement(RidgeConfig.Standard)) &&
                        map.Blueprint().StartsWith(RidgeMap.Version+",",StringComparison.Ordinal) &&
                        RidgeMap.TryBlueprint(map.Blueprint(),out var copy) && copy.Code==map.Code &&
                        copy.Blueprint()==map.Blueprint() && copy.GapMetres==metres,
                        "Board spacing, station, format or readiness digest drifted");

                    // Use the same occupied layout as a fresh match. A fixed
                    // pad reserves bodies across the public yard exit.
                    var duel=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,survey:map);
                    Require(duel.Apply(0,Ready) && duel.Apply(1,Ready),"Spacing fixture readiness");
                    for (int seat=0;seat<2;seat++)
                    {
                        var report=ShelterPacket(duel,seat);
                        var peer=report.Layout;
                        Require(peer.FreePlacement && RidgeHomestead.FoundingHQ(report,seat)!=null &&
                            peer.Code==map.Code && peer.GapMetres==metres &&
                            peer.BypassY==centres[1] && peer.SpanY(2)==centres[2],
                            "Seat lost bypass or middle alignment on the wire");
                        int mouth=OriginX+(seat==0 ? -13000 : 13000);
                        foreach(int lane in new[]{0,1})
                        {
                            var from=peer.ExitAt(Yard(seat),0);
                            Require(SurveyRoute(peer,from,(mouth,centres[lane]))>0 &&
                                peer.Clear(mouth,centres[lane],OriginX,centres[lane]),
                                $"Seat {seat} cannot reach crossing {lane}");
                        }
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
                        // available span. Inspect where the path crosses the river axis.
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
            Console.WriteLine("PASS survey identity, spacing 25–28 m, Compact and Standard at both " +
                "station extremes, two seat packets, approaches, works, exact lane edges and single-span detours");
        }
    }
}
