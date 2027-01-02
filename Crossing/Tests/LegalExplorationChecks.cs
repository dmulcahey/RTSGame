#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using static Crossing.LegalReplay;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static void LegalExploration()
        {
            var trials = new List<Trial>();
            OpeningSearch(trials);
            BridgeSearch(trials);
            Console.WriteLine("Legal exploration: building and commissioning the ferry opening");
            FerrySearch(trials);
            Console.WriteLine("Legal exploration: checking the recorded branches");
            // Ferry reversals also have legal, non-staged pause pairs. Only the
            // gather opening supplies a worker and its independent reserve edit.
            var opening = trials.Where(t => !t.Match.Staged && t.Match.InputCount >= 2 &&
                t.Match.Input(0).Order.Action == Maneuver.Gather && t.Match.Input(1).Order.Action == Maneuver.Reserve)
                .MaxBy(t => t.Match.InputCount) ?? throw new InvalidOperationException("Missing recorded gather and reserve opening");
            var paused = opening.Match;
            var withoutPause = Reissue(paused, paused.Inputs.Where(i => i.Order.Action != Maneuver.Pause), opening.Terrain);
            Require(withoutPause == null, "Dropped the pause that authorizes a step");
            var repeated = Reissue(paused, paused.Inputs, opening.Terrain) ??
                throw new InvalidOperationException("Legal command sequence was refused");
            Require(repeated.FinalFingerprint == paused.FinalFingerprint, "Reissue changed a legal command sequence");
            var script = ScriptFor(paused,
                new { worker = new { id = paused.Input(0).Order.Unit, seat = 0 } },
                new Dictionary<string, object> { ["worker.visible"] = true, ["view.Tick"] = paused.EndTick,
                    ["view.KeepAlloy"] = paused.Input(1).Order.X });
            var scripted = ScenarioScript.Run(ScenarioFiles.Json(script), paused);
            Require(scripted.Inputs.SequenceEqual(paused.Inputs) && scripted.FinalFingerprint == paused.FinalFingerprint,
                "Scenario conversion changed paused or same-tick commands");
            Scenario.ObserveDirectOutcome("LEGAL_EXPLORE", "selected-opening-reissue-and-script", new
            {
                opening.Seed, Source = ScenarioFiles.Hash(paused.Encode()), paused.InputCount,
                DroppedPauseRefused = withoutPause == null, Original = paused.FinalFingerprint,
                Reissued = repeated.FinalFingerprint, Scripted = scripted.FinalFingerprint,
                ScriptInputs = scripted.InputCount
            });
            var issues = Investigate(trials);
            Require(issues.Length == 0, $"Legal exploration found {issues.Length} groups: " +
                string.Join(", ", issues.Select(c => c.Folder)));
            Console.WriteLine($"PASS {trials.Count} branches ({trials.Count(t => t.Match.Staged)} staged), seeds {string.Join(',', trials.Select(t => t.Seed))}, " +
                $"{trials.Sum(t => t.Match.InputCount)} accepted orders, pause/restore, combat, collapse, passengers");
            ReductionControls(opening);
            ExploreVariants(trials, opening);
        }

        // Verify the shared opening once. Only the bounded player alternatives
        // after that checkpoint are eligible for reduction.
        private static void Search(List<Trial> trials, RecordedMatch opening, RidgeMap terrain, string group, int seed,
            Action<Duel, Random> play, Func<RecordedMatch, (Finding? Failure, object? Observed)> check)
        {
            var game = OpenLegal(opening, terrain, opening.EndTick).VerifiedGame;
            using var capture = Scenario.Record(game, 32, 8, openingTerrain: terrain);
            try { play(game, new Random(seed)); }
            catch (Exception error)
            {
                error.Data["Match"] = game;
                error.Data["Actual"] = new { seed, error.Message, game.Tick, capture.InputCount };
                throw;
            }
            var match = RecordedMatch.Read(capture.Capture().Encode(), game.Scale, out _, openingTerrain: terrain);
            Require(match.Staged == opening.Staged && Eligible(match),
                $"Exploration budget or provenance, seed {seed}");
            trials.Add(new Trial(seed, match, terrain, history =>
            {
                var (failure, observed) = check(history);
                if (ReferenceEquals(history, match))
                    Scenario.ObserveDirectOutcome("LEGAL_EXPLORE", $"{group}/{seed}", new
                    {
                        Seed = seed, Opening = opening.FinalFingerprint, Survey = terrain.SurveyStamp,
                        Archive = ScenarioFiles.Hash(match.Encode()), Final = match.FinalFingerprint,
                        match.StartTick, match.EndTick, match.InputCount, match.Staged,
                        Actions = match.Inputs.Select(input => input.Order.Action.ToString()).Distinct().ToArray(),
                        Observed = observed
                    });
                return failure;
            }));
        }

        private static MatchCursor OpenLegal(RecordedMatch match, RidgeMap terrain, int tick, int applied = -1) =>
            match.Timeline.Open(match.Timeline.At(tick, applied), terrain);

        private static void PauseAndLoad(Duel game, Random choices)
        {
            int tick = game.Tick;
            for (int i = choices.Next(1, 4); i > 0; --i)
            {
                Order(game, 0, Maneuver.Pause, 1);
                Order(game, 0, Maneuver.Pause, 0);
            }
            Order(game, 0, Maneuver.Pause, 1);
            Order(game, 0, Maneuver.Step, 0);
            var saved = RecordedMatch.Read(game.Recording!.Capture().Encode(), game.Scale, out var terrain,
                openingTerrain: game.CheckpointTerrain.DepositGround());
            var loaded = saved.Timeline.Open(saved.Timeline.At(tick, saved.InputCount), terrain).VerifiedGame;
            Require(loaded.Paused && loaded.SaveState().SequenceEqual(game.SaveState()), "Lost paused input cursor");
            loaded.Step();
            game.Step();
            Require(loaded.Tick == tick + 1 && game.Paused && loaded.SaveState().SequenceEqual(game.SaveState()),
                "Pending step lost or applied twice across load");
            Order(game, 0, Maneuver.Pause, 0);
        }

        private static Finding? CheckOrder(RecordedMatch match, Maneuver action, string assertion, int tick,
            int? actor, string field, object expected, object actual)
        {
            int at = match.Inputs.FindIndex(i => i.Order.Action == action);
            if (at < 0 || expected.Equals(actual)) return null;
            return new Finding(new Signature(assertion, tick, RidgePhase.End,
                new ReplayDivergence.Field(actor, field, expected, actual), match.Input(at)),
                match.Position(tick, true), at);
        }

        // Keep the controller decisions in the verified opening. Search
        // player alternatives from its checkpoint without rewriting AI state.
        private static void OpeningSearch(List<Trial> trials)
        {
            var position = ScenarioRules.Capture(RidgeConfig.Standard, ScenarioRules.DefaultSeed, 0, Duel.Rate, solo:true);
            var terrain = Scenario.VerifyHistory(position, null).VerifiedGame.CheckpointTerrain.DepositGround();
            Require(!position.Staged && position.Seed==ScenarioRules.DefaultSeed && position.Inputs.Any(i => i.Origin == InputOrigin.Decision) &&
                !Eligible(position), "Missing AI checkpoint or admitted controller edits");
            foreach (int seed in new[] { 109, 113, 127 })
                Search(trials, position, terrain, nameof(OpeningSearch), seed, (d, rng) =>
                {
                    var view = d.View(0);
                    var workers = view.Units.Where(u => u.Seat == 0 && u.Kind == Hull.Worker).ToArray();
                    Order(d, 0, Maneuver.Gather, workers[rng.Next(workers.Length)].Id, HomeNode(view.HomePad));
                    Order(d, 0, Maneuver.Reserve, 0, rng.Next(1, 50), 10);
                    Advance(d, rng.Next(1, 10));
                    PauseAndLoad(d, rng);
                }, history =>
                {
                    int at = history.Inputs.FindIndex(i => i.Order.Action == Maneuver.Reserve);
                    if (at < 0) return (null, null);
                    int ordered = history.Input(at).Order.X;
                    int restored = OpenLegal(history, terrain, history.EndTick).VerifiedGame.View(0).KeepAlloy;
                    return (CheckOrder(history, Maneuver.Reserve, "reserve across load", history.EndTick,
                        null, "KeepAlloy", ordered, restored), new { Ordered = ordered, Restored = restored });
                });
        }

        private static void BridgeSearch(List<Trial> trials)
        {
            // Deliberate opposing placements on two spans isolate the final warning tick.
            var rules=RiverSettings();
            static (int X,int Y) AtDeck(RidgeMap map,int id,int dx)
            {
                int x=map.SpanX(id)+dx;
                return (x,(int)Math.Round(map.SpanYAt(id,x)));
            }
            static bool Fits(RidgeMap m,int id,int delta,Hull hull)
            {
                var p=AtDeck(m,id,delta);
                return m.Open(id) && m.Deck(id).Contains(p.X,p.Y) && RidgeConvoy.Fits(m,hull,p.X,p.Y);
            }
            (int Breach,int Volley) Pair(RidgeMap m)
            {
                for(int i=0;i<m.PublicCount;i++)
                {
                    if(m.SpanNearY(i)!=m.SpanFarY(i) || !Fits(m,i,-6000,Hull.Heavy)) continue;
                    for(int j=0;j<m.PublicCount;j++)
                    {
                        if(j==i || !Fits(m,j,-2400,Hull.Patrol) || !Fits(m,j,2400,Hull.Patrol)) continue;
                        var a=AtDeck(m,j,-2400);
                        var b=AtDeck(m,j,2400);
                        if(Battlefield.Length(b.X-m.SpanX(i),b.Y-m.SpanY(i))<=
                            RidgeTactics.MaximumSight(rules,rules.Sight(Hull.Patrol)) ||
                            Battlefield.Length(b.X-a.X,b.Y-a.Y)>rules.Range(Hull.Patrol) ||
                            !m.FireLine(a.X,a.Y,b.X,b.Y)) continue;
                        return (i,j);
                    }
                }
                return (-1,-1);
            }
            var survey=PassageBoard(m=>Pair(m).Breach>=0,"independent combat and hidden breach");
            var (deck,other)=Pair(survey);
            var fixture=CrossingMatch(survey,rules,true);
            int gun=fixture.SpanFixture(0,Hull.Heavy,deck,-6000);
            var from=AtDeck(survey,other,-2400);
            var to=AtDeck(survey,other,2400);
            int shooter=fixture.StageCrossingActor(0,Hull.Patrol,from.X,from.Y);
            int target=fixture.StageCrossingActor(1,Hull.Patrol,to.X,to.Y);
            fixture.Step();
            int start = fixture.Tick;
            var position = fixture.Recording!.Capture();
            var terrain = fixture.CheckpointTerrain.DepositGround();
            Scenario.VerifyHistory(position, null, terrain);
            foreach (int seed in new[] { 73, 83, 89, 97 })
                Search(trials, position, terrain, nameof(BridgeSearch), seed, (d, rng) =>
                {
                    void Fire() => Order(d, 0, Maneuver.Stance, shooter, (int)FirePolicy.Free);
                    bool first = rng.Next(2) == 0;
                    if (first) Fire();
                    Order(d, 0, Maneuver.Breach, gun, deck);
                    if (!first) Fire();
                    Advance(d, rng.Next(0, 25));
                    PauseAndLoad(d, rng);
                    Advance(d, start + 54 - d.Tick);
                    PauseAndLoad(d, rng); // the final warning tick
                }, history =>
                {
                    // A guard launch exposes a direction only. The later impact
                    // must name the actual target in the same authorized sighting.
                    var cursor = OpenLegal(history, terrain, start + 1, history.Position(start + 1, true));
                    var volley = cursor.Game.View(0);
                    var rival = volley.Units.SingleOrDefault(c => c.Id == target);
                    var launch = volley.Events.FirstOrDefault(e => e.Tick == volley.Tick &&
                        e.Phase == RidgeEventPhase.Launch && e.Source == shooter && e.Target == -1);
                    bool seen = false;
                    if (rival != null && launch.Serial > 0 && rival.InSighting(launch))
                        while (cursor.Tick < history.EndTick)
                        {
                            int next = cursor.Tick + 1;
                            cursor.Advance(next, history.Position(next, true));
                            var result = cursor.Game.View(0);
                            if (!rival.SameSighting(result.ReportedContact(target))) break;
                            seen = result.Events.Any(e => e.Tick == next && e.Phase == RidgeEventPhase.Impact &&
                                e.LaunchSerial == launch.Serial && e.Target == target && rival.InSighting(e));
                            if (seen) break;
                        }
                    var last = OpenLegal(history, terrain, history.EndTick).VerifiedGame;
                    bool ownBridgeOpen = last.View(0).Layout.Open(deck), rivalBridgeOpen = last.View(1).Layout.Open(deck);
                    return (CheckOrder(history, Maneuver.Stance, "combat sight", volley.Tick, shooter, "visible shot", true, seen)
                        ?? CheckOrder(history, Maneuver.Breach, "bridge collapse", last.Tick, gun, "open", false, ownBridgeOpen)
                        ?? CheckOrder(history, Maneuver.Breach, "unseen bridge", last.Tick, gun, "rival open", true, rivalBridgeOpen),
                        new { Seen = seen, OwnBridgeOpen = ownBridgeOpen, RivalBridgeOpen = rivalBridgeOpen });
                });
        }

        private static void FerrySearch(List<Trial> trials)
        {
            var chart = RidgeMap.Generate(ScenarioRules.DefaultSeed);
            var cfg = CapacityRules(("startAlloy", 1200), ("weatherTicks", 0), ("fog", 0),
                ("Worker.speedMm", RidgeConfig.Setting(GridField("Worker.speedMm")).Max));
            var fixture = Scenario.Open(Arena.Ridge, Side.FarShore, Side.Custodians, cfg, solo:true, survey:chart);
            var openingTerrain = fixture.CheckpointTerrain.DepositGround();
            var view = fixture.View(0);
            var map = view.Layout;
            int builder = Own(fixture, 0, Hull.Worker).Id;
            int worker = view.Units.First(u => u.Seat == 0 && u.Kind == Hull.Worker && u.Id != builder).Id;
            // Commit in the assigned homeland. Only then can the player
            // discover coastal ore or route a builder outside the district.
            Scenario.Order(fixture, 0, Ready);
            Scenario.Order(fixture, 1, Ready);
            fixture.Step();
            var live=fixture.View(0);
            map=live.Layout;
            var hand=Actor(fixture,0,builder);
            var carrier=Actor(fixture,0,worker);
            var beaches=map.Coast.Beaches(hand.X,hand.Y,dock:false)
                .Where(b=>RidgeFleet.TryLanding(map,b.X,b.Y,out _)).ToArray();
            var approaches=from id in Enumerable.Range(0,map.DrySites)
                where map.CoastNode(id) && live.KnownSeam(id) && live.Remaining[id]>0 &&
                    map.TrySite(id,out _) && map.Active(cfg,id)
                from slot in Enumerable.Range(0,SlotCount)
                let pad=map.PickupAt(id,slot)
                where RidgeConvoy.Fits(map,Hull.Worker,pad.X,pad.Y)
                from beach in beaches
                let dx=(long)pad.X-beach.Landing.X
                let dy=(long)pad.Y-beach.Landing.Y
                orderby dx*dx+dy*dy
                select (id,pad,beach);
            var (node,stand,p)=approaches.First(lane=>
                RidgeConvoy.Plan(map,Hull.Worker,carrier.X,carrier.Y,lane.pad.X,lane.pad.Y)!=null &&
                RidgeConvoy.Plan(map,Hull.Worker,lane.pad.X,lane.pad.Y,lane.beach.Landing.X,lane.beach.Landing.Y)!=null);
            Require(map.CoastNode(node) && live.Observed(node),$"Missing surveyed pickup at {stand} on {map.Code}");
            var pier=DockCandidates(live,hand).First(dock=>
                Math.Abs(dock.Across(p.X,p.Y))>dock.Pier.DockHalf+map.Marine.Separation &&
                RidgeFleet.Route(map,dock.Exit.X,dock.Exit.Y,p.LandingBerth.X,p.LandingBerth.Y,0)!=null);
            int road = 4 * map.Margin * Duel.Rate / Actor(fixture, 0, worker).Speed;
            Scenario.Order(fixture, 0, new Directive(Maneuver.PlaceDock, builder, pier.X, pier.Y, pier.Heading));
            Order(fixture, 0, Maneuver.Gather, worker, node);
            Until(fixture, road, () => Actor(fixture, 0, worker).Cargo > 0, "exploration pickup");
            int cargo = Actor(fixture, 0, worker).Cargo;
            Order(fixture, 0, Maneuver.Stop, worker);
            Until(fixture, road, () => new Duel.ScenarioPoll(fixture, 0).OwnCount(Hull.Dock) == 1, "exploration pier");
            int dock = Own(fixture, 0, Hull.Dock).Id;
            Until(fixture, cfg.Duration(Hull.Dock), () => Actor(fixture, 0, dock).BuildTicks == 0, "exploration dock");
            Order(fixture, 0, Maneuver.Train, dock, (int)Hull.Ferry);
            Advance(fixture, cfg.Duration(Hull.Ferry) + cfg.DeployTicks);
            int ferry = Own(fixture, 0, Hull.Ferry).Id;
            Require(fixture.View(0).Stock == view.Stock - cfg.Price(Hull.Dock) - cfg.Price(Hull.Ferry),
                "Dock and ferry commission did not charge both prices");
            March(fixture, 0, worker, p.Landing);
            Order(fixture, 0, Maneuver.Land, ferry, p.X, p.Y);
            Until(fixture, road, () => At(Actor(fixture, 0, ferry), p.LandingBerth) &&
                Actor(fixture, 0, ferry).State == Work.Idle, "exploration ferry");
            // A stationary ship can still be lowering its gate. Start the
            // reversal window only once a passenger can actually step aboard.
            Advance(fixture, RidgeGangway.OpenTicks);
            Until(fixture, road, () => At(Actor(fixture, 0, worker), p.Landing), "loaded worker at beach");
            int visibleWorker = Actor(fixture, 1, worker).Id;
            Require(visibleWorker == worker && Actor(fixture, 0, worker).Cargo == cargo,
                "Rival must see the worker before boarding and the load must reach shore");
            Console.WriteLine($"Legal exploration: verifying the ferry opening through tick {fixture.Tick}");
            var (position, end) = Scenario.ReplayExport(fixture, fixture.Recording!, openingTerrain);
            var initial = position.Timeline.Open(position.Timeline.At(position.StartTick, 0), openingTerrain).VerifiedGame;
            Require(!position.Staged && initial.View(0).Layout.SameSurvey(chart),
                "Ferry exploration requires a live opening on the selected survey");

            // An entire walk to the deck and back can exceed the reduction window.
            // Exercise that journey separately from the early reversals below.
            Console.WriteLine("Legal exploration: checking the full deck journey");
            var terrain = end.VerifiedGame.CheckpointTerrain.DepositGround();
            var crossing = Scenario.Fork(position, position.EndTick, openingTerrain: terrain);
            Order(crossing, 0, Maneuver.Shelter, worker, ferry);
            int ramp = RidgeGangway.Length(view.Own, 0, map.Scale) * Duel.Rate / Actor(fixture, 0, worker).Speed + Duel.Rate;
            Until(crossing, ramp, () => crossing.View(0).Residents.Any(r => r.Id == worker && r.Host == ferry && r.Ramp == 0),
                "Worker never reached the ferry deck");
            var opponent = crossing.View(1);
            int visiblePassengers = opponent.Residents.Length;
            bool workerDisclosed = opponent.Units.Any(unit => unit.Id == worker);
            Require(visiblePassengers == 0 && !workerDisclosed, "Deck passenger leaked to rival");
            Order(crossing, 0, Maneuver.Evacuate, ferry);
            Until(crossing, ramp, () => crossing.View(0).Evacuated == 1, "Worker never returned from deck");
            int returnedCargo = Actor(crossing, 0, worker).Cargo;
            Require(returnedCargo == cargo, "Deck crossing lost cargo");
            var crossingHistory = crossing.Recording!.Capture();
            var crossingEnd = Scenario.VerifyHistory(crossingHistory, null, terrain);
            Scenario.ObserveDirectOutcome("LEGAL_EXPLORE", "FerrySearch/visible-authorized-live-ramp", new
            {
                Opening = position.FinalFingerprint, Survey = terrain.SurveyStamp,
                Archive = ScenarioFiles.Hash(crossingHistory.Encode()), crossingHistory.StartTick, EndTick = crossingEnd.Tick,
                crossingHistory.Staged, Worker = worker, VisibleWorker = visibleWorker,
                VisiblePassengers = visiblePassengers, WorkerDisclosed = workerDisclosed,
                Evacuated = crossing.View(0).Evacuated, Cargo = cargo, ReturnedCargo = returnedCargo
            });
            Console.WriteLine("Legal exploration: checking the short ferry reversals");
            foreach (int seed in new[] { 101, 103, 107 })
                Search(trials, position, terrain, nameof(FerrySearch), seed, (d, rng) =>
                {
                    Console.WriteLine($"Legal exploration: ferry reversal {seed}, tick {d.Tick}");
                    Order(d, 0, Maneuver.Shelter, worker, ferry);
                    PauseAndLoad(d, rng);
                    Advance(d, rng.Next(5, 16));
                    Order(d, 0, Maneuver.Evacuate, ferry);
                    PauseAndLoad(d, rng);
                    Advance(d, 4 * Duel.Rate);
                }, history =>
                {
                    var exit = history.Inputs.FindIndex(i => i.Order.Action == Maneuver.Evacuate);
                    if (exit < 0) return (null, null);
                    int tick = history.Input(exit).Tick;
                    var held = OpenLegal(history, terrain, tick, exit).VerifiedGame;
                    var last = OpenLegal(history, terrain, history.EndTick).VerifiedGame.View(0);
                    bool privateCrew = held.View(0).Residents.Count(r => r.Id == worker && r.Host == ferry) == 1 &&
                        held.View(1).Residents.Length == 0 && held.View(1).Units.All(u => u.Id != worker);
                    int retained = last.Units.SingleOrDefault(c => c.Id == worker)?.Cargo ?? -1;
                    return (CheckOrder(history, Maneuver.Shelter, "private passenger", tick, worker, "resident", true, privateCrew)
                        ?? CheckOrder(history, Maneuver.Evacuate, "release once", last.Tick, ferry, "evacuated", 1, last.Evacuated)
                        ?? CheckOrder(history, Maneuver.Evacuate, "retained cargo", last.Tick, worker, "cargo", cargo, retained),
                        new { PrivateCrew = privateCrew, last.Evacuated, Cargo = cargo, RetainedCargo = retained });
                });
        }

        // A deliberately injected divergence exercises the same diagnosis as
        // a failing candidate. No fault, trigger or switch ships in the game.
        private static void ReductionControls(Trial trial)
        {
            // Use the same occupied opening before the first Gather. Only the
            // rally and reserve inputs belong to each reduction experiment.
            Console.WriteLine("Legal exploration: preparing the injected reduction branches");
            var opening = trial.Match;
            var start = opening.Timeline.At(opening.StartTick, 0);
            var terrain = trial.Terrain;
            var fixture = opening.Timeline.Open(start, terrain).VerifiedGame;
            int actor = Own(fixture, 0, Hull.Base).Id;
            const int variantOffset = 1000;
            var road = fixture.RuleMap(0);
            var worker = fixture.View(0).Units.FirstOrDefault(u => u.Seat == 0 && u.Kind == Hull.Worker &&
                !road.Blocked(u.X, u.Y) && !road.Blocked(u.X, u.Y + variantOffset) &&
                !road.Blocked(u.X + variantOffset, u.Y)) ?? throw new InvalidOperationException("Missing legal rally variants");
            int x = worker.X, y = worker.Y;
            int faultTick = fixture.Tick + 3;
            Finding? Bad(RecordedMatch m) => Difference(m, d => d.InjectRallyOffset(actor, faultTick, RidgePhase.Combat), terrain);
            Finding? Fixed(RecordedMatch m) => Difference(m, _ => { }, terrain);
            Trial Branch(int seed, int offset)
            {
                var game = opening.Timeline.Open(start, terrain).VerifiedGame;
                using var recording = Scenario.Record(game, 8, 4, openingTerrain: terrain);
                Advance(game, 1);
                Order(game, 0, Maneuver.Rally, actor, x, y + offset);
                Order(game, 0, Maneuver.Reserve, 0, 20 + seed, 10);
                Advance(game, 5);
                return new Trial(seed, recording.Capture(), terrain, Bad);
            }
            var branches = new[] { Branch(1, 0), Branch(2, 0), Branch(3, variantOffset) };
            Console.WriteLine("Legal exploration: diagnosing and reducing the injected faults");
            var groups = Investigate(branches, injected:true);
            Require(groups.Length == 2 && groups[0].Failure.Key.Field == new ReplayDivergence.Field(actor, "RallyX", x, x + 1)
                && groups[0].Failure.Key.Phase == RidgePhase.Travel && groups[0].Failure.Key.Tick == faultTick &&
                groups.All(item => item.Reduced.InputCount == 1 && item.Reduced.Input(0).Order.Action == Maneuver.Rally),
                "Lost exact failure, command distinction or reduction");
            Console.WriteLine("Legal exploration: checking promotion refusals and the corrected neighbor");
            var sample = groups[0];
            var small = sample.Reduced;
            RecordedMatch? Change(int owner, int goal, int? tick = null) => Reissue(small, new[] {
                new MatchInput(tick ?? small.Input(0).Tick, owner, new Directive(Maneuver.Rally, actor, goal, y), InputOrigin.Player, true)
            }, terrain);
            Require(Change(1, x) == null, "Reduction admitted another seat's order");
            // The identical order just after the faulty phase must pass
            // under both the original and corrected implementations.
            var neighbor = Change(0, x, small.EndTick) ?? throw new InvalidDataException("Legal neighbor rejected.");
            object Script(RecordedMatch match) => RallyScript(match, false);
            object RallyScript(RecordedMatch match, bool issueAtOpening)
            {
                var rally = match.Input(0).Order;
                return ScriptFor(match, new { hub = new { id = actor, seat = 0 } },
                    new Dictionary<string, object> {
                        ["hub.HasRally"] = true, ["hub.RallyX"] = rally.X, ["hub.RallyY"] = rally.Y
                    }, issueAtOpening);
            }
            int refusals = 0;
            void Reject(Case issue, RecordedMatch other, Func<RecordedMatch, Finding?> probe,
                Func<RecordedMatch, object>? recipe = null)
            {
                try { Promote(issue, other, probe, recipe ?? Script); }
                catch (InvalidDataException) { refusals++; return; }
                throw new InvalidOperationException("Promoted a changed failure, broken fix or duplicate neighbor");
            }
            Reject(sample with { Failure = groups[1].Failure }, neighbor, Fixed);
            Reject(sample, neighbor, Bad);
            Reject(sample, small, Fixed);
            Reject(sample, Change(0, x + variantOffset)!, Fixed);
            // A tick-early rally can reach identical bytes. It is still the
            // wrong regression, even when all three predicates pass.
            var early = Reissue(small, new[] { new MatchInput(small.StartTick, 0, small.Input(0).Order,
                InputOrigin.Player, true) }, terrain)!;
            Require(early.FinalFingerprint == small.FinalFingerprint, "Missing convergent control");
            Reject(sample, neighbor, Fixed, _ => RallyScript(early, true));
            Promote(sample, neighbor, Fixed, Script);

            Console.WriteLine("Legal exploration: comparing cold replay and checked survey reuse");
            var cold = Scenario.VerifyHistory(small, null);
            var warm = Scenario.VerifyHistory(small, null, terrain);
            Require(cold.Tick == warm.Tick && cold.Applied == warm.Applied &&
                cold.Game.SaveState().SequenceEqual(warm.Game.SaveState()) &&
                Enumerable.Range(0, cold.Game.SeatCount).All(s =>
                    ObservationBytes(cold.Game.View(s)).SequenceEqual(ObservationBytes(warm.Game.View(s)))),
                "Checked survey reuse changed replay state or private reports");
            var wrong = RidgeMap.Generate(ScenarioRules.DefaultSeed, compact:true).WithPrivateDeposits();
            Require(!wrong.SameSurvey(terrain), "Missing different-survey control");
            bool configured = false, rejected = false;
            try { ReplayDivergence.First(small, _ => configured = true, wrong); }
            catch (InvalidDataException e) when (e.Message == "Deployment survey changed during replay.") { rejected = true; }
            Require(rejected && !configured, "Divergence analysis accepted a different survey");
            Scenario.ObserveDirectOutcome("LEGAL_EXPLORE", nameof(ReductionControls), new
            {
                Source = ScenarioFiles.Hash(opening.Encode()), Branches = branches.Length, Groups = groups.Length,
                OriginalCommands = sample.Source.Match.InputCount, ReducedCommands = small.InputCount,
                ReducedAction = small.Input(0).Order.Action.ToString(),
                ReducedArchive = ScenarioFiles.Hash(small.Encode()), NeighborArchive = ScenarioFiles.Hash(neighbor.Encode()),
                Refusals = refusals, ColdTick = cold.Tick, WarmTick = warm.Tick,
                ColdApplied = cold.Applied, WarmApplied = warm.Applied, WrongSurveyRefused = rejected && !configured
            });
            Console.WriteLine($"PASS injected fault: three branches, two causes, {sample.Source.Match.InputCount} to " +
                $"{small.InputCount} orders. Matched failure, fixed replay and neighboring regression in {sample.Folder}");
        }
    }
}
