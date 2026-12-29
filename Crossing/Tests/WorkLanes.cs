#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // A participant ID is not a bank. Use an occupied, asymmetric
        // production deployment. Only the collector and sight probes are staged.
        internal static void ResourceOrderParity()
        {
            var people=MatchFixtures.People(3);
            people[2]=new RidgeParticipant(2,2,Side.Custodians,RidgeController.Human,0);
            var game=MatchFixtures.Open(new RidgeRoster(people));
            CommitRoster(game);
            foreach(int seat in new[]{2,0})
            {
                var start=game.View(seat);
                int bank=start.BankOf(seat),home=HomeNode(start.HomePad);
                var map=start.Layout;
                int worker=Own(game,seat,Hull.Worker).Id,hq=Own(game,seat,Hull.Base).Id;
                Require(bank!=seat && map.Site(home).Seat==bank && start.KnownSeam(home) &&
                    RidgeStanding.SupplyReason(start,home).Length==0,"Bank-swapped starting economy");
                Order(game,seat,Maneuver.RallyNode,hq,home);
                Order(game,seat,Maneuver.Gather,worker,home);
                bool Append(int id,int node)=>game.Apply(seat,new Directive(Maneuver.Gather,id,node,flags:OrderFlags.Append));
                Require(Append(worker,home) && Actor(game,seat,worker).OrderInputs.Length==1,
                    $"Seat {seat} lost its queued supply");
                int other=Enumerable.Range(0,map.DrySites).First(i=>map.Site(i).Seat==bank &&
                    map.Site(i).Type==0 && i!=home && Enumerable.Range(0,game.SeatCount)
                        .All(s=>HomeNode(game.View(s).HomePad)!=i));
                int hidden=Enumerable.Range(0,map.DrySites).First(i=>map.Site(i).Seat==bank &&
                    !map.CoastNode(i) && start.TryProspect(i,out _) && !start.KnownSeam(i));
                int wet=Enumerable.Range(map.DrySites,map.SiteTotal-map.DrySites)
                    .First(i=>start.TryProspect(i,out _) && !start.KnownSeam(i));
                var seam=map.Site(home);
                var size=map.Scale.DryOre(seam.Type);
                var box=new RidgeSite(home,seat,Hull.Worker,seam.X,seam.Y,size.HalfX,size.HalfY,scale:map.Scale,bank:bank);
                var stand=Enumerable.Range(0,RidgeSite.Faces).Select(i=>RidgeConvoy.Door(box,Hull.Sluice,i))
                    .First(p=>RidgeConvoy.Fits(map,Hull.Sluice,p.X,p.Y) && map.Visible(p.X,p.Y,seam.X,seam.Y));
                int rig=game.FleetActor(seat,Hull.Sluice,stand);
                var before=game.View(seat);
                var collector=Actor(game,seat,rig);
                Require(RidgeActions.HarvestAccess(before,collector,home) &&
                    game.Apply(seat,new Directive(Maneuver.Gather,rig,home)) && Append(rig,home),
                    $"Seat {seat} could not harvest its starter with an industrial order");
                void Reject(int id)
                {
                    var view=game.View(seat);
                    var packet=SeatPacket(view);
                    Require(!game.Apply(seat,new Directive(Maneuver.RallyNode,hq,id)) &&
                        !game.Apply(seat,new Directive(Maneuver.Gather,worker,id)) && !Append(worker,id) &&
                        !RidgeActions.HarvestAccess(view,Actor(game,seat,rig),id) &&
                        !game.Apply(seat,new Directive(Maneuver.Gather,rig,id)) && !Append(rig,id) &&
                        packet.SequenceEqual(SeatPacket(game.View(seat))),
                        $"Seat {seat} probed or changed orders through deposit {id}");
                }
                Reject(other); Reject(hidden); Reject(wet);
                Require(RidgeActions.HarvestReason(before,collector,hidden)=="Bring this deposit into sight.",
                    "Collector quoted an unsighted resource as discovered");
                // A visibly used home belonging to another seat on our bank
                // has positive stock. Visibility alone must not authorize it.
                if(seat==2)
                {
                    int occupied=HomeNode(game.View(1).HomePad);
                    game.SetObserverFixture(Own(game,seat,Hull.Patrol).Id,map.PickupAt(occupied,SlotCount/2));
                    var sight=game.View(seat);
                    Require(sight.Observed(occupied) && sight.Remaining[occupied]>0,"Missing shared-bank control");
                    Reject(occupied);
                }
            }
            Console.WriteLine("PASS swapped and third-seat resource orders, private prospects and industrial parity");
        }

        // A real recruit reaches an already-full ore face. No units, money,
        // damage or map positions are injected after setup.
        internal static void WorkLanes()
        {
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                // Keep the home apron visible without revealing a second job.
                int fog=GridField("fog"),phase=GridField("weatherTicks"),night=GridField("nightSight");
                int interval=RidgeConfig.Setting(phase).Step;
                var cfg=Preset((GridField("Worker.ticks"),30),(GridField("startingWorkers"),SlotCount),
                    (GridField("startingGuards"),0),(GridField("alloyFronts"),2),(GridField("sightPercent"),50),(fog,1),
                    (night,RidgeConfig.Setting(night).Min));
                var d=SupplyMatch(cfg,RidgeMap.Reference);
                // Keep clear daylight through the opening, then use a legal
                // phase edit to reach night without any new orders or units.
                Advance(d,2*interval);
                var initial=d.View(seat);
                int home=Own(d,seat,Hull.Base).Id, node=HomeNode(initial.HomePad);
                var starters=initial.Units.Where(a=>a.Seat==seat && a.Kind==Hull.Worker).Select(a=>a.Id).ToArray();
                Contact Get(int id)=>Actor(d,seat,id);
                // Give the recruit a witnessed approach to the same pickup as
                // the first worker. A distant exit may require crossing fog.
                var goal=new RidgeSite(Get(home)).Delivery(0,false);
                Order(d,seat,Maneuver.Rally,home,goal.X,goal.Y);
                Order(d,seat,Maneuver.Train,home,(int)Hull.Worker);
                Until(d,cfg.Duration(Hull.Worker)+Duel.Rate,()=>Get(home).Queued==0,"New hauler blocked");
                int reserve=d.View(seat).Units.Single(a=>a.Seat==seat && a.Kind==Hull.Worker && !starters.Contains(a.Id)).Id;
                Until(d,2*RidgeHomestead.Radius*Duel.Rate/d.MarchSpeed(reserve),()=>At(Get(reserve),goal),
                    $"Seat {seat} recruit never reached the witnessed loading lane");
                foreach(int id in starters.Append(reserve)) Order(d,seat,Maneuver.Duty,id,(int)Duty.Alloy);
                d.Step();
                var full=starters.Select(Get).ToArray();
                Require(full.All(u=>u.NodeId==node) && full.Select(u=>(u.TargetX,u.TargetY)).Distinct().Count()==SlotCount,
                    "Two allied haulers owned one pickup");
                Require(Get(reserve).NodeId<0 && Get(reserve).Standby==Standby.NoLane &&
                    !d.Apply(seat,new Directive(Maneuver.Gather,reserve,node)) && Get(reserve).Duty==Duty.Alloy,
                    "Overbooked a full yard or canceled duty on a refused order");
                int left=starters[0];
                Order(d,seat,Maneuver.Stop,left);
                Require(!Duel.TargetOverlap(Hull.Worker,full[0].TargetX,full[0].TargetY,Hull.Worker,
                    Get(left).TargetX,Get(left).TargetY,initial.Layout.Scale),"Stopped worker still physically blocks the vacancy");
                Until(d,Duel.Rate,()=>Get(reserve).NodeId==node,"Released job remained reserved");
                Require(Get(left).Duty==Duty.Off && Get(left).NodeId<0 && Get(reserve).TargetX==full[0].TargetX &&
                    Get(reserve).TargetY==full[0].TargetY,"Reassigned the wrong vacancy");

                // Give this worker two known alternatives to the busy home.
                var map=initial.Layout;
                int local=Enumerable.Range(0,SiteCount).Single(i=>map.Site(i).Seat==seat && map.Site(i).Type==1);
                int inland=Mine(seat);
                long Distance(int index)
                {
                    var p=map.Site(index);
                    long dx=p.X-full[0].X,dy=p.Y-full[0].Y;
                    return dx*dx+dy*dy;
                }
                int closer=Distance(local)<Distance(inland) ? local : inland;
                var blind=d.View(seat);
                Require(!blind.Observed(closer) && !blind.KnownSeam(closer) && blind.Remaining[closer]<0 &&
                    !d.Apply(seat,new Directive(Maneuver.Gather,left,closer)),
                    "Alternate supply should start undiscovered");
                Adjust(d,fog,0);
                var open=d.View(seat);
                Require(open.Remaining[local]>0 && open.Remaining[inland]>0,"Missing alternate supply");
                Order(d,seat,Maneuver.Duty,left,(int)Duty.Alloy);
                d.Step();
                Require(Get(left).NodeId==closer,$"Seat {seat} ignored nearer seam {closer} in favor of {Get(left).NodeId}");
                // A dated survey can outlive sight of the deposit. The work
                // face is nearer than the seam centre and can still be lit.
                // Prove the actual destination goes dark before requiring a stop.
                var hand=Get(left);
                int tx=hand.TargetX,ty=hand.TargetY;
                var exposed=d.View(seat);
                Require(exposed.Observed(closer) && RidgeVision.Current(exposed,tx,ty),
                    "Dispatch lacked current sight of the supply route");
                Adjust(d,fog,1);
                var day=d.View(seat);
                bool daySight=RidgeVision.Current(day,tx,ty);
                Adjust(d,phase,interval);
                var hidden=d.View(seat);
                Require(RidgeTactics.Light(hidden.Config,d.Tick)==hidden.Config.NightSight,"Expected night");
                Require(hidden.KnownSeam(closer) && !hidden.Observed(closer) &&
                    hidden.Remaining[closer]==exposed.Remaining[closer] &&
                    hidden.SurveyTick(closer)==exposed.SurveyTick(closer) && !RidgeVision.Current(hidden,tx,ty),
                    "A dated survey must not supply live sight of the pickup");
                Until(d,Duel.Rate,()=>Get(left).NodeId<0 && Get(left).Standby==Standby.Unsafe,
                    "Lost visibility of a queued trip but kept following it");
                Console.WriteLine($"PASS seat {seat} survey {hidden.SurveyTick(closer)}, pickup sight by day {daySight}, hidden by night, stopped at {d.Tick}");
                foreach(int id in starters.Append(reserve)) Order(d,seat,Maneuver.Stop,id);
                Adjust(d,fog,0);
                Advance(d,2*Duel.Rate);
                Require(starters.Append(reserve).Select(Get).All(u=>u.Duty==Duty.Off && u.State==Work.Idle && u.NodeId<0) &&
                    d.View(seat).Stock==initial.Stock-cfg.Price(Hull.Worker),"Revealing work restarted a canceled task");
            }
            AdjacentPickups();
            DeliveryClearance();
            Console.WriteLine("PASS home berths on both banks: full, refused order, single vacancy, nearer safe source, fog interrupted and group Stop");
        }

        // Feed the chooser successive private reports with a loaded hauler
        // stopped beside an idle worker. No test-only motion is sent to Core.
        private static void DeliveryClearance()
        {
            foreach (int seat in new[] { 0, 1 })
            {
                var cfg = Preset((GridField("startAlloy"), 0), (GridField("startingWorkers"), 2));
                var d = Scenario.Open(Arena.Ridge, Side.FarShore, Side.Custodians, cfg);
                Require(d.Apply(0, Ready) && d.Apply(1, Ready), "Unloading test readiness");
                d.Step();
                var site = new RidgeSite(Own(d, seat, Hull.Base));
                var workers = d.View(seat).Units.Where(c => c.Kind == Hull.Worker).ToArray();
                int idle = workers[0].Id, carrier = workers[1].Id;
                var brain = Duel.TrialOpponent();
                int tick = 1;
                void Report(bool expectMove, Duty duty = Duty.Off, bool held = false)
                {
                    var v = d.View(seat);
                    v.Tick = tick;
                    tick += cfg.ThinkTicks;
                    for(int site=0;site<v.Remaining.Length;site++) v.Remaining[site]=0;
                    var a = v.Units.Single(c => c.Id == idle);
                    var b = v.Units.Single(c => c.Id == carrier);
                    (a.X, a.Y) = (a.TargetX, a.TargetY) = site.Delivery(2, true);
                    (b.X, b.Y) = site.Delivery(3, true);
                    (b.TargetX, b.TargetY) = site.Delivery(3, false);
                    a.Duty = duty;
                    b.State = Work.Return;
                    b.Cargo = cfg.Load(false);
                    b.RouteHeld = held;
                    int moves = 0;
                    brain(v, (owner, order) =>
                    {
                        if (order.Action != Maneuver.March || (order.Unit != idle && order.Unit != carrier)) return false;
                        Require(owner == seat && order.Unit == idle &&
                            Enumerable.Range(0, BerthCount).Any(i => site.Muster(i) == (order.X, order.Y)) &&
                            v.Layout.Clear(a.X, a.Y, order.X, order.Y), "Invalid release of a busy receiving face");
                        moves++;
                        return true;
                    });
                    Require(moves == (expectMove ? 1 : 0), $"Seat {seat} unloading moves {moves}, expected {expectMove}");
                }
                Report(false);
                Report(false, Duty.Service);
                Report(false, held: true);
                Report(false);
                Report(true);
            }
            Console.WriteLine("PASS both banks: blocked delivery retains carrier, duty and held route, moves only idle crew");
        }

        // New surveys spread reserves apart. Keep real occupied jobs on
        // both outer lanes and isolate a neighbouring seam in the private
        // AI report. The return trip must retain its earlier pickup claim.
        private static void AdjacentPickups()
        {
            foreach(int bank in new[]{0,1})
            foreach(int facing in new[]{0,SlotCount-1})
            {
                var cfg=Preset((GridField("startAlloy"),RidgeEconomy.Price(Hull.Worker)),
                    (GridField("Worker.ticks"),30),(GridField("gatherTicks"),90));
                var west=facing==0 ? Side.Custodians : Side.FarShore;
                var east=facing==0 ? Side.FarShore : Side.Custodians;
                var d=Scenario.Open(Arena.Ridge,west,east,cfg,survey:RidgeMap.Reference);
                CommitRoster(d);
                int seat=bank;
                var first=d.View(seat);
                var map=first.Layout;
                int ore=HomeNode(first.HomePad),rare=Mine(bank)+1;
                var ids=first.Units.Where(c=>c.Seat==seat && c.Kind==Hull.Worker).Select(c=>c.Id).ToArray();
                Order(d,seat,Maneuver.Train,Own(d,seat,Hull.Base).Id,(int)Hull.Worker);
                Advance(d,cfg.Duration(Hull.Worker));
                int spare=d.View(seat).Units.Single(c=>c.Seat==seat && c.Kind==Hull.Worker && !ids.Contains(c.Id)).Id;
                var vacancy=map.PickupAt(ore,facing);
                var other=map.PickupAt(ore,facing==0 ? 1 : facing-1);
                int gap=map.Scale.Gap(Hull.Worker,Hull.Worker),sign=Math.Sign(vacancy.X-other.X);
                var conflict=(X:vacancy.X+sign*(gap-1),Y:vacancy.Y);
                var clear=(X:vacancy.X+sign*gap,Y:vacancy.Y);
                Require(sign!=0 && Duel.TargetOverlap(Hull.Worker,conflict.X,conflict.Y,Hull.Worker,vacancy.X,vacancy.Y,map.Scale) &&
                    !Duel.TargetOverlap(Hull.Worker,clear.X,clear.Y,Hull.Worker,vacancy.X,vacancy.Y,map.Scale),
                    "Collector gap threshold");
                for(int i=0;i<SlotCount;i++)
                {
                    d.StageReach(ids[i],map.PickupAt(ore,i));
                    Order(d,seat,Maneuver.Gather,ids[i],ore);
                }
                int holder=ids[facing];
                var brain=Duel.TrialOpponent();
                void Check(bool available)
                {
                    var v=d.View(seat);
                    // A detached seat report can stage a 1 mm overlap on
                    // another seam without changing shared survey geometry.
                    for(int i=0;i<v.Remaining.Length;i++) if(i!=ore) v.Remaining[i]=0;
                    var occupant=v.Units.Single(u=>u.Id==holder);
                    if(occupant.NodeId==ore)
                    {
                        occupant.NodeId=rare;
                        if(occupant.State==Work.Gather) (occupant.TargetX,occupant.TargetY)=conflict;
                    }
                    int attempts=0;
                    brain(v,(owner,order)=>
                    {
                        if(order.Action!=Maneuver.Gather || order.Unit!=spare || order.X!=ore) return false;
                        attempts++;
                        return d.Apply(owner,order);
                    });
                    Require(attempts==(available?1:0) && (Actor(d,seat,spare).NodeId==ore)==available,
                        $"Seat {seat} made {attempts} attempts with adjacent pickup available={available}");
                }
                Require(!d.Apply(seat,new Directive(Maneuver.Gather,spare,ore)),"Full pickup accepted");
                Check(false);
                Until(d,cfg.GatherTicks+Rate,()=>Actor(d,seat,holder).State==Work.Return,
                    "Adjacent pickup did not start delivery");
                Require(!d.Apply(seat,new Directive(Maneuver.Gather,spare,ore)),"Return lost pickup reservation");
                Check(false);
                Order(d,seat,Maneuver.Stop,holder);
                var exit=map.PickupAt(ore,facing==0?SlotCount-1:0);
                March(d,seat,holder,exit);
                var guard=Own(d,seat,Hull.Patrol);
                March(d,seat,guard.Id,vacancy);
                Require(!d.Apply(seat,new Directive(Maneuver.Gather,spare,ore)),"Ignored patrol target");
                Check(false);
                Order(d,seat,Maneuver.Stop,guard.Id);
                Check(true);
                var won=Actor(d,seat,spare);
                Require((won.TargetX,won.TargetY)==vacancy,$"Seat {seat} did not reclaim {vacancy}");
                Console.WriteLine($"PASS bank {bank} lane {facing}: live reservation and adjacent AI return, patrol and release");
            }
        }
    }
}
