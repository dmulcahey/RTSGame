#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal ((int X,int Y) Point,int Tick)[] ScoutGoalDates(int seat) =>
            opponents[seat]!.ScoutGoalDates();

        internal ((int X,int Y) Point,int Tick,bool Prospect)[] ScoutSurvey(int seat) =>
            opponents[seat]!.ScoutSurvey();

        internal void ObserveScoutFixture(int seat) =>
            opponents[seat]!.ObserveScoutFixture(ControllerView(seat).Rules);

        internal readonly struct ScoutMarchProbe
        {
            internal readonly int Building,Last;
            internal readonly (int X,int Y) Goal;
            internal readonly bool District;
            internal readonly Directive Order;

            internal ScoutMarchProbe(int building,(int X,int Y) point,int last,bool district,Directive order)
            { Building=building; Goal=point; Last=last; District=district; Order=order; }
        }

        private System.Collections.Generic.List<ScoutMarchProbe>? scoutMarches;

        partial void ScoutMarchSubmitted(int seat,int tick,int building,(int X,int Y) point,int last,
            bool district,Directive order,bool accepted,int input)
        {
            if(scoutMarches==null || !accepted) return;
            if(input>=0)
            {
                var recorded=recording!.Input(input);
                if(!recorded.Accepted || recorded.Origin!=InputOrigin.Controller || recorded.Tick!=tick ||
                    recorded.Seat!=seat || !recorded.Order.Same(order))
                    throw new InvalidOperationException($"Scout {order.Unit} did not commit its attributed march to the input stream");
            }
            scoutMarches.Add(new ScoutMarchProbe(building,point,last,district,order));
        }

        internal ScoutMarchProbe[] ThinkScoutOrders(int seat)
        {
            if(scoutMarches!=null) throw new InvalidOperationException("Overlapping scout observations.");
            scoutMarches=new System.Collections.Generic.List<ScoutMarchProbe>();
            try
            {
                Think(seat);
                return scoutMarches.ToArray();
            }
            finally { scoutMarches=null; }
        }

        internal void CheckScoutPriority(DuelView report,(int X,int Y) older,(int X,int Y) recent) =>
            opponents[report.Seat]!.CheckScoutPriority(report,older,recent);

        private sealed partial class RidgeOpponent
        {
            internal ((int X,int Y) Point,int Tick)[] ScoutGoalDates() =>
                search.Where(goal=>goal.BuildingId==0).Select(goal=>(goal.Point,goal.Last)).ToArray();

            internal ((int X,int Y) Point,int Tick,bool Prospect)[] ScoutSurvey() =>
                search.Where(g=>g.BuildingId==0).Select(g=>(g.Point,g.Last,g.Prospect)).ToArray();

            internal void ObserveScoutFixture(DuelView report)
            {
                using var plan=new Decision(report,null);
                Survey(report,plan.Seen,plan);
            }

            internal void CheckScoutPriority(DuelView report,(int X,int Y) older,(int X,int Y) recent)
            {
                var ignored=Enumerable.Range(0,search.Count).Where(i=>search[i].BuildingId!=0 ||
                    search[i].Point!=older && search[i].Point!=recent).ToHashSet();
                foreach(var scout in report.Units.Where(c=>c.Seat==report.Seat && c.Kind==Hull.Scout))
                {
                    int first=Destination(report,scout,unavailable:ignored);
                    if(first<0 || search[first].Point!=older)
                        throw new InvalidOperationException($"Scout {scout.Id} did not prefer the older observation {older} over {recent}");
                }
            }
        }
    }

    public static partial class DuelChecks
    {
        internal static void ScoutOrders()
        {
            // Draw once for all three cuts. An unseen patrol is the
            // only difference between the unopposed and hidden cases.
            var map=PassageBoard(m=>FieldSlot(m)==m.PublicCount && m.FieldCount>1,
                "alternative field sites").WithPrivateDeposits();
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                SplitScoutOrders(seat);
                var empty=ScoutLanding(map,seat,0);
                var hidden=ScoutLanding(map,seat,-1);
                Require(empty.SequenceEqual(hidden),$"Seat {seat} changed orders for an unseen patrol");
                ScoutLanding(map,seat,1);
            }
            Console.WriteLine("PASS both seats, stale public areas, distinct scout orders and remembered depots, " +
                "AI bridge refit, opposed siting, traversal and spotter release under fog");
        }

        // Observe real public goals with two scouts on the deployed board. Read
        // the controller's dates, but let only a normal planning tick set them.
        private static void SplitScoutOrders(int seat)
        {
            var cfg=Preset((GridField("fog"),1),(GridField("thinkTicks"),15),(GridField("startAlloy"),0));
            var (d,span)=DeployedFieldDeck("scout approaches",new[]
                { (Hull.Scout,-6000,0), (Hull.Scout,-3500,0), (Hull.Scout,3500,0), (Hull.Scout,6000,0) },cfg);
            SurveyPendingScoutDeposits(d,seat);
            var opening=ShelterPacket(d,seat);
            var map=opening.Layout;
            var hq=Own(d,seat,Hull.Base);
            int direction=RidgeBridgePermit.EndOf(map,span,hq.X,hq.Y)==0 ? -1 : 1;
            int first=FieldDeckActor(d,seat,Hull.Scout,span,direction*3500);
            int second=FieldDeckActor(d,seat,Hull.Scout,span,direction*6000);
            (int X,int Y) Point(int actor)
            {
                var contact=Actor(d,seat,actor);
                return (contact.X,contact.Y);
            }
            var start=Point(first);
            var next=Point(second);
            var rival=Own(d,1-seat,Hull.Base);
            Require(opening.HomeFor(1-seat)<0 && opening.ReportedContact(rival.Id)==null,
                $"Seat {seat} learned the rival headquarters before scouting");

            DuelView Plan()
            {
                Until(d,cfg.ThinkTicks,()=>cfg.PlanDue(d.Tick),"Scout planning interval");
                var report=ShelterPacket(d,seat);
                d.Think(seat);
                return report;
            }
            d.Step();
            var initial=Plan();
            var goals=d.ScoutGoalDates(seat);
            var districts=map.Homelands.ToArray().Select(map.Survey.Pad)
                .Select(p=>initial.ProspectArea(p.X,p.Y)).Distinct().ToArray();
            Require(districts.All(p=>goals.Count(g=>g.Point==p)==1),
                $"Seat {seat} opening reconnaissance omitted or duplicated a public district");
            var pending=districts.Where(p=>goals.Any(g=>g.Point==p && g.Tick==0))
                .OrderByDescending(p=>Battlefield.Length(start.X-p.X,start.Y-p.Y)).ToArray();
            Require(pending.Length>=2,$"Seat {seat} needs two unseen public areas to compare");
            var stale=new[]{pending[0],pending[1]};

            void Show(int scout,(int X,int Y) goal)
            {
                var report=ShelterPacket(d,seat);
                var sensor=RidgeAdvance.Observe(report,Actor(d,seat,scout)) ??
                    throw new InvalidOperationException($"Seat {seat} does not own observing scout {scout}");
                foreach(var p in SurveyStands(map,goal).TakeWhile(p=>
                    Math.Max(Math.Abs(p.X-goal.X),Math.Abs(p.Y-goal.Y))<=sensor.Range.Limit))
                {
                    if(!d.OpenForStage(scout,p.X,p.Y) ||
                        !new RidgeVision.Source(scout,p.X,p.Y,sensor).Covers(report,goal.X,goal.Y)) continue;
                    d.StageReach(scout,p);
                    return;
                }
                throw new InvalidOperationException($"Seat {seat} has no legal sampled scout observation of public area {goal}");
            }

            // Put both previously unknown districts under live observation in
            // the same decision. The seat report independently proves sight.
            Advance(d,cfg.ThinkTicks);
            Show(first,stale[0]);
            Show(second,stale[1]);
            var seen=Plan();
            Require(stale.All(p=>RidgeVision.Current(seen,p.X,p.Y)) &&
                stale.All(p=>d.ScoutGoalDates(seat).Any(g=>g.Point==p && g.Tick==seen.Tick+1)),
                $"Seat {seat} did not date two independently observed public areas together");
            foreach(var fresh in districts.Where(p=>!stale.Contains(p)))
            {
                Advance(d,cfg.ThinkTicks);
                Show(first,fresh);
                var reading=Plan();
                Require(RidgeVision.Current(reading,fresh.X,fresh.Y) &&
                    d.ScoutGoalDates(seat).Any(g=>g.Point==fresh && g.Tick==reading.Tick+1),
                    $"Seat {seat} did not refresh the public area {fresh}");
            }
            Advance(d,cfg.ThinkTicks);
            d.StageReach(first,start);
            d.StageReach(second,next);
            var current=ShelterPacket(d,seat);
            var recalled=d.ScoutGoalDates(seat);
            Require(stale.All(p=>!RidgeVision.Current(current,p.X,p.Y) &&
                recalled.Any(g=>g.Point==p && g.Tick>=seen.Tick+1 && g.Tick<current.Tick+1)),
                $"Seat {seat} refreshed a stale public area after its scouts withdrew");
            double Range((int X,int Y) from,(int X,int Y) to)=>Battlefield.Length(from.X-to.X,from.Y-to.Y);
            int oldest=recalled.Single(p=>p.Point==stale[0]).Tick;
            var fresher=recalled.Where(g=>districts.Contains(g.Point) && !stale.Contains(g.Point) &&
                g.Tick>oldest && Range(start,g.Point)<Range(start,stale[0]) &&
                Range(next,g.Point)<Range(next,stale[0])).OrderByDescending(g=>g.Tick).FirstOrDefault();
            Require(fresher.Tick>oldest,$"Seat {seat} needs a newer public goal nearer to both recalled scouts");
            var expected=d.ThinkScoutOrders(seat);
            Require(expected.Length==2 && expected.All(g=>g.Building==0 && g.Order.Action==Maneuver.March) &&
                expected[0].Goal!=expected[1].Goal,
                $"Seat {seat} assigned both scouts the same public goal after recall");
            d.CheckScoutPriority(current,stale[0],fresher.Point);
            var resolved=d.ScoutGoalDates(seat);
            Require(stale.All(p=>resolved.Single(g=>g.Point==p).Tick==recalled.Single(g=>g.Point==p).Tick),
                $"Seat {seat} gave a newer date to an out-of-sight public goal");
            var a=Actor(d,seat,first);
            var b=Actor(d,seat,second);
            bool Assigned(Contact scout)
            {
                var march=expected.Single(g=>g.Order.Unit==scout.Id).Order;
                return march.Action==Maneuver.March && scout.State==Work.Move &&
                    (scout.TargetX,scout.TargetY)==(march.X,march.Y);
            }
            Require(Assigned(a) && Assigned(b) && (a.TargetX,a.TargetY)!=(b.TargetX,b.TargetY),
                $"Seat {seat} tick {d.Tick} failed to split its scouts after the observation sweep: " +
                $"{a.State} {a.TargetX},{a.TargetY} and {b.State} {b.TargetX},{b.TargetY}");
        }

        private static void SurveyPendingScoutDeposits(Duel game,int seat)
        {
            var worker=Own(game,seat,Hull.Worker);
            var home=(worker.X,worker.Y);
            var ground=game.OccupiedFixtureGround;
            var surveyed=new System.Collections.Generic.HashSet<int>();
            var report=ShelterPacket(game,seat);
            void Walk((int X,int Y) target)
            {
                if(At(Actor(game,seat,worker.Id),target)) return;
                March(game,seat,worker.Id,target);
                int travel=OrderedTravelTicks(game,seat,worker.Id,target);
                Until(game,checked(travel+game.OrderedNorth(worker.Id).Length+2*Duel.Rate),
                    ()=>At(Actor(game,seat,worker.Id),target),$"Scout survey worker did not reach {target}");
            }
            while(true)
            {
                int node=Enumerable.Range(0,ground.DrySites).FirstOrDefault(id=>
                    report.KnownSeam(id) && report.Remaining[id]<0,-1);
                if(node<0) break;
                Require(surveyed.Add(node) && report.Layout.TrySite(node,out _) && !report.Observed(node) &&
                    !game.Apply(seat,new Directive(Maneuver.Gather,worker.Id,node)),
                    $"Seat {seat} could extract from unsurveyed deposit {node}");
                var deposit=report.Layout.Site(node);
                var from=Actor(game,seat,worker.Id);
                int reach=report.SeamSurveyRange(node);
                var stand=Enumerable.Range(0,SlotCount).Select(i=>ground.PickupAt(node,i))
                    .Where(p=>game.OpenForStage(worker.Id,p.X,p.Y) &&
                        Battlefield.Length(p.X-deposit.X,p.Y-deposit.Y)<=reach &&
                        report.Layout.FireLine(p.X,p.Y,deposit.X,deposit.Y) &&
                        Duel.FieldRoute(from.X,from.Y,p.X,p.Y,report.Layout,Hull.Worker)!=null)
                    .OrderBy(p=>Battlefield.Length(p.X-from.X,p.Y-from.Y))
                    .Select(p=>((int X,int Y)?)p).FirstOrDefault() ??
                    throw new InvalidOperationException($"Seat {seat} has no reachable survey stand for deposit {node}");
                Walk(stand);
                game.Step();
                report=ShelterPacket(game,seat);
                Require(report.KnownSeam(node) && report.Observed(node) && report.SurveyTick(node)==report.Tick &&
                    report.Remaining[node]>0 && RidgeStanding.SupplyReason(report,node).Length==0,
                    $"Seat {seat} did not earn a stocked observation at deposit {node}");
            }
            if(surveyed.Count==0) return;
            Walk(home);
            report=ShelterPacket(game,seat);
            Require(surveyed.All(id=>report.KnownSeam(id) && report.Remaining[id]>0),
                $"Seat {seat} lost a lawful survey after returning to the opening");
        }

        // Use one surveyed reach, with the actual coordinates of both
        // shoes. A visible threat can change either landing or the reach.
        private static byte[] ScoutLanding(RidgeMap map,int seat,int opposition)
        {
            int chosen=FieldSlot(map),rival=1-seat;
            var cfg=RiverSettings();
            var d=Scenario.Open(Arena.Ridge,seat==0 ? Side.Custodians : Side.FarShore,
                seat==0 ? Side.FarShore : Side.Custodians,cfg,false,map,freePlacement:true);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Scout crossing readiness");
            SurveyPendingScoutDeposits(d,seat);
            var origin=Own(d,seat,Hull.Base);
            int end=RidgeBridgePermit.EndOf(map,chosen,origin.X,origin.Y);
            int sign=end==0 ? -1 : 1;
            var near=map.BridgeAnchor(chosen,end);
            var far=map.BridgeAnchor(chosen,1-end);
            (int X,int Y) Inland(int distance)=>(near.X+sign*distance,near.Y);
            int rig=d.FleetActor(seat,Hull.Cradle,Inland(13000));
            int hall=d.StageServiceSite(seat,Hull.Hall,Inland(33500));
            d.StageServiceSite(seat,Hull.Depot,Inland(52500));
            d.Step();
            Until(d,cfg.ThinkTicks,()=>cfg.PlanDue(d.Tick),"First plan after the opening survey");
            d.Think(seat);
            var kit=Actor(d,seat,rig).Detail;
            Require(kit.Mode==FieldOp.BridgeKit && kit.Target==hall,$"Seat {seat} skipped the Hall refit");
            Advance(d,cfg.RepairTicks);
            Until(d,cfg.ThinkTicks,()=>cfg.PlanDue(d.Tick),"Next plan after the refit");

            var clear=SeatPacket(d.View(seat));
            bool defended=opposition>0;
            var challenge=defended ? near : far;
            int enemy=opposition==0 ? -1 :
                d.StageCrossingActor(rival,Hull.Patrol,challenge.X,challenge.Y);
            var report=ShelterPacket(d,seat);
            Require(map.PublicMask.IsSubsetOf(report.Layout.OpenMask) && !report.Layout.Open(chosen) &&
                report.Units.Any(u=>u.Id==enemy)==defended && clear.SequenceEqual(SeatPacket(report))!=defended,
                $"Seat {seat} incorrect landing report, defended {defended}");
            d.Think(seat);
            var ordered=ShelterPacket(d,seat);
            int span=Enumerable.Range(map.PublicCount,map.FieldCount)
                .Single(i=>ordered.Passages[i].Builder==rig);
            var job=ordered.Passages[span];
            var rigOrder=Actor(d,seat,rig);
            int y=job.Y,farY=job.FarY;
            long Threat(int side,int at)
            {
                long dx=map.BridgeAnchor(span,side).X-challenge.X,dy=at-challenge.Y;
                return dx*dx+dy*dy;
            }
            long reach=cfg.Reach(Hull.Patrol);
            bool changed=span!=chosen || y!=map.SpanNearY(chosen) || farY!=map.SpanFarY(chosen);
            Require(rigOrder.Detail.Fitted && rigOrder.State==Work.Engineer &&
                rigOrder.PaidAlloy==cfg.BridgePrice(report.Own,true) && changed==defended &&
                (!defended || Math.Min(Threat(0,y),Threat(1,farY))>reach*reach) &&
                RidgeBridgePermit.Allows(report,RidgeBridgePermit.Place(map,rig,span,y,farY)),
                $"Seat {seat} tick {d.Tick} span {span} anchors {y}/{farY}, defended {defended}, {rigOrder.State}, paid {rigOrder.PaidAlloy}");
            if(opposition==0) return SeatPacket(ordered);

            // The far patrol is invisible at dispatch but physically contests
            // the handoff. Move it away only after observing the live pause.
            int limit=d.Tick+30*Duel.Rate;
            int pausedAt=0;
            while(d.Tick<limit && d.Winner<0)
            {
                d.Step();
                d.Think(seat);
                var v=d.View(seat);
                if(v.Layout.Open(span)) break;
                var actor=v.Units.Single(u=>u.Id==rig);
                Require(actor.State==Work.Engineer && v.Passages[span].Builder==rig && v.Passages[span].Y==y && v.Passages[span].FarY==farY,
                    $"Seat {seat} tick {d.Tick} interrupted the accepted crossing at {y}");
                if(actor.Standby!=Standby.Unsafe || pausedAt>0) continue;
                Require(!defended && actor.PaidAlloy==rigOrder.PaidAlloy &&
                    v.Passages[span].Left==job.Total && v.Units.All(u=>u.Id!=enemy),
                    $"Seat {seat} tick {d.Tick} invalid disputed landing");
                pausedAt=d.Tick;
                d.StageReach(enemy,RemoteStand(d,rival));
            }
            var open=ShelterPacket(d,seat);
            Require((pausedAt==0)==defended && open.Layout.Open(span) && open.Layout.SpanNearY(span)==y && open.Layout.SpanFarY(span)==farY,
                $"Seat {seat} tick {d.Tick} deck {y}, {open.Passages[span].Left} work left, rig {Actor(d,seat,rig).State}");
            Console.WriteLine($"Scout seat {seat}, defended {defended}, site {y}, order {report.Tick}, " +
                $"pause {pausedAt}, open {open.Tick}");
            if(!defended) UseScoutShortcut(d,seat,rig,enemy,span,end);
            return SeatPacket(ordered);
        }

        private static (int X,int Y) RemoteStand(Duel game,int seat)
        {
            var home=new RidgeSite(Own(game,seat,Hull.Base));
            return Enumerable.Range(0,BerthCount).Select(home.Muster)
                .First(p=>game.OpenProjectStand(Hull.Patrol,p.X,p.Y));
        }

        private static void PrepareDepotRecon(Duel game,int seat,(int Id,(int X,int Y) Stand)[] scouts,
            (int X,int Y) near,(int X,int Y) far)
        {
            var cfg=game.Config;
            var original=game.ScoutSurvey(seat).Select(g=>g.Point).ToHashSet();
            var examined=new System.Collections.Generic.HashSet<(int X,int Y)>();
            int examinedLocal=0;
            double Distance((int X,int Y) a,(int X,int Y) b)=>Battlefield.Length(a.X-b.X,a.Y-b.Y);
            bool Competes((int X,int Y) p)=>scouts.Any(s=>
                Distance(s.Stand,p)<=Math.Max(Distance(s.Stand,near),Distance(s.Stand,far)));

            bool TryObserve(int scout,(int X,int Y) point,bool close)
            {
                var report=ShelterPacket(game,seat);
                var sensor=RidgeAdvance.Observe(report,Actor(game,seat,scout)) ??
                    throw new InvalidOperationException($"Seat {seat} does not own observing scout {scout}");
                int limit=close ? cfg.CloseDetect : sensor.Range.Limit;
                foreach(var stand in SurveyStands(report.Layout,point).TakeWhile(p=>
                    Math.Max(Math.Abs(p.X-point.X),Math.Abs(p.Y-point.Y))<=limit))
                {
                    if(Distance(stand,point)>limit || !game.OpenForStage(scout,stand.X,stand.Y) ||
                        !new RidgeVision.Source(scout,stand.X,stand.Y,sensor).Covers(report,point.X,point.Y)) continue;
                    game.StageReach(scout,stand);
                    return true;
                }
                return false;
            }

            // Only the finite opening list and strictly competing local
            // survey points matter. Read the live observations after each
            // cut. A genuine obstruction stays unknown and gains no date.
            while(true)
            {
                var survey=game.ScoutSurvey(seat);
                var pending=survey.Where(g=>g.Tick==0 && !examined.Contains(g.Point) &&
                    (original.Contains(g.Point) || Competes(g.Point))).ToArray();
                if(pending.Length==0) break;
                int localCount=pending.Count(g=>!original.Contains(g.Point));
                Require(localCount+examinedLocal<=original.Count,$"Seat {seat} needs {localCount} more survey areas " +
                    $"before the two depots become competitive; the opening contains {original.Count}");
                var goal=pending[0];
                examined.Add(goal.Point);
                if(!original.Contains(goal.Point)) examinedLocal++;
                var report=ShelterPacket(game,seat);
                bool close=goal.Prospect && RidgeConvoy.Fits(report.Layout,Hull.Scout,goal.Point.X,goal.Point.Y);
                using var placement=new Scenario.Edit(game);
                if(!TryObserve(scouts[0].Id,goal.Point,close)) continue;
                if(close && !TryObserve(scouts[1].Id,goal.Point,true)) continue;
                report=ShelterPacket(game,seat);
                Require(RidgeVision.Current(report,goal.Point.X,goal.Point.Y),
                    $"Seat {seat} cannot see the staged survey point {goal.Point}");
                game.ObserveScoutFixture(seat);
            }
            SurveyPendingScoutDeposits(game,seat);
            foreach(var scout in scouts) game.StageReach(scout.Id,scout.Stand);
        }

        private static void UseScoutShortcut(Duel d,int seat,int rig,int enemy,int span,int end)
        {
            int sign=end==0 ? -1 : 1,rival=1-seat;
            var cfg=d.Config;
            var map=d.View(seat).Layout;
            var origin=map.BridgeAnchor(span,end);
            var exit=map.BridgeAnchor(span,1-end);
            (int X,int Y) Approach(int distance,int dy=0)=>(origin.X+sign*distance,origin.Y+dy);
            (int X,int Y) Beyond(int distance,int dy=0)=>(exit.X-sign*distance,exit.Y+dy);
            // Clear the rig and stage one survey between decisions. The second
            // scout was recruited by the AI. Both reports must survive the
            // withdrawal as remembered geometry without live enemy contacts.
            d.StageReach(rig,Approach(13000));
            int recruited=Own(d,seat,Hull.Scout).Id;
            int eye=d.FleetActor(seat,Hull.Scout,Beyond(5500));
            var nearLot=Beyond(21500,10000);
            var farLot=Beyond(21500,-10000);
            var waiting=Approach(1500,2000);

            (int Near,int Far,DuelView Report) RevealAndWithdraw(Duel branch)
            {
                branch.StageReach(eye,Beyond(5500));
                int first=branch.StageServiceSite(rival,Hull.Depot,nearLot);
                int second=branch.StageServiceSite(rival,Hull.Depot,farLot);
                branch.Step();
                var disclosed=ShelterPacket(branch,seat);
                var observer=Actor(branch,seat,eye);
                var sight=new RidgeVision.Source(eye,observer.X,observer.Y,RidgeAdvance.Observe(disclosed,observer));
                Require(disclosed.Units.Where(u=>u.Id==first || u.Id==second)
                    .Count(u=>sight.Covers(disclosed,u.X,u.Y))==2,"Missing live depot reports from the forward scout");
                branch.StageReach(eye,waiting);
                Until(branch,cfg.ThinkTicks,()=>cfg.PlanDue(branch.Tick),"Next plan after withdrawal");
                var stale=ShelterPacket(branch,seat);
                Require(stale.Layout.Structures.Count(s=>s.Id==first || s.Id==second)==2 &&
                    stale.Units.All(u=>u.Id!=first && u.Id!=second),$"Seat {seat} missing or live stale reports");
                return (first,second,stale);
            }

            var opening=d.CaptureCheckpoint();
            var priority=opening.Restore();
            var (earlyNear,earlyFar,early)=RevealAndWithdraw(priority);
            var publicDistricts=early.Layout.Homelands.ToArray().Select(early.Layout.Survey.Pad)
                .Select(p=>early.ProspectArea(p.X,p.Y)).ToHashSet();
            var earlyMarches=priority.ThinkScoutOrders(seat);
            Require(earlyMarches.Any(g=>g.Building==0 && g.District && g.Last==0 &&
                publicDistricts.Contains(g.Goal) && !RidgeVision.Current(early,g.Goal.X,g.Goal.Y)),
                $"Seat {seat} did not pursue unmapped public ground while two old depot reports were available");
            var absent=opening.Restore();
            absent.StageReach(eye,waiting);
            Advance(absent,priority.Tick-absent.Tick);
            var noReports=ShelterPacket(absent,seat);
            Require(noReports.Layout.Structures.All(s=>s.Id!=earlyNear && s.Id!=earlyFar) &&
                absent.ThinkScoutOrders(seat).All(g=>g.Building!=earlyNear && g.Building!=earlyFar),
                "Absent depots produced a remembered survey objective");

            // The same scouts make genuine observations of the nearer
            // competing fields, before either depot exists or can be seen.
            var arrival=ShelterPacket(d,seat);
            var recruit=Actor(d,seat,recruited);
            var optics=RidgeAdvance.Observe(arrival,recruit) ??
                throw new InvalidOperationException($"Seat {seat} does not own recruited scout {recruited}");
            int radius=cfg.Sight(Hull.Scout);
            int gap=map.Scale.Gap(Hull.Scout,Hull.Scout);
            bool SupportsPair((int X,int Y) point)
            {
                double distance=Battlefield.Length(point.X-waiting.Item1,point.Y-waiting.Item2);
                if(distance<=gap || distance>radius || RidgeBridgePermit.EndOf(map,span,point.X,point.Y)!=end ||
                    !d.OpenForStage(recruited,point.X,point.Y) ||
                    !RidgeConvoy.Clear(arrival.Layout,Hull.Scout,point.X,point.Y,waiting.Item1,waiting.Item2)) return false;
                var source=new RidgeVision.Source(recruited,point.X,point.Y,optics);
                return !source.Covers(arrival,nearLot.Item1,nearLot.Item2) &&
                    !source.Covers(arrival,farLot.Item1,farLot.Item2);
            }
            var secondStand=SurveyStands(arrival.Layout,waiting).TakeWhile(p=>
                Math.Max(Math.Abs(p.X-waiting.Item1),Math.Abs(p.Y-waiting.Item2))<=radius)
                .Where(SupportsPair).Select(p=>((int X,int Y)?)p).FirstOrDefault() ??
                throw new InvalidOperationException($"No clear and concealed pair of scout stands on {map.Code} span {span}");
            d.StageReach(recruited,secondStand);
            PrepareDepotRecon(d,seat,new[]{(recruited,secondStand),(eye,waiting)},nearLot,farLot);
            var (near,far,stale)=RevealAndWithdraw(d);
            bool Depot(int id)=>id==near || id==far;
            var remembered=stale.Layout.Structures.Where(s=>Depot(s.Id)).ToArray();
            var assigned=new System.Collections.Generic.Dictionary<int,Duel.ScoutMarchProbe>();
            var accepted=new System.Collections.Generic.Dictionary<int,Duel.ScoutMarchProbe>();
            var reacquired=new System.Collections.Generic.HashSet<(int Scout,int Depot)>();
            bool Reacquired(Duel.ScoutMarchProbe order)=>reacquired.Contains((order.Order.Unit,order.Building));
            void CollectOrders()
            {
                foreach(var order in d.ThinkScoutOrders(seat))
                {
                    if(order.Order.Unit!=recruited && order.Order.Unit!=eye) continue;
                    accepted[order.Order.Unit]=order;
                    if(!Depot(order.Building))
                    {
                        if(assigned.TryGetValue(order.Order.Unit,out var prior) && !Reacquired(prior))
                            assigned.Remove(order.Order.Unit);
                        continue;
                    }
                    Require(remembered.Any(s=>s.Id==order.Building && (s.X,s.Y)==order.Goal),
                        $"Scout {order.Order.Unit} marched to a depot position absent from its legal report");
                    if(!assigned.TryGetValue(order.Order.Unit,out var previous) || !Reacquired(previous))
                        assigned[order.Order.Unit]=order;
                }
            }
            int JourneyTicks(Contact scout)
            {
                var sensor=RidgeAdvance.Observe(stale,scout) ??
                    throw new InvalidOperationException($"Missing scout optics for {scout.Id}");
                int Travel(RidgeSite site)
                {
                    var target=(site.X,site.Y);
                    var bounds=SurveyStands(stale.Layout,target).TakeWhile(p=>
                        Math.Max(Math.Abs(p.X-site.X),Math.Abs(p.Y-site.Y))<=sensor.Range.Limit);
                    foreach(var p in bounds)
                    {
                        if(!RidgeConvoy.Fits(stale.Layout,Hull.Scout,p.X,p.Y) ||
                            !new RidgeVision.Source(scout.Id,p.X,p.Y,sensor).Covers(stale,site.X,site.Y)) continue;
                        var route=Duel.FieldRoute(scout.X,scout.Y,p.X,p.Y,stale.Layout,Hull.Scout);
                        if(route==null) continue;
                        double length=RidgeStanding.RouteLength(scout.X,scout.Y,route);
                        int travel=(int)Math.Ceiling(length*Duel.Rate/scout.Speed);
                        int decisions=(int)Math.Ceiling(length/cfg.Sight(Hull.Scout));
                        return checked(travel+route.Count+cfg.ThinkTicks*(decisions+2));
                    }
                    throw new InvalidOperationException($"Scout {scout.Id} has no authorized observation route to depot {site.Id}");
                }
                Require(scout.Speed>0,$"Scout {scout.Id} cannot travel");
                return remembered.Max(Travel);
            }
            var scouts=new[]{Actor(d,seat,recruited),Actor(d,seat,eye)};
            int limit=checked(d.Tick+scouts.Max(JourneyTicks));
            var progress=scouts.ToDictionary(s=>s.Id,s=>(s.X,s.Y,d.Tick));
            string Evidence(Contact scout)
            {
                string objective=accepted.TryGetValue(scout.Id,out var prior)
                    ? $"{prior.Goal} (building {prior.Building})" : "no accepted objective";
                bool clear=RidgeConvoy.Clear(d.View(seat).Layout,Hull.Scout,scout.X,scout.Y,scout.TargetX,scout.TargetY);
                return $"scout {scout.Id}, objective {objective}, {scout.State} at {scout.X}/{scout.Y}, " +
                    $"target {scout.TargetX}/{scout.TargetY}, known clear {clear}, held {scout.RouteHeld}";
            }
            CollectOrders();
            var b=Actor(d,seat,eye);
            int half=map.GapHalf(span),middle=map.SpanX(span);
            bool crossed=false;
            void ObserveDepots()
            {
                var report=ShelterPacket(d,seat);
                foreach(var assignment in assigned.Values)
                {
                    if(Reacquired(assignment)) continue;
                    var scout=Actor(d,seat,assignment.Order.Unit);
                    var sensor=RidgeAdvance.Observe(report,scout);
                    if(report.ReportedContact(assignment.Building) is Contact target &&
                        (target.X,target.Y)==assignment.Goal &&
                        new RidgeVision.Source(scout.Id,scout.X,scout.Y,sensor).Covers(report,target.X,target.Y))
                        reacquired.Add((scout.Id,assignment.Building));
                }
            }
            int arrived=0;
            while((arrived==0 || reacquired.Count<2) && d.Tick<limit && d.Winner<0)
            {
                d.Step();
                ObserveDepots();
                if(cfg.PlanDue(d.Tick))
                {
                    foreach(var started in scouts)
                    {
                        var scout=Actor(d,seat,started.Id);
                        if(assigned.TryGetValue(scout.Id,out var assignment) && Reacquired(assignment)) continue;
                        var prior=progress[scout.Id];
                        if((scout.X,scout.Y)!=(prior.X,prior.Y) || scout.State!=Work.Move)
                            progress[scout.Id]=(scout.X,scout.Y,d.Tick);
                        else if(d.Tick-prior.Tick>2*cfg.ThinkTicks)
                            throw new InvalidOperationException(
                                $"Scout failed to advance across two planning intervals at tick {d.Tick}: {Evidence(scout)}");
                    }
                    CollectOrders();
                }
                if(arrived!=0 || !assigned.ContainsKey(eye)) continue;
                b=Actor(d,seat,eye);
                if(Math.Abs(b.X-middle)<half)
                {
                    Require(map.Deck(span).Contains(b.X,b.Y) && Math.Abs(b.Y-map.SpanYAt(span,b.X))<=map.LaneClearance(span),"Scout used a different crossing");
                    crossed=true;
                }
                if(crossed && sign*(b.X-middle)<=-half) arrived=d.Tick;
            }
            if(assigned.Count!=2 || !assigned.Values.Select(a=>a.Building).OrderBy(id=>id)
                .SequenceEqual(new[]{near,far}.OrderBy(id=>id)) || reacquired.Count!=2)
                throw new InvalidOperationException(
                    $"Seat {seat} tick {d.Tick} did not send two scouts to reacquire the two remembered depots: " +
                    string.Join("; ",scouts.Select(s=>Evidence(Actor(d,seat,s.Id)))));
            Require(arrived!=0,$"Scout {eye} tick {d.Tick} failed to cross surveyed span {span}, {b.State} at {b.X},{b.Y}");
            // Keep the open deck visible while only its hostile traffic leaves
            // sight. An old sighting must not hold the spotter in service.
            Until(d,cfg.ThinkTicks,()=>cfg.PlanDue(d.Tick),"Next plan after crossing");
            d.StageReach(eye,Approach(1200,13500));
            d.StageReach(enemy,(middle,map.SpanY(span)));
            var live=ShelterPacket(d,seat);
            Require(live.Passages[span].Seen && live.Units.Any(u=>u.Id==enemy),"Missing deck traffic");
            d.Think(seat);
            Require(Actor(d,seat,eye).Detail.Deployed,"No spotter over the occupied crossing");
            d.StageReach(enemy,RemoteStand(d,rival));
            Advance(d,cfg.ThinkTicks);
            var lost=ShelterPacket(d,seat);
            Require(lost.Passages[span].Seen && lost.Layout.Open(span) && lost.Units.All(u=>u.Id!=enemy) &&
                Actor(d,seat,eye).Detail.Deployed,"Expected only the hostile traffic to leave sight");
            d.Think(seat);
            Require(!Actor(d,seat,eye).Detail.Deployed,$"Seat {seat} kept an obsolete spotter at tick {d.Tick}");
            Console.WriteLine($"Scout seat {seat}, stale depots split {stale.Tick}, crossed {arrived}, " +
                $"deployed {live.Tick}, released {lost.Tick}");
        }
    }
}
