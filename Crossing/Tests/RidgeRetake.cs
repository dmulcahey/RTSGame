#nullable enable
using System;
using System.Buffers.Binary;
using System.Linq;
using System.Collections.Generic;
using System.IO;

namespace Crossing
{
    public static partial class DuelChecks
    {
        private const int RetakeShotDistance = 5000;
        private const string RetakeCasePrefix = "RETAKE.RetakeChecks.";

        private static int RetakeCrewDistance(RidgeMap map, Hull kind) =>
            Math.Max(map.WreckRadius + map.Scale.Service(Hull.Worker) - 1,
                map.Scale.Gap(Hull.Worker, kind) + 1);

        private static int RetakeDeck(Duel d, int seat, Hull kind, bool withWorkers = true)
        {
            var map = d.View(seat).Layout;
            int stand = RetakeCrewDistance(map, kind);
            bool Fits(Hull role, (int X, int Y) p) => d.OpenProjectStand(role, p.X, p.Y);
            bool Shot((int X, int Y) a, (int X, int Y) b) =>
                map.FireLine(a.X, a.Y, b.X, b.Y) && map.WoodlandSight(a.X, a.Y, b.X, b.Y);
            for (int i = 0; i < map.PublicCount; i++)
            {
                if (!map.Open(i)) continue;
                var deck = map.Deck(i);
                var centre = DeckStation(map, i, 0);
                var west = DeckStation(map, i, -RetakeShotDistance);
                var east = DeckStation(map, i, RetakeShotDistance);
                if (!deck.Contains(west.X, west.Y) || !deck.Contains(east.X, east.Y) ||
                    !Fits(kind, centre) || !Fits(Hull.Heavy, west) || !Fits(Hull.Heavy, east) ||
                    !Shot(west, centre) || !Shot(east, centre)) continue;
                if (!withWorkers) return i;

                var near = DeckStation(map, i, -stand);
                var far = DeckStation(map, i, stand);
                if (Fits(Hull.Worker, near) && Fits(Hull.Worker, far) &&
                    Shot(near, centre) && Shot(far, centre)) return i;
            }
            throw new InvalidOperationException($"No usable recovery deck for {kind}, seat {seat}, on {map.Code}.");
        }

        // A wounded hostile and two empty workers stand on the actual deck.
        // An instant Heavy hit creates the wreck on the volley tick.
        private static (int HullId, int Worker, int Rival) RetakeSite(Duel d, int seat, Hull kind, int span = -1)
        {
            int sign = seat == 0 ? -1 : 1;
            var map = d.View(seat).Layout;
            if (span < 0) span = RetakeDeck(d, seat, kind);
            int stand = RetakeCrewDistance(map, kind);
            int Place(int owner, Hull role, int offset)
            {
                var point = DeckStation(map, span, offset);
                return TerrainStand(d, map, owner, role, point.X, point.Y);
            }
            int worker = Place(seat, Hull.Worker, sign * stand);
            int rival = Place(1 - seat, Hull.Worker, -sign * stand);
            int gun = Place(seat, Hull.Heavy, sign * RetakeShotDistance);
            int id = Place(1 - seat, kind, 0);
            RetakeCasualty(d, seat, gun, id);
            return (id, worker, rival);
        }

        private static void RetakeCasualty(Duel d, int seat, int gun, int id)
        {
            d.DamagePost(id, 1);
            Order(d, seat, Maneuver.Attack, gun, id);
            d.Step();
            Require(d.View(seat).Events.Any(e => e.Tick == d.Tick && e.Source == gun &&
                    e.Target == id && e.Phase == RidgeEventPhase.Instant && e.Lethal) &&
                d.View(1 - seat).HonourRoll.Any(c => c.Lineage == id && c.Members == 0),
                "Expected the staged Heavy's lethal shot and the victim's crew loss");
        }

        internal static void RetakeChecks()
        {
            foreach (var item in RetakeFamilies()) Scenario.Probe(item.Test, item.Name);
            Console.WriteLine("PASS both banks: neutral wreck, private competing claims, interrupted assembly, new crew, paid salvage basis, strip exclusion, deployment, heavy checks, casualty retention, depletion, deck loss and workshop loss either side of commissioning");
        }

        internal static void RetakeSuite() => Checks.RunFamilies("RETAKE");

        internal static IEnumerable<Checks.Family> RetakeFamilies()
        {
            // Keep the original aggregate identity and the separately
            // exercised case labels in both official and local histories.
            yield return Checks.Family.Probe(ContestFirst, "RetakeChecks.CONTEST_FIRST");
            yield return Checks.Family.Probe(ContestSecond, "RetakeChecks.CONTEST_SECOND");
            yield return Checks.Family.Probe(StripRace, "RetakeChecks.RETAKE_RACE");
            yield return Checks.Family.Probe(RetakeReleaseCapacity, "RetakeChecks.RETAKE_CAP");
            yield return Checks.Family.Probe(RetakeLockedSiege, "RetakeChecks.RETAKE_SIEGE");
            yield return Checks.Family.Probe(RetakePaidHeavy, "RetakeChecks.RETAKE_HEAVY");
            yield return Checks.Family.Probe(RetakeUnfunded, "RetakeChecks.RETAKE_CASH");
            yield return Checks.Family.Probe(RecoveryFirst, "RetakeChecks.RECOVERY_FIRST");
            yield return Checks.Family.Probe(RecoverySecond, "RetakeChecks.RECOVERY_SECOND");
            yield return Checks.Family.Probe(RetakePressure, "RetakeChecks.RETAKE_PRESSURE");
            yield return Checks.Family.Probe(InterruptFirst, "RetakeChecks.REFIT_FIRST_INTERRUPTED");
            yield return Checks.Family.Probe(CommitFirst, "RetakeChecks.REFIT_FIRST_COMMITTED");
            yield return Checks.Family.Probe(InterruptSecond, "RetakeChecks.REFIT_SECOND_INTERRUPTED");
            yield return Checks.Family.Probe(CommitSecond, "RetakeChecks.REFIT_SECOND_COMMITTED");
        }

        private static void InterruptFirst() => LastRefit(0, true);
        private static void CommitFirst() => LastRefit(0, false);
        private static void InterruptSecond() => LastRefit(1, true);
        private static void CommitSecond() => LastRefit(1, false);
        private static void ContestFirst() => RetakeContested(0);
        private static void ContestSecond() => RetakeContested(1);
        private static void RecoveryFirst() => RecoverySelection(0);
        private static void RecoverySecond() => RecoverySelection(1);

        internal static void ValidateRetakeCoverage(Checks.Family[] cases)
        {
            // Identify the executable cases independently of the display
            // labels, including each seat and the official recording scope.
            if (cases.Any(item => item.Test == RetakeChecks || item.Test == RetakeSuite))
                throw new InvalidDataException("The Retake aggregate cannot also be a scheduled case.");
            // These names are stable retry keys. Exchanging two bodies must
            // fail even if discovery still returns a complete set of names.
            (string Key,Action Body)[] required =
            {
                ("CONTEST_FIRST",ContestFirst), ("CONTEST_SECOND",ContestSecond),
                ("RETAKE_RACE",StripRace), ("RETAKE_CAP",RetakeReleaseCapacity),
                ("RETAKE_SIEGE",RetakeLockedSiege), ("RETAKE_HEAVY",RetakePaidHeavy),
                ("RETAKE_CASH",RetakeUnfunded), ("RECOVERY_FIRST",RecoveryFirst),
                ("RECOVERY_SECOND",RecoverySecond), ("RETAKE_PRESSURE",RetakePressure),
                ("REFIT_FIRST_INTERRUPTED",InterruptFirst),
                ("REFIT_FIRST_COMMITTED",CommitFirst),
                ("REFIT_SECOND_INTERRUPTED",InterruptSecond),
                ("REFIT_SECOND_COMMITTED",CommitSecond)
            };
            foreach (var (key,body) in required)
            {
                var matches = cases.Where(item => item.Test == body).ToArray();
                if (matches.Length != 1 || !matches[0].Nested || matches[0].ProbeTitle!=null || matches[0].Name != "RetakeChecks." + key)
                    throw new InvalidDataException($"Expected one recorded Retake case for {body.Method.Name}.");
            }
        }

