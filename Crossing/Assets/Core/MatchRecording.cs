#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;

namespace Crossing
{
    // A viewer can receive only a DuelView. The local match owner can record a
    // Duel. None of this format is accepted by DuelWire or by Peer.Receive.
    public enum InputOrigin : byte { Player, Controller, Host, Decision, IdleStep, Fixture }

    public readonly struct MatchInput
    {
        public readonly int Tick, Seat;
        public readonly Directive Order;
        public readonly InputOrigin Origin;
        public readonly bool Accepted;
        internal readonly byte[]? Data;

        internal MatchInput(int tick, int seat, Directive order, InputOrigin origin, bool accepted, byte[]? data = null)
        {
            Tick = tick; Seat = seat; Order = order; Origin = origin; Accepted = accepted; Data = data;
        }

        internal void Validate(int index)
        {
            bool blank = Order.Action == default && Order.Unit == 0 && Order.X == 0 && Order.Y == 0 &&
                !DirectiveCodec.Extended(Order);
            bool ok = Origin switch
            {
                InputOrigin.Player or InputOrigin.Controller or InputOrigin.Host => Data == null,
                InputOrigin.Decision => Accepted && blank && (uint)Seat < RidgeMap.Players && Data != null,
                InputOrigin.IdleStep => !Accepted && blank && Seat == -1 && Data == null,
                InputOrigin.Fixture => Accepted && blank && Seat == -1 && Data != null,
                _ => false
            };
            // A local negative test can submit a malformed order. Keep its
            // full bytes and require the authority to reject it again during
            // playback. Accepted inputs and non-order records stay strict.
            if (!ok || Accepted && !DirectiveCodec.ValidExtension(Order, true))
                throw new InvalidDataException($"Invalid {Origin} at tick {Tick}, operation {index}.");
        }
    }

    internal readonly struct MatchMark
    {
        internal readonly int Tick, Applied;
        internal readonly byte[] Hash;
        internal readonly byte[]? State;
        internal MatchMark(int tick, int applied, byte[] hash, byte[]? state)
        {
            Tick = tick; Applied = applied; Hash = hash; State = state;
        }
    }

    public sealed partial class Duel
    {
        private MatchRecording? recording;
        internal MatchRecording? Recording => recording;
        // Source provenance follows a restored match, even if it is recorded
        // again without any further fixture edits. Neither field affects play.
        private bool stagedSource;
        private int? recordedSeed;
        internal int? SourceSeed => recordedSeed ?? layout.SourceSeed;
        internal bool StagedSource => stagedSource;
        internal void Inherit(bool staged, int? seed)
        {
            stagedSource |= staged;
            recordedSeed = seed;
        }
        internal int StartDraw
        {
            get
            {
                int choice = 0;
                for (int seat = 1; seat >= 0; seat--)
                {
                    int i = 0;
                    while (i < RidgeMap.StartsPerBank && RidgeLayout.Candidate(seat, i) != homePads[seat]) i++;
                    MatchStream.Check(i < RidgeMap.StartsPerBank, "Invalid deployment.");
                    choice = choice * RidgeMap.StartsPerBank + i;
                }
                return choice;
            }
        }

        public MatchRecording Record(int snapshotEvery = MatchRecording.DefaultSnapshotEvery,
            int fingerprintEvery = MatchRecording.DefaultFingerprintEvery, bool watch = false, int? seed = null)
        {
            if (recording != null) throw new InvalidOperationException("This match is already being recorded.");
            if (snapshotEvery < 1 || fingerprintEvery < 1) throw new ArgumentOutOfRangeException("Recording intervals must be positive.");
            if (watch && audience == null)
            {
                if (map != Arena.Ridge) throw new InvalidOperationException("Watch requires Ridge.");
                OpenAudience();
            }
            return recording = new MatchRecording(this, snapshotEvery, fingerprintEvery, seed ?? SourceSeed);
        }

        internal void Unlink(MatchRecording owner)
        {
            if (recording == owner) recording = null;
        }

        internal bool CanWatch => audience != null;
        internal Side West => sides[0];
        internal Side East => sides[1];
        internal string BoardCode => layout.Code;
        internal bool FreeSites => layout.FreePlacement;
    }

    public sealed partial class MatchRecording : IDisposable
    {
        public const int DefaultSnapshotEvery = 900;
        public const int DefaultFingerprintEvery = 120;
        private readonly Duel game;
        private readonly int interval, frequency;
        private readonly int? seed;
        private readonly bool stagedAtStart;
        private readonly List<MatchInput> inputs = new();
        private readonly List<MatchMark> marks = new();
        private int size;
        private bool closed;
        public string? Error { get; private set; }
        public int InputCount => inputs.Count;
        public MatchInput Input(int index) => inputs[index];
        public int StartTick => marks[0].Tick;
        public int LastCheckpoint { get; private set; }
        public int CheckpointCount { get; private set; }
        public int CapturedBytes => size;

