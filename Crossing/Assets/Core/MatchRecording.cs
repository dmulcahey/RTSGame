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
        internal int? SourceSeed => layout.SourceSeed;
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

        public MatchRecording Record(int snapshotEvery = 900, int fingerprintEvery = 120, bool watch = false, int? seed = null)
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

    public sealed class MatchRecording : IDisposable
    {
        private readonly Duel game;
        private readonly int interval, frequency;
        private readonly int? seed;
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
            Mark(true);
        }

        internal static byte[] Fingerprint(byte[] state)
        {
            using var hash = SHA256.Create();
            return hash.ComputeHash(state);
        }

        private bool Reserve(int bytes)
        {
            if (bytes > RecordedMatch.MaximumBytes - size || inputs.Count + marks.Count >= RecordedMatch.MaximumEntries)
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
            if (Reserve(32 + (item.Data?.Length ?? 0))) inputs.Add(item);
        }

        internal void Order(int tick, int seat, Directive order, InputOrigin origin, bool accepted) =>
            Append(new MatchInput(tick, seat, order, origin, accepted));

        internal void Decision(int seat) =>
            Append(new MatchInput(game.Tick, seat, default, InputOrigin.Decision, true, game.OpponentBytes(seat)));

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
            if (elapsed % interval == 0) Mark(true);
            else if (elapsed % frequency == 0) Mark(false);
        }

        private void Mark(bool checkpoint)
        {
            byte[] state = game.SaveState();
            if (!Reserve(48 + (checkpoint ? state.Length : 0))) return;
            marks.Add(new MatchMark(game.Tick, inputs.Count, Fingerprint(state), checkpoint ? state : null));
            if (checkpoint) { CheckpointCount++; LastCheckpoint = game.Tick; }
        }

        // Only fixture helpers compiled into tests call this, after a direct
        // edit. A test with such an edit cannot be admitted as a played match.
        internal void Staged()
        {
            byte[] state = game.SaveState();
            Append(new MatchInput(game.Tick, -1, default, InputOrigin.Fixture, true, state));
        }

        public RecordedMatch Capture()
        {
            if (Error != null) throw new InvalidOperationException(Error);
            if (closed) throw new ObjectDisposedException(nameof(MatchRecording));
            var saved = marks.ToArray();
            var last = saved[saved.Length - 1];
            if (last.Tick != game.Tick || last.Applied != inputs.Count)
            {
                Array.Resize(ref saved, saved.Length + 1);
                saved[saved.Length - 1] = new MatchMark(game.Tick, inputs.Count, Fingerprint(game.SaveState()), null);
            }
            return new RecordedMatch(inputs.ToArray(), saved, interval, frequency, seed);
        }

        public void Dispose()
        {
            if (!closed) game.Unlink(this);
            closed = true;
        }
    }
}