        private static RidgeConfig RetakeSettings() =>
            Preset((GridField("captureTicks"), 3), (GridField("salvageTicks"), 3),
                (GridField("salvagePercent"), 50), (GridField("capturePercent"), 50),
                (GridField("recommissionPercent"), 35));

        private static bool RetakeDue(Duel d, Contact worker, int wreck, bool capture) =>
            worker.State == Work.Salvage && worker.WreckId == wreck && worker.Capturing == capture &&
            worker.WorkTicks == 1 && d.OrderedNorth(worker.Id).Length == 0;

        internal sealed record RetakeContestInputs(int Seat, int Span, int Wreck, int Worker, int Rival);

        internal sealed record RetakeStripRaceInputs(int Receiver, int Wreck, int Stripper, int Rival, int LocalRun);

        private static Duel RetakeRaceOpening()
        {
            var ground = Scenario.Situation.Proposals(RidgeMap.Reference);
            var game = Scenario.Open(Arena.Ridge, Side.FarShore, Side.Custodians, RetakeSettings(), survey: ground);
            Require(game.Apply(0, Ready) && game.Apply(1, Ready) && game.AllActiveSeatsReady, "Deployment readiness");
            return game;
        }

        internal static (Duel Game, RetakeContestInputs Inputs) AuthorRetakeContest(int seat)
        {
            var game = RetakeRaceOpening();
            int span = RetakeDeck(game, seat, Hull.Patrol);
            var (wreck, worker, rival) = RetakeSite(game, seat, Hull.Patrol, span);
            return (game, new RetakeContestInputs(seat, span, wreck, worker, rival));
        }

        internal static (Duel Game, RetakeStripRaceInputs Inputs) AuthorRetakeStripRace()
        {
            Console.WriteLine("CHECK strip race: open occupied deployment");
            var game = RetakeRaceOpening();
            var receiver = Own(game, 0, Hull.Base);
            var (wreck, stripper, rival, run) = StripFreightSite(game, receiver);
            return (game, new RetakeStripRaceInputs(receiver.Id, wreck, stripper, rival, run));
        }

        private static bool AtRetakeRaceCut(Duel game, int seat, int wreckId, int worker, int rival)
        {
            if (game.Tick != 1 || game.Solo || !game.AllActiveSeatsReady || !game.StagedSource ||
                !game.Config.Equals(RetakeSettings()))
                return false;
            var first = ShelterPacket(game, seat);
            var second = ShelterPacket(game, 1 - seat);
            return first.Stock == game.Config.StartAlloy && second.Stock == game.Config.StartAlloy &&
                first.Salvaged == 0 && second.Salvaged == 0 && first.Wrecks.Length == 1 &&
                second.Wrecks.Length == 1 && first.Wrecks[0].Equals(second.Wrecks[0]) &&
                first.Wrecks[0] is { Kind: Hull.Patrol, Reusable: true, Amount: 35 } wreck && wreck.Id == wreckId &&
                first.ReportedContact(worker) is { Kind: Hull.Worker, WreckId: 0, Cargo: 0, Scrap: 0 } crew &&
                crew.Seat == seat &&
                second.ReportedContact(rival) is { Kind: Hull.Worker, WreckId: 0, Cargo: 0, Scrap: 0 } opposing &&
                opposing.Seat == 1 - seat;
        }

        internal static bool AtRetakeContestCut(Duel game, RetakeContestInputs input, int seat)
        {
            if (input.Seat != seat || !AtRetakeRaceCut(game, seat, input.Wreck, input.Worker, input.Rival))
                return false;
            var view = game.View(seat);
            var wreck = view.Wrecks.Single();
            return (uint)input.Span < (uint)view.Layout.PublicCount && view.Layout.Open(input.Span) &&
                DeckStation(view.Layout, input.Span, 0) == (wreck.X, wreck.Y);
        }

        internal static bool AtRetakeStripRaceCut(Duel game, RetakeStripRaceInputs input) =>
            AtRetakeRaceCut(game, 0, input.Wreck, input.Stripper, input.Rival) &&
            game.View(0).ReportedContact(input.Receiver) is { Seat: 0, Kind: Hull.Base } receiver &&
            input.LocalRun == receiver.Reach + game.Scale.Service(Hull.Worker);

        internal static void VerifyRetakeContestHistory(Duel game, RecordedMatch cut, int seat) =>
            VerifyRetakeRaceHistory(game, cut, seat);

        internal static void VerifyRetakeStripRaceHistory(Duel game, RecordedMatch cut) =>
            VerifyRetakeRaceHistory(game, cut, 0);

        private static void VerifyRetakeRaceHistory(Duel game, RecordedMatch cut, int seat)
        {
            Require(cut.StartTick == 0 && cut.EndTick == 1 && cut.EndTick == game.Tick &&
                cut.Staged && !cut.StagedAtStart && cut.InputCount == 8,
                "Retake lost the original deployment and casualty history");
            for (int s = 0; s < RidgeCapacity.PairedSeats; ++s)
            {
                var ready = cut.Input(s);
                Require(ready.Origin == InputOrigin.Player && ready.Seat == s && ready.Tick == 0 &&
                    ready.Accepted && ready.Order.Same(Ready), "Retake lost an original readiness order");
            }
            for (int i = 2; i < 7; ++i)
            {
                var edit = cut.Input(i);
                Require(edit.Origin == InputOrigin.Fixture && edit.Seat == -1 && edit.Tick == 0 &&
                    edit.Accepted && edit.Data != null, "Retake lost a placement or damage operation");
            }
            var attack = cut.Input(7);
            Require(attack.Origin == InputOrigin.Player && attack.Seat == seat && attack.Tick == 0 &&
                attack.Accepted && attack.Order.Action == Maneuver.Attack,
                "Retake lost the actual lethal attack order");
            var timeline = cut.Timeline;
            var cursor = timeline.Open(timeline.At(0, 0), game.CheckpointTerrain);
            cursor.Advance(0, 7);
            var before = cursor.VerifiedGame;
            int victim = attack.Order.X;
            Require(before.View(seat).ReportedContact(attack.Order.Unit) is { Kind: Hull.Heavy } gun &&
                gun.Seat == seat && before.View(1 - seat).ReportedContact(victim) is { Kind: Hull.Patrol, Health: 1 } hull &&
                hull.Seat == 1 - seat && before.View(seat).Wrecks.Length == 0,
                "The replay did not reach the original wounded Patrol before the shot");
            cursor.Advance(cut.EndTick, cut.InputCount);
            var replayed = cursor.VerifiedGame;
            Require(replayed.View(seat).Events.Any(e => e.Tick == replayed.Tick &&
                    e.Source == attack.Order.Unit && e.Target == victim && e.Phase == RidgeEventPhase.Instant && e.Lethal) &&
                replayed.View(1 - seat).HonourRoll.Any(c => c.Lineage == victim && c.Members == 0) &&
                replayed.SaveState().SequenceEqual(game.SaveState()) &&
                Enumerable.Range(0, RidgeCapacity.PairedSeats).All(s =>
                    SeatPacket(replayed.View(s)).SequenceEqual(SeatPacket(game.View(s)))),
                "Retake replay changed the casualty, crew loss or either private report");
        }

