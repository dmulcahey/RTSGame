#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal void CheckGuardReservations(DuelView view,Contact guard,RidgeSite site,int preferred,int first) =>
            RidgeOpponent.CheckGuardReservations(view,guard,site,preferred,first);

        // The planner may refresh an accepted build's destination only for
        // its owner. Even delegated control doesn't disclose an allied target.
        internal void CheckBuilderAccess(DuelView owner,Contact worker,bool shared)
        {
            var writer=new PlanWriter(this);
            var current=View(owner.Seat).ReportedContact(worker.Id)!;
            var reported=writer.Builder(owner,worker);
            if(reported==null || reported.Seat!=owner.Seat || reported.State!=Work.Build ||
                (reported.TargetX,reported.TargetY)!=(current.TargetX,current.TargetY) ||
                default(PlanWriter).Builder(owner,worker)!=null)
                throw new Exception("Wrong confirmed build destination");
            var ally=View(owner.Seat+1);
            if(ally.Controls(owner.Seat)!=shared || shared && ally.ReportedContact(worker.Id)==null ||
                writer.Builder(ally,worker)!=null)
                throw new Exception("Consulted a foreign builder");
            var forged=worker.Fork();
            forged.Seat=ally.Seat;
            if(writer.Builder(ally,forged)!=null) throw new Exception("Trusted an unconfirmed worker owner");
        }

        internal void CheckBuilderClaims(DuelView view,Contact prior,int node,int free) =>
            RidgeOpponent.CheckBuilderClaims(this,view,prior,node,free);

        private sealed partial class RidgeOpponent
        {
            // Put the old target on an otherwise open pickup. Exercise both
            // lookup paths and a remembered return on detached reports.
            internal static void CheckBuilderClaims(Duel game,DuelView view,Contact prior,int node,int free)
            {
                var map=view.Layout;
                var far=map.ServicePoint(1-view.BankOf(view.Seat));
                var old=map.PickupAt(node,RidgeLayout.SlotCount-1);
                var columns=new Columns();
                foreach(int count in new[]{CandidateGrid.MinRoster-1,CandidateGrid.MinRoster})
                {
                    var ai=new RidgeOpponent();
                    var builder=prior.Fork();
                    builder.State=Work.Gather;
                    builder.NodeId=node;
                    (builder.TargetX,builder.TargetY)=old;
                    view.Units=Enumerable.Range(1,count-1).Select(i=>new Contact(map.Scale)
                    {
                        Id=builder.Id+i,Seat=view.Seat,Kind=Hull.Worker,Health=1,TargetX=far.X,TargetY=far.Y
                    }).Prepend(builder).ToArray();
                    foreach(var state in new[]{Work.Gather,Work.Return})
                    {
                        builder.State=state;
                        if(state==Work.Return) (builder.TargetX,builder.TargetY)=far;
                        using var plan=new Decision(view,(_,_)=>false);
                        ai.ObservePickups(plan.Team);
                        var supply=new SupplyMap(plan,ai.exhausted,(_,_)=>false,ai.reconsider,columns,new PlanWriter(game));
                        supply.ReserveBuilder(builder);
                        pickupSurveys=0;
                        var worker=plan.Workers.Last();
                        for(int assigned=0;assigned<=RidgeLayout.SlotCount;assigned++)
                            if(supply.HasPickup(ai,worker,node,assigned)!=(assigned<free))
                                throw new Exception($"Old builder target or claim retained for {count} actors, {state}, {assigned}");
                        if(ai.pickups[builder.Id]!=(node,old) ||
                            (count>=CandidateGrid.MinRoster ? pickupSurveys!=RidgeLayout.SlotCount : pickupSurveys<=RidgeLayout.SlotCount))
                            throw new Exception("Changed recorded claims or missed pickup reuse");
                    }
                }
            }

            // Focused report controls for the cyclic slot order. Keep
            // another actor's private destination out of our reservations.
            internal static void CheckGuardReservations(DuelView view,Contact guard,RidgeSite site,int preferred,int first)
            {
                var producer=view.Units.Single(c=>c.Seat==view.Seat && c.Kind==Hull.Base);
                int nextId=view.Units.Max(c=>c.Id)+1;
                int foe=Enumerable.Range(0,view.SeatCount).First(view.Hostile);
                Contact Patrol(int seat,(int X,int Y) at,(int X,int Y) goal) => new Contact(view.Layout.Scale)
                {
                    Seat=seat,Id=nextId++,Kind=Hull.Patrol,Health=guard.Health,
                    X=at.X,Y=at.Y,TargetX=goal.X,TargetY=goal.Y,State=at==goal ? Work.Idle : Work.Move
                };
                var p=site.Muster(first);
                var home=(guard.X,guard.Y);
                var q=Enumerable.Range(1,RidgeLayout.BerthCount-1).Select(i=>site.Muster((first+i)%RidgeLayout.BerthCount))
                    .First(t=>t!=home && RidgeConvoy.Fits(view.Layout,guard.Kind,t.X,t.Y) &&
                        RidgeSpan(p.X,p.Y,t.X,t.Y)>=Squared(view.Layout.Scale.Gap(guard.Kind,guard.Kind)));
                var other=site.Muster(preferred+1);
                var second=Patrol(view.Seat,other,other);
                var scratch=new Columns();
                bool priorSurvey=false;
                GuardBerths Plan(params Contact[] blockers)
                {
                    view.Units=new[]{producer,guard,second}.Concat(blockers).ToArray();
                    return new GuardBerths(view,priorSurvey,scratch);
                }
                void Check(GuardBerths seats,Contact unit,(int X,int Y)? expected,bool accept=true,int? start=null)
                {
                    int count=0;
                    seats.Assign(unit,producer,(start??preferred)+RidgeLayout.BerthCount,(seat,order)=>
                    {
                        if(expected==null || seat!=view.Seat || order.Unit!=unit.Id ||
                            order.Action!=Maneuver.March || expected.Value!=(order.X,order.Y))
                            throw new Exception($"Unexpected guard order to {order.X},{order.Y}, expected {expected}");
                        count++;
                        return accept;
                    });
                    if(count!=(expected.HasValue ? 1 : 0)) throw new Exception("Missing or repeated guard order");
                }
                // Reuse the same scratch across physical scale changes.
                // Exhaust the ground pairs independently, including both
                // orders, to reject a stale clearance in either direction.
                var map=view.Layout;
                var hulls=Enum.GetValues(typeof(Hull)).Cast<Hull>()
                    .Where(h=>RidgeStats.Mobile(h) && !RidgeStats.Marine(h)).ToArray();
                int Width(RidgeMap m) => hulls.Max(a=>hulls.Max(b=>m.Scale.Gap(a,b)));
                var wider=map.Survey.WithScale(map.Scale.With(new RidgeScaleEdit("CU-Procession",width:2*map.Scale.Get("CU-Procession").Width)));
                if(Width(wider)<=Width(map)) throw new Exception("Missing expanded ground clearance control");
                foreach(var survey in new[]{map,wider,map})
                {
                    view.Layout=survey;
                    _=Plan();
                    if(scratch.BerthGap.Gap!=Width(survey))
                        throw new Exception("Stale station clearance after physical scale change");
                }
                var shared=Plan();
                Check(shared,guard,p,accept:false);
                Check(shared,second,p);
                Check(shared,guard,q);
                Check(Plan(Patrol(view.Seat,home,p)),guard,q);
                // A distant unit can still reserve a station. The same
                // hidden enemy destination must never reserve it for us.
                var far=(RidgeLayout.OriginX,p.Y);
                Check(Plan(Patrol(view.Seat,far,p)),guard,q);
                Check(Plan(Patrol(foe,far,p)),guard,p);
                Check(Plan(Patrol(foe,p,home)),guard,q);
                Check(Plan(Patrol(foe,home,p)),guard,p);
                Check(Plan(Patrol(view.Seat,p,home)),guard,p,start:first);
                Check(Plan(Patrol(foe,p,p)),guard,q,start:first);
                Check(Plan(Patrol(view.Seat,p,p)),guard,q,start:first);
                int gap=view.Layout.Scale.Gap(guard.Kind,guard.Kind);
                var near=(p.X+gap-1,p.Y);
                Check(Plan(Patrol(foe,near,near)),guard,q);
                Check(Plan(Patrol(view.Seat,near,near)),guard,q,start:first);
                Check(Plan(Patrol(view.Seat,home,near)),guard,p,start:first);
                Check(Plan(Patrol(view.Seat,home,near)),guard,q);
                Check(Plan(Patrol(view.Seat,home,p)),guard,q,start:first);
                var full=Enumerable.Range(0,RidgeLayout.BerthCount)
                    .Select(i=>Patrol(view.Seat,site.Muster(i),site.Muster(i))).ToArray();
                Check(Plan(full),guard,null);
                Check(Plan(full),guard,null,start:first);

                // A later survey must still reject a former assignment
                // away from the station, at a blocked position or when
                // another order now has the same claim.
                priorSurvey=true;
                var away=Patrol(view.Seat,near,near);
                Check(Plan(away),away,q);
                var bad=site.Muster(preferred);
                var invalid=Patrol(view.Seat,bad,bad);
                Check(Plan(invalid),invalid,p);
                var arrived=Patrol(view.Seat,p,p);
                Check(Plan(arrived,Patrol(view.Seat,home,p)),arrived,q);
                Check(Plan(arrived,Patrol(foe,p,p)),arrived,q);
                int open=Enumerable.Range(0,RidgeLayout.BerthCount).Single(i=>site.Muster(i)==q);
                Check(Plan(arrived),arrived,q,start:open);
            }
        }

        // Compare the actual planner inputs against a direct scan of the
        // private report and the host's relationships. Preserve report order.
        internal void CheckBotContacts(DuelView view)
        {
            CheckViewerRows(view);
            using var plan=new RidgeOpponent.Decision(view,BotOrder);
            var enemies=view.Units.Where(c=>Hostile(view.Seat,c.Seat)).ToArray();
            if(!plan.Team.SequenceEqual(view.Units.Where(c=>c.Seat==view.Seat)) ||
                !plan.Seen.SequenceEqual(enemies) ||
                !plan.Guns.SequenceEqual(enemies.Where(c=>c.BuildTicks==0 && Config.Damage(c.Kind)>0)))
                throw new Exception($"Wrong planner contacts for seat {view.Seat} at tick {view.Tick}");
        }
    }

    public static partial class DuelChecks
    {
        internal static void RosterAIOrders()
        {
            BuilderPickupOrders();
            GuardBerthOrders();
            const int seats=RidgeCapacity.Participants;
            var opening=ActiveRoster(100,seats,2);
            CheckControllerOrders(opening,allBots:true);
            OccupiedOpening(opening);
            var mixed=MatchFixtures.Open(new RidgeRoster(MatchFixtures.People(seats,mixed:true)));
            using(var history=Scenario.Record(mixed,watch:true))
            {
                ReadyHumans(mixed);
                mixed.WatchTick();
                mixed.WatchTick();
                CheckControllerOrders(history.Capture(),allBots:false);
            }

            var first=BotFocus(sameCloser:true,hiddenDirection:1);
            var hidden=BotFocus(sameCloser:true,hiddenDirection:-1);
            Require(first.Report.SequenceEqual(hidden.Report) && first.Commands.SequenceEqual(hidden.Commands) &&
                first.Memory.SequenceEqual(hidden.Memory),"Unseen movement influenced AI orders or memory");
            BotFocus(sameCloser:false,hiddenDirection:1);
            Console.WriteLine("PASS 100 active actors across eight AI seats, mixed controllers, private orders and multi-hostile focus");
        }

        // The staged eight-seat opening routes a tower builder across its
        // home seam. Verify the actual stand, the remaining capacity and
        // the next legal order. Revisit if deployment or site layout changes.
        private static void BuilderPickupOrders()
        {
            const int seat=2;
            var history=ActiveRoster(2*RidgeCapacity.InitialMobile,RidgeCapacity.Participants,2);
            history.Verify();
            var orders=history.Inputs.Select((r,i)=>(r,i)).Where(p=>p.r.Tick==history.StartTick &&
                p.r.Origin==InputOrigin.Controller && p.r.Seat==seat).ToArray();
            var tower=orders.Single(p=>p.r.Order.Action==Maneuver.PlaceTower);
            var before=history.Fork(history.StartTick,tower.i).View(seat);
            var worker=before.ReportedContact(tower.r.Order.Unit)!;
            var game=history.Fork(history.StartTick,tower.i+1);
            var builder=game.View(seat).ReportedContact(worker.Id)!;
            var map=before.Layout;
            int node=RidgeLayout.HomeNode(before.HomePad);
            long gap=map.Scale.Gap(Hull.Worker,Hull.Worker);
            int Free(Contact c) => Enumerable.Range(0,RidgeLayout.SlotCount).Select(i=>map.PickupAt(node,i))
                .Count(p=>!map.Blocked(p.X,p.Y) &&
                    (long)(p.X-c.TargetX)*(p.X-c.TargetX)+(long)(p.Y-c.TargetY)*(p.Y-c.TargetY)>=gap*gap);
            int free=Free(builder);
            Require(tower.r.Accepted && worker.State!=Work.Build && builder.State==Work.Build &&
                Free(worker)==RidgeLayout.SlotCount && free>0 && free<Free(worker),
                $"Missing tower stand across home pickups {node} {Free(worker)} {free}");
            var gathers=orders.Where(p=>p.r.Order.Action==Maneuver.Gather && p.r.Order.X==node).ToArray();
            Require(gathers.Length==free && gathers.All(p=>p.i>tower.i && p.r.Accepted),
                "AI requested a pickup already occupied by its accepted builder");
            game.CheckBuilderAccess(before,worker,false);
            game.CheckBuilderClaims(before,worker,node,free);

            // Deliberately offer a fourth pickup at the same order boundary.
            // Only the alternative command should pass authority validation.
            var next=orders.First(p=>p.i>gathers[^1].i && p.r.Order.Action==Maneuver.Gather);
            var full=history.Fork(history.StartTick,next.i);
            using(var probe=Scenario.Record(full,watch:true))
            {
                Require(next.r.Accepted && next.r.Order.X!=node &&
                    !full.Apply(seat,new Directive(Maneuver.Gather,next.r.Order.Unit,node)) &&
                    full.Apply(seat,next.r.Order),"Builder pickup changed host acceptance");
                probe.Capture().Verify();
            }
            var people=MatchFixtures.People(game.SeatCount,teamSize:2,sight:true,control:true);
            var allies=new Duel(new RidgeDeployment(new RidgeRoster(people),game.Deployment!.Map,game.Config));
            using var shared=Scenario.Record(allies);
            CommitRoster(allies);
            var own=allies.View(seat);
            Require(allies.Apply(seat,tower.r.Order),"Missing shared construction control");
            allies.CheckBuilderAccess(own,own.ReportedContact(worker.Id)!,true);
            shared.Capture().Verify();
        }

        // This opening has accepted marches onto idle workers under the
        // old rule. Use the initial report, before boarding or gathering
        // changes those workers' orders. The second guard must also avoid
        // the first guard's accepted destination.
        private static void OccupiedOpening(RecordedMatch match)
        {
            var before=match.Fork(match.StartTick,0);
            foreach(var (seat,start,preferred,expected) in new[]{(6,8,1,6),(6,12,3,7),(7,8,1,6)})
            {
                var view=before.View(seat);
                var site=before.Deployment!.Home(seat).Site;
                var guard=view.Units.Single(c=>c.Seat==seat && c.Kind==Hull.Patrol &&
                    (c.X,c.Y)==site.Muster(start));
                var target=site.Muster(expected);
                var order=match.Inputs.Single(i=>i.Tick==match.StartTick && i.Seat==seat &&
                    i.Origin==InputOrigin.Controller && i.Order.Unit==guard.Id && i.Order.Action==Maneuver.March);
                Require(view.Units.Any(c=>c.Seat==seat && c.Kind==Hull.Worker && c.State==Work.Idle &&
                        (c.X,c.Y)==site.Muster(preferred)) &&
                    !view.Units.Any(c=>(c.X,c.Y)==target) && order.Accepted && (order.Order.X,order.Order.Y)==target,
                    $"Seat {seat} guard {guard.Id} should avoid occupied berth {preferred} and take {expected}");
            }
        }

        // Fresh planning regression on the mixed eight-seat survey. A
        // patrol's preferred berth admits a point but clips its chassis.
        // Revisit the witness when changing the survey or opening formation.
        private static void GuardBerthOrders()
        {
            const int seat=2,preferred=3,start=5,next=6,earlier=2;
            var history=ActiveRoster(2*RidgeCapacity.InitialMobile,RidgeCapacity.Participants,
                RidgeConfig.Standard.ThinkTicks+1,maneuvers:true);
            history.Verify();
            var game=history.Fork(history.StartTick,0);
            var view=game.View(seat);
            var site=game.Deployment!.Home(seat).Site;
            var guard=view.Units.Single(c=>c.Seat==seat && c.Kind==Hull.Patrol && (c.X,c.Y)==site.Muster(start));
            var bad=site.Muster(preferred);
            var goal=site.Muster(next);
            bool Taken(int slot) => view.Units.Any(c=>(c.X,c.Y)==site.Muster(slot));
            Require(view.Config.Fog && !view.Layout.Blocked(bad.X,bad.Y) &&
                !RidgeConvoy.Fits(view.Layout,guard.Kind,bad.X,bad.Y) &&
                Taken(preferred+1) && Taken(start) && !Taken(next) &&
                RidgeConvoy.Fits(view.Layout,guard.Kind,goal.X,goal.Y),"Missing guard clearance and occupancy controls");
            var issued=history.Inputs.Where(row=>row.Origin==InputOrigin.Controller && row.Seat==seat &&
                row.Order.Unit==guard.Id && row.Order.Action==Maneuver.March).ToArray();
            Require(issued.Length==1 && issued[0].Tick==history.StartTick && issued[0].Accepted && (issued[0].Order.X,issued[0].Order.Y)==goal,
                $"Expected accepted guard march to berth {next}, got "+
                string.Join(",",issued.Select(row=>$"{row.Order.X}/{row.Order.Y}/{row.Accepted}")));
            var neighbor=view.Units.Single(c=>c.Seat==seat && c.Kind==Hull.Patrol &&
                (c.X,c.Y)==site.Muster(preferred+1));
            var prior=history.Inputs.Where(row=>row.Origin==InputOrigin.Controller && row.Seat==seat &&
                row.Order.Unit==neighbor.Id && row.Order.Action==Maneuver.March).ToArray();
            Require(prior.Length==1 && prior[0].Accepted && prior[0].Tick==history.StartTick &&
                (prior[0].Order.X,prior[0].Order.Y)==site.Muster(earlier),"Legal guard destination displaced");
            var after=history.Fork(history.StartTick).View(seat).ReportedContact(guard.Id)!;
            Require((after.TargetX,after.TargetY)==goal && after.State==Work.Move,"Guard march did not install");
            var continuing=history.Fork(history.EndTick).View(seat).ReportedContact(guard.Id)!;
            Require((continuing.X,continuing.Y)!=(guard.X,guard.Y) &&
                (continuing.TargetX,continuing.TargetY)==goal,"Guard reversed while marching to its substitute");
            GuardArrival(history,guard,goal,contested:true);
            const int sheltered=8;
            GuardArrival(history,guard,site.Muster(sheltered),contested:false);
            GuardPrivacy(history,guard,goal);
            game.CheckGuardReservations(view,guard,site,preferred,next);
            // The host must still reject the unchanged bad destination.
            var signals=new System.Collections.Generic.List<RidgeRouteSignal>();
            game.RouteObserved+=(id,signal)=>{ if(id==guard.Id) signals.Add(signal); };
            using var control=Scenario.Record(game,watch:true);
            Require(!game.Apply(seat,new Directive(Maneuver.March,guard.Id,bad.X,bad.Y)) &&
                signals.Contains(RidgeRouteSignal.DestinationInvalid) &&
                game.Apply(seat,new Directive(Maneuver.March,guard.Id,goal.X,goal.Y)),
                "Guard fix changed march validation");
            control.Capture().Verify();
            Console.WriteLine($"PASS guard clearance and occupied alternatives, berth {preferred} refused, {next} accepted");
        }

        // Stage a short final approach after the opening assignment. Let
        // the production route finish. A visible threat takes priority.
        // Without one, a guard at a legal station should stay and deploy.
        private static void GuardArrival(RecordedMatch history,Contact guard,(int X,int Y) goal,bool contested)
        {
            int seat=guard.Seat;
            var game=history.Fork(history.StartTick);
            int stride=game.Config.Speed(guard.Kind,game.View(seat).Own)/Duel.Rate;
            Require(stride>0,"Missing guard travel step");
            game.StageReach(guard.Id,(goal.X+stride,goal.Y));
            using var control=Scenario.Record(game,watch:true);
            Scenario.Order(game,seat,new Directive(Maneuver.March,guard.Id,goal.X,goal.Y));
            Scenario.Advance(game,game.Config.ThinkTicks);
            var view=game.View(seat);
            var before=view.ReportedContact(guard.Id)!;
            Require(before.State==Work.Idle && (before.X,before.Y)==goal && (before.TargetX,before.TargetY)==goal &&
                !before.Detail.Deployed,"Guard never arrived at the substitute");
            game.ThinkSelectedControllers(new[]{seat});
            var match=control.Capture();
            match.Verify();
            var orders=match.Inputs.Where(i=>i.Origin==InputOrigin.Controller && i.Seat==seat &&
                i.Order.Unit==guard.Id).ToArray();
            Require(orders.Length==1 && orders[0].Accepted,"Missing or repeated arrival decision");
            var order=orders[0].Order;
            if(contested)
                Require(order.Action==Maneuver.Attack && view.ReportedContact(order.X) is Contact foe &&
                    view.Hostile(foe.Seat),"Guard lost priority on a visible threat");
            else
                Require(order.Action==Maneuver.Operate && order.X==(int)FieldOp.Deploy &&
                    game.View(seat).ReportedContact(guard.Id)!.Detail.Deployed,
                    $"Arrived guard left its legal station for {order.Action} {order.X},{order.Y}");
        }

        private static void GuardPrivacy(RecordedMatch history,Contact guard,(int X,int Y) goal)
        {
            int seat=guard.Seat;
            var first=history.Fork(history.StartTick,0);
            var changed=history.Fork(history.StartTick,0);
            var view=first.View(seat);
            var away=first.WatchReport(RidgeWatch.All).Units.Where(c=>view.Hostile(c.Seat) &&
                c.Kind==Hull.Patrol && view.ReportedContact(c.Id)==null);
            int gap=first.Scale.Gap(Hull.Patrol,Hull.Patrol);
            var move=away.SelectMany(c=>new[]{(c.Id,X:c.X+gap,Y:c.Y),(c.Id,X:c.X-gap,Y:c.Y)})
                .First(d=>!RidgeVision.Current(view,d.X,d.Y) && changed.PressureStand(d.Id,d.X,d.Y));
            changed.StageReach(move.Id,(move.X,move.Y));
            Require(changed.View(seat).ReportedContact(move.Id)==null &&
                SeatPacket(view).SequenceEqual(SeatPacket(changed.View(seat))),"Hidden guard control changed the seat report");
            MatchInput[] Think(Duel branch)
            {
                using var record=Scenario.Record(branch,watch:true);
                branch.ThinkSelectedControllers(new[]{seat});
                var match=record.Capture();
                match.Verify();
                Require(match.Inputs.Any(i=>i.Origin==InputOrigin.Controller && i.Accepted &&
                    i.Order.Unit==guard.Id && i.Order.Action==Maneuver.March &&
                    (i.Order.X,i.Order.Y)==goal),"Missing fresh guard choice");
                return match.Inputs;
            }
            var a=Think(first); var b=Think(changed);
            Require(a.Length==b.Length && a.Zip(b,(x,y)=>SameReceipt(x,y)).All(x=>x) &&
                first.OpponentBytes(seat).SequenceEqual(changed.OpponentBytes(seat)),
                "Concealed patrol changed guard assignments, acceptance or controller memory");
        }

        private static void ReadyHumans(Duel game)
        {
            for(int seat=0;seat<game.SeatCount;seat++)
                if(game.Participants[seat].Controller==RidgeController.Human) Scenario.Order(game,seat,Ready);
        }

        // Inspect both sides of the first planning cut. A Commit, a decision
        // marker or a rejected or redundant order cannot satisfy this check.
        private static void CheckControllerOrders(RecordedMatch match,bool allBots)
        {
            int tick=match.Inputs.First(i=>i.Origin==InputOrigin.Decision).Tick;
            var before=match.Fork(tick,match.Position(tick,true));
            var after=match.Fork(tick);
            Require(tick>0 && before.BothReady && !before.Participants.Paired &&
                before.SeatCount==RidgeCapacity.Participants,"Missing live roster decision");
            int bots=0;
            for(int seat=0;seat<before.SeatCount;seat++)
            {
                var inputs=match.Inputs.Where(i=>i.Seat==seat && i.Tick==tick &&
                    i.Origin is InputOrigin.Controller or InputOrigin.Decision).ToArray();
                if(before.Participants[seat].Controller==RidgeController.Human)
                {
                    Require(inputs.Length==0,$"AI acted for human seat {seat}");
                    continue;
                }
                ++bots;
                var view=before.View(seat);
                before.CheckBotContacts(view);
                var changed=after.View(seat);
                bool attacked=false,gathered=false;
                foreach(var input in inputs.Where(i=>i.Origin==InputOrigin.Controller))
                {
                    var order=input.Order;
                    if(order.Action is not (Maneuver.Attack or Maneuver.Gather)) continue;
                    var actor=view.ReportedContact(order.Unit);
                    var updated=changed.ReportedContact(order.Unit);
                    Require(actor?.Seat==seat && updated?.Seat==seat,$"Seat {seat} ordered another owner's crew");
                    if(order.Action==Maneuver.Attack)
                    {
                        Require(view.ReportedContact(order.X) is Contact target && view.Hostile(target.Seat),
                            $"Seat {seat} ordered an attack on undisclosed or protected actor {order.X}");
                        attacked|=input.Accepted && actor!.AttackId!=order.X && updated!.AttackId==order.X;
                    }
                    else gathered|=input.Accepted && actor!.NodeId!=order.X && updated!.NodeId==order.X;
                }
                Require(inputs.Count(i=>i.Origin==InputOrigin.Decision)==1 && (attacked || !allBots && gathered),
                    $"Seat {seat} did not execute a post-commit order at tick {tick}");
            }
            Require(allBots ? bots==before.SeatCount : bots>0 && bots<before.SeatCount,"Wrong controller mix");
        }

        // All guards stand on the same open span. A teammate and a neutral
        // are closer than either enemy. Keep actor IDs and insertion order
        // fixed while swapping which hostile is nearer.
        private static (byte[] Report,(Directive,bool)[] Commands,byte[] Memory) BotFocus(
            bool sameCloser,int hiddenDirection)
        {
            const int shooter=3,same=0,other=4,ally=5,neutral=2,hidden=6;
            var people=MatchFixtures.People(RidgeCapacity.Participants);
            foreach(int seat in new[]{shooter,ally,neutral})
            {
                var p=people[seat];
                int truce=seat==shooter ? 1<<neutral : seat==neutral ? 1<<shooter : 0;
                people[seat]=new RidgeParticipant(seat,seat==ally ? shooter : seat,p.Faction,
                    seat==shooter ? RidgeController.Computer : RidgeController.Human,p.Bank,truce);
            }
            var game=MatchFixtures.Open(new RidgeRoster(people));
            ReadyHumans(game);
            game.WatchTick();
            int gap=game.Scale.Gap(Hull.Patrol,Hull.Patrol);
            int gun=game.StageRosterGun(shooter,0,automatic:true);
            int friend=game.StageRosterGun(ally,gap,lateral:gap);
            int bystander=game.StageRosterGun(neutral,-gap,lateral:-gap);
            int a=game.StageRosterGun(same,-(sameCloser ? 2 : 3)*gap);
            int b=game.StageRosterGun(other,(sameCloser ? 3 : 2)*gap);
            int unseen=game.StageRosterGun(hidden,hiddenDirection*(game.Config.Sight(Hull.Patrol)+gap));
            game.MarkStagedFixture();
            var view=game.View(shooter);
            game.CheckBotContacts(view);
            Require(view.Config.Fog && view.Friendly(ally) && !view.Hostile(neutral) && !view.Friendly(neutral) &&
                view.Hostile(same) && view.Hostile(other) && view.Hostile(hidden) &&
                view.Own==view.FactionOf(same) && view.Own!=view.FactionOf(other) &&
                view.ReportedContact(unseen)==null && game.View(hidden).ReportedContact(unseen)!=null &&
                new[]{friend,bystander,a,b}.All(id=>view.ReportedContact(id)!=null),
                "Focus fixture did not establish two hostile choices and a hidden guard");
            var report=SeatPacket(view);
            using var journal=Scenario.Record(game,watch:true);
            game.WatchTick();
            var inputs=journal.Capture().Inputs.Where(i=>i.Seat==shooter).ToArray();
            var commands=inputs.Where(i=>i.Origin==InputOrigin.Controller).Select(i=>(i.Order,i.Accepted)).ToArray();
            int expected=sameCloser ? a : b;
            var focus=commands.Single(i=>i.Order.Unit==gun && i.Order.Action==Maneuver.Attack);
            Require(focus.Accepted && focus.Order.X==expected,
                $"Guard {gun} chose {focus.Order.X} instead of visible enemy {expected}");
            Require(CompleteGuardStrike(game,shooter,gun,expected,watch:true).Damage>0,
                $"Guard {gun} failed to hit visible enemy {expected}");
            return (report,commands,inputs.Single(i=>i.Origin==InputOrigin.Decision).Data!);
        }
    }
}
