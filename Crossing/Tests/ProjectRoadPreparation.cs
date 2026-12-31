#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using static Crossing.Scenario;

namespace Crossing
{
    public static partial class DuelChecks
    {
        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record ProjectRoadValues(int Unit, int Near, int Far, int Lot);
        [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
        internal sealed record ProjectRoadCaptureInputs(ProjectRoadValues Values, int Applied, PreparationOperation[] Operations);

        private static RidgeConfig ProjectRoadConfig(bool fog) =>
            Preset((GridField("startAlloy"), 2000), (GridField("startRare"), 500),
                (GridField("fog"), fog ? 1 : 0), (GridField("weatherTicks"), 0));

        // Capture the actual original preparation, including its legal commissioning
        // and stage helpers. No generated or alternate survey is substituted.
        internal static (Duel Game, ProjectRoadCaptureInputs Inputs) AuthorProjectRoad(int seat, Hull kind, bool fog)
        {
            using var capture = SemanticSetup.BeginCapture();
            var (game, unit, near, far, lot) = ProjectRoad(seat, kind, fog:fog);
            var operations = capture.Finish(game);
            var recording = game.Recording ?? throw new InvalidDataException("Missing original ProjectRoad recording.");
            return (game, new ProjectRoadCaptureInputs(new ProjectRoadValues(unit, near, far, lot),
                recording.InputCount, operations));
        }

        internal static bool AtProjectRoadCut(Duel d, ProjectRoadCaptureInputs inputs, int seat, Hull kind, bool fog)
        {
            if (inputs.Values == null || inputs.Operations == null || (uint)seat >= RidgeCapacity.PairedSeats ||
                kind is not (Hull.Procession or Hull.Mover)) return false;
            bool custodians = kind == Hull.Procession, firstCU = (seat == 0) == custodians;
            var values = inputs.Values;
            var ops = inputs.Operations;
            int actors = custodians ? 3 : 4;
            var ids = custodians ? new[] { values.Unit, values.Near, values.Far } :
                new[] { values.Unit, values.Near, values.Far, values.Lot };
            if (d.Tick != d.Config.WorksSeat || !d.StagedSource || d.Solo || d.Paused ||
                d.Winner != RidgeOutcome.Playing || !d.AllActiveSeatsReady || !d.CheckpointTerrain.FreePlacement ||
                !d.Config.Equals(ProjectRoadConfig(fog)) || ids.Any(id => id <= 0) ||
                ids.Distinct().Count() != actors ||
                !d.Participants.SameAs(RidgeRoster.Pair(firstCU ? Side.Custodians : Side.FarShore,
                    firstCU ? Side.FarShore : Side.Custodians, false)) ||
                d.SourceSeed != ProjectSeed || !d.CheckpointSurvey.MatchesDraw(ProjectSeed,false,d.Config.CoverCount) ||
                !d.View(seat).HomeWorks.Online || d.RuleDoctrine(seat) != seat + 1 ||
                ops.Length != actors + 1 || inputs.Applied != RidgeCapacity.PairedSeats + 1 + ops.Length ||
                ops[0] is not CharterPreparation charter || charter.Seat != seat || charter.Branch != seat + 1)
                return false;
            bool Actor(int index, int id, Hull expected) =>
                ops[index] is ActorPreparation op && op.Seat == seat && op.ActorId == id &&
                op.Kind == expected && d.View(seat).ReportedContact(id) is Contact contact &&
                contact.Seat == seat && contact.Kind == expected && contact.X == op.X && contact.Y == op.Y;
            var station = custodians ? Hull.Substation : Hull.Crane;
            return Actor(1, values.Near, station) && Actor(2, values.Far, station) &&
                (custodians ? values.Lot == 0 : Actor(3, values.Lot, Hull.Radiator)) &&
                Actor(actors, values.Unit, kind);
        }

        internal static void VerifyProjectRoadHistory(Duel d, RecordedMatch cut, ProjectRoadCaptureInputs inputs,
            int seat, Hull kind, bool fog, bool sameOutputVersion = true)
        {
            if (!AtProjectRoadCut(d, inputs, seat, kind, fog) || cut.StartTick != 0 || cut.StagedAtStart ||
                !cut.Staged || cut.EndTick != d.Tick || cut.InputCount != inputs.Applied)
                throw new InvalidDataException("Changed ProjectRoad preparation cursor.");
            for (int player = 0; player < RidgeCapacity.PairedSeats; ++player)
            {
                var ready = cut.Input(player);
                if (ready.Tick != 0 || ready.Origin != InputOrigin.Player || ready.Seat != player ||
                    !ready.Accepted || !ready.Order.Same(new Directive(Maneuver.Commit, 1)))
                    throw new InvalidDataException("ProjectRoad lost an original Ready order.");
            }
            int commissionIndex = RidgeCapacity.PairedSeats;
            var commission = cut.Input(commissionIndex);
            if (commission.Origin != InputOrigin.Player || commission.Tick != 0 || commission.Seat != seat ||
                !commission.Accepted || !commission.Order.Same(new Directive(Maneuver.Found, 0, (int)WorksAction.Commission)))
                throw new InvalidDataException("ProjectRoad lost its original paid commission.");
            for (int index = commissionIndex + 1; index < cut.InputCount; index++)
                if (cut.Input(index).Origin != InputOrigin.Fixture || cut.Input(index).Tick != cut.EndTick)
                    throw new InvalidDataException("ProjectRoad contains unsupported prior input.");
            SemanticSetup.VerifyFixtureHistory(cut, inputs.Operations, sameOutputVersion);
        }
    }
}