        internal static void RetakeContested(int seat)
        {
            var (d, input) = Scenario.Situation.Load<RetakeContestInputs>($"retake-contest-{seat}", startGameplay: false);
            var settings = d.Config;
            int other = 1 - seat;
            int span = input.Span, id = input.Wreck, worker = input.Worker, rival = input.Rival;
            var packet=ShelterPacket(d,seat);
            var site=packet.Wrecks.Single();
            var field=packet.Layout;
            int h = field.Scale.Wall(Hull.Worker), edge = field.WreckRadius + h;
            var deck = field.Deck(span);
            // An exactly axis-aligned probe preserves the one-millimetre
            // contact boundary even when the deck itself is skewed.
            bool xAxis = Math.Abs((long)deck.TX - deck.X) >= Math.Abs((long)deck.TY - deck.Y);
            (int X, int Y) FromWreck(int mm) => xAxis ? (site.X + mm, site.Y) : (site.X, site.Y + mm);
            var a = FromWreck(-edge);
            var b = FromWreck(edge);
            var clear = FromWreck(edge + 1);
            Require(deck.Contains(a.X, a.Y) && deck.Contains(b.X, b.Y) && deck.Contains(clear.X, clear.Y) &&
                field.HasWrecks && !field.WreckClear(a.X, a.Y, b.X, b.Y, h, h) &&
                !field.WreckClear(b.X, b.Y, a.X, a.Y, h, h) && !field.WreckClear(b.X, b.Y, b.X, b.Y, h, h) &&
                field.WreckClear(clear.X, clear.Y, clear.X, clear.Y, h, h) && field.FireLine(a.X, a.Y, b.X, b.Y),
                "A low chassis blocks travel at contact but not ground fire across the deck");
            byte[] state=d.SaveState();
            var back=Duel.RestoreState(state);
            Require(state.SequenceEqual(back.SaveState()) && ShelterPacket(back,seat).Layout.HasWrecks &&
                !back.View(other).Layout.WreckClear(b.X, b.Y, a.X, a.Y, h, h),
                "Reopening the wreck changed the terrain or lost its geometry");
            using var gameplay = Scenario.TimedGameplay(d, "retake-contest");
            var request = new Directive(Maneuver.Recover, worker, id, 1);
            Require(site.Id == id && site.Kind == Hull.Patrol && site.Reusable && site.Amount == 35 &&
                ShelterPacket(d, other).Wrecks.Single().Equals(site) && !d.Apply(other, request) &&
                !d.Apply(seat, new Directive(Maneuver.Recover, worker, id, 2)), "Hull identity or authorization");
            byte[] before = SeatPacket(d.View(other));
            bool claimPrivate = d.Apply(seat, request) && before.SequenceEqual(SeatPacket(d.View(other)));
            Require(claimPrivate,
                "Rival seat learned of an unexecuted claim");
            d.Step();
            var contact = ShelterPacket(d, seat).Units.Single(u => u.Id == worker);
            Require(contact.Capturing && contact.WreckId == id && contact.WorkTicks == 2 &&
                !Actor(d, other, worker).Capturing && Actor(d, other, worker).WreckId == 0,
                "Claim state missing or leaked");
            Order(d, seat, Maneuver.Stop, worker);
            bool interruptedWithoutDebit = d.View(seat).Stock == settings.StartAlloy &&
                d.View(seat).Wrecks.Single().Equals(site) && !Actor(d, seat, worker).Capturing;
            Require(interruptedWithoutDebit, "Interruption charged or consumed the hull");

            // Reverse command arrival. Both crews finish together. The
            // first simulated worker wins, independently of player seat.
            Order(d, other, Maneuver.Recover, rival, id, 1);
            Require(d.Apply(seat, request), "A rival order privately locked the hull");
            Advance(d, 2);
            Require(d.Apply(seat, request) && d.View(seat).Stock == settings.StartAlloy &&
                Actor(d, seat, worker).WorkTicks == 1, "Replay changed progress or charged early");
            var firstCrew = ShelterPacket(d, seat).Units.Single(c => c.Id == worker && c.Seat == seat);
            var rivalCrew = ShelterPacket(d, other).Units.Single(c => c.Id == rival && c.Seat == other);
            Require(RetakeDue(d, firstCrew, id, capture: true) && RetakeDue(d, rivalCrew, id, capture: true) &&
                d.View(other).Stock == settings.StartAlloy,
                $"Both crews must be due to assemble wreck #{id} on the same tick, seat {seat} " +
                $"{firstCrew.State}/{firstCrew.WorkTicks}, seat {other} {rivalCrew.State}/{rivalCrew.WorkTicks}");
            d.Step();
            var winner = ShelterPacket(d, seat);
            var loser = ShelterPacket(d, other);
            var built = winner.Units.Single(c => c.X == site.X && c.Y == site.Y);
            Require(built.Id != id && built.Seat == seat && built.Kind == Hull.Patrol && built.Health == 42 &&
                built.Crew.Lineage == built.Id && built.Crew.Members == 2 && built.Crew.Credits == 0 &&
                built.Crew.Honours == 0 && built.Veteran == 0 && built.AttackId == -1 &&
                loser.Units.Single(u => u.Id == built.Id).Crew.Lineage == 0 &&
                winner.Stock == settings.StartAlloy - 35 && loser.Stock == settings.StartAlloy &&
                !winner.Layout.HasWrecks && !loser.Layout.HasWrecks &&
                winner.Wrecks.Length + loser.Wrecks.Length == 0 && Actor(d, other, rival).State == Work.Idle &&
                !d.Apply(seat, request), "Contested recovery duplicated a hull, crew, payment or order");
            var shot = DeckStation(loser.Layout, span, seat == 0 ? RetakeShotDistance : -RetakeShotDistance);
            int counter = TerrainStand(d, loser.Layout, other, Hull.Heavy, shot.X, shot.Y);
            d.DamagePost(built.Id, 1);
            Order(d, other, Maneuver.Attack, counter, built.Id);
            d.Step();
            var again = d.View(other).Wrecks.Single();
            Require(again.Id == built.Id && again.Amount == 17 && d.View(other).Salvaged == 0,
                "Second destruction paid the original chassis value");
            Scenario.ObserveOutcome("retake-contest", new { Seat = seat,
                AlloyDebit = settings.StartAlloy - winner.Stock, RivalAlloyDebit = settings.StartAlloy - loser.Stock,
                ClaimPrivate = claimPrivate, InterruptedWithoutDebit = interruptedWithoutDebit,
                WreckAmount = again.Amount, CrewMembers = built.Crew.Members }, casePrefix: RetakeCasePrefix);
            Console.WriteLine($"PASS seat {seat}: private recovery race, interruption, exact payment and second destruction");
        }

