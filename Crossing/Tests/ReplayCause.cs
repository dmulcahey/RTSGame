#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    // One private, bounded query. Only filtered contact values and the viewer's
    // own player actions can leave this method. Archive ordinals are never public.
    internal static class ReplayCause
    {
        internal sealed record Input(int Tick, string Action);
        internal sealed record Change(int Tick, object Before, object After, string? Phase,
            Input? PrecedingOrder, string? ConfirmedCause);
        private sealed record Transition(int Tick, int Applied, bool Command, bool Owned,
            object Before, object After, Input? Context);

        private static Func<Contact, object> Read(string name) => name switch
        {
            nameof(Contact.Health) => c => c.Health,
            nameof(Contact.X) => c => c.X,
            nameof(Contact.Y) => c => c.Y,
            nameof(Contact.Heading) => c => c.Heading,
            nameof(Contact.Jamming) => c => c.Jamming,
            nameof(Contact.State) => c => c.State.ToString(),
            nameof(Contact.TargetX) => c => c.TargetX,
            nameof(Contact.TargetY) => c => c.TargetY,
            nameof(Contact.RallyX) => c => c.RallyX,
            nameof(Contact.RallyY) => c => c.RallyY,
            nameof(Contact.QueueTicks) => c => c.QueueTicks,
            nameof(Contact.Queued) => c => c.Queued,
            _ => throw new ArgumentException("Choose Health, X, Y, Heading, Jamming, State, TargetX, TargetY, RallyX, RallyY, QueueTicks or Queued.")
        };

        internal static Change? Query(RecordedMatch source, int seat, int actor, string field,
            string change, int from, int start, int tick, int stop, int inputs = -1)
        {
            if (seat < 0 || actor <= 0 || change is not ("first" or "last"))
                throw new ArgumentException("Select a player seat, positive actor and first or last change.");
            var read = Read(field);
            if (from < source.StartTick || from > tick || tick > source.EndTick || tick - from > 180)
                throw new ArgumentException("Use an ordered window of at most 180 ticks in the recording.");
            if (start == -1) start = source.Position(from, true);
            try
            {
                ScenarioCommand.Position(source, from, start, -1);
                stop = ScenarioCommand.Position(source, tick, stop, inputs).Applied;
            }
            catch (ArgumentException) { throw new ArgumentException("Invalid query cursor."); }
            var checkpoint = source.Marks.Last(m => m.State != null && m.Tick <= from && m.Applied <= start);
            if (stop < start || stop - start > 4096 || tick - checkpoint.Tick > 3600 || stop - checkpoint.Applied > 16384)
                throw new ArgumentException("Choose a shorter interval near a retained checkpoint.");

            var cursor = source.Open(from, start);
            if (!cursor.Game.Player(seat)) throw new ArgumentException("Select a seat in this recording.");
            Contact? Visible(Duel game)
            {
                var view = game.View(seat);
                var contact = Array.Find(view.Units, c => c.Id == actor);
                if (contact == null || !view.Reports(contact) &&
                    field is not (nameof(Contact.X) or nameof(Contact.Y) or nameof(Contact.Health) or nameof(Contact.Heading)))
                    return null;
                return contact;
            }
            Contact? prior = Visible(cursor.Game);
            Input? context = null;
            Transition? selected = null;
            while (cursor.Tick < tick || cursor.Applied < stop)
            {
                int applied = cursor.Applied;
                var (end, count, input) = ReplayDivergence.Next(source, cursor);
                var item = input ? source.Input(applied) : default;
                cursor.Advance(end, count);
                var current = Visible(cursor.Game);
                // Even after finding a change, scan to the requested cursor.
                // A single unseen operation or replacement cuts all earlier evidence.
                if (current == null || !current.SameSighting(prior) || input && item.Origin == InputOrigin.Fixture)
                {
                    context = null;
                    selected = null;
                }
                else
                {
                    bool own = current.Seat == seat;
                    bool direct = input && own && item.Seat == seat && item.Origin == InputOrigin.Player &&
                        ReplayDivergence.Addresses(item, actor);
                    if (direct) context = new Input(end, item.Order.Action.ToString());
                    if (selected == null || change == "last")
                    {
                        object before = read(prior!), after = read(current);
                        if (!before.Equals(after))
                            selected = new Transition(end, applied, input, own, before, after,
                                !input || direct ? context : null);
                    }
                }
                prior = current;
            }
            if (selected is not Transition hit) return null;
            string? phase = null, cause = null;
            if (hit.Command && hit.Context != null)
            {
                // One accepted input. Reissue and omit it at exactly the same
                // cursor using T05's legality checks. No ticks elapse in either run.
                var one = source.Window(hit.Tick, hit.Tick, hit.Applied, hit.Applied + 1);
                bool Has(RecordedMatch? trial, object value) =>
                    trial != null && Visible(trial.Fork(hit.Tick)) is Contact c && read(c).Equals(value);
                if (Has(LegalReplay.Reissue(one, one.Inputs), hit.After) &&
                    Has(LegalReplay.Reissue(one, Array.Empty<MatchInput>()), hit.Before))
                {
                    phase = RidgePhase.Command.ToString();
                    cause = hit.Context.Action;
                }
            }
            else if (!hit.Command && hit.Owned)
            {
                // Replay just this step on a detached cursor. Only name a phase
                // if a single observed transition accounts for the entire change.
                var step = source.Open(hit.Tick - 1, hit.Applied);
                var initial = Visible(step.Game);
                RidgePhase previous = RidgePhase.Idle, changed = RidgePhase.Idle;
                object value = hit.Before;
                int transitions = 0;
                bool continuous = true;
                step.Game.PhaseChanged += next =>
                {
                    var c = Visible(step.Game);
                    if (c == null || !c.SameSighting(initial)) continuous = false;
                    else if (!value.Equals(read(c))) { ++transitions; changed = previous; value = read(c); }
                    previous = next;
                };
                step.Advance(hit.Tick, hit.Applied);
                if (continuous && transitions == 1 && changed != RidgePhase.Idle && value.Equals(hit.After) &&
                    step.Game.SaveState().AsSpan().SequenceEqual(source.Fork(hit.Tick, hit.Applied).SaveState()))
                {
                    phase = changed.ToString();
                    if (field == nameof(Contact.Health) && changed == RidgePhase.Combat)
                    {
                        var events = step.Game.View(seat).Events.Where(e => e.Tick == hit.Tick && e.Target == actor).ToArray();
                        if (events.Length == 1 && events[0].Damage > 0 &&
                            (int)hit.Before - (int)hit.After == events[0].Damage) cause = "Damage";
                    }
                }
            }
            return new Change(hit.Tick, hit.Before, hit.After, phase, hit.Context, cause);
        }
    }

    public static partial class DuelChecks
    {
        private static void ReplayCauseChecks(RecordedMatch match, int actor, int at)
        {
            ReplayCause.Change? Rally(int seat, int applied, int start = -1) =>
                ReplayCause.Query(match, seat, actor, "RallyX", "first", 5, start == -1 ? at : start, 5, applied);
            Require(Rally(0, at) == null && Rally(0, at + 1) is { ConfirmedCause: "Rally", Phase: "Command" } &&
                Rally(0, at + 2) == Rally(0, at + 1) && Rally(1, at + 2) == null &&
                Rally(0, at + 2, at + 1) == null, "Query crossed a cursor or observer cut");

            var edge = Match(solo:true);
            edge.Step();
            var (target, emitter, eye, guard) = edge.WatchEdge(0);
            var scout = Actor(edge, 0, target);
            edge.SetObserverFixture(eye, (scout.X - edge.Config.ScanRadius, scout.Y));
            Order(edge, 0, Maneuver.Pause, 1);
            int first = edge.Recording!.InputCount;
            int hp = GridField("Scout.hp");
            void Tune(int multiple) => Order(edge, 0, Maneuver.TuneActor, target,
                RidgeScope.Pack(hp, multiple * scout.Maximum), edge.ConfigRevision);
            Tune(2);
            Order(edge, 0, Maneuver.Signal, emitter, 1);
            Require(!edge.View(1).Units.Any(c => c.Id == target), "Signal did not cut sight");
            Tune(3);
            Order(edge, 0, Maneuver.Signal, emitter, 0);
            Require(Actor(edge, 1, target).Health == scout.Maximum * 3, "Hidden adjustment or reacquisition lost");
            var history = RecordedMatch.Read(edge.Recording.Capture().Encode());
            ReplayCause.Change? Query(int seat, int id, string field, int count, string which = "first") =>
                ReplayCause.Query(history, seat, id, field, which, edge.Tick, first, edge.Tick, first + count);
            Require(Query(1, target, "Health", 1) is { PrecedingOrder:null, ConfirmedCause:null, Phase:null } &&
                Query(1, target, "Health", 2) == null && Query(1, target, "Health", 3) == null &&
                Query(1, target, "Health", 4) == null && Query(1, target, "Health", 4, "last") == null,
                "Hidden input, sighting or private action escaped");
            Require(Query(0, target, "Health", 3, "last") is { ConfirmedCause:"TuneActor" } &&
                Query(0, emitter, "Jamming", 4) is { Before:false, After:true, ConfirmedCause:"Signal" } &&
                Query(0, emitter, "Jamming", 4, "last") is { Before:true, After:false, ConfirmedCause:"Signal" } &&
                Query(1, emitter, "Jamming", 2) == null && Query(1, target, "Health", 4) == null,
                "Same-tick first/last or cross-seat history");
            history.Verify();

            // This order precedes movement. Only a recorded hit that accounts
            // for the whole health change is evidence of combat damage.
            int paused = edge.Tick;
            var jammer = Actor(edge, 0, emitter);
            Order(edge, 0, Maneuver.Pause, 0);
            Order(edge, 1, Maneuver.Stance, guard, (int)FirePolicy.Free);
            March(edge, 0, emitter, (jammer.X - 2000, jammer.Y));
            edge.Step();
            var live = edge.Recording.Capture();
            var move = ReplayCause.Query(live, 0, emitter, "X", "first", paused, first, edge.Tick, -1);
            var hit = ReplayCause.Query(live, 0, target, "Health", "last", paused, first, edge.Tick, -1);
            Require(move is { Phase:"Travel", PrecedingOrder:{ Action:"March" }, ConfirmedCause:null },
                $"Movement claimed a cause without proof: {move}");
            Require(hit is { Phase:"Combat", PrecedingOrder:{ Action:"TuneActor" }, ConfirmedCause:"Damage" },
                $"Filtered volley or context lost: {hit}");
            Console.WriteLine("PASS viewer query, legal omission, same-tick first/last, sight cuts, Travel context and Combat damage");
        }
    }
}
