#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace Crossing
{
    internal sealed partial class Scenario
    {
        // Every original command/input cursor is explicit. Successful
        // clock advances are implicit in the recorder; represent their
        // exact spans rather than inventing another game clock.
        [JsonPolymorphic(TypeDiscriminatorPropertyName = "$step", IgnoreUnrecognizedTypeDiscriminators = false)]
        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        [JsonDerivedType(typeof(PlayerPreparation), "player")]
        [JsonDerivedType(typeof(FixturePreparation), "fixture")]
        [JsonDerivedType(typeof(IdlePreparation), "idle")]
        [JsonDerivedType(typeof(AdvancePreparation), "advance")]
        internal abstract record PreparationStep(int Tick, int InputIndex);

        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record PreparationDirective(Maneuver Action, int Unit, int X, int Y,
            int Heading, OrderFlags Flags, int X2, int Y2)
        {
            internal PreparationDirective(Directive row) :
                this(row.Action, row.Unit, row.X, row.Y, row.Heading, row.Flags, row.X2, row.Y2) { }

            internal Directive Order() => new Directive(Action, Unit, X, Y, Heading, Flags, X2, Y2);
        }

        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record PlayerPreparation(int Tick, int InputIndex, int Seat,
            PreparationDirective Command, bool Accepted) : PreparationStep(Tick, InputIndex);

        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record FixturePreparation(int Tick, int InputIndex,
            PreparationOperation Operation) : PreparationStep(Tick, InputIndex);

        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record IdlePreparation(int Tick, int InputIndex) : PreparationStep(Tick, InputIndex);

        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record AdvancePreparation(int Tick, int InputIndex, int ToTick) : PreparationStep(Tick, InputIndex);

        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record PreparationTimeline(int Format, int EndTick, int Applied, PreparationStep[] Steps)
        {
            internal static PreparationTimeline Capture(RecordedMatch source, PreparationOperation[] fixtures)
            {
                if (source.StartTick != 0 || source.StagedAtStart || fixtures == null)
                    throw new InvalidDataException("Expected an ordinary uncommitted original opening.");
                var steps = new List<PreparationStep>();
                int tick = 0, fixture = 0;
                for (int input = 0; input < source.InputCount; input++)
                {
                    var row = source.Input(input);
                    if (row.Tick > tick)
                    {
                        steps.Add(new AdvancePreparation(tick, input, row.Tick));
                        tick = row.Tick;
                    }
                    if (row.Tick != tick) throw new InvalidDataException("Unordered preparation input.");
                    switch (row.Origin)
                    {
                        case InputOrigin.Player:
                            steps.Add(new PlayerPreparation(tick, input, row.Seat,
                                new PreparationDirective(row.Order), row.Accepted));
                            break;
                        case InputOrigin.Fixture:
                            if (fixture == fixtures.Length) throw new InvalidDataException("Unmapped semantic fixture.");
                            steps.Add(new FixturePreparation(tick, input, fixtures[fixture++]));
                            break;
                        case InputOrigin.IdleStep:
                            steps.Add(new IdlePreparation(tick, input));
                            break;
                        default:
                            // A replay decision is not a new live AI decision,
                            // nor may its opaque controller state become a setup
                            // recipe. Extend supported origins deliberately.
                            throw new InvalidDataException($"Unsupported preparation origin {row.Origin}.");
                    }
                }
                if (fixture != fixtures.Length) throw new InvalidDataException("Unused semantic fixture.");
                if (source.EndTick > tick)
                    steps.Add(new AdvancePreparation(tick, source.InputCount, source.EndTick));
                var timeline = new PreparationTimeline(1, source.EndTick, source.InputCount, steps.ToArray());
                timeline.Verify(source, sameOutputVersion:true);
                return timeline;
            }

            private static void VerifyInput(PreparationStep step, MatchInput row, bool exactFixture)
            {
                if (row.Tick != step.Tick) throw new InvalidDataException("Changed preparation tick.");
                switch (step)
                {
                    case PlayerPreparation player:
                        if (player.Command == null || row.Origin != InputOrigin.Player || row.Seat != player.Seat ||
                            row.Accepted != player.Accepted || !row.Order.Same(player.Command.Order()) || row.Data != null)
                            throw new InvalidDataException("Changed original player directive.");
                        break;
                    case IdlePreparation _:
                        if (row.Origin != InputOrigin.IdleStep || row.Accepted || row.Seat != -1 ||
                            !row.Order.Same(default(Directive)) || row.Data != null)
                            throw new InvalidDataException("Changed original idle step.");
                        break;
                    case FixturePreparation fixture:
                        var operation = fixture.Operation;
                        if (operation == null || operation.Tick != step.Tick || operation.InputIndex != step.InputIndex ||
                            row.Origin != InputOrigin.Fixture || !row.Accepted || row.Seat != -1 || row.Data == null ||
                            row.Data.Length == 0 || !row.Order.Same(default(Directive)) ||
                            exactFixture && Convert.ToHexString(SHA256.HashData(row.Data)) != operation.FixtureSha256)
                            throw new InvalidDataException("Changed original semantic fixture.");
                        break;
                    default: throw new InvalidDataException("Unsupported preparation input step.");
                }
            }

            internal void Verify(RecordedMatch source, bool sameOutputVersion)
            {
                if (Format != 1 || Steps == null || EndTick != source.EndTick || Applied != source.InputCount ||
                    source.StartTick != 0 || source.StagedAtStart)
                    throw new InvalidDataException("Changed preparation timeline identity.");
                int tick = 0, input = 0;
                var fixtures = new List<PreparationOperation>();
                foreach (var step in Steps)
                {
                    if (step == null || step.Tick != tick || step.InputIndex != input)
                        throw new InvalidDataException("Missing or reordered preparation step.");
                    if (step is AdvancePreparation advance)
                    {
                        if (advance.ToTick <= tick || advance.ToTick > EndTick ||
                            input < Applied && source.Input(input).Tick < advance.ToTick)
                            throw new InvalidDataException("Advance skipped an original command.");
                        tick = advance.ToTick;
                    }
                    else
                    {
                        if (input >= Applied) throw new InvalidDataException("Unexpected extra preparation input.");
                        VerifyInput(step, source.Input(input), sameOutputVersion);
                        if (step is FixturePreparation edit) fixtures.Add(edit.Operation);
                        ++input;
                    }
                }
                if (tick != EndTick || input != Applied)
                    throw new InvalidDataException("Missing preparation endpoint.");
                if (fixtures.Count != 0)
                    SemanticSetup.VerifyFixtureHistory(source, fixtures.ToArray(), sameOutputVersion);
                else if (source.Staged)
                    throw new InvalidDataException("Missing semantic preparation edits.");
            }

            internal void Replay(Duel game, bool sameOutputVersion, Action<Duel,int>? observe = null)
            {
                if (Format != 1 || Steps == null || game.Recording is not MatchRecording recording ||
                    game.Tick != 0 || recording.InputCount != 0 || !game.Participants.Paired)
                    throw new InvalidDataException("Expected a fresh paired preparation recorder.");
                observe?.Invoke(game,recording.InputCount);
                foreach (var step in Steps)
                {
                    if (step == null || step.Tick != game.Tick || step.InputIndex != recording.InputCount)
                        throw new InvalidDataException("Changed live preparation cursor.");
                    if (step is AdvancePreparation advance)
                    {
                        if (advance.ToTick <= game.Tick || advance.ToTick > EndTick)
                            throw new InvalidDataException("Invalid preparation clock span.");
                        while (game.Tick < advance.ToTick)
                        {
                            int before = game.Tick;
                            game.Step();
                            if (game.Tick != before + 1 || recording.InputCount != step.InputIndex)
                                throw new InvalidDataException("Advance emitted unexpected preparation input.");
                            observe?.Invoke(game,recording.InputCount);
                        }
                        continue;
                    }
                    switch (step)
                    {
                        case PlayerPreparation player:
                            if (player.Command == null || game.Apply(player.Seat, player.Command.Order()) != player.Accepted)
                                throw new InvalidDataException("Changed original preparation admission.");
                            break;
                        case FixturePreparation edit:
                            SemanticSetup.ReplayFixture(game, edit.Operation, sameOutputVersion);
                            break;
                        case IdlePreparation _:
                            game.Step();
                            break;
                        default: throw new InvalidDataException("Unsupported preparation operation.");
                    }
                    if (game.Tick != step.Tick || recording.InputCount != checked(step.InputIndex + 1))
                        throw new InvalidDataException("Changed preparation operation cursor.");
                    VerifyInput(step, recording.Input(step.InputIndex), sameOutputVersion);
                    observe?.Invoke(game,recording.InputCount);
                }
                if (game.Tick != EndTick || recording.InputCount != Applied)
                    throw new InvalidDataException("Changed preparation endpoint.");
            }
        }
    }
}