        internal static void StripRace()
        {
            var (d, input) = Scenario.Situation.Load<RetakeStripRaceInputs>("retake-strip-race", startGameplay: false);
            var config = d.Config;
            var receiver = Actor(d, 0, input.Receiver);
            int id = input.Wreck, strip = input.Stripper, assemble = input.Rival, localRun = input.LocalRun;
            using var gameplay = Scenario.TimedGameplay(d, "retake-strip-race");
            Order(d, 1, Maneuver.Recover, assemble, id, 1);
            Order(d, 0, Maneuver.Recover, strip, id);
            Advance(d, config.SalvageTicks - 1);
            var stripBefore = ShelterPacket(d, 0);
            var assembleBefore = ShelterPacket(d, 1);
            var stripping = stripBefore.Units.Single(c => c.Id == strip && c.Seat == 0);
            var assembling = assembleBefore.Units.Single(c => c.Id == assemble && c.Seat == 1);
            var intact = assembleBefore.Wrecks.Single();
            Require(RetakeDue(d, stripping, id, capture: false) && RetakeDue(d, assembling, id, capture: true),
                $"Both crews must be on the same wreck with one work tick left, strip {stripping.State}/" +
                $"{stripping.WreckId}/{stripping.WorkTicks}, assemble {assembling.State}/" +
                $"{assembling.WreckId}/{assembling.WorkTicks}");
            Require(stripping.Scrap == 0 && stripping.Cargo == 0 && assembling.Cargo == 0 &&
                stripBefore.Stock == config.StartAlloy && assembleBefore.Stock == config.StartAlloy &&
                intact.Id == id && intact.Reusable && intact.Amount == 35 &&
                stripBefore.Wrecks.Single().Equals(intact), "Strip changed the wreck, cargo or stock before completion");
            static int[] PatrolIds(DuelView view) => view.Units
                .Where(c => c.Seat == view.Seat && c.Kind == Hull.Patrol).Select(c => c.Id).OrderBy(actorId => actorId).ToArray();
            var stripPatrols = PatrolIds(stripBefore);
            var assemblyPatrols = PatrolIds(assembleBefore);
            Console.WriteLine($"CHECK strip race: tick {d.Tick + 1} settles competing work and prepares the loaded route");
            d.Step();
            var stripAfter = ShelterPacket(d, 0);
            var assembleAfter = ShelterPacket(d, 1);
            var left = assembleAfter.Wrecks.Single();
            var abandoned = assembleAfter.Units.Single(c => c.Id == assemble && c.Seat == 1);
            bool assemblyPrevented = left.Id == id && PatrolIds(stripAfter).SequenceEqual(stripPatrols) &&
                PatrolIds(assembleAfter).SequenceEqual(assemblyPatrols) &&
                abandoned.State == Work.Idle && abandoned.WreckId == 0 && !abandoned.Capturing && abandoned.WorkTicks == 0;
            Require(assemblyPrevented,
                "Strip completion created a captured Patrol or retained the rival's completed claim");
            Require(!d.View(0).Layout.HasWrecks && !ShelterPacket(d,1).Layout.HasWrecks &&
                !left.Reusable && left.Amount == 27 && Actor(d, 0, strip).Scrap == 8 &&
                d.View(0).Stock == config.StartAlloy && d.View(1).Stock == config.StartAlloy &&
                Actor(d, 1, assemble).State == Work.Idle &&
                !d.Apply(1, new Directive(Maneuver.Recover, assemble, id, 1)) &&
                !d.Apply(0, new Directive(Maneuver.Recover, strip, id, 1)),
                "Stripped material also produced a vehicle or paid without unloading");
            var carrier = Actor(d, 0, strip);
            var destination = (X: carrier.TargetX, Y: carrier.TargetY);
            Require(carrier.State == Work.Return && d.HarvestSample(strip).Receiver == receiver.Id &&
                SupplyFace(receiver, destination) && !At(carrier, destination),
                "Earned scrap did not reserve an actual receiving face");
            int travel = OrderedTravelTicks(d, 0, strip, destination);
            int budget = (localRun + 2 * RidgeSite.StandPitch) * Rate / carrier.Speed + Rate;
            Require(travel > 0 && travel <= budget, $"Strip freight left its local frontage, path {travel} ticks");
            Until(d, budget, () => d.View(0).Salvaged != 0, "Loaded scrap never reached the receiver");
            Require(At(Actor(d, 0, strip), destination) && Actor(d, 0, strip).Scrap == 0 &&
                d.View(0).Stock == config.StartAlloy + 8 && d.View(0).Salvaged == 8 &&
                d.View(1).Stock == config.StartAlloy && d.View(1).Salvaged == 0,
                "Actual unloading did not credit exactly the recovered scrap to its owner");
            d.Step();
            var owner = d.View(0);
            var rival = d.View(1);
            Require(owner.Stock == config.StartAlloy + 8 && owner.Salvaged == 8 &&
                rival.Stock == config.StartAlloy, "An idle tick credited the same scrap again");
            Scenario.ObserveOutcome("retake-strip-race", new { AssemblyPrevented = assemblyPrevented,
                DeliveredScrap = owner.Salvaged, AlloyCredit = owner.Stock - config.StartAlloy,
                RivalCredit = rival.Stock - config.StartAlloy, WreckAmount = left.Amount },
                casePrefix: RetakeCasePrefix);
            Console.WriteLine("PASS stripping prevented assembly and paid eight alloy once after local unloading");
        }

        private static (int HullId, int Stripper, int Rival, int LocalRun) StripFreightSite(Duel d, Contact receiver)
        {
            var ground = d.OccupiedFixtureGround;
            var site = new RidgeSite(receiver);
            int hullGap = ground.Scale.Gap(Hull.Worker, Hull.Patrol);
            int service = ground.WreckRadius + ground.Scale.Service(Hull.Worker);
            int stand = (hullGap + service) / 2;
            // Keep the hostile actors beyond the defending HQ's firing
            // range. The numbered bay remains only a short, straight haul.
            int run = receiver.Reach + ground.Scale.Service(Hull.Worker);
            int gap = ground.Scale.Gap(Hull.Worker, Hull.Worker);
            var traffic = d.View(0).Units.Where(c => c.Seat == 0 && RidgeStats.Mobile(c.Kind)).ToArray();
            bool Fits(Hull kind, (int X, int Y) p) => d.OpenProjectStand(kind, p.X, p.Y);
            bool Clear((int X, int Y) p, (int X, int Y) q) =>
                ground.Visible(p.X, p.Y, q.X, q.Y) && ground.WoodlandSight(p.X, p.Y, q.X, q.Y);
            bool AtHull((int X, int Y) p, (int X, int Y) q)
            {
                long x = p.X - q.X, y = p.Y - q.Y, square = x * x + y * y;
                return square > (long)hullGap * hullGap && square <= (long)service * service && Clear(p, q);
            }
            foreach (bool north in new[] { true, false })
            for (int lane = 0; lane < RidgeLayout.SlotCount; lane++)
            {
                var bay = site.Delivery(lane, north);
                if (!Fits(Hull.Worker, bay) || !ground.Visible(bay.X, bay.Y, site.X, site.Y)) continue;
                int sign = north ? -1 : 1;
                var basis = site.ToLocal(bay.X, bay.Y);
                int bayX = (int)Math.Round(basis.X), bayY = (int)Math.Round(basis.Y);
                (int X, int Y) Position(int along, int across = 0) =>
                    site.ToWorld(bayX + across, bayY + sign * along);
                var worker = Position(run);
                if (!Fits(Hull.Worker, worker) ||
                    !RidgeConvoy.Clear(ground, Hull.Worker, worker.X, worker.Y, bay.X, bay.Y) ||
                    traffic.Any(c => RidgeFleet.Obstructs(c.X, c.Y, worker.X, worker.Y, bay.X, bay.Y,
                        Math.Max(gap, ground.Scale.Gap(c.Kind, Hull.Worker))))) continue;
                var wreck = Position(run + stand);
                var rival = Position(run + 2 * stand);
                if (!Fits(Hull.Patrol, wreck) || !Fits(Hull.Worker, rival) ||
                    !AtHull(worker, wreck) || !AtHull(rival, wreck)) continue;
                foreach (int wing in new[] { -1, 1 })
                {
                    var shot = Position(run + stand, wing * RetakeShotDistance);
                    if (!Fits(Hull.Heavy, shot) || !Clear(shot, wreck) ||
                        !ground.FireLine(shot.X, shot.Y, wreck.X, wreck.Y)) continue;
                    Console.WriteLine($"CHECK strip race on {ground.Code}: receiver #{receiver.Id}, lane {lane}, " +
                        $"north {north}, worker {worker}, wreck {wreck}, receiving point {bay}");
                    int strip = TerrainStand(d, ground, 0, Hull.Worker, worker.X, worker.Y);
                    int assemble = TerrainStand(d, ground, 1, Hull.Worker, rival.X, rival.Y);
                    int gun = TerrainStand(d, ground, 0, Hull.Heavy, shot.X, shot.Y);
                    int id = TerrainStand(d, ground, 1, Hull.Patrol, wreck.X, wreck.Y);
                    RetakeCasualty(d, 0, gun, id);
                    return (id, strip, assemble, run);
                }
            }
            throw new InvalidOperationException($"No clear local strip freight frontage at HQ #{receiver.Id} on {ground.Code}.");
        }

