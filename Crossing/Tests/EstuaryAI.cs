#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal static (int[] Targets,int Work) EstuaryTargets(DuelView view) => RidgeOpponent.Classify(view);

        // Challenge the same decision with a moved apron only when
        // the generated shore contains no obstructing stand. No edit
        // reaches the survey, authority, routes or knowledge cut.
        internal bool StageApron(int seat,int worker,int grove,ShoreSite apron) =>
            RidgeOpponent.ApronOrder(View(seat),worker,grove,apron,(side,d)=>Apply(side,d));

        private sealed partial class RidgeOpponent
        {
            internal static bool ApronOrder(DuelView view,int worker,int grove,ShoreSite apron,
                Func<int,Directive,bool> apply)
            {
                using var plan=new Decision(view,apply);
                return OpenLanding(plan,plan.Workers.Single(c=>c.Id==worker),grove,new List<ShoreSite>{apron},plan.Issue);
            }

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
            var __semanticPoint = Scenario.SemanticSetup.Before(this);
            var __semanticResult = StageEstuarySemanticCore(owner, hull, p);
            if (__semanticPoint != null)
                Scenario.SemanticSetup.RecordGenerated(__semanticPoint, this, (tick, cursor, sha) =>
                    new Scenario.StageEstuaryPreparation(tick, cursor, sha, owner, hull, p.X, p.Y, __semanticResult));
            return __semanticResult;
        }

        private int StageEstuarySemanticCore(int owner,Hull hull,(int X,int Y) p)
        {
            using var edit = new Scenario.Edit(this);
            if(!RidgeStats.Marine(hull) || !RidgeFleet.Navigable(TravelFor(owner),p.X,p.Y,owner))
                throw new Exception($"Cannot stage {hull} at {p}");
            return RidgeAdd(owner,hull,p).Id;
        }

        internal int StageEstuaryDock(int owner,ShoreSite shore)
        {
            var __semanticPoint = Scenario.SemanticSetup.Before(this);
            var __semanticResult = StageEstuaryDockSemanticCore(owner, shore);
            if (__semanticPoint != null)
                Scenario.SemanticSetup.RecordGenerated(__semanticPoint, this, (tick, cursor, sha) =>
                    new Scenario.StageEstuaryDockPreparation(tick, cursor, sha, owner, Scenario.PreparationShoreSite.From(shore,Scale), __semanticResult));
            return __semanticResult;
        }

        private int StageEstuaryDockSemanticCore(int owner,ShoreSite shore)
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
        private static void EstuaryPriorities(DuelView v)
        {
            // Stage only the contact order and passengers in a fresh private
            // report. Keep the seat's actual crossing warnings and terrain.
            int seat=v.Seat,rival=1-seat,next=0;
            var chart=v.Layout;
            Require(!v.IsAllSeatsObserver && v.Passages.Length==chart.SpanCount,"Incomplete coastal planning report");
            Contact Row(int owner,Hull kind,int offset) => new Contact(chart.Scale)
            {
                Id=++next,Seat=owner,Kind=kind,Health=1,State=Work.Move,Reach=v.Config.Reach(kind),
                X=chart.SpanX(0)+offset,Y=chart.SpanY(0)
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

        // Find exposed timber on a real approach first. Sample the
        // rotated strip independently of the AI overlap query.
        private static (int Grove,(int X,int Y) Hand,ShoreSite? Staged) BeachTimber(Duel game,int seat)
        {
            var view=game.View(seat);
            var chart=view.Layout;
            var home=chart.Pad(view.HomePad);
            var landings=chart.Coast.Beaches(home.X,home.Y,false).ToArray();
            (int Grove,(int X,int Y) Hand,ShoreSite? Staged)? staged=null;
            for(int grove=RidgeFeature.Fixed;grove<RidgeFeature.WoodLimit;grove++)
            {
                if(!RidgeFeature.Exists(chart,grove) || RidgeFelling.Visible(view,grove)) continue;
                var bodies=RidgeFeature.WoodlotBodies(chart,grove);
                bool blocked=false;
                foreach(var p in landings)
                {
                    for(int a=-2;a<=0 && !blocked;a++)
                    for(int k=-1;k<=1 && !blocked;k++)
                    {
                        var foot=p.At(a*p.Pier.DryLength/2,k*p.Pier.SlipHalf);
                        foreach(var b in bodies)
                            if(Math.Abs(foot.X-b.X)<b.Width && Math.Abs(foot.Y-b.Y)<b.Depth) { blocked=true; break; }
                    }
                    if(blocked) break;
                }
                if(!blocked && staged.HasValue) continue;
                var centre=RidgeFeature.Woodlot(chart,grove);
                foreach(var b in bodies)
                foreach(var q in new[]{(X:b.X,Y:b.Y+b.Depth+RidgeSite.Access),(X:b.X,Y:b.Y-b.Depth-RidgeSite.Access),
                    (X:b.X+b.Width+RidgeSite.Access,Y:b.Y),(X:b.X-b.Width-RidgeSite.Access,Y:b.Y)})
                {
                    long x=q.X-centre.X,y=q.Y-centre.Y,r=chart.Coast.Pier.ExitDistance;
                    if(x*x+y*y>r*r || !game.OpenProjectStand(Hull.Worker,q.X,q.Y)) continue;
                    var lip=RidgeFeature.Point(chart,grove,q.X,q.Y);
                    if(!chart.Clear(q.X,q.Y,lip.X,lip.Y) || !chart.FireLine(q.X,q.Y,lip.X,lip.Y)) continue;
                    if(blocked) return (grove,q,null);
                    var source=landings[0];
                    var off=source.At(-source.Pier.DryLength/2);
                    staged??=(grove,q,new ShoreSite(b.X+source.X-off.X,b.Y+source.Y-off.Y,
                        source.DX,source.DY,source.Region,source.Heading,chart.Scale));
                }
            }
            return staged ?? throw new InvalidOperationException($"No exposed timber on {chart.Code} for seat {seat}");
        }

        // A profitable opening dock may already see ore. Scout from a
        // surveyed slip outside both observers' sight of every shoal.
        private static ShoreSite BlindSlip(DuelView view,int worker,RidgeMap host)
        {
            var map=view.Layout;
            int reach=Math.Max(RidgeAdvance.Sight(view,Hull.Dock),RidgeAdvance.Sight(view,Hull.Skimmer));
            return FleetShore(map,view.Seat,p=>
            {
                var berth=p.Berth;
                int bound=reach+Math.Max(p.Pier.BerthDistance,p.Pier.ExitDistance-p.Pier.BerthDistance);
                for(int i=map.DrySites;i<map.SiteTotal;i++)
                {
                    var node=host.Site(i);
                    if(Math.Abs(node.X-berth.X)<=bound && Math.Abs(node.Y-berth.Y)<=bound) return false;
                }
                return RidgeSiting.Probe(view,worker,Hull.Dock,p.X,p.Y,p.Heading).Length==0;
            });
        }

        // Stage the outermost working bar relative to a real friendly
        // dock. A contact-free patrol should turn back toward that port
        // on its public survey, even on a twisting or inland route.
        private static void CutterSweep(RidgeMap chart,RidgeConfig setup,int seat)
        {
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,setup,false,chart);
            Scenario.Order(d,0,Ready);
            Scenario.Order(d,1,Ready);
            d.Step();
            var dock=FleetShore(d.View(seat).Layout,seat);
            d.StageEstuaryDock(seat,dock);
            long Distance(int x,int y)=>(long)(x-dock.X)*(x-dock.X)+(long)(y-dock.Y)*(y-dock.Y);
            var outer=Enumerable.Range(chart.DrySites,chart.SiteTotal-chart.DrySites)
                .Where(i=>chart.Active(setup,i)).Select(chart.Site).OrderByDescending(p=>Distance(p.X,p.Y)).First();
            var point=(outer.X,outer.Y);
            int cutter=d.StageEstuary(seat,Hull.Cutter,point);
            var sea=d.View(seat);
            Require(!sea.Units.Any(c=>c.Seat!=seat && RidgeStats.Marine(c.Kind)),
                "Unexpected maritime contact during the return sweep");
            d.Think(seat);
            var order=Actor(d,seat,cutter);
            Require(order.State==Work.Move && Distance(order.TargetX,order.TargetY)<Distance(point.X,point.Y) &&
                Enumerable.Range(chart.DrySites,chart.SiteTotal-chart.DrySites).Any(i=>
                    sea.KnownSeam(i) ? (chart.Site(i).X,chart.Site(i).Y)==(order.TargetX,order.TargetY) :
                    sea.TryProspect(i,out var area) && Math.Abs(area.X-order.TargetX)<=DuelView.ProspectHalfWidth &&
                    Math.Abs(area.Y-order.TargetY)<=DuelView.ProspectHalfWidth),
                $"{chart.Code} seat {seat} did not patrol toward its own port after reaching {point}");
            Scenario.ObserveOutcome($"ai/cutter-sweep/seat-{seat}",
                new { Seat=seat, chart.SurveyStamp, MapSpan=chart.Span, Cutter=cutter, d.Tick, order.TargetX, order.TargetY }, casePrefix: "ESTUARY.");
        }

        // A cutter that cannot survive another exchange should cover
        // an allied harbour, leave the slip clear and stay on station.
        // Keep this separate from the undamaged cross-channel patrol.
        private static void CutterWithdrawal(RidgeMap chart,RidgeConfig setup,int seat)
        {
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,setup,false,chart);
            Scenario.Order(d,0,Ready);
            Scenario.Order(d,1,Ready);
            d.Step();
            var v=d.View(seat);
            int gap=(chart.Marine.Separation+setup.Reach(Hull.Cutter))/2;
            int offshore=chart.Coast.Pier.ExitDistance+2*chart.Marine.Separation;
            var port=FleetShore(v.Layout,seat,p=>
            {
                var edge=p.At(offshore+gap);
                return chart.Coast.Clear(p.Exit.X,p.Exit.Y,edge.X,edge.Y);
            });
            d.StageEstuaryDock(seat,port);
            int ship=d.FleetActor(seat,Hull.Cutter,port.At(offshore),hp:setup.Damage(Hull.Cutter));
            int peer=d.StageEstuary(1-seat,Hull.Cutter,port.At(offshore+gap));
            Order(d,1-seat,Maneuver.Stance,peer,(int)FirePolicy.Hold);
            Require(d.View(seat).Units.Any(c=>c.Id==peer),"Missing offshore threat");
            using var gameplay=Scenario.TimedGameplay(d,$"ai/cutter-withdrawal/seat-{seat}");
            d.Think(seat);
            var order=Actor(d,seat,ship);
            var guard=(X:order.TargetX,Y:order.TargetY);
            Require(order.State==Work.Move && RidgeFleet.ExitOptions(port).Contains(guard) &&
                !RidgeFleet.InApproach(port,guard.X,guard.Y),
                $"{chart.Code} seat {seat} wounded cutter failed to cover the port");
            int deadline=OrderedTravelTicks(d,seat,ship,guard)+setup.ThinkTicks;
            Until(d,deadline,()=>At(Actor(d,seat,ship),guard),"Cutter did not return to port");
            d.Think(seat);
            Require(Actor(d,seat,ship).State==Work.Idle,"Wounded cutter abandoned the port");
            Scenario.ObserveOutcome($"ai/cutter-withdrawal/seat-{seat}",
                new { Seat=seat, chart.SurveyStamp, MapSpan=chart.Span, Cutter=ship, Rival=peer,
                     d.Tick, GuardX=guard.X, GuardY=guard.Y, Stays=Actor(d,seat,ship).State==Work.Idle }, casePrefix: "ESTUARY.");
        }

        internal static void EstuaryAI()
        {
            foreach(int seat in new[]{0,1})
            {
                var setup=Preset((GridField("startAlloy"),1500),(GridField("weatherTicks"),0));
                var chart=RidgeMap.Generate(68231,seat==1).WithPrivateDeposits();
                var sea=chart.Coast;
                CutterSweep(chart,setup,seat);
                CutterWithdrawal(chart,setup,seat);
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
                var opening=first.View(seat);
                EstuaryPriorities(first.View(seat));
                var initial=Decide(first);
                var build=initial.Single(o=>o.Action==Maneuver.PlaceDock);
                Require(sea.TryDock(build.X,build.Y,out var shore,heading:build.Heading) && RidgeFleet.CanLaunch(opening.Layout,shore,seat) &&
                    RidgeSiting.Probe(opening,build.Unit,Hull.Dock,shore.X,shore.Y,shore.Heading).Length==0 &&
                    initial.Count(o=>o.Unit==build.Unit)==1,"Dock site or duplicate builder");
                var hand=Actor(first,seat,build.Unit);
                Require(hand.Placement && hand.PlannedKind==Hull.Dock && hand.PaidAlloy==setup.Price(Hull.Dock) &&
                    (hand.PlannedX,hand.PlannedY,hand.PlannedHeading)==(build.X,build.Y,build.Heading),"Dock escrow or coordinate changed");
                // A requested draw can be reassigned. Select a legal contrast on
                // the same private chart before making a second AI decision.
                var deployment=first.Deployment!;
                var home=deployment[seat];
                int rival=1-seat;
                int opposing=deployment[rival].Pad;
                int other=Enumerable.Range(0,chart.PairedDrawCount)
                    .Where(draw=>chart.PairedHome(draw,seat)==home.Pad && chart.PairedHome(draw,rival)!=opposing)
                    .Where(draw=>
                    {
                        var candidate=RidgeDeployment.CreatePair(deployment.Roster,chart,setup,draw);
                        var own=candidate[seat];
                        return candidate.AssignedDraw==draw &&
                            (own.Pad,own.X,own.Y,own.Heading)==(home.Pad,home.X,home.Y,home.Heading);
                    }).DefaultIfEmpty(-1).First();
                Require(other>=0,$"No legal private rival contrast on {chart.Code} seat {seat}, draw {deployment.AssignedDraw}");
                var twin=Start(other);
                var twinView=twin.View(seat);
                Require(twin.Deployment!.AssignedDraw==other && twinView.HomePad==opening.HomePad &&
                    twin.View(rival).HomePad!=first.View(rival).HomePad,"Private rival contrast was reassigned");
                Require(ObservationBytes(opening).SequenceEqual(ObservationBytes(twinView)),
                    "Unseen land start altered the coastal report");
                Require(initial.SequenceEqual(Decide(twin)),"Unseen land start altered coastal decisions");

                // Use an exposed real stand. Only authorized new sight can
                // let a felling order displace the worker's other assignment.
                var woods=Start();
                var (grove,stand,apron)=BeachTimber(woods,seat);
                int woodcutter=Own(woods,seat,Hull.Worker).Id;
                Require(!RidgeFelling.Visible(woods.View(seat),grove) &&
                    !initial.Any(o=>o.Action==Maneuver.ClearSite),"Hidden cape was targeted");
                if(apron.HasValue)
                    Require(!woods.StageApron(seat,woodcutter,grove,apron.Value),"Blind apron clearance");
                woods.StageReach(woodcutter,stand);
                Require(RidgeFelling.Preview(woods.View(seat),woodcutter,grove).Allowed &&
                    (apron.HasValue ? woods.StageApron(seat,woodcutter,grove,apron.Value) :
                        Decide(woods).Any(o=>o.Action==Maneuver.ClearSite && o.Unit==woodcutter && o.X==grove)) &&
                    Actor(woods,seat,woodcutter).State==Work.Fell,"Visible timber remained unassigned");
                Console.WriteLine($"PASS seat {seat} coast clearance, staged strip={apron.HasValue}");

                // The private chart is used for staging and the oracle only.
                // The controller receives just the seat's report.
                var wet=Enumerable.Range(chart.DrySites,chart.SiteTotal-chart.DrySites)
                    .Where(i=>chart.Active(setup,i)).OrderBy(i=>
                    {
                        var p=chart.Site(i);
                        return (long)(p.X-shore.X)*(p.X-shore.X)+(long)(p.Y-shore.Y)*(p.Y-shore.Y);
                    }).ToArray();
                int node=wet.First();
                var n=chart.Site(node);
                foreach(var role in new[]{Hull.Skimmer,Hull.Cutter,Hull.Ferry})
                {
                    var port=Start();
                    int dock=port.StageEstuaryDock(seat,shore);
                    int boat=0;
                    if(role!=Hull.Skimmer) boat=port.StageEstuary(seat,Hull.Skimmer,(n.X,n.Y));
                    if(role==Hull.Ferry)
                    {
                        var remote=chart.Site(wet.Last());
                        port.StageEstuary(seat,Hull.Cutter,(remote.X,remote.Y));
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
                var blind=BlindSlip(scout.View(seat),build.Unit,chart);
                scout.StageEstuaryDock(seat,blind);
                int search=scout.StageEstuary(seat,Hull.Skimmer,blind.Berth);
                var departure=scout.View(seat);
                Require(!Enumerable.Range(0,chart.SiteTotal).Any(i=>chart.WetNode(i) && departure.KnownSeam(i)),
                    "Expected a blind departure");
                bool Claim(Duel game,int actor,int id,OrderFlags flags) =>
                    game.Apply(seat,new Directive(Maneuver.Gather,actor,id,flags:flags));
                Require(!Claim(scout,search,node,OrderFlags.None) && !Claim(scout,search,node,OrderFlags.Append),
                    "Undiscovered direct or queued skimmer order");
                var sweep=Decide(scout).Single(o=>o.Unit==search && o.Action==Maneuver.March);
                Require(sea.Navigable(sweep.X,sweep.Y) &&
                    !wet.Any(i=>(chart.Site(i).X,chart.Site(i).Y)==(sweep.X,sweep.Y)) &&
                    Enumerable.Range(chart.DrySites,chart.SiteTotal-chart.DrySites)
                        .Any(i=>departure.TryProspect(i,out var area) && Math.Abs(area.X-sweep.X)<=DuelView.ProspectHalfWidth &&
                            Math.Abs(area.Y-sweep.Y)<=DuelView.ProspectHalfWidth),"Skimmer bypassed its search area");

                var discovery=Start();
                discovery.StageEstuaryDock(seat,blind);
                var prior=discovery.View(seat);
                int reach=(prior.SeamSurveyRange(node)+RidgeAdvance.Sight(prior,Hull.Skimmer))/2;
                var station=new[]{(X:n.X-reach,Y:n.Y),(X:n.X+reach,Y:n.Y),(X:n.X,Y:n.Y-reach),(X:n.X,Y:n.Y+reach)}
                    .First(p=>sea.Clear(n.X,n.Y,p.X,p.Y) && RidgeFleet.Navigable(prior.Layout,p.X,p.Y,seat));
                int witness=discovery.StageEstuary(seat,Hull.Skimmer,station);
                var far=discovery.View(seat);
                Require(far.KnownSeam(node) && !far.Observed(node) && far.Remaining[node]==-1 &&
                    !Claim(discovery,witness,node,OrderFlags.None) && !Claim(discovery,witness,node,OrderFlags.Append),
                    "A distant identification fabricated a marine survey");
                var inspect=Decide(discovery);
                Require(inspect.Any(o=>o.Unit==witness && o.Action==Maneuver.March && (o.X,o.Y)==(n.X,n.Y)),
                    "Cautious skimmer did not close to inspect the identified bar");

                var pair=Start();
                pair.StageEstuaryDock(seat,blind);
                int lead=pair.StageEstuary(seat,Hull.Skimmer,blind.Berth);
                int trail=pair.StageEstuary(seat,Hull.Skimmer,blind.Exit);
                var bids=Decide(pair).Where(o=>o.Unit==lead || o.Unit==trail).ToArray();
                Require(bids.Length==2 && bids.All(o=>o.Action==Maneuver.March) &&
                    (bids[0].X,bids[0].Y)!=(bids[1].X,bids[1].Y),"Two skimmers claimed one unexplored shoal");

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
                    RidgeFleet.TryLanding(shoreMap,o.X,o.Y,out var target) && target.Landing!=ramp.Landing &&
                    !shoreMap.InHomeland(landing.View(seat).HomePad,target.Landing.X,target.Landing.Y) &&
                    RidgeConvoy.Fits(shoreMap,Hull.Patrol,target.Landing.X,target.Landing.Y) &&
                    RidgeFleet.Route(shoreMap,ramp.LandingBerth.X,ramp.LandingBerth.Y,
                        target.LandingBerth.X,target.LandingBerth.Y,seat)!=null),
                    "Ferry failed to depart with a passenger for another usable landing");
                Scenario.ObserveOutcome($"ai/coastal-order-chain/seat-{seat}",
                    new { Seat=seat, chart.SurveyStamp, MapSpan=chart.Span, Builder=build.Unit, Node=node, Ferry=ferry, Patrol=patrol,
                         landing.Tick, Resident=landing.View(seat).Residents.Any(g=>g.Id==patrol && g.Host==ferry),
                         LandOrders=voyage.Count(o=>o.Action==Maneuver.Land && o.Unit==ferry) }, casePrefix: "ESTUARY.");
            }
            Console.WriteLine("PASS staged coastal decisions for both seats, hidden start, observed felling, dock escrow, ship orders, scouting, wet gather, observed target, boarding and loaded departure");
        }
    }
}
