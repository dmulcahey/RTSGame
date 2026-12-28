#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Reconstruct the seat and commodity from the wire order. Keep
        // inland shares independent of the separate coastal budgets.
        private static void SurveyResources(RidgeMap map,RidgeMap copy,string label)
        {
            var cfg=RidgeConfig.Standard;
            var coast=map.Coast;
            int pairs=(map.Rich ? 1 : 0)+(map.Expanded ? 1 : 0);
            int inland=SiteCount+4*pairs;
            Require(map.Pairs==pairs && map.DrySites==inland+RidgeMap.MaxShoreSeams &&
                map.SiteTotal==map.DrySites+RidgeMap.MaxWaterShoals && map.SiteTotal<=MaxSites &&
                coast.Seams.Length==RidgeMap.MaxShoreSeams && coast.Shoals.Length==RidgeMap.MaxWaterShoals,
                label+" dry or water resource count");
            var points=new HashSet<(int X,int Y)>();
            var held=new int[SiteCount];
            for(int i=0;i<map.SiteTotal;i++)
            {
                var p=map.Site(i);
                bool water=i>=map.DrySites;
                int amount=map.Deposit(cfg,i);
                Require(p==copy.Site(i) && points.Add((p.X,p.Y)) && amount==copy.Deposit(cfg,i) &&
                    map.WetNode(i)==water && map.CoastNode(i)==(i>=inland),
                    $"{label} duplicate, moved or misclassified deposit {i}");
                if(water)
                {
                    int j=i-map.DrySites;
                    Require(p.Seat==j%RidgeMap.Banks && p.Type==3 && (p.X,p.Y)==coast.Shoals[j] &&
                        amount==cfg.ShoalAlloy && coast.Navigable(p.X,p.Y) && coast.Depth(p.X,p.Y)>=RidgeCoast.Draft,
                        $"{label} unavailable shoal {j}");
                    continue;
                }
                var size=map.Scale.DryOre(p.Type);
                Require(coast.Dry(p.X,p.Y,size.HalfX+Clearance,size.HalfY+Clearance) &&
                    !map.TidalBank(p.X,p.Y,size.HalfX+Clearance,size.HalfY+Clearance) &&
                    !map.CliffBank(p.X,p.Y,size.HalfX,size.HalfY) && map.Grade(p.X,p.Y)>RidgeCoast.Water,
                    $"{label} submerged or unsupported dry deposit {i}");
                if(i>=inland)
                {
                    int j=i-inland, local=j%RidgeCoast.SeamCount;
                    int bank=local/2, material=local%2;
                    Require(p.Seat==bank && p.Type==3+material &&
                        (p.X,p.Y)==coast.Seams[j-local+material*RidgeMap.Banks+bank] &&
                        amount==(material==1 ? cfg.CoastRare : cfg.CoastAlloy),
                        $"{label} landed seam {j} missing or assigned to the wrong tray");
                    continue;
                }
                int basis=i<SiteCount ? i : Mine(0)+(i-SiteCount)%4;
                int shares=basis>=Mine(0) && basis<=Mine(1)+1 ? pairs+1 : 1;
                int total=cfg.Deposit(basis);
                Require(RidgeMap.ReserveBase(i)==basis && map.Shares(i)==shares &&
                    amount==total/shares+(i==basis ? total%shares : 0),$"{label} deposit {i} changed reserve split");
                held[basis]+=amount;
            }
            for(int i=0;i<held.Length;i++)
                Require(held[i]==cfg.Deposit(i),$"{label} inland stock changed for {i}");
        }

        public static void WildChecks()
        {
            var seeds=new[]{68231,615,972,25619}.AsEnumerable();
            if(Environment.GetEnvironmentVariable("CROSSING_WILD_SWEEP")=="1")
                seeds=seeds.Concat(Enumerable.Range(0,64));
            int boards=0, asymmetric=0;
            var positions=new HashSet<(int X,int Y)>();
            foreach(int seed in seeds)
            foreach(bool compact in new[]{false,true})
            {
                var agreements=new HashSet<int>();
                foreach(bool expanded in new[]{false,true})
                foreach(bool rich in new[]{false,true})
                {
                    var map=RidgeMap.Generate(seed,compact,expanded:expanded,rich:rich);
                    string label=$"Wild {seed} {compact} {map.Code} {expanded}/{rich}";
                    Require(map.Rich==rich && map.Expanded==expanded && agreements.Add(map.Agreement(RidgeConfig.Standard)),
                        label+" reused another resource agreement");
                    string record=map.Blueprint();
                    Require(RidgeMap.TryBlueprint(record,out var copy) && copy.SameSurvey(map) &&
                        copy.Blueprint()==record && copy.Code==map.Code,label+" altered terrain on reload");
                    if(seed==68231)
                    {
                        string suffix=record.Substring(record.IndexOf(','));
                        Require(!RidgeMap.TryBlueprint((RidgeMap.Version-1)+suffix,out _) &&
                            !RidgeMap.TryBlueprint((RidgeMap.Version+1)+suffix,out _) &&
                            !RidgeMap.TryBlueprint("0"+record,out _) && !RidgeMap.TryBlueprint(record+",0",out _),
                            label+" accepted obsolete or noncanonical geometry");
                    }
                    SurveyResources(map,copy,label);
                    Require(map.GroveCount==RidgeFeature.GroveSlots,label+" incomplete woodland identities");
                    for(int i=0;i<map.GroveCount;i++)
                    {
                        var a=map.Grove(0,i);
                        var b=map.Grove(1,i);
                        Require(a==copy.Grove(0,i) && b==copy.Grove(1,i),label+" moved woodland");
                        positions.Add((a.X,a.Y));
                        if(a.X+b.X!=2*OriginX || a.Y!=b.Y) asymmetric++;
                    }
                    boards++;
                }
            }
            Require(positions.Count>RidgeFeature.GroveSlots && asymmetric>0,"Surveys repeated or mirrored the forest");
            Console.WriteLine($"PASS {boards} surveys with independent bank resources, {positions.Count} distinct west stands and {asymmetric} asymmetric pairs");
        }
    }
}