        // Read only the same worker, wreck and occupied places available
        // to the owner's Services panel, including jobs paid this tick.
        private static Standby RetakeStatus(Duel match, int seat, int actor)
        {
            var v = ShelterPacket(match, seat);
            return RidgeRecruitment.From(v).CheckCapture(v.Units.Single(c => c.Id == actor), v.Wrecks.Single());
        }

        internal static void RetakeReleaseCapacity()
        {
            var d = DeployedMatch(Preset((GridField("captureTicks"), 3), (GridField("capacity"), 12)));
            var (id, worker, _) = RetakeSite(d, 0, Hull.Patrol);
            var empty = ShelterPacket(d, 0).Wrecks.Single();
            Require(empty.Reusable && empty.Amount == 0 &&
                !d.Apply(0, new Directive(Maneuver.Recover, worker, id)), "Zero scrap became cargo");
            var claim = new Directive(Maneuver.Recover, worker, id, 1);
            // Deliberate adverse control: occupy the exact surveyed release
            // point on the wreck so preview and execution must differ.
            int blocker = d.StageCrossingActor(1, Hull.Scout, empty.X, empty.Y);
            Require(RetakeStatus(d, 0, worker) == Standby.Ready && d.Apply(0, claim),
                "Order validation probed actual deployment occupancy");
            Advance(d, 3);
            var blocked = Actor(d, 0, worker).Standby;
            Require(blocked == Standby.NoLane && d.View(0).Wrecks.Single().Equals(empty) &&
                d.View(0).Stock == d.Config.StartAlloy, "Blocked chassis spawned, charged or vanished");
            d.StrikeSite(blocker);
            d.Step();
            Require(d.Apply(0, claim), "Clear site could not be retried");
            d.Step();
            Order(d, 0, Maneuver.Train, Own(d, 0, Hull.Base).Id, (int)Hull.Worker);
            Require(RetakeStatus(d, 0, worker) == Standby.Capacity, "Preview ignored a paid final place");
            Advance(d, 2);
            var held = Actor(d, 0, worker).Standby;
            bool accepted = held == Standby.Capacity && d.Apply(0, claim);
            var view = d.View(0);
            bool wreckPreserved = held == Standby.Capacity && !accepted &&
                view.Stock == d.Config.StartAlloy - d.Config.Price(Hull.Worker) &&
                view.Wrecks.Single().Equals(empty);
            Require(wreckPreserved, "Paid queue did not reserve last place");
            Scenario.ObserveOutcome("retake-capacity", new { Blocked = blocked.ToString(), Held = held.ToString(),
                RetakeAccepted = accepted, WreckPreserved = wreckPreserved, AlloyDebit = d.Config.StartAlloy - view.Stock },
                casePrefix: RetakeCasePrefix);
            Console.WriteLine("PASS occupied release and paid capacity hold preserved the frame and balance");
        }

        internal static void RetakeLockedSiege()
        {
            var d = DeployedMatch(Preset((GridField("startRare"), 100)));
            var heavy = RetakeSite(d, 0, Hull.Heavy);
            d.FrontierDepot(0);
            var status = RetakeStatus(d, 0, heavy.Worker);
            bool accepted = status == Standby.Research &&
                d.Apply(0, new Directive(Maneuver.Recover, heavy.Worker, heavy.HullId, 1));
            Require(status == Standby.Research && !accepted, "Locked siege technology bypassed");
            Scenario.ObserveOutcome("retake-siege", new { Status = status.ToString(), Accepted = accepted },
                casePrefix: RetakeCasePrefix);
            Console.WriteLine("PASS qualified depot did not bypass locked siege technology");
        }

        internal static void RetakePaidHeavy()
        {
            var d = DeployedMatch(Preset((GridField("startRare"), 100), (GridField("progression"), 0),
                (GridField("captureTicks"), 3)), solo: true);
            var heavy = RetakeSite(d, 0, Hull.Heavy);
            int shooter = Own(d, 0, Hull.Heavy).Id;
            var refit = new Directive(Maneuver.Recover, heavy.Worker, heavy.HullId, 1);
            Require(RetakeStatus(d, 0, heavy.Worker) == Standby.Research && !d.Apply(0, refit),
                "Heavy assembled with no qualified works");
            d.FrontierDepot(0);
            Require(RetakeStatus(d, 0, heavy.Worker) == Standby.Ready && d.Apply(0, refit),
                "Eligible heavy recovery rejected");
            d.Step();
            Adjust(d, GridField("capturePercent"), 100);
            Advance(d, 2);
            var view = d.View(0);
            var recovered = view.Units.Single(u => u.Seat == 0 && u.Kind == Hull.Heavy && u.Id != shooter);
            Require(recovered.Health == 63 && recovered.Rounds == 0 && view.Rare == 85 &&
                view.Stock == d.Config.StartAlloy - 63, "Heavy ammunition, quote rounding or price drift");
            Scenario.ObserveOutcome("retake-paid-heavy", new { recovered.Health, recovered.Rounds,
                AlloyDebit = d.Config.StartAlloy - view.Stock, RareDebit = d.Config.StartRare - view.Rare },
                casePrefix: RetakeCasePrefix);
            Console.WriteLine("PASS paid Heavy recovery preserved first-contact price and empty magazine");
        }

        internal static void RetakeUnfunded()
        {
            var d = DeployedMatch(Preset((GridField("startAlloy"), 0)));
            var unfunded = RetakeSite(d, 1, Hull.Patrol);
            var status = RetakeStatus(d, 1, unfunded.Worker);
            bool accepted = status == Standby.Budget &&
                d.Apply(1, new Directive(Maneuver.Recover, unfunded.Worker, unfunded.HullId, 1));
            var view = d.View(1);
            bool reusable = status == Standby.Budget && !accepted && view.Stock == 0 && view.Wrecks.Single().Reusable;
            Require(reusable, "Unfunded refit held the hull");
            Scenario.ObserveOutcome("retake-unfunded", new { Status = status.ToString(), Accepted = accepted,
                view.Stock, WreckReusable = reusable }, casePrefix: RetakeCasePrefix);
            Console.WriteLine("PASS unfunded recovery left the hull and balance unchanged");
        }