        internal MatchRecording(Duel match, int snapshotEvery, int fingerprintEvery, int? sourceSeed)
        {
            game = match;
            interval = snapshotEvery;
            frequency = fingerprintEvery;
            seed = sourceSeed;
            stagedAtStart = game.StagedSource;
            Mark(true);
        }

        internal MatchRecording(Duel match, RecordedMatch prior)
        {
            game = match;
            interval = prior.SnapshotEvery;
            frequency = prior.FingerprintEvery;
            seed = prior.Seed;
            stagedAtStart = prior.StagedAtStart;
            foreach (var item in prior.Inputs) Append(item);
            foreach (var mark in prior.Marks)
            {
                if (!Reserve(48 + (mark.State?.Length ?? 0))) break;
                marks.Add(mark);
                if (mark.State != null) { ++CheckpointCount; LastCheckpoint = mark.Tick; }
            }
            if (Error != null) throw new InvalidDataException(Error);
        }

        internal static byte[] Fingerprint(byte[] state)
        {
            using var hash = SHA256.Create();
            return hash.ComputeHash(state);
        }

        private bool Reserve(int bytes)
        {
            // Keep room for the fixed body fields and the final fingerprint
            // even when the last input is at an already-checkpointed tick.
            const int finalBytes = 32 + 48;
            if (bytes > RecordedMatch.MaximumBytes - finalBytes - size ||
                inputs.Count + marks.Count >= RecordedMatch.MaximumEntries - 1)
            {
                // Never stall or stop play because an optional local recording filled up.
                Error = "Recording reached the archive limit.";
                Dispose();
                return false;
            }
            size += bytes;
            return true;
        }

        private void Append(MatchInput item)
        {
            int width = game.ScaledMatch ? DirectiveCodec.Size - DirectiveCodec.LegacySize : 0;
            if (Reserve(32 + width + (item.Data?.Length ?? 0))) inputs.Add(item);
        }

        internal void Order(int tick, int seat, Directive order, InputOrigin origin, bool accepted) =>
            Append(new MatchInput(tick, seat, order, origin, accepted));

        private bool CannotRecord(Exception error)
        {
            if (!(error is IOException or InvalidDataException or InvalidOperationException or ArgumentException or OverflowException))
                return false;
            Error = $"Recording stopped at tick {game.Tick}. {error.Message}";
            Dispose();
            return true;
        }

        internal void Decision(int seat)
        {
            try { Append(new MatchInput(game.Tick, seat, default, InputOrigin.Decision, true, game.OpponentBytes(seat))); }
            catch (Exception e) when (CannotRecord(e)) { }
        }

        internal void AfterStep(int from)
        {
            // Successful steps are implicit between tick stamps. A no-op step
            // during pause or before readiness has a distinct position.
            if (game.Tick == from)
            {
                Append(new MatchInput(from, -1, default, InputOrigin.IdleStep, false));
                return;
            }
            int elapsed = game.Tick - StartTick;
            try
            {
                if (elapsed % interval == 0) Mark(true);
                else if (elapsed % frequency == 0) Mark(false);
            }
            catch (Exception e) when (CannotRecord(e)) { }
        }

        private void Mark(bool checkpoint)
        {
            byte[] state = game.SaveState();
            if (!Reserve(48 + (checkpoint ? state.Length : 0))) return;
            marks.Add(new MatchMark(game.Tick, inputs.Count, Fingerprint(state), checkpoint ? state : null));
            if (checkpoint) { CheckpointCount++; LastCheckpoint = game.Tick; }
        }

        // Recovery never certifies the half-applied step that raised an
        // exception. Trim any operations after the last sealed fingerprint.
        internal RecordedMatch LastValid()
        {
            var last = marks[marks.Count - 1];
            return new RecordedMatch(inputs.GetRange(0, last.Applied).ToArray(), marks.ToArray(),
                interval, frequency, seed, stagedAtStart);
        }

        public RecordedMatch Capture()
        {
            if (Error != null) throw new InvalidOperationException(Error);
            if (closed) throw new ObjectDisposedException(nameof(MatchRecording));
            var saved = marks.ToArray();
            var last = saved[saved.Length - 1];
            var current = Fingerprint(game.SaveState());
            if (last.Tick != game.Tick || last.Applied != inputs.Count)
            {
                Array.Resize(ref saved, saved.Length + 1);
                saved[saved.Length - 1] = new MatchMark(game.Tick, inputs.Count, current, null);
            }
            else if (!System.Linq.Enumerable.SequenceEqual(last.Hash, current))
                throw new InvalidDataException($"Unrecorded edit at tick {game.Tick}, operation {inputs.Count}.");
            return new RecordedMatch(inputs.ToArray(), saved, interval, frequency, seed, stagedAtStart);
        }

        // Implemented only by the checks assembly for explicitly scoped runs.
        partial void Closing();

        public void Dispose()
        {
            if (closed) return;
            Closing();
            game.Unlink(this);
            closed = true;
        }
    }
}
