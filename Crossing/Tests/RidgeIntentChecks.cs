#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;
using static Crossing.OrderFlags;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static void IntentChecks()
        {
            OpeningIntent();
            QueuedIntent();
            MovementIntent();
            WorkIntent();
            VisibilityIntent();
            NorthernIntent();
            RallyIntent();
            SpanIntent();
        }

        private static Duel IntentMatch(bool fog = false)
        {
            var game = new Duel(Arena.Ridge, Side.Custodians, Side.FarShore,
                RiverSettings(fog), solo:true, worldScale:true);
            Require(game.Apply(0, Ready) && game.Apply(1, Ready) && game.View(0).Layout.WorldScale,
                "Tactical orders require a scaled Ridge match");
            return game;
        }

        // No actor placement or fixture edits. This case must also be valid
        // through the player archive decoder, which rejects staged games.
        private static void OpeningIntent()
        {
            var d = IntentMatch();
            using var capture = Scenario.Record(d);
            var actor = Own(d, 0, Hull.Patrol);
            int target = Own(d, 1, Hull.Base).Id;
            int y = d.View(0).Layout.MainY;
            Order(d, 0, Maneuver.Stance, actor.Id, (int)FirePolicy.Hold);
            var first = new Directive(Maneuver.March, actor.Id, OriginX - 6200, y, flags:Direct | Append);
            var second = new Directive(Maneuver.March, actor.Id, OriginX - 3000, y, flags:Direct | Exact | Append);
            var attack = new Directive(Maneuver.Attack, actor.Id, target, flags:Direct | Append);
            Require(d.Apply(0, first) && d.Apply(0, second) && d.Apply(0, attack) &&
                Actor(d, 0, actor.Id).Orders.Length == 2, "Opening itinerary");
            d.Step();
            var saved = RecordedMatch.Decode(capture.Capture().Encode());
            saved.Verify();
            var copy = Scenario.Fork(saved, d.Tick);
            var restored = Actor(copy, 0, actor.Id);
            Require(restored.Orders.SequenceEqual(new[] { second, attack }) && restored.Flags == Direct &&
                restored.TargetX == first.X && copy.SaveState().SequenceEqual(d.SaveState()),
                "Player save lost original actor, point, target or active policy");
            Order(copy, 0, Maneuver.Stop, actor.Id);
            Require(Actor(copy, 0, actor.Id).Orders.Length == 0 && Actor(d, 0, actor.Id).Orders.Length == 2,
                "Player branch wrote through to the original queue");
            Console.WriteLine("PASS unstaged player save, replay and independent branch");
        }

        // Two paused waypoints and an original enemy ID survive recording
        // and restoration. Forking away a target must never select a decoy.
        private static void QueuedIntent()
        {
            var d = IntentMatch();
            using var capture = Scenario.Record(d, 7, 3);
            int id = d.SpanFixture(0, Hull.Patrol, 0, -7600);
            int target = d.SpanFixture(1, Hull.Worker, 0, 4400);
            int y = d.View(0).Layout.MainY;
            d.Step();
            int pausedTick = d.Tick;
            Order(d, 0, Maneuver.Pause, 1);
            var first = new Directive(Maneuver.March, id, OriginX - 5900, y, flags:Direct | Exact);
            var second = new Directive(Maneuver.March, id, OriginX - 3500, y, flags:Append | Direct);
            var attack = new Directive(Maneuver.Attack, id, target, flags:Append | Direct);
            Require(d.Apply(0, first) && d.Apply(0, second) && d.Apply(0, attack), "Queue submission");
            var waiting = Actor(d, 0, id);
            Require(waiting.Orders.SequenceEqual(new[]{second, attack}) && waiting.Flags == first.Flags &&
                waiting.AttackId < 0 && waiting.TargetX == first.X && waiting.X == OriginX - 7600 &&
                Actor(d, 1, id).Orders.Length == 0 && Actor(d, 1, id).Flags == OrderFlags.None,
                "Append changed the active leg or exposed private intent");
            Require(!d.Apply(1, second) && !d.Apply(0, new Directive(Maneuver.Attack, id, id, flags:Append)) &&
                !d.Apply(0, new Directive(Maneuver.March, id, int.MaxValue, y, flags:Cautious)) &&
                !DirectiveCodec.RidgeFrame(new Directive(Maneuver.March, id, first.X, y, flags:Direct | Cautious), true, true) &&
                Actor(d, 0, id).Orders.SequenceEqual(waiting.Orders) && Actor(d, 0, id).Flags == first.Flags,
                "Foreign or invalid order changed a paid or active route");
            d.Step();
            Require(d.Tick == pausedTick && At(Actor(d, 0, id), (waiting.X, waiting.Y)), "Paused queue advanced");
            int paused = capture.InputCount;
            var checkpoint = d.SaveState();
            Order(d, 0, Maneuver.Pause, 0);
            int submitted = capture.InputCount;
            Until(d, Rate * 20, () => Actor(d, 0, id).Orders.Length == 1, "First waypoint");
            var middle = Actor(d, 0, id);
            Require(middle.X == first.X && middle.TargetX == second.X && middle.AttackId < 0 &&
                middle.Flags == Direct, "A waypoint was skipped or carried stale policy");
            Until(d, Rate * 20, () => Actor(d, 0, id).AttackId == target, "Queued focus");
            var arrived = Actor(d, 0, id);
            Require(arrived.X == second.X && arrived.Orders.Length == 0 && arrived.Fire == FirePolicy.Hold &&
                capture.InputCount == submitted, "Activation moved, fired, or recorded duplicate input");
            var match = RecordedMatch.Read(capture.Capture().Encode());
            match.Verify();
            var fork = Scenario.Fork(match, pausedTick, paused);
            Require(fork.Paused && checkpoint.SequenceEqual(fork.SaveState()) &&
                match.Fork(d.Tick).SaveState().SequenceEqual(d.SaveState()), "Queued replay or checkpoint drift");
            fork.StrikeSite(target);
            fork.SpanFixture(1, Hull.Worker, 0, 4400);
            Order(fork, 0, Maneuver.Pause, 0);
            Advance(fork, d.Tick - pausedTick + 1);
            var lost = Actor(fork, 0, id);
            Require(lost.State == Work.Idle && lost.AttackId < 0 && lost.Orders.Length == 0 &&
                lost.X == second.X && Actor(d, 0, id).AttackId == target, "Stale ID substituted or parent altered");
            Order(d, 0, Maneuver.Stance, id, (int)FirePolicy.ArmedOnly);
            Require(Actor(d, 0, id).AttackId == target, "Stance interrupted focus");
            Require(d.Apply(0, first) && d.Apply(0, second) && d.Apply(0, first) &&
                Actor(d, 0, id).Orders.Length == 0, "Plain replacement did not clear the queue");
            for (int i = 0; i < DirectiveCodec.QueueLimit; i++)
                Require(d.Apply(0, second), "Queue refused a legal waypoint within capacity");
            Require(!d.Apply(0, second) && Actor(d, 0, id).Orders.Length == DirectiveCodec.QueueLimit, "Queue bound");
            Order(d, 0, Maneuver.Stop, id);
            var stopped = Actor(d, 0, id);
            Require(stopped.State == Work.Idle && stopped.Fire == FirePolicy.ArmedOnly &&
                stopped.Orders.Length == 0 && stopped.Flags == OrderFlags.None, "Stop lost stance or retained a leg");
            Require(d.Apply(0, new Directive(Maneuver.Stop, id, flags:Reset)) &&
                Actor(d, 0, id).Fire == FirePolicy.Free, "Explicit reset did not restore free fire");
            Console.WriteLine("PASS paused queue, replay, branch, identity, replacement, capacity, Stop and reset");
        }

        private static void MovementIntent()
        {
            var d = IntentMatch();
            using var capture = Scenario.Record(d);
            int id = d.SpanFixture(0, Hull.Patrol, 0, -7400);
            int nearby = d.SpanFixture(1, Hull.Worker, 0, -3100);
            int y = d.View(0).Layout.MainY;
            Order(d, 0, Maneuver.Stance, id, (int)FirePolicy.Free);
            var control = Scenario.Fork(capture.Capture(), d.Tick);
            int x = Actor(d, 0, id).X;
            int hp = Actor(d, 0, nearby).Health;
            Require(d.Apply(0, new Directive(Maneuver.March, id, x - 1600, y, flags:Direct | AttackMove)) &&
                control.Apply(0, new Directive(Maneuver.March, id, x - 1600, y, flags:Direct)) &&
                Actor(d, 0, nearby).Health == hp, "Attack-move dealt instant damage or was rejected");
            d.Step();
            control.Step();
            var fighting = Actor(d, 0, id);
            Require(fighting.X == x && fighting.TargetX == x - 1600 && fighting.FiringAt == nearby &&
                Actor(d, 0, nearby).Health < hp && Actor(control, 0, id).X < x,
                "Attack-move did not pause for local fire or March was diverted");
            d.StrikeSite(nearby);
            Until(d, Rate * 10, () => Actor(d, 0, id).X == x - 1600, "Attack-move lost original endpoint");
            Console.WriteLine("PASS attack-move pauses, fires through combat and resumes the route");
        }

        private static void WorkIntent()
        {
            var d = IntentMatch();
            using var capture = Scenario.Record(d);
            int worker = d.SpanFixture(0, Hull.Worker, 0, -8400, ore:true);
            int guard = d.SpanFixture(0, Hull.Patrol, 0, -15800);
            d.SpanFixture(1, Hull.Patrol, 0, -4300);
            int node = HomeNode(d.View(0).HomePad);
            var alternative = Scenario.Fork(capture.Capture(), d.Tick);
            int x = Actor(d, 0, worker).X;
            int stock = d.View(0).Stock;
            void Assign(Duel game, OrderFlags flags)
            {
                Require(game.Apply(0, new Directive(Maneuver.Gather, worker, node, flags:flags)) &&
                    game.Apply(0, new Directive(Maneuver.Escort, guard, worker, flags:flags)), "Risk policy rejected");
                Require(Actor(game, 0, worker).X == x && Actor(game, 0, worker).Cargo == 7 &&
                    game.View(0).Stock == stock, "Accepted haul moved or paid instantly");
            }
            Assign(d, Direct);
            Assign(alternative, Cautious);
            int destination = d.HarvestSample(worker).Receiver;
            Advance(d, 4);
            Advance(alternative, 4);
            var committed = Actor(d, 0, worker);
            var held = Actor(alternative, 0, worker);
            Require(destination > 0 && committed.X < x && d.HarvestSample(worker).Receiver == destination && committed.Cargo == 7 &&
                held.X == x && alternative.HarvestSample(worker).Receiver == destination && held.Cargo == 7 && held.Standby == Standby.Unsafe &&
                Actor(d, 0, guard).Standby != Standby.Unsafe && Actor(alternative, 0, guard).Standby == Standby.Unsafe,
                "Danger policy failed to preserve the loaded worker, destination or escort");
            Assign(alternative, Direct);
            alternative.Step();
            Require(Actor(alternative, 0, worker).X < x && alternative.HarvestSample(worker).Receiver == destination,
                "Changing a held haul to Direct discarded the order");
            Console.WriteLine("PASS risky haul and close escort versus cautious work from the same checkpoint");
        }

        private static void VisibilityIntent()
        {
            var d = IntentMatch(fog:true);
            using var capture = Scenario.Record(d);
            int id = d.SpanFixture(0, Hull.Patrol, 0, -7400);
            int gun = d.SpanFixture(1, Hull.Heavy, 0, 16000);
            int y = d.View(0).Layout.MainY;
            int goal = OriginX + 4600;
            bool Spotted() => d.View(0).Units.Any(c => c.Id == gun);
            Require(!Spotted() && d.Apply(0, new Directive(Maneuver.March, id, goal, y, flags:Cautious)) &&
                !d.Apply(0, new Directive(Maneuver.Attack, id, gun, flags:Append | Direct)),
                "A hidden ID became a legal queued focus");
            d.Step();
            Require(!Spotted() && Actor(d, 0, id).X > OriginX - 7400,
                "Caution exposed an unseen gun covering the end of the route");
            Until(d, Rate * 10, () => Actor(d, 0, id).Standby == Standby.Unsafe, "Newly observed threat");
            int x = Actor(d, 0, id).X;
            Require(Spotted() && x < goal && d.Apply(0, new Directive(Maneuver.March, id, goal, y, flags:Direct)),
                "Visible threat or direct replacement failed");
            d.Step();
            Require(Actor(d, 0, id).X > x, "Direct order retained the voluntary safety hold");
            Console.WriteLine("PASS caution reacts to a newly visible gun without exposing a hidden actor");
        }

        private static void SpanIntent()
        {
            var d = IntentMatch();
            using var capture = Scenario.Record(d);
            int gun = d.SpanFixture(0, Hull.Heavy, 0, -6000);
            int worker = d.SpanFixture(0, Hull.Worker, 0, 3100, ore:true);
            int y = d.View(0).Layout.MainY;
            Order(d, 0, Maneuver.Breach, gun);
            Until(d, Rate * 4, () => d.View(0).Passages[0].Warning > 0, "Direct test span warning");
            Require(!d.Apply(0, new Directive(Maneuver.March, worker, OriginX, y, flags:Cautious)) &&
                d.Apply(0, new Directive(Maneuver.March, worker, OriginX, y, flags:Direct)),
                "Voluntary travel could not enter a warned open span");
            d.Step();
            Require(Actor(d, 0, worker).X < OriginX + 3100 && Actor(d, 0, worker).Cargo == 7,
                "Direct crossing did not move physically");
            Until(d, Rate * 2, () => !d.View(0).Layout.Open(0), "Warning failed to collapse");
            Require(!d.View(0).Units.Any(c => c.Id == worker) && d.View(0).Delivered == 0,
                "An occupied collapse rescued the worker or deposited cargo");
            Console.WriteLine("PASS voluntary warned crossing and physical collapse");
        }

        private static void NorthernIntent()
        {
            var survey = RidgeMap.Generate(68231).WithFrontier(true, true);
            var d = new Duel(Arena.Ridge, Side.FarShore, Side.Custodians, RiverSettings(false),
                survey:survey, worldScale:true);
            Require(d.Apply(0, Ready) && d.Apply(1, Ready), "Northern readiness");
            using var capture = Scenario.Record(d, seed:68231);
            int middle = (RidgeMap.ShelfEntry + RidgeMap.OldNorth) / 2;
            int worker = d.SpanFixture(0, Hull.Worker, 0, 0, ore:true);
            var start = survey.SurveyPoint(0, survey.GateRadius(0), middle + 12000);
            d.StageReach(worker, start);
            for (int i = 0; i < 2; i++)
            {
                int gun = d.SpanFixture(1, Hull.Patrol, 0, 0);
                d.StageReach(gun, survey.SurveyPoint(0, survey.GateRadius(i), middle));
            }
            int node = HomeNode(d.View(0).HomePad);
            int stock = d.View(0).Stock;
            Require(d.Apply(0, new Directive(Maneuver.Gather, worker, node, flags:Cautious)),
                "Suspended haul rejected");
            int recipient = d.HarvestSample(worker).Receiver;
            Advance(d, Rate / 2);
            var held = Actor(d, 0, worker);
            Require(recipient > 0 && held.RouteHeld && At(held, start) && held.Cargo == 7 &&
                d.OrderedNorth(worker).Length == 0, "Cautious return lost the loaded reservation");
            Require(d.Apply(0, new Directive(Maneuver.Gather, worker, node, flags:Direct)) &&
                d.OrderedNorth(worker).Length > 0 && d.HarvestSample(worker).Receiver == recipient &&
                At(Actor(d, 0, worker), start), "Direct order replaced a northern reservation or moved instantly");
            Advance(d, Rate / 2);
            var moving = Actor(d, 0, worker);
            Require(!moving.RouteHeld && !At(moving, start) && moving.Cargo == 7 &&
                d.HarvestSample(worker).Receiver == recipient && d.View(0).Stock == stock,
                "Northern safety review overrode the direct haul");
            Console.WriteLine("PASS northern two-gate hold and explicit release with the original recipient");
        }

        private static void RallyIntent()
        {
            var d = IntentMatch();
            using var capture = Scenario.Record(d);
            var owner = Own(d, 0, Hull.Base);
            var occupied = Own(d, 0, Hull.Patrol);
            int original = d.View(0).Units.Max(c => c.Id);
            Require(d.Apply(0, new Directive(Maneuver.Rally, owner.Id, occupied.X, occupied.Y, flags:Exact)),
                "Occupied rally rejected");
            Order(d, 0, Maneuver.Train, owner.Id, (int)Hull.Worker);
            var source = Scenario.Fork(capture.Capture(), d.Tick);
            int node = HomeNode(source.View(0).HomePad);
            Require(source.Apply(0, new Directive(Maneuver.RallyNode, owner.Id, node, flags:Exact)),
                "Pinned source rejected");
            source.GridDeplete(node);
            Contact? Recruit(Duel game) => game.View(0).Units.FirstOrDefault(c =>
                c.Seat == 0 && c.Kind == Hull.Worker && c.Id > original);
            Until(d, Rate * 30, () => Recruit(d) != null, "Exact rally launch");
            Until(source, Rate * 30, () => Recruit(source) != null, "Pinned gathering launch");
            var child = Recruit(d)!;
            var idle = Recruit(source)!;
            Require(child.State == Work.Move && child.TargetX == occupied.X && child.TargetY == occupied.Y &&
                !At(child, (occupied.X, occupied.Y)) && idle.NodeId < 0 && idle.Duty == Duty.Off &&
                idle.State == Work.Idle && idle.Standby == Standby.NoWork, "Rally operated instantly or substituted a goal");
            Console.WriteLine("PASS occupied exact rally and depleted pinned node wait without fallback");
        }
    }
}