        internal sealed record RecoverySelectionInputs(int Seat, int Tick, int Home, int Resident,
            int Idle, int Wreck, int Engineer, int Rival, int Span, int NearY, int FarY);

        private static RidgeConfig RecoverySelectionRules() =>
            Preset((GridField("startAlloy"), 180), (GridField("capacity"), 12),
                (GridField("fs.newBridge"), 150), (GridField("cu.newBridge"), 150),
                (GridField("salvagePercent"), 50), (GridField("captureTicks"), 3));

        internal static (Duel Game, RecoverySelectionInputs Inputs) AuthorRecoverySelection(int seat)
        {
            var cfg = RecoverySelectionRules();
            Console.WriteLine($"CHECK recovery seat {seat}: open matched deployment");
            var ground = Scenario.Situation.Proposals(RidgeMap.Reference);
            var d = Scenario.Open(Arena.Ridge, Side.FarShore, Side.Custodians, cfg, survey: ground);
            Require(d.Apply(0, Ready) && d.Apply(1, Ready) && d.AllActiveSeatsReady, "Deployment readiness");
            int home = Own(d, seat, Hull.Base).Id, resident = Own(d, seat, Hull.Worker).Id;
            Console.WriteLine($"CHECK recovery seat {seat}: shelter worker {resident} on {d.View(seat).Layout.Code}");
            Order(d, seat, Maneuver.Shelter, resident, home);
            Until(d, 20 * Rate, () => d.View(seat).Residents.Length == 1, "No sheltered worker");
            int idle = Own(d, seat, Hull.Worker).Id;
            Console.WriteLine($"CHECK recovery seat {seat}, tick {d.Tick}: select and stage local field works");
            var (id, engineer, rival, span, near, far) = RecoveryEscrowSite(d, seat);
            return (d, new RecoverySelectionInputs(seat, d.Tick, home, resident, idle, id, engineer, rival,
                span, near, far));
        }

        internal static bool AtRecoverySelectionCut(Duel game, RecoverySelectionInputs input, int seat)
        {
            if (input.Seat != seat || game.Tick != input.Tick || game.Tick <= 0 || game.Solo ||
                !game.AllActiveSeatsReady || !game.StagedSource || !game.Config.Equals(RecoverySelectionRules()))
                return false;
            var view = ShelterPacket(game, seat);
            var map = view.Layout;
            if (!map.IsField(input.Span) || map.BuiltMask.Contains(input.Span) ||
                !map.CanBridge(input.Span, input.NearY, input.FarY))
                return false;
            return view.Stock == game.Config.StartAlloy &&
                view.Residents.Length == 1 && view.Residents.Single().Id == input.Resident &&
                view.Residents.Single().Host == input.Home &&
                view.Wrecks.Length == 1 && view.Wrecks.Single() is { Reusable: true } wreck &&
                wreck.Id == input.Wreck && view.ReportedContact(input.Home) is { Kind: Hull.Base } home &&
                home.Seat == seat && view.ReportedContact(input.Idle) is { Kind: Hull.Worker, State: Work.Idle } idle &&
                idle.Seat == seat && view.ReportedContact(input.Engineer) is { Kind: Hull.Worker, PaidAlloy: 0 } engineer &&
                engineer.Seat == seat && idle.Id != engineer.Id &&
                game.View(1 - seat).ReportedContact(input.Rival) is { Kind: Hull.Worker } rival && rival.Seat == 1 - seat;
        }

        internal static void VerifyRecoverySelectionHistory(Duel game, RecordedMatch cut, int seat)
        {
            Require(cut.StartTick == 0 && cut.EndTick == game.Tick && cut.Staged && !cut.StagedAtStart &&
                cut.InputCount == 9, "Recovery lost the original ready, shelter and casualty history");
            for (int s = 0; s < RidgeCapacity.PairedSeats; ++s)
            {
                var ready = cut.Input(s);
                Require(ready.Origin == InputOrigin.Player && ready.Seat == s && ready.Tick == 0 &&
                    ready.Accepted && ready.Order.Same(Ready), "Recovery lost an original readiness order");
            }
            var shelter = cut.Input(2);
            var attack = cut.Input(8);
            Require(shelter.Origin == InputOrigin.Player && shelter.Seat == seat && shelter.Tick == 0 &&
                shelter.Accepted && shelter.Order.Action == Maneuver.Shelter &&
                attack.Origin == InputOrigin.Player && attack.Seat == seat &&
                attack.Accepted && attack.Order.Action == Maneuver.Attack && attack.Tick <= 20 * Rate &&
                attack.Tick + 1 == cut.EndTick,
                "Recovery lost the actual shelter order or lethal shot");
            for (int i = 3; i < 8; ++i)
            {
                var edit = cut.Input(i);
                Require(edit.Origin == InputOrigin.Fixture && edit.Seat == -1 && edit.Accepted &&
                    edit.Tick == attack.Tick && edit.Data != null, "Recovery lost an original placement or damage fixture");
            }
            var timeline = cut.Timeline;
            var cursor = timeline.Open(timeline.At(0, 0), game.CheckpointTerrain);
            cursor.Advance(attack.Tick, 3);
            var housed = cursor.VerifiedGame.View(seat).Residents;
            Require(housed.Length == 1 && housed.Single().Id == shelter.Order.Unit &&
                housed.Single().Host == shelter.Order.X,
                "The replay did not shelter the actual ordered worker");
            cursor.Advance(cut.EndTick, cut.InputCount);
            var replayed = cursor.VerifiedGame;
            int victim = attack.Order.X;
            Require(replayed.View(seat).Events.Any(e => e.Tick == replayed.Tick &&
                    e.Source == attack.Order.Unit && e.Target == victim && e.Phase == RidgeEventPhase.Instant && e.Lethal) &&
                replayed.View(1 - seat).HonourRoll.Any(c => c.Lineage == victim && c.Members == 0) &&
                replayed.SaveState().SequenceEqual(game.SaveState()) &&
                Enumerable.Range(0, RidgeCapacity.PairedSeats).All(s =>
                    SeatPacket(replayed.View(s)).SequenceEqual(SeatPacket(game.View(s)))),
                "Recovery replay changed the casualty, crew loss, pre-escrow authority or either private report");
        }

