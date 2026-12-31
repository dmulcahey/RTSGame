#nullable enable
using System;
using System.IO;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Read authority directly, independently of both serializers and View.
        internal (int Alloy, FirePolicy Fire, int X, int Y) SnapshotFields(int id)
        {
            var unit = Find(id)!;
            return (keepAlloy[unit.Seat], unit.Fire, unit.FaceX, unit.FaceY);
        }
    }

    public static partial class DuelChecks
    {
        internal sealed record SnapshotFieldInputs(int Home,int Heavy);

        private static RidgeConfig SnapshotFieldRules()
        {
            Require(SiegeRules().TrySet(GridField("fog"), 0, out var rules), "Open vision rules");
            return rules;
        }

        internal static (Duel Game,SnapshotFieldInputs Inputs) AuthorSnapshotFieldState()
        {
            var survey=Scenario.Situation.Proposals(RidgeMap.Reference);
            var game=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,SnapshotFieldRules(),survey:survey);
            CapacityStart(game);
            int baseId = Own(game, 0, Hull.Base).Id;
            Order(game, 0, Maneuver.Train, baseId, (int)Hull.Heavy);
            Until(game, 20 * Rate, () => Actor(game, 0, baseId).Queued == 0, "Field probe recruitment");
            return (game,new SnapshotFieldInputs(baseId,Own(game,0,Hull.Heavy).Id));
        }

        internal static bool AtSnapshotFieldCut(Duel game,SnapshotFieldInputs inputs)
        {
            if(game.Tick<=1 || game.Paused || game.Solo || !game.AllActiveSeatsReady ||
                !game.Participants.SameAs(RidgeRoster.Pair(Side.Custodians,Side.FarShore,false)) ||
                !game.Config.Equals(SnapshotFieldRules())) return false;
            var owner=game.View(0);
            return owner.KeepAlloy==0 && owner.Stock==game.Config.StartAlloy-game.Config.Price(Hull.Heavy) &&
                owner.ReportedContact(inputs.Home) is { Seat:0,Kind:Hull.Base,Queued:0 } &&
                owner.ReportedContact(inputs.Heavy) is { Seat:0,Kind:Hull.Heavy,Fire:FirePolicy.Free } &&
                game.View(1).ReportedContact(inputs.Heavy) is { Seat:0,Kind:Hull.Heavy };
        }

        // Keep the contact visible to both players. Only the owner may observe
        // its stance and reserve. Hull direction must change on both links.
        private static void SnapshotFields()
        {
            var (game,inputs)=Scenario.Situation.Load<SnapshotFieldInputs>("actor-state-snapshot-fields",startGameplay:false);
            var heavy=Actor(game,0,inputs.Heavy);
            // New recruits leave the door on a deployment route. Face is a
            // stationary order. Choose a clear pair with matching horizontal aim.
            Order(game, 0, Maneuver.Stop, heavy.Id);
            var layout = game.View(0).Layout;
            int offset = Enumerable.Range(1, 10).Select(i => i * 2000).First(dx =>
                RidgeTactics.CanFace(layout, heavy.X, heavy.Y, heavy.X + dx, heavy.Y + dx) &&
                RidgeTactics.CanFace(layout, heavy.X, heavy.Y, heavy.X + dx, heavy.Y - dx));
            void Face(int sign) => Order(game, 0, Maneuver.Face, heavy.Id, heavy.X + offset, heavy.Y + sign * offset);
            Face(1);
            var opening = game.SaveState();
            int tick = game.Tick;
            byte[]? prior = null;
            RidgeMap? restoredGround = null;
            using var owner = new FieldLink();
            using var rival = new FieldLink();

            // Change exactly one selected field at a time, without advancing
            // the clock. A tick or an unrelated order must not mask an omission.
            void Check(string field, int alloy, FirePolicy fire, int direction, bool privateChange = false)
            {
                var actual = game.SnapshotFields(heavy.Id);
                Require(game.Tick == tick && actual.Alloy == alloy && actual.Fire == fire &&
                    actual.X > 0 && Math.Sign(actual.Y) == direction, $"Authority missed {field}");
                var bytes = game.SaveState();
                var hash = MatchRecording.Fingerprint(bytes);
                Require(prior == null || !hash.SequenceEqual(prior), $"Fingerprint missed {field}");
                prior = hash;
                // The opening restore reads cold. Later reads still decode
                // every checkpoint row, sharing only that verified origin.
                var restored = Duel.RestoreState(bytes, game.Scale, restoredGround);
                Require(restoredGround == null
                    ? !ReferenceEquals(restored.CheckpointSurvey, game.CheckpointSurvey)
                    : ReferenceEquals(restored.CheckpointSurvey, restoredGround.Survey),
                    "Snapshot restore used the wrong survey origin");
                Require(restored.SnapshotFields(heavy.Id) == actual && bytes.SequenceEqual(restored.SaveState()),
                    $"Checkpoint lost {field}");
                restoredGround ??= restored.CheckpointTerrain.DepositGround();

                for (int seat = 0; seat < RidgeCapacity.PairedSeats; seat++)
                {
                    string at = $"{field}, seat {seat}";
                    Contact Unit(DuelView view) => view.Units.Single(u => u.Id == heavy.Id);
                    bool Matches(DuelView view)
                    {
                        var u = Unit(view);
                        return view.Seat == seat && view.Tick == tick && u.Seat == 0 &&
                            view.KeepAlloy == (seat == 0 ? actual.Alloy : 0) &&
                            u.Fire == (seat == 0 ? actual.Fire : FirePolicy.Free) &&
                            (u.FaceX, u.FaceY) == (actual.X, actual.Y);
                    }

                    var full = game.View(seat);
                    var restoredView = restored.View(seat);
                    var expected = SeatPacket(full, out var decoded);
                    Require(Matches(full) && Matches(decoded), $"Filtered or decoded report lost or exposed {at}");
                    Require(Matches(restoredView) && expected.SequenceEqual(SeatPacket(restoredView)), $"Restored report differs at {at}");
                    var link = seat == 0 ? owner : rival;
                    if (seat == 1 && privateChange)
                        Require(expected.SequenceEqual(SeatPacket(link.Last!)), $"Private order changed rival report at {at}");
                    var delivered = link.Send(full);
                    Require(Matches(delivered) && expected.SequenceEqual(SeatPacket(delivered)) &&
                        Unit(delivered).SameSighting(Unit(full)), $"Incremental report differs at {at}");

                    // Fault controls touch a detached decode only, never the
                    // live game, its recording, or either receiver's baseline.
                    if (fire == FirePolicy.Hold)
                    {
                        Unit(decoded).Fire = seat == 0 ? FirePolicy.Free : FirePolicy.Hold;
                        Require(!Matches(decoded), $"Missed stance omission or private leak at {at}");
                    }
                }
            }

            const int reserve = RidgeStanding.ReserveStep;
            Check("opening", 0, FirePolicy.Free, 1);
            Order(game, 0, Maneuver.Reserve, 0, reserve);
            Check(nameof(DuelView.KeepAlloy), reserve, FirePolicy.Free, 1, true);
            Order(game, 0, Maneuver.Stance, heavy.Id, (int)FirePolicy.Hold);
            Check(nameof(Contact.Fire), reserve, FirePolicy.Hold, 1, true);
            Face(-1);
            Check(nameof(Contact.FaceY), reserve, FirePolicy.Hold, -1);
            Face(1);
            Order(game, 0, Maneuver.Stance, heavy.Id, (int)FirePolicy.Free);
            Order(game, 0, Maneuver.Reserve, 0, 0);
            Check("reset", 0, FirePolicy.Free, 1);
            Require(opening.SequenceEqual(game.SaveState()), "Reversing field edits changed the checkpoint");
            Console.WriteLine("PASS same-tick reserve, stance and facing across checkpoint, fingerprint and both seat deltas, omission and disclosure controls");
        }

        private sealed class FieldLink : IDisposable
        {
            private readonly ReportChanges changes = new();
            private readonly DuelTransport.Receiver receiver = new();
            internal DuelView? Last { get; private set; }

            internal DuelView Send(DuelView full)
            {
                const int epoch = 1;
                long revision = receiver.Revision + 1;
                using var body = new MemoryStream();
                using var gzip = new MemoryStream();
                using var writer = new BinaryWriter(body);
                DuelTransport.WriteReport(writer, epoch, revision, full, full.Events.ToArray(), 0, Array.Empty<(long, RidgeOrderResult)>());
                // Hold acknowledgements back one report on both private links.
                long ack = receiver.Revision <= 1 ? receiver.Acknowledge : receiver.Acknowledge - 1;
                var frame = changes.Select(body, gzip, epoch, full.Seat, revision, ack, true);
                using var reader = new BinaryReader(new MemoryStream(frame.ToArray(), false));
                Require(reader.ReadByte() == (Last == null ? DuelTransport.Gzip : DuelTransport.Changes),
                    $"Expected initial full report then changes for seat {full.Seat}, revision {revision}");
                Last = Last == null ? receiver.Unpack(reader, null, out _) :
                    receiver.Update(reader, Last) ?? throw new InvalidDataException("Missing acknowledged base.");
                return Last;
            }

            public void Dispose() => changes.Dispose();
        }
    }
}
