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
            var cfg=CapacityRules(("west.home",2200),("east.home",3700));
            var coast=map.Coast;
            int pairs=(map.Rich ? 1 : 0)+(map.Expanded ? 1 : 0);
            int founding=SiteCount+RidgeMap.Banks*(map.SurveyBasins-RidgeMap.StartsPerBank);
            int inland=founding+4*pairs;
            Require(map.FoundingSites==founding && map.Pairs==pairs && map.DrySites==inland+RidgeMap.MaxShoreSeams &&
                map.SiteTotal==map.DrySites+RidgeMap.MaxWaterShoals && map.SiteTotal<=MaxSites &&
                coast.Seams.Length==RidgeMap.MaxShoreSeams && coast.Shoals.Length==RidgeMap.MaxWaterShoals,
                label+" dry or water resource count");
            // Reading the wrong survey used to assign the first additional
            // opening a yard share. Challenge both banks with unequal grants.
            for(int slot=0;slot<map.SurveyBasins;slot++)
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            {
                int pad=Candidate(bank,slot),node=HomeNode(pad);
                var seam=map.Site(node);
                var home=map.Pad(pad);
                Require(seam.Type==0 && seam.Seat==bank && map.Active(cfg,node) &&
                    map.Shares(node)==1 && map.ReserveBase(node)==node &&
                    map.Deposit(cfg,node,RidgeCapacity.Participants)==cfg.Deposit(bank*3) &&
                    (slot<RidgeMap.StartsPerBank || node==SiteCount+(slot-RidgeMap.StartsPerBank)*RidgeMap.Banks+bank),
                    $"{label} lost bank {bank} opening {slot} at {node}");
                for(int lane=0;lane<SlotCount;lane++)
                {
                    var pickup=map.PickupAt(node,lane);
                    Require(Math.Sign(pickup.Y-seam.Y)==Math.Sign(home.Y-seam.Y) &&
                        pickup==copy.PickupAt(node,lane),$"{label} reversed opening {node} lane {lane}");
                }
            }
            var points=new HashSet<(int X,int Y)>();
            var held=new int[founding];
            for(int i=0;i<map.SiteTotal;i++)
            {
                var p=map.Site(i);
                bool water=i>=map.DrySites;
                int amount=map.Deposit(cfg,i,RidgeCapacity.PairedSeats);
                Require(p==copy.Site(i) && points.Add((p.X,p.Y)) && amount==copy.Deposit(cfg,i,RidgeCapacity.PairedSeats) &&
                    map.WetNode(i)==water && map.CoastNode(i)==(i>=inland),
                    $"{label} duplicate, moved or misclassified deposit {i}");
                if(water)
                {
                    int j=i-map.DrySites;
                    Require(p.Seat==j%RidgeMap.Banks && p.Type==3 && (p.X,p.Y)==coast.Shoals[j] &&
                        amount==ExpectedShoal(cfg) && coast.Navigable(p.X,p.Y) && coast.Depth(p.X,p.Y)>=RidgeCoast.Draft,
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
                        amount==ExpectedShore(cfg,material==1),
                        $"{label} landed seam {j} missing or assigned to the wrong tray");
                    continue;
                }
                int basis=i<founding ? i : Mine(0)+(i-founding)%4;
                int shares=basis>=Mine(0) && basis<=Mine(1)+1 ? pairs+1 : 1;
                int total=p.Type==0 ? cfg.Deposit(p.Seat*3) :
                    ExpectedExpansion(cfg,IsRare(p.Type),cfg.Deposit(basis),RidgeCapacity.PairedSeats);
                Require(map.ReserveBase(i)==basis && map.Shares(i)==shares &&
                    amount==total/shares+(i==basis ? total%shares : 0),$"{label} deposit {i} changed reserve split");
                held[basis]+=amount;
            }
            for(int i=0;i<held.Length;i++)
            {
                var type=map.Site(i).Type;
                int total=type==0 ? cfg.Deposit(map.Site(i).Seat*3) :
                    ExpectedExpansion(cfg,IsRare(type),cfg.Deposit(i),RidgeCapacity.PairedSeats);
                Require(held[i]==total,$"{label} inland stock changed for {i}");
            }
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
            // A full asymmetric roster requires a survey at the storage
            // boundary. Reject the next ID before it can alias a yard grant.
            var owners=Enumerable.Range(0,RidgeCapacity.Participants).Select(i=>
                new RidgeParticipant(i,i,Side.Custodians,RidgeController.Human,0)).ToArray();
            var largest=RidgeMap.Reference.ForRoster(new RidgeRoster(owners));
            Require(largest.SurveyBasins==owners.Length && largest.SiteTotal==MaxSites &&
                largest.ResourceSlots==MaxSites && largest.WetNode(MaxSites-1),"Missing final surveyed shoal");
            Require(RidgeMap.TryBlueprint(largest.Blueprint(),out var restored) &&
                restored.SameSurvey(largest),"Largest resource survey changed during restore");
            SurveyResources(largest,restored,"Full asymmetric survey");
            bool refused=false;
            try { largest.ReserveBase(MaxSites); }
            catch(ArgumentOutOfRangeException) { refused=true; }
            Require(refused,"Invalid site wrapped to a legal expansion reserve");
            Require(positions.Count>RidgeFeature.GroveSlots && asymmetric>0,"Surveys repeated or mirrored the forest");
            Console.WriteLine($"PASS {boards} surveys with independent bank resources, {positions.Count} distinct west stands and {asymmetric} asymmetric pairs");
        }
    }
}