        internal static void RecoverySelection(int seat)
        {
            var (d, input) = Scenario.Situation.Load<RecoverySelectionInputs>($"retake-recovery-{seat}", startGameplay: false);
            var cfg = d.Config;
            int home = input.Home, idle = input.Idle, engineer = input.Engineer, rival = input.Rival, id = input.Wreck;
            var crossing = RidgeBridgePermit.Place(d.View(seat).Layout, engineer, input.Span, input.NearY, input.FarY);
            // A selected engineer can release its own unspent bridge payment.
            // A separate idle crew must not borrow it or interrupt it to strip.
            using var gameplay = Scenario.TimedGameplay(d, $"recovery-selection-{seat}");
            // Escrow a new crossing. Repair is unavailable until the deck has been built.
            Console.WriteLine($"CHECK recovery seat {seat}, tick {d.Tick}: pay exact field permit {crossing.X}");
            CheckPermit(d, seat, new Directive(Maneuver.Engineer, engineer, crossing.X), false);
            CheckPermit(d, seat, crossing, true);
            var booked = Actor(d, seat, engineer);
            Require(booked.State == Work.Engineer && !booked.RouteHeld && booked.PaidAlloy == 150 &&
                d.View(seat).Stock == 30, "Field face did not admit real funded work");
            var selected = new HashSet<int> { idle, engineer, rival };
            RidgeWreckRecovery Panel(DuelView v) => RidgeWreckRecovery.Preview(v, v.Wrecks.Single(), selected);
            var v = ShelterPacket(d, seat);
            var choice = Panel(v);
            var rebuild = new Directive(Maneuver.Recover, engineer, id, 1);
            var unpaid = new Directive(Maneuver.Recover, idle, id, 1);
            var strip = new Directive(Maneuver.Recover, idle, id);
            Require(v.Stock == 30 && choice.Carrier == idle && choice.CanStrip && choice.Builder == engineer &&
                RidgeWreckRecovery.Allows(v, strip) && !RidgeWreckRecovery.Allows(v, new Directive(Maneuver.Recover, rival, id)) &&
                choice.CanRebuild && RidgeWreckRecovery.Allows(v, rebuild) && !RidgeWreckRecovery.Allows(v, unpaid) &&
                !d.Apply(seat, unpaid), "Mixed selection borrowed escrow or overlooked a funded worker");
            selected.Remove(engineer);
            Require(Panel(v).Rebuild == Standby.Budget && !Panel(v).CanRebuild, "Unselected engineer funded a rebuild");
            selected.Add(engineer);

            Order(d, seat, Maneuver.Train, home, (int)Hull.Worker);
            v = ShelterPacket(d, seat);
            var roster = RidgeRecruitment.From(v);
            Require(roster.Mobile == 10 && roster.Housed == 1 && roster.Queued == 1 && roster.Full &&
                Panel(v).Rebuild == Standby.Capacity && !Panel(v).CanRebuild && Panel(v).CanStrip &&
                !RidgeWreckRecovery.Allows(v, rebuild) && !d.Apply(seat, rebuild),
                "Sheltered or paid last place did not block rebuild alone");
            Order(d, seat, Maneuver.CancelJob, home, Actor(d, seat, home).Jobs.Single().Id);
            v = ShelterPacket(d, seat);
            Require(Panel(v).CanRebuild && RidgeWreckRecovery.Allows(v, rebuild) && d.Apply(seat, rebuild),
                "Released slot did not restore the funded engineer");
            v = ShelterPacket(d, seat);
            int refundStock = v.Stock;
            Require(v.Stock == cfg.StartAlloy && Panel(v).Assigned && !Panel(v).CanStrip &&
                !Panel(v).CanRebuild && !RidgeWreckRecovery.Allows(v, strip) && !d.Apply(seat, strip),
                "Crew assignment or escrow refund diverged");
            Advance(d, cfg.CaptureTicks);
            v = ShelterPacket(d, seat);
            int occupied = RidgeRecruitment.From(v).Occupied;
            Require(v.Stock == 145 && v.Wrecks.Length == 0 && occupied == 12 &&
                !RidgeWreckRecovery.Allows(v, rebuild), "Wrong recovery payment, final roster or expired claim");
            Scenario.ObserveOutcome("retake-recovery", new { Seat = seat, PermitAlloy = booked.PaidAlloy,
                roster.Housed, roster.Queued, RefundStock = refundStock, FinalStock = v.Stock, Wrecks = v.Wrecks.Length,
                Occupied = occupied }, casePrefix: RetakeCasePrefix);
            Console.WriteLine($"PASS seat {seat}: mixed recovery selection, sheltered and queued capacity, refund and rebuild");
        }

        private static (int HullId, int Engineer, int Rival, int Span, int NearY, int FarY)
            RecoveryEscrowSite(Duel d, int seat)
        {
            var map = d.OccupiedFixtureGround;
            int service = RetakeCrewDistance(map, Hull.Patrol);
            var directions = new[] { (X: 1, Y: 0), (X: 0, Y: 1), (X: -1, Y: 0), (X: 0, Y: -1),
                (X: 1, Y: 1), (X: -1, Y: 1), (X: 1, Y: -1), (X: -1, Y: -1) };
            bool Fits(Hull kind, (int X, int Y) p) => d.OpenProjectStand(kind, p.X, p.Y);
            bool Clear((int X, int Y) a, (int X, int Y) b) =>
                map.Visible(a.X, a.Y, b.X, b.Y) && map.WoodlandSight(a.X, a.Y, b.X, b.Y);
            static (int X, int Y) Offset((int X, int Y) p, int x, int y, int distance)
            {
                double step = distance / Math.Sqrt(x * x + y * y);
                return (p.X + (int)Math.Round(x * step), p.Y + (int)Math.Round(y * step));
            }
            for (int span = map.PublicCount; span < map.SpanCount; span++)
            {
                if (map.BuiltMask.Contains(span)) continue;
                int near = map.SpanNearY(span), far = map.SpanFarY(span);
                if (!map.CanBridge(span, near, far)) continue;
                for (int end = 0; end < 2; end++)
                {
                    // Author the engineer at the first ordinary work face.
                    // The assertion concerns a paid reservation, not a
                    // journey from a remote public bridge to this field site.
                    var hand = RidgeBridgePermit.BridgeFace(map, span, end, near, far, Hull.Worker, 0);
                    if (!Fits(Hull.Worker, hand) ||
                        RidgeBridgePermit.EndOf(map, span, hand.X, hand.Y, near, far) != end) continue;
                    foreach (var bearing in directions)
                    {
                        var centre = Offset(hand, bearing.X, bearing.Y, service);
                        if (!Fits(Hull.Patrol, centre) || !Clear(hand, centre)) continue;
                        var enemy = Offset(centre, bearing.X, bearing.Y, service);
                        if (!Fits(Hull.Worker, enemy) || !Clear(enemy, centre)) continue;
                        foreach (int side in new[] { -1, 1 })
                        {
                            var shot = Offset(centre, bearing.Y * side, -bearing.X * side, RetakeShotDistance);
                            if (!Fits(Hull.Heavy, shot) || !Clear(shot, centre) ||
                                !map.FireLine(shot.X, shot.Y, centre.X, centre.Y)) continue;
                            Console.WriteLine($"CHECK recovery seat {seat}: author at span {span}, face {end} on {map.Code}");
                            int engineer = TerrainStand(d, map, seat, Hull.Worker, hand.X, hand.Y);
                            int rival = TerrainStand(d, map, 1 - seat, Hull.Worker, enemy.X, enemy.Y);
                            int gun = TerrainStand(d, map, seat, Hull.Heavy, shot.X, shot.Y);
                            int id = TerrainStand(d, map, 1 - seat, Hull.Patrol, centre.X, centre.Y);
                            RetakeCasualty(d, seat, gun, id);
                            return (id, engineer, rival, span, near, far);
                        }
                    }
                }
            }
            throw new InvalidOperationException($"No field work face with a nearby supported recovery fixture on {map.Code}, seat {seat}.");
        }

