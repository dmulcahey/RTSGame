#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal static (int[] Targets,int Work) EstuaryTargets(DuelView view) => RidgeOpponent.Classify(view);

        private sealed partial class RidgeOpponent
        {
            [ThreadStatic] private static int classified;
            static partial void ClassifiedTarget() => classified++;

            internal static (int[],int) Classify(DuelView view)
            {
                classified=0;
                var targets=new List<int>();
                bool Issue(int seat,Directive order)
                {
                    if(seat!=view.Seat || order.Action!=Maneuver.Attack) throw new Exception("Unexpected fleet order");
                    targets.Add(order.X);
                    return true;
                }
                using var plan=new Decision(view,Issue);
                new RidgeOpponent().FleetOrders(plan,view.Layout.Coast,plan.Army,plan.Issue);
                foreach(var guard in plan.Army) targets.Add(plan.Target(guard,true)?.Id ?? -1);
                return (targets.ToArray(),classified);
            }
        }

        // Fixtures isolate decisions. The construction and sailing checks
        // elsewhere follow production and transit from intervening orders.
        internal int StageEstuary(int owner,Hull hull,(int X,int Y) p)
        {
            using var edit = new Scenario.Edit(this);
            if(!RidgeStats.Marine(hull) || !RidgeFleet.Navigable(TravelFor(owner),p.X,p.Y,owner))
                throw new Exception($"Cannot stage {hull} at {p}");
            return RidgeAdd(owner,hull,p).Id;
        }

        internal int StageEstuaryDock(int owner,ShoreSite shore)
        {
            using var edit = new Scenario.Edit(this);
            var u=RidgeAdd(owner,Hull.Dock,(shore.X,shore.Y),heading:shore.Heading);
            RefreshBuildings();
            return u.Id;
        }
    }

    public static partial class DuelChecks
    {
        // Every observation here is at the same tick. Classification depends
        // on this report, while distance and firing lines depend on the actor.
        private static void EstuaryPriorities(int seat,RidgeMap chart,RidgeConfig setup)
        {
            int rival=(1-seat),sign=seat==0 ? 1 : -1,next=0;
            var v=new DuelView{Seat=seat,Config=setup,Layout=chart.WithSites(Array.Empty<RidgeSite>())}.WithRoster(RidgeRoster.Pair(Side.Custodians,Side.FarShore,false));
            Contact Row(int owner,Hull kind,int offset) => new Contact
            {
                Id=++next,Seat=owner,Kind=kind,Health=1,State=Work.Move,Reach=setup.Reach(kind),
                X=RidgeLayout.OriginX+sign*offset,Y=chart.MainY
            };
            void Expect(Contact? first,Contact? second)
            {
                var result=Duel.EstuaryTargets(v);
                Require(result.Targets.SequenceEqual(new[]{first?.Id ?? -1,second?.Id ?? -1}),
                    "Target priority, distance, seat or report order changed");
                Require(result.Work==v.Units.Count(c=>c.Seat==rival),"Repeated or missing target classification");
            }
            var a=Row(seat,Hull.Cutter,0);
            var b=Row(seat,Hull.Cutter,10);
            var ferry=Row(seat,Hull.Ferry,12);
            var skimmer=Row(seat,Hull.Skimmer,1); skimmer.Cargo=1;
            var near=Row(rival,Hull.Skimmer,0); near.Cargo=1;
            var cutter=Row(rival,Hull.Cutter,4);
            var decoy=Row(rival,Hull.Patrol,0); decoy.FiringAt=near.Id;
            var right=Row(rival,Hull.Patrol,10); right.FiringAt=skimmer.Id;
            var left=Row(rival,Hull.Patrol,-10); left.FiringAt=ferry.Id;
            v.Units=new[]{a,near,b,cutter,decoy,left,ferry,right,skimmer};
            v.Residents=new[]{new Resident{Id=++next,Host=ferry.Id,Kind=Hull.Patrol}};
            Expect(left,right); // Left was reported first despite its higher ID.
            v.Residents=Array.Empty<Resident>();
            Expect(right,right);
            v.Units=v.Units.Where(c=>c!=skimmer).ToArray();
            Expect(cutter,cutter);
            v.Units=v.Units.Where(c=>c!=cutter).ToArray();
            Expect(near,near);

            var guard=Row(seat,Hull.Patrol,-1);
            var partner=Row(seat,Hull.Patrol,-2);
            var scout=Row(rival,Hull.Scout,100);
            var jammer=Row(rival,Hull.Scout,200); jammer.JammerId=scout.Id;
            var works=Row(seat,Hull.Base,500); works.BuildTicks=1; works.JammerId=jammer.Id;
            v.Units=new[]{guard,scout,partner,jammer,works};
            Expect(jammer,jammer);
            v.Units=new[]{guard,scout,partner,jammer,Row(seat,Hull.Base,500)};
            Expect(scout,scout);
            v.Units=new[]{guard,scout,partner,jammer};
            Expect(null,null);
        }

        // A supported depot clearing inland says nothing about a beach.
        // Survey actual landings once and find standing timber across the
        // centre of a dry approach. Choose a free, exposed cutting face
        // before asking the opponent or preview for any decision.
        private static (int Grove,(int X,int Y) Hand) BeachTimber(Duel game,RidgeMap chart,int bank)
        {
            var home=chart.Pad(game.View(bank).HomePad);
            var landings=chart.Coast.Beaches(bank,home.X,home.Y,false);
            for(int i=0;i<chart.GroveCount;i++)
            {
                int grove=RidgeFeature.Grove(bank,i);
                var bodies=RidgeFeature.WoodlotBodies(chart,grove);
                bool blocked=false;
                foreach(var p in landings)
                {
                    var foot=p.At(-p.Pier.DryLength);
                    foreach(var b in bodies)
                        if(Math.Abs(foot.X-b.X)<b.Width && Math.Abs(foot.Y-b.Y)<b.Depth) { blocked=true; break; }
                    if(blocked) break;
                }
                if(!blocked) continue;
                var centre=RidgeFeature.Woodlot(chart,grove);
                foreach(var b in bodies)
                foreach(var q in new[]{(X:b.X,Y:b.Y+b.Depth+RidgeSite.Access),(X:b.X,Y:b.Y-b.Depth-RidgeSite.Access),
                    (X:b.X+b.Width+RidgeSite.Access,Y:b.Y),(X:b.X-b.Width-RidgeSite.Access,Y:b.Y)})
                {
                    long x=q.X-centre.X,y=q.Y-centre.Y,r=chart.Coast.Pier.ExitDistance;
                    if(x*x+y*y>r*r || !game.OpenProjectStand(Hull.Worker,q.X,q.Y)) continue;
                    var lip=RidgeFeature.Point(chart,grove,q.X,q.Y);
                    if(chart.Clear(q.X,q.Y,lip.X,lip.Y) && chart.FireLine(q.X,q.Y,lip.X,lip.Y)) return (grove,q);
                }
            }
            throw new InvalidOperationException($"No exposed beach timber on {chart.Code} bank {bank}");
        }

        // A profitable opening dock may already see ore. Scout from a
        // surveyed slip outside both observers' sight of every shoal.
        private static ShoreSite BlindSlip(DuelView view,int worker)
        {
            var map=view.Layout;
            int reach=Math.Max(RidgeAdvance.Sight(view,Hull.Dock),RidgeAdvance.Sight(view,Hull.Skimmer));
            return FleetShore(map,view.BankOf(view.Seat),p=>
            {
                var berth=p.Berth;
                int bound=reach+p.Pier.BerthDistance;
                for(int i=map.DrySites;i<map.SiteTotal;i++)
                {
                    var node=map.Site(i);
                    if(Math.Abs(node.X-berth.X)<=bound && Math.Abs(node.Y-berth.Y)<=bound) return false;
                }
                return RidgeSiting.Probe(view,worker,Hull.Dock,p.X,p.Y,p.Heading).Length==0;
            });
        }

        internal static void EstuaryAI()
        {
            foreach(int seat in new[]{0,1})
            {
                var setup=Preset((GridField("startAlloy"),1500),(GridField("weatherTicks"),0));
                var chart=RidgeMap.Generate(68231,seat==1);
                var sea=chart.Coast;
                EstuaryPriorities(seat,chart,setup);
                Duel Start(int pair=0)
                {
                    var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,setup,false,chart,pair);
                    Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Coast readiness");
                    d.Step();
                    return d;
                }
                Directive[] Decide(Duel d)
                {
                    var v=d.View(seat);
                    var sent=new List<Directive>();
                    Duel.TrialOpponent()(v,(owner,order)=>
                    {
                        Require(owner==seat,"Opponent crossed seats");
                        if(order.Action==Maneuver.Gather && chart.WetNode(order.X))
                            Require(v.Observed(order.X) && v.Remaining[order.X]>0 &&
                                v.Units.Single(c=>c.Id==order.Unit).Kind==Hull.Skimmer,"Blind wet gather");
                        if(order.Action==Maneuver.Attack)
                            Require(v.Units.Any(c=>c.Id==order.X && c.Seat!=seat),"Invisible attack");
                        if(!d.Apply(owner,order)) return false;
                        sent.Add(order);
                        return true;
                    });
                    return sent.ToArray();
                }

                var first=Start();
                var initial=Decide(first);
                var build=initial.Single(o=>o.Action==Maneuver.PlaceDock);
                Require(sea.TryDock(build.X,build.Y,out var shore,heading:build.Heading) && shore.Region==seat &&
                    initial.Count(o=>o.Unit==build.Unit)==1,"Dock site or duplicate builder");
                var hand=Actor(first,seat,build.Unit);
                Require(hand.Placement && hand.PlannedKind==Hull.Dock && hand.PaidAlloy==setup.Price(Hull.Dock) &&
                    (hand.PlannedX,hand.PlannedY,hand.PlannedHeading)==(build.X,build.Y,build.Heading),"Dock escrow or coordinate changed");
                Require(initial.SequenceEqual(Decide(Start(seat==0 ? RidgeMap.StartsPerBank : 1))),
                    "Unseen land start altered coastal decisions");

                // Use an exposed real stand. Only authorized new sight can
                // let a felling order displace the worker's other assignment.
                var woods=Start();
                var (grove,stand)=BeachTimber(woods,chart,seat);
                int woodcutter=Own(woods,seat,Hull.Worker).Id;
                Require(!RidgeFelling.Visible(woods.View(seat),grove) &&
                    !initial.Any(o=>o.Action==Maneuver.ClearSite),"Hidden cape was targeted");
                woods.StageReach(woodcutter,stand);
                Require(RidgeFelling.Preview(woods.View(seat),woodcutter,grove).Allowed &&
                    Decide(woods).Any(o=>o.Action==Maneuver.ClearSite && o.Unit==woodcutter && o.X==grove) &&
                    Actor(woods,seat,woodcutter).State==Work.Fell,"Visible shoreline timber remained unassigned");

                int node=Enumerable.Range(0,chart.SiteTotal).First(i=>chart.WetNode(i) &&
                    chart.Site(i).Seat==seat && chart.Active(setup,i));
                var n=chart.Site(node);
                foreach(var role in new[]{Hull.Skimmer,Hull.Cutter,Hull.Ferry})
                {
                    var port=Start();
                    int dock=port.StageEstuaryDock(seat,shore);
                    int boat=0;
                    if(role!=Hull.Skimmer) boat=port.StageEstuary(seat,Hull.Skimmer,(n.X,n.Y));
                    if(role==Hull.Ferry)
                    {
                        var remote=sea.Shoals[sea.Shoals.Length-1-seat];
                        port.StageEstuary(seat,Hull.Cutter,remote);
                    }
                    var orders=Decide(port);
                    Require(orders.Count(o=>o.Action==Maneuver.Train && o.Unit==dock && o.X==(int)role)==1 &&
                        Actor(port,seat,dock).Jobs.Single().Alloy==setup.Price(role),$"Unpaid or missing {role}");
                    if(boat!=0)
                        Require(orders.Any(o=>o.Unit==boat && o.Action==Maneuver.Gather && o.X==node),
                            "No visible shoal assignment");
                    Require(!orders.Any(o=>o.Action==Maneuver.PlaceDock),"Duplicate dock investment");
                }

                var scout=Start();
                var blind=BlindSlip(scout.View(seat),build.Unit);
                scout.StageEstuaryDock(seat,blind);
                int search=scout.StageEstuary(seat,Hull.Skimmer,blind.Berth);
                var departure=scout.View(seat);
                Require(!Enumerable.Range(0,chart.SiteTotal).Any(i=>chart.WetNode(i) && departure.Observed(i)),
                    "Expected a blind departure");
                Require(Decide(scout).Any(o=>o.Unit==search && o.Action==Maneuver.March &&
                    sea.Navigable(o.X,o.Y)),"Skimmer failed to scout");

                var battle=Start();
                int cutter=battle.StageEstuary(seat,Hull.Cutter,(n.X,n.Y));
                // Preserve the 21 m engagement on an actual clear bearing.
                const int range=21000;
                var contact=new[]{(X:n.X+range,Y:n.Y),(X:n.X-range,Y:n.Y),
                    (X:n.X,Y:n.Y+range),(X:n.X,Y:n.Y-range)}
                    .First(p=>sea.Clear(n.X,n.Y,p.X,p.Y));
                int opponent=battle.StageEstuary(1-seat,Hull.Skimmer,contact);
                Require(Decide(battle).Any(o=>o.Unit==cutter && o.Action==Maneuver.Attack && o.X==opponent),
                    "No attack against visible shipping");

                var landing=Start();
                var shoreMap=landing.View(seat).Layout;
                var ramp=FleetLanding(shoreMap,seat);
                Require(landing.OpenProjectStand(Hull.Patrol,ramp.Landing.X,ramp.Landing.Y),"No accessible pick-up");
                int ferry=landing.StageEstuary(seat,Hull.Ferry,ramp.LandingBerth);
                int patrol=Own(landing,seat,Hull.Patrol).Id;
                landing.StageReach(patrol,ramp.Landing);
                var board=Decide(landing);
                Require(board.Any(o=>o.Unit==patrol && o.Action==Maneuver.Shelter && o.X==ferry) &&
                    board.Count(o=>o.Unit==patrol)==1,"Boarding lost to land assignment");
                Until(landing,Duel.Rate,()=>landing.View(seat).Residents.Any(g=>g.Id==patrol && g.Host==ferry),
                    "Missing passenger at ramp");
                var voyage=Decide(landing);
                Require(voyage.All(o=>o.Action!=Maneuver.Evacuate || o.Unit!=ferry) &&
                    voyage.Any(o=>o.Action==Maneuver.Land && o.Unit==ferry &&
                    sea.TryLanding(o.X,o.Y,out var target) && target.Region==1-seat),
                    "Ferry failed to carry an actual passenger to a second bank");
            }
            Console.WriteLine("PASS staged coastal decisions on both banks: hidden start, observed felling, dock escrow, ship orders, scouting, wet gather, observed target, boarding and loaded departure");
        }
    }
}
