#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.OrderFlags;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static void OrderChecks()
        {
            PrivateOrderReasons();
            CautiousOrder();
            VanishedTarget();
            ReturningCrewOrder();
            PaidOrderDecisions();
            InterruptedOrder(0, true);
            InterruptedOrder(0, false);
            InterruptedOrder(1, false);
        }

        // Reproduce the legal scale opening through the player commands. Three
        // flush towers and one voluntarily parked worker leave no Heavy exit.
        // Solo alone permits pause. Repeat the same orders on both real seats
        // with the full report codec, without sending solo data to a guest.
        private static void InterruptedOrder(int seat, bool solo)
        {
            const int seed = 68231;
            var cfg = CapacityRules(("startAlloy", 2000), ("startRare", 100), ("fog", 0),
                ("heavyYard", 0), ("progression", 0), ("Tower.ticks", 30), ("Heavy.ticks", 60));
            var board = RidgeMap.Generate(seed, false);
            var d = new Duel(Arena.Ridge, Side.Custodians, Side.FarShore, cfg, solo, survey:board, deployments:2);
            using var recording = Scenario.Record(d, 60, 15, seed:seed);
            var changes = new List<RidgeOrderResult>();
            d.OrderChanged += changes.Add;
            var crew = d.View(seat).Units.Where(u => u.Seat == seat && u.Kind != Hull.Base)
                .OrderBy(u => u.Kind != Hull.Worker).Select(u => u.Id).ToArray();
            // Exercise a flush build on a real patch in the assigned
            // district. Keep the pickup on its surveyed seam, and clear the
            // watch from the flanks before moving the tower crews.
            var start = d.View(seat);
            int node = HomeNode(start.HomePad);
            var pad = board.Pad(start.HomePad);
            var tower = board.Scale.Site(Hull.Tower);
            var baseSize = board.Scale.Site(Hull.Base);
            int side = baseSize.HalfX + tower.HalfY, down = baseSize.HalfY + tower.HalfX;
            int stand = tower.HalfY + board.Scale.Service(Hull.Worker);
            (int X,int Y)[] Deploy()
            {
                const int pitch = RidgeMap.ReliefPitch;
                int distance = side + stand;
                // Free up the former HQ during the site search. No one
                // has committed yet. Only the private district is visible.
                var ground=start.Layout.WithSites(Array.Empty<RidgeSite>());
                for(int r=1;r<=RidgeHomestead.SearchReach/pitch;r++)
                for(int i=-r;i<=r;i++)
                for(int j=-r;j<=r;j++)
                {
                    if(Math.Max(Math.Abs(i),Math.Abs(j))!=r) continue;
                    int px=pad.X+i*pitch, py=pad.Y+j*pitch;
                    var hq=new RidgeSite(0,seat,Hull.Base,px,py,scale:board.Scale);
                    RidgeSite Tower(int tx,int ty)=>new RidgeSite(0,seat,Hull.Tower,tx,ty,900,board.Scale);
                    var walls=new[]{hq,Tower(px-side,py),Tower(px+side,py),Tower(px,py+down)};
                    if(!walls.All(site=>ground.Fits(site))) continue;
                    // The paid producer later tests every real exit.
                    // First reserve the only intended release lane.
                    var exit=RidgeConvoy.Door(hq,Hull.Heavy,2);
                    var points=new (int X,int Y)[]
                    {
                        (px-distance,py),(px+distance,py),(px,py+down+stand),exit,
                        board.PickupAt(node,SlotCount/2),(px-10000,py-18300),(px+10000,py-18300),
                        (px+6000,py-18300),(px+17000,py-18300)
                    };
                    bool FreePickup(int slot)
                    {
                        var p=board.PickupAt(node,slot);
                        return walls.Skip(1).All(site=>!Duel.BlocksFoundation(site,start.Own,Hull.Worker,p.X,p.Y,0)) &&
                            ground.InHomeland(seat,start.HomePad,p.X,p.Y) && !ground.Blocked(p.X,p.Y);
                    }
                    int free=Enumerable.Range(0,SlotCount).OrderBy(i=>Math.Abs(i-SlotCount/2)).Where(FreePickup).DefaultIfEmpty(-1).First();
                    if(free<0) continue;
                    points[4]=board.PickupAt(node,free);
                    if(points.Any(q=>!ground.InHomeland(seat,start.HomePad,q.X,q.Y) || ground.Blocked(q.X,q.Y)) ||
                        !RidgeConvoy.Clear(ground,Hull.Worker,exit.X,exit.Y,px,py-17000) ||
                        !RidgeConvoy.Clear(ground,Hull.Lead,px-10000,py-18300,px-12500,py-18300) ||
                        !RidgeHomestead.Survey(start,px,py).Allowed) continue;
                    Order(d,seat,Maneuver.FoundHome,0,px,py);
                    bool ready=true;
                    foreach(int role in Enumerable.Range(0,crew.Length).OrderBy(i=>i<SlotCount))
                    {
                        var p=points[role];
                        if(!RidgeHomestead.CanPlaceCrew(d.View(seat),crew[role],p.X,p.Y)) { ready=false; break; }
                        Scenario.Order(d,seat,new Directive(Maneuver.FoundHome,crew[role],p.X,p.Y,flags:Exact));
                    }
                    if(ready) return points;
                }
                throw new InvalidOperationException($"No supported blocked exit in district {start.HomePad} on {board.Code}");
            }
            var poses=Deploy();
            var v=d.View(seat);
            var baseActor=Own(d,seat,Hull.Base);
            int home=baseActor.Id, x=baseActor.X, y=baseActor.Y;
            var gate=poses[3];
            CapacityStart(d);
            Order(d, seat, Maneuver.Gather, crew[4], node);
            Until(d, 20 * Rate, () => Actor(d, seat, crew[4]).Cargo > 0, "Load before interruption");
            Order(d, seat, Maneuver.Stop, crew[4]);
            int cargo = Actor(d, seat, crew[4]).Cargo;
            int opening = d.View(seat).Stock;
            var sites = new[] { (X:x-side, Y:y), (X:x+side, Y:y), (X:x, Y:y+down) };
            var invalid = new Directive(Maneuver.PlaceTower, crew[0], x-side+1, y, 900, Direct);
            Require(RidgeOrderResult.PreviewSite(d.View(seat), invalid).Reason == RidgeReason.Position &&
                !d.Apply(seat, invalid, out var bad) && bad.Stage == RidgeOrderStage.Refused &&
                bad.Reason == RidgeReason.Position && d.View(seat).Stock == opening, "Overlap accepted or charged");
            for (int i = 0; i < sites.Length; ++i)
                Scenario.Order(d, seat, new Directive(Maneuver.PlaceTower, crew[i], sites[i].X, sites[i].Y, 900, Direct));
            Until(d, Rate, () => Actor(d, seat, crew[0]).FoundationId > 0, "First builder commitment");
            int foundation = Actor(d, seat, crew[0]).FoundationId;
            Order(d, seat, Maneuver.Stop, crew[0]);
            Until(d, 3 * Rate, () => d.View(seat).Units.Count(u=>u.Seat==seat && u.Kind==Hull.Tower && u.BuildTicks==0)==2 &&
                Actor(d, seat, crew[2]).State==Work.Idle, "Both flank towers must be built before resuming");
            int towersPaid = opening - sites.Length * cfg.Price(Hull.Tower);
            Require(Actor(d, seat, foundation).BuildTicks > 0 && d.View(seat).Stock == towersPaid,
                "Interrupted tower lost payment or built itself");
            if (solo) Order(d, seat, Maneuver.Pause, 1);
            int tick = d.Tick;
            // Keep an actual queued itinerary, distinct from the producer queue,
            // across the same paused operation boundary.
            var patrol = poses[5];
            var outbound = new Directive(Maneuver.March, crew[5], patrol.X-2500, patrol.Y, flags:Direct | Exact);
            var back = new Directive(Maneuver.March, crew[5], patrol.X, patrol.Y, flags:Append | Direct | Exact);
            Scenario.Order(d, seat, outbound);
            Require(d.Apply(seat, back, out var queued) && queued.Stage == RidgeOrderStage.Queued, "Patrol queue");
            Order(d, seat, Maneuver.ResumeSite, crew[2], foundation);
            int before = recording.InputCount;
            var replaced = d.SaveState();
            var train = new Directive(Maneuver.Train, home, (int)Hull.Heavy);
            Require(d.Apply(seat, train, out var reserved) && reserved.Stage == RidgeOrderStage.Reserved &&
                reserved.Tick == tick && reserved.Alloy == cfg.Price(Hull.Heavy) &&
                reserved.Rare == cfg.RareCost(Hull.Heavy), "Training quote or ticket changed");
            var paid = d.SaveState();
            var job = Actor(d, seat, home).Jobs.Single();
            int balance = towersPaid - job.Alloy, premium = v.Rare - job.Rare;
            Require(job.Id == reserved.Ticket && recording.InputCount == before + 1 &&
                changes.Count == 1 && changes[0].Stage == RidgeOrderStage.Reserved &&
                d.View(seat).Stock == balance && Actor(d, seat, crew[2]).FoundationId == foundation,
                "Replacement charged or lost the committed foundation");
            if (solo) Order(d, seat, Maneuver.Pause, 0);
            Order(d, seat, Maneuver.Grid, 0, RidgeGrid.Defence);
            int progress = Actor(d, seat, home).QueueTicks;
            Until(d, 30 * Rate, () => Actor(d, seat, foundation).BuildTicks == 0, "Second builder completion");
            var power = RidgeOrderResult.Current(ShelterPacket(d, seat), home, job.Id);
            Require(power.Stage == RidgeOrderStage.Blocked && power.Reason == RidgeReason.Power &&
                Actor(d, seat, home).QueueTicks == progress && Actor(d, seat, home).Jobs.Single().Equals(job) &&
                d.View(seat).Stock == balance && d.View(seat).Rare == premium && changes.Count == 1,
                "Power loss advanced, settled or repriced the job");
            var outage = CapacityReplay(recording, d);
            Order(d, seat, Maneuver.Grid, 0, RidgeGrid.Production);
            Order(outage, seat, Maneuver.Grid, 0, RidgeGrid.Production);
            int window = job.Duration + job.DeployTicks + Rate;
            Advance(d, window); Advance(outage, window);
            var held = ShelterPacket(d, seat);
            var blocked = RidgeOrderResult.Current(held, home, job.Id);
            Require(blocked.Stage == RidgeOrderStage.Blocked && blocked.Reason == RidgeReason.Exit &&
                blocked.Pending == 1 && blocked.Alloy == job.Alloy && blocked.Rare == job.Rare &&
                held.Units.Single(u => u.Id == home).Jobs.Single().Equals(job) && At(Actor(d, seat, crew[3]), gate) &&
                held.Stock == balance && held.Rare == premium && changes.Count == 1 &&
                d.SaveState().SequenceEqual(outage.SaveState()),
                $"Blocked departure lost its paid reservation on {board.Code} HQ {x},{y} gate={gate} " +
                $"at {d.Tick}, stage={blocked.Stage}/{blocked.Reason}, pending={blocked.Pending}, free={held.Stock}, " +
                $"events={changes.Count}, crew {crew[3]} at {Actor(d,seat,crew[3]).X},{Actor(d,seat,crew[3]).Y}, " +
                $"positions {string.Join(" ",held.Units.Where(u=>u.Seat==seat).Select(u=>$"{u.Id}:{u.Kind}@{u.X-x},{u.Y-y} heading={u.Heading} construction={u.BuildTicks}"))}");
            var saved = RecordedMatch.Decode(recording.Capture().Encode());
            saved.Verify();
            var one = saved.Fork(tick, before);
            var two = saved.Fork(tick, before + 1);
            Require(replaced.SequenceEqual(one.SaveState()) && paid.SequenceEqual(two.SaveState()) &&
                one.Paused == solo && two.Paused == solo && Actor(one, seat, home).Queued == 0 &&
                Actor(two, seat, home).Jobs.Single().Equals(job) && Actor(two, seat, crew[4]).Cargo == cargo &&
                Actor(one, seat, crew[5]).Orders.Single().Equals(back) && Actor(two, seat, crew[5]).Orders.Single().Equals(back) &&
                At(Actor(d, seat, crew[5]), patrol) && Actor(d, seat, crew[5]).Orders.Length == 0,
                "Wrong operation boundary or cargo after restore");
            var restored = saved.Fork(d.Tick);
            var resumed = new List<RidgeOrderResult>();
            restored.OrderChanged += resumed.Add;
            Require(SeatPacket(held).SequenceEqual(SeatPacket(restored.View(seat))), "Restored owner report drift");
            if (!solo)
            {
                var rival = ShelterPacket(d, 1 - seat);
                var masked = RidgeOrderResult.Current(rival, home, job.Id);
                Require(masked.Ticket == 0 && masked.Alloy == 0 && masked.Pending == 0 &&
                    rival.Units.Single(u => u.Id == home).Jobs.Length == 0 &&
                    rival.Units.Single(u => u.Id == crew[4]).Cargo == 0 &&
                    SeatPacket(rival).SequenceEqual(SeatPacket(restored.View(1 - seat))), "Rival saw private work or cargo");
            }
            var cancel = new Directive(Maneuver.CancelJob, home, job.Id);
            var cancelled = saved.Fork(d.Tick);
            using var refundHistory = Scenario.Record(cancelled, seed:seed);
            var refund = new List<RidgeOrderResult>();
            cancelled.OrderChanged += refund.Add;
            Require(cancelled.Apply(seat, cancel) && !cancelled.Apply(seat, cancel) &&
                refund.Single().Stage == RidgeOrderStage.Cancelled && refund[0].Ticket == job.Id &&
                cancelled.View(seat).Stock == towersPaid && cancelled.View(seat).Rare == v.Rare,
                "Repeated blocked cancellation refunded twice");
            var destroyed = Scenario.Fork(saved, d.Tick);
            var losses = new List<RidgeOrderResult>();
            destroyed.OrderChanged += losses.Add;
            destroyed.DamagePost(home, 0);
            Advance(destroyed, 5);
            Require(losses.Single().Stage == RidgeOrderStage.Destroyed && losses[0].Ticket == job.Id &&
                !destroyed.Apply(seat, cancel) && destroyed.View(seat).Stock == balance &&
                destroyed.View(seat).Rare == premium && destroyed.View(seat).Units.All(u => u.Seat != seat || u.Kind != Hull.Heavy),
                "Lost producer refunded or spawned an orphan");
            var clear = new Directive(Maneuver.March, crew[3], x, y-17000, flags:Direct | Exact);
            foreach (var branch in new[] { d, restored, cancelled })
            {
                Scenario.Order(branch, seat, clear);
                Advance(branch, 6 * Rate);
                Require(!branch.Apply(seat, cancel) && Actor(branch, seat, home).Queued == 0 &&
                    Actor(branch, seat, crew[4]).Cargo == cargo, "Release lost cargo or allowed a late cancellation");
            }
            var child = d.View(seat).Units.Single(u => u.Seat == seat && u.Kind == Hull.Heavy);
            Require(changes.Count == 2 && changes[1].Stage == RidgeOrderStage.Completed &&
                changes[1].Ticket == job.Id && changes[1].Actor == child.Id && resumed.Single().Equals(changes[1]) &&
                d.View(seat).Stock == balance && d.View(seat).Rare == premium &&
                d.SaveState().SequenceEqual(restored.SaveState()) && refund.Count == 1 &&
                cancelled.View(seat).Units.All(u => u.Seat != seat || u.Kind != Hull.Heavy),
                "Deployment duplicated a child, actor ID, charge or refund");
            RecordedMatch.Decode(refundHistory.Capture().Encode()).Verify();
            var final = RecordedMatch.Decode(recording.Capture().Encode());
            final.Verify();
            Require(final.Fork(d.Tick).SaveState().SequenceEqual(d.SaveState()), "Release replay drift");
            Console.WriteLine($"PASS seat {seat} solo {solo}, tick {tick} ops {before}/{before+1}, builder #{crew[2]} " +
                $"site #{foundation}, ticket {job.Id}, cargo {cargo}, stock {balance}, paid once, released #{child.Id} " +
                $"at {changes[1].Tick} once, independent refund and staged loss once each");
        }

        private static void VanishedTarget()
        {
            var d = IntentMatch();
            using var capture = Scenario.Record(d);
            int id = d.SpanFixture(0, Hull.Patrol, 0, -7600);
            int target = d.SpanFixture(1, Hull.Worker, 0, 4400);
            int x = d.View(0).Layout.SpanX(0) - 7600, y = d.View(0).Layout.SpanY(0);
            d.Step();
            Order(d, 0, Maneuver.Pause, 1);
            var move = new Directive(Maneuver.March, id, x+1700, y, flags:Direct | Exact);
            var attack = new Directive(Maneuver.Attack, id, target, flags:Append | Direct);
            var back = new Directive(Maneuver.March, id, x, y, flags:Append | Direct | Exact);
            Scenario.Order(d, 0, move);
            Require(d.Apply(0, attack, out var first) && first.Stage == RidgeOrderStage.Queued &&
                d.Apply(0, back, out var second) && second.Stage == RidgeOrderStage.Queued &&
                first.Tick == second.Tick && first.Pending == 1 && second.Pending == 2 &&
                Actor(d, 0, id).Orders.SequenceEqual(new[] { attack, back }),
                "Two paused legs were not accepted in order");
            var history = capture.Capture();
            history.Verify();
            var control = Scenario.Fork(history, d.Tick);
            Order(control, 0, Maneuver.Pause, 0);
            Until(control, Rate * 10, () => Actor(control, 0, id).AttackId == target, "Live focus not activated");
            Require(Actor(control, 0, id).Orders.Single().Equals(back), "Successful focus dropped the return leg");
            d.StrikeSite(target);
            int decoy = d.SpanFixture(1, Hull.Worker, 0, 4400);
            var changes = new List<RidgeOrderResult>();
            d.OrderChanged += changes.Add;
            Order(d, 0, Maneuver.Pause, 0);
            int count = capture.InputCount;
            Advance(d, 6 * Rate);
            var view = ShelterPacket(d, 0);
            var stopped = view.Units.Single(u => u.Id == id);
            var shown = RidgeOrderResult.Current(view, id);
            Require(At(stopped, (move.X, y)) && stopped.AttackId <= 0 && stopped.Orders.Length == 0 &&
                stopped.Standby == Standby.NoWork && shown.Stage == RidgeOrderStage.Interrupted &&
                shown.Reason == RidgeReason.QueueEnded && changes.Single().Reason == shown.Reason &&
                changes[0].Stage == RidgeOrderStage.Refused && changes[0].Ticket == 0 &&
                RidgeStanding.Support(view, stopped) == RidgeOrderResult.Describe(shown.Reason) &&
                capture.InputCount == count && decoy != target && Actor(d, 1, decoy).Health > 0,
                "Vanished focus selected a decoy, moved to an ID, replayed a command or retained the tail");
            Scenario.Order(d, 0, back);
            Until(d, Rate * 10, () => At(Actor(d, 0, id), (x,y)), "Fresh return order failed");
            capture.Capture().Verify();
            Console.WriteLine("PASS vanished focus cleared the valid return, no ID substitution, explicit return accepted");
        }

        private static void PrivateOrderReasons()
        {
            var d = CapacityGame(CapacityRules(("startAlloy", 2000)), solo:false);
            using var capture = Scenario.Record(d, seed:68231);
            CapacityStart(d);
            var lot = ScaleLot(d, Hull.Depot, 5700, 137, 1);
            int builder = Own(d, 0, Hull.Worker).Id;
            var order = new Directive(Maneuver.PlaceDepot, builder, lot.X, lot.Y, lot.Heading, Direct);
            int hidden = d.StageScaleActor(1, Hull.Depot, (lot.X, lot.Y), lot.Heading);
            var twin = Scenario.Fork(capture.Capture(), d.Tick);
            twin.StrikeSite(hidden);
            d.Step(); twin.Step();
            Require(d.View(0).Units.All(u => u.Id != hidden) && Actor(d, 1, hidden).Health > 0 &&
                twin.View(1).Units.All(u => u.Id != hidden) && SeatPacket(d.View(0)).SequenceEqual(SeatPacket(twin.View(0))),
                "Hidden twin setup differed");
            int patrol = Own(d, 0, Hull.Patrol).Id;
            foreach (var probe in new[]
            {
                new Directive(Maneuver.March, hidden, lot.X, lot.Y, flags:Direct | Exact),
                new Directive(Maneuver.Attack, hidden, patrol),
                new Directive(Maneuver.Attack, patrol, hidden),
                new Directive(Maneuver.Attack, patrol, hidden, flags:Append | Direct)
            })
                Require(!d.Apply(0, probe, out var a) && !twin.Apply(0, probe, out var b) &&
                    a.Equals(b) && a.Reason != RidgeReason.None && a.Actor == 0 && a.Ticket == 0,
                    $"Order reason exposed a hidden actor via {probe.Action}");
            var preview = RidgeOrderResult.PreviewSite(d.View(0), order);
            Require(preview.Stage == RidgeOrderStage.Preview && preview.Equals(RidgeOrderResult.PreviewSite(twin.View(0), order)) &&
                d.Apply(0, order, out var live) && twin.Apply(0, order, out var empty) && live.Equals(empty) &&
                live.Stage == RidgeOrderStage.Reserved && live.Alloy == preview.Alloy &&
                SeatPacket(d.View(0)).SequenceEqual(SeatPacket(twin.View(0))), "Location disclosed an unseen obstruction");

            var busy = CapacityGame(CapacityRules(("startAlloy", 2000)), solo:false);
            using var busyHistory = Scenario.Record(busy, seed:68231);
            CapacityStart(busy);
            int coworker = busy.StageScaleActor(0, Hull.Worker, (lot.X, lot.Y));
            var initial = busy.View(0);
            var warning = RidgeOrderResult.PreviewSite(initial, order);
            Require(warning.Stage == RidgeOrderStage.Warning && warning.Reason == RidgeReason.Occupied &&
                busy.Apply(0, order, out var paid) && paid.Stage == RidgeOrderStage.Reserved &&
                busy.View(0).Stock == initial.Stock - paid.Alloy && At(Actor(busy, 0, coworker), (lot.X, lot.Y)),
                "Visible occupant vetoed work, moved automatically or lost payment");

            var poor = CapacityGame(CapacityRules(("startAlloy", 0)), solo:false);
            using var poorHistory = Scenario.Record(poor, seed:68231);
            CapacityStart(poor);
            var actor = Own(poor, 0, Hull.Base);
            var roster = RidgeRecruitment.From(poor.View(0));
            Require(RidgeOrderResult.PreviewSite(poor.View(0), order).Reason == RidgeReason.Budget &&
                !poor.Apply(0, order, out var denied) && denied.Reason == RidgeReason.Budget &&
                !poor.Apply(0, new Directive(Maneuver.Train, actor.Id, (int)Hull.Worker), out var refused) &&
                refused.Ticket == 0 && refused.Alloy == 0 && refused.Reason == RidgeReason.Budget &&
                refused.Reason == RidgeOrderResult.From(roster.Check(actor, Hull.Worker)),
                "Insufficient stock diverged between preview and authority");
            Console.WriteLine("PASS private twin refusal, visible warning, legal obstruction, placement and training budget");
        }

        private static void CautiousOrder()
        {
            var d = IntentMatch(fog:true);
            using var capture = Scenario.Record(d);
            int id = d.SpanFixture(0, Hull.Patrol, 0, -7400);
            int gun = d.SpanFixture(1, Hull.Heavy, 0, 16000);
            int x = d.View(0).Layout.SpanX(0) + 4600, y = d.View(0).Layout.SpanY(0);
            var wait = new Directive(Maneuver.March, id, x, y, flags:Cautious | Exact);
            var go = new Directive(Maneuver.March, id, x, y, flags:Direct | Exact);
            Require(d.View(0).Units.All(u => u.Id != gun) && d.Apply(0, wait, out var allowed) &&
                allowed.Reason == RidgeReason.None && allowed.Stage == RidgeOrderStage.Accepted, "Hidden threat vetoed exact order");
            Until(d, 10 * Rate, () => Actor(d, 0, id).Standby == Standby.Unsafe, "Visible threat failed to hold");
            var view = ShelterPacket(d, 0);
            var held = RidgeOrderResult.Current(view, id);
            var crew = Actor(d, 0, id);
            Require(view.Units.Any(u => u.Id == gun) && held.Stage == RidgeOrderStage.Blocked &&
                held.Reason == RidgeReason.Unsafe && crew.Flags == wait.Flags && crew.TargetX == x &&
                d.Apply(0, go, out var directed) && directed.Reason == RidgeReason.None,
                "Risk explanation or direct override failed");
            d.Step();
            var moving = Actor(d, 0, id);
            Require(moving.X > crew.X && moving.TargetX == x && moving.Flags == go.Flags,
                "Direct override did not honor the exact point");
            capture.Capture().Verify();
            Console.WriteLine("PASS cautious exact destination held on sight, direct order voluntarily reopened it");
        }

        private static void ReturningCrewOrder()
        {
            var d = Match(Preset((GridField("startAlloy"), 0), (GridField("startingWorkers"), 1),
                (GridField("startingGuards"), 1), (GridField("fog"), 0)));
            int hq = Own(d, 0, Hull.Base).Id, guard = Own(d, 0, Hull.Patrol).Id;
            d.StrikeSite(Own(d, 0, Hull.Worker).Id);
            d.Step();
            d.StageDoor(hq, guard);
            var changes = new List<RidgeOrderResult>();
            d.OrderChanged += changes.Add;
            var train = new Directive(Maneuver.Train, hq, (int)Hull.Worker, guard);
            Require(d.Apply(0, train, out var job) && job.Ticket > 0 && job.Alloy == 0 && job.Rare == 0,
                "Crew handover charged stock");
            var plugs = d.PlugDoors(hq);
            var cancel = new Directive(Maneuver.CancelJob, hq, job.Ticket);
            Require(d.Apply(0, cancel) && !d.Apply(0, cancel), "Repeated donor cancellation");
            d.Step();
            Require(changes.Count == 2 && changes.All(c => !c.Settled) &&
                RidgeOrderResult.Current(ShelterPacket(d, 0), hq, job.Ticket).Reason == RidgeReason.Returning,
                "A blocked donor settled before release");
            var copy = Scenario.Staged(d.CaptureCheckpoint().Restore());
            var restored = new List<RidgeOrderResult>();
            copy.OrderChanged += restored.Add;
            foreach (var game in new[] { d, copy })
            {
                game.StrikeSite(plugs[0]);
                Advance(game, 3);
                Require(game.View(0).Stock == 0 && Actor(game, 0, guard).Kind == Hull.Patrol &&
                    Actor(game, 0, hq).Jobs.Length == 0 && !game.Apply(0, cancel), "Refunded or duplicated donor");
            }
            Require(changes.Count == 3 && changes.Last().Stage == RidgeOrderStage.Cancelled &&
                changes.Last().Actor == guard && changes.Last().Ticket == job.Ticket &&
                restored.Single().Equals(changes.Last()), "Donor released under a different ticket");
            Console.WriteLine("PASS blocked donor return, zero cash and one terminal cancellation on the original actor");
        }

        private static void PaidOrderDecisions()
        {
            var d = IntentMatch();
            using var capture = Scenario.Record(d);
            var changes = new List<RidgeOrderResult>();
            d.OrderChanged += changes.Add;
            int home = Own(d, 0, Hull.Base).Id, opening = d.View(0).Stock;
            var train = new Directive(Maneuver.Train, home, (int)Hull.Worker);
            d.Step();
            Order(d, 0, Maneuver.Pause, 1);
            var before = d.SaveState();
            int first = capture.InputCount;
            int cost = d.Config.Price(Hull.Worker);
            Require(d.Apply(0, train, out var a) && a.Stage == RidgeOrderStage.Reserved && a.Reason == RidgeReason.None &&
                a.Ticket > 0 && a.Alloy == cost && a.Seat == 0 && a.Unit == home && !a.Settled &&
                d.View(0).Stock == opening - cost, "First paused reservation");
            var middle = d.SaveState();
            Require(d.Apply(0, train, out var b) && b.Ticket != a.Ticket && b.Tick == a.Tick &&
                b.Stage == RidgeOrderStage.Reserved && a.Pending == 1 && b.Pending == 2 &&
                b.Alloy == cost && d.View(0).Stock == opening - 2 * cost &&
                capture.InputCount == first + 2 && changes.Count == 2, "Identical commands did not reserve twice");
            var after = d.SaveState();
            var seat = ShelterPacket(d, 0);
            var own = RidgeOrderResult.Current(seat, home, b.Ticket);
            var other = RidgeOrderResult.Current(d.View(1), home, b.Ticket);
            Require(own.Stage == RidgeOrderStage.Reserved && own.Pending == 2 && own.Ticket == b.Ticket &&
                own.Alloy == cost && own.Reason == RidgeReason.Waiting && other.Ticket == 0 && other.Pending == 0 &&
                other.Stage == RidgeOrderStage.Refused && other.Alloy == 0 && other.Rare == 0,
                "Seat-specific queue and payment");
            var cancel = new Directive(Maneuver.CancelJob, home, b.Ticket);
            Require(!d.Apply(1, cancel, out var denied) && denied.Stage == RidgeOrderStage.Refused &&
                denied.Ticket == 0 && denied.Reason == RidgeReason.Unavailable && d.SaveState().SequenceEqual(after),
                "Foreign cancellation disclosed or changed the ticket");
            Require(d.Apply(0, cancel, out var cancelled) && cancelled.Stage == RidgeOrderStage.Accepted &&
                cancelled.Ticket == b.Ticket && cancelled.Pending == 1 && !cancelled.Settled && !d.Apply(0, cancel, out _) &&
                changes.Count == 3 && changes.Last().Stage == RidgeOrderStage.Cancelled &&
                changes.Last().Ticket == b.Ticket && changes.Last().Alloy == cost && d.View(0).Stock == opening - cost,
                "Cancellation accepted or refunded twice");
            var history = RecordedMatch.Read(capture.Capture().Encode());
            history.Verify();
            Require(before.SequenceEqual(history.Fork(a.Tick, first).SaveState()) &&
                middle.SequenceEqual(history.Fork(a.Tick, first + 1).SaveState()) &&
                after.SequenceEqual(history.Fork(a.Tick, first + 2).SaveState()),
                "Paused operation positions merged");
            Order(d, 0, Maneuver.Pause, 0);
            Until(d, Rate * 30, () => changes.Count >= 4, "Paid release");
            Advance(d, Rate);
            Require(changes.Count == 4 && changes.Last().Stage == RidgeOrderStage.Completed &&
                changes.Last().Ticket == a.Ticket && Actor(d, 0, changes.Last().Actor).Kind == Hull.Worker &&
                changes.Count(r => r.Settled) == 2 && d.View(0).Stock == opening - cost &&
                RidgeOrderResult.Current(seat, home, b.Ticket).Pending == 2,
                "Terminal counts or detached report changed");
            Console.WriteLine("PASS paused identical orders, private receipts, three archive positions and two single settlements");
        }
    }
}