        internal static void RetakePressure()
        {
            // Use the original occupied deck and admitted shot. Stacking at
            // one site is deliberately authored to isolate casualty retention.
            const int formerLimit = 50, casualties = 260;
            var ids = new int[casualties];
            var rules = Preset((GridField("fog"), 0), (GridField("salvagePercent"), 50));
            int replayWrecks = 0, firstReportWrecks = 0, secondReportWrecks = 0, afterDeckLoss = 0;
            Scenario.Isolated(() =>
            {
                var d = DeployedMatch(rules);
                var map = d.View(0).Layout;
                int span = RetakeDeck(d, 0, Hull.Patrol, withWorkers: false);
                var shot = DeckStation(map, span, -RetakeShotDistance);
                var centre = DeckStation(map, span, 0);
                for (int i = 0; i < ids.Length; i++)
                {
                    if (i > 0) d.Step();
                    int gun = TerrainStand(d, map, 0, Hull.Heavy, shot.X, shot.Y);
                    int victim = ids[i] = d.StageCrossingActor(1, Hull.Patrol, centre.X, centre.Y);
                    if (i != formerLimit) d.DamagePost(victim, 1);
                    void Hit()
                    {
                        Order(d, 0, Maneuver.Attack, gun, victim);
                        d.Step();
                    }
                    if (i == casualties - 1)
                    {
                        using var journal = d.Record(snapshotEvery: 1, fingerprintEvery: 1);
                        Hit();
                        var replay = RecordedMatch.Read(journal.Capture().Encode(), d.Scale);
                        replay.Verify();
                        var end = replay.Fork(d.Tick, replay.InputCount);
                        var wrecks = end.View(0).Wrecks;
                        Require(end.SaveState().SequenceEqual(d.SaveState()) &&
                            wrecks.Select(w => w.Id).SequenceEqual(ids),
                            "Casualties changed on replay");
                        replayWrecks = wrecks.Length;
                    }
                    else if (i == formerLimit) RetakeCasualty(d, 0, gun, victim);
                    else Hit();
                    if (i == formerLimit - 1)
                        Require(ShelterPacket(d, 0).Wrecks.Select(w => w.Id).SequenceEqual(ids.Take(formerLimit)),
                            "An original casualty was lost before the former cap");
                    if (i == formerLimit)
                        Require(d.View(1).Units.All(c => c.Id != victim) &&
                            ShelterPacket(d, 0).Wrecks.Select(w => w.Id).SequenceEqual(ids.Take(formerLimit + 1)),
                            "The 51st casualty survived or its wreck was missing or replaced another");
                    d.StrikeSite(gun);
                }
                d.Step();
                byte[] packet = SeatPacket(d.View(0), out var west);
                var sites = west.Wrecks;
                var east = ShelterPacket(d, 1).Wrecks;
                Require(sites.Select(w => w.Id).SequenceEqual(ids) && sites.All(w => w.Amount == 35 && w.Reusable) &&
                    east.SequenceEqual(sites), "Large salvage report omitted or changed a wreck");
                firstReportWrecks = sites.Length;
                secondReportWrecks = east.Length;
                var state = d.SaveState();
                var restored = Duel.RestoreState(state, d.Scale);
                Require(restored.SaveState().SequenceEqual(state) &&
                    ShelterPacket(restored, 0).Wrecks.SequenceEqual(sites) &&
                    ShelterPacket(restored, 1).Wrecks.SequenceEqual(sites), "Large occupied wreck ledger changed on restore");
                RejectMalformedWreckReports(west.Layout.Survey, packet, sites[0], casualties);

                d.CutObservedSpans(span);
                d.Step();
                afterDeckLoss = d.View(0).Wrecks.Length + d.View(1).Wrecks.Length;
                Require(afterDeckLoss == 0 &&
                    !Duel.RestoreState(d.SaveState(), d.Scale).View(0).Layout.HasWrecks,
                    "A wreck remained on a severed deck");
            }, observeRecording: true);

            var recovery = RecoveryOpening(Preset((GridField("Patrol.alloy"), 5), (GridField("salvagePercent"), 50)));
            int target = recovery.GridYardTarget();
            recovery.Step();
            var opening = recovery.View(0);
            Require(opening.Wrecks.Single() is { Amount: 2 } wreck && wreck.Id == target,
                "Missing the small recoverable chassis");
            int worker = Own(recovery, 0, Hull.Worker).Id;
            Order(recovery, 0, Maneuver.Recover, worker, target);
            Advance(recovery, recovery.Config.SalvageTicks);
            var loaded = Actor(recovery, 0, worker);
            var destination = (X: loaded.TargetX, Y: loaded.TargetY);
            int receiver = recovery.HarvestSample(worker).Receiver;
            Require(loaded.State == Work.Return && loaded.Scrap == 2 && loaded.Cargo == 2 &&
                receiver > 0 && SupplyFace(Actor(recovery, 0, receiver), destination) &&
                recovery.View(0).Stock == opening.Stock && recovery.View(0).Salvaged == 0,
                "Depleted chassis did not load two scrap for an actual receiving face without early credit");
            // An occupied opening can select a different facing lane and
            // return route. Allow the ordered trip and local arrival time.
            int travel = OrderedTravelTicks(recovery, 0, worker, destination);
            Until(recovery, checked(travel + Rate), () => recovery.View(0).Salvaged != 0,
                "Depleted salvage did not arrive");
            var returned = ShelterPacket(recovery, 0);
            var delivered = Actor(recovery, 0, worker);
            Require(At(delivered, destination) && delivered.Scrap == 0 && delivered.Cargo == 0 &&
                returned.Wrecks.Length == 0 && !returned.Layout.HasWrecks && returned.Salvaged == 2 &&
                returned.Stock == opening.Stock + 2 && returned.Delivered == 0 &&
                !recovery.Apply(0, new Directive(Maneuver.Recover, worker, target)),
                "Depletion left a chassis, duplicated material or retained its target");
            Scenario.ObserveOutcome("retake-retention", new { ReplayWrecks = replayWrecks,
                FirstReportWrecks = firstReportWrecks, SecondReportWrecks = secondReportWrecks,
                AfterDeckLoss = afterDeckLoss, AfterDepletion = returned.Wrecks.Length,
                DeliveredScrap = returned.Salvaged }, casePrefix: RetakeCasePrefix);
            Console.WriteLine("PASS casualty retention through replay and both reports, malformed reports refused, depletion and deck loss");
        }

        private static void RejectMalformedWreckReports(RidgeMap survey, byte[] packet, Wreck head, int count)
        {
            // Find the count and first row in a valid, independently decoded
            // report before corrupting either the count or a distinct identity.
            const int rowBytes = 4 * sizeof(int) + 2 * sizeof(byte);
            Span<byte> first = stackalloc byte[sizeof(int) + rowBytes];
            BinaryPrimitives.WriteInt32LittleEndian(first, count);
            BinaryPrimitives.WriteInt32LittleEndian(first[4..], head.Id);
            BinaryPrimitives.WriteInt32LittleEndian(first[8..], head.X);
            BinaryPrimitives.WriteInt32LittleEndian(first[12..], head.Y);
            BinaryPrimitives.WriteInt32LittleEndian(first[16..], head.Amount);
            first[20] = (byte)head.Kind;
            first[21] = 1;
            int offset = packet.AsSpan().IndexOf(first);
            Require(offset >= 0 && offset == packet.AsSpan().LastIndexOf(first), "Missing distinct wreck wire control");

            void Decode(byte[] bytes)
            {
                using var reader = new BinaryReader(new MemoryStream(bytes, false));
                Require(reader.ReadByte() == DuelWire.Playing, "Wrong report control");
                DuelWire.ReadView(reader, scale: survey.Scale, preparedSurvey: survey);
            }
            Decode(packet);
            var badCount = (byte[])packet.Clone();
            BinaryPrimitives.WriteInt32LittleEndian(badCount.AsSpan(offset), int.MaxValue);
            RejectRecording(() => Decode(badCount), "oversized wreck report count");
            BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(offset + sizeof(int) + rowBytes), head.Id);
            RejectRecording(() => Decode(packet), "duplicate wreck identity in report");
        }
    }
}
