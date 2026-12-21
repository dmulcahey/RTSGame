#nullable enable
using System;
using System.IO;
using System.Linq;

namespace Crossing
{
    // Position is (simulation tick, number of consumed records). Tick alone
    // cannot distinguish an edit, a pending single step and a second edit.
    public sealed partial class RecordedMatch
    {
        internal const int MaximumBytes = 128 * 1024 * 1024;
        internal const int MaximumEntries = 1_000_000;
        internal readonly MatchInput[] Inputs;
        internal readonly MatchMark[] Marks;
        public int SnapshotEvery { get; }
        public int FingerprintEvery { get; }
        public int? Seed { get; }
        public int StartTick => Marks[0].Tick;
        public int EndTick => Marks[Marks.Length - 1].Tick;
        public int InputCount => Inputs.Length;
        public MatchInput Input(int index) => Inputs[index];
        public int CheckpointCount => Marks.Count(m => m.State != null);
        public int FingerprintCount => Marks.Length;
        public bool Staged { get; }
        public int SourceVersion => ArchiveFor(StateVersion);
        public RidgeScaleSnapshot Scale { get; }
        public bool WorldScale => StateVersion != Duel.UnscaledStateFormat;
        internal int StateVersion { get; }
        internal bool StagedAtStart { get; }
        public string FinalFingerprint => Hex(Marks[Marks.Length - 1].Hash);
        internal static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "");

        internal RecordedMatch(MatchInput[] inputs, MatchMark[] marks, int interval, int frequency, int? seed,
            bool stagedAtStart = false, RidgeScaleSnapshot? scale = null)
        {
            Inputs = inputs;
            Marks = marks;
            SnapshotEvery = interval;
            FingerprintEvery = frequency;
            Seed = seed;
            Scale = scale ?? RidgeScale.Default;
            StateVersion = Duel.CheckpointFormat(marks[0].State ?? throw new InvalidDataException("Missing opening state."), Scale);
            StagedAtStart = stagedAtStart;
            Staged = stagedAtStart || inputs.Any(i => i.Origin == InputOrigin.Fixture);
        }

        public int Position(int tick, bool beforeOrders = false)
        {
            if (tick < StartTick || tick > EndTick) throw new ArgumentOutOfRangeException(nameof(tick));
            int left = 0, right = Inputs.Length;
            while (left < right)
            {
                int mid = left + (right - left) / 2;
                if (Inputs[mid].Tick < tick || (!beforeOrders && Inputs[mid].Tick == tick)) left = mid + 1;
                else right = mid;
            }
            return left;
        }

        // The archive is immutable. Every fork reconstructs its own mutable
        // objects, including unit references, previous orders and AI memories.
        public Duel Fork(int tick, int applied = -1) => Open(tick, applied).Game;

        public MatchCursor Open(int tick, int applied = -1)
        {
            var cursor = new MatchCursor(this);
            cursor.Seek(tick, applied);
            return cursor;
        }

        public void Verify()
        {
            // Do not skip a command by using a later checkpoint when validating.
            var cursor = new MatchCursor(this);
            cursor.Advance(EndTick, InputCount);
        }
    }

    public sealed class MatchCursor
    {
        private readonly RecordedMatch match;
        private int nextMark;
        private bool ready;
        private Duel game = null!;
        public int Tick => game.Tick;
        public int Applied { get; private set; }
        public int RestoredTick { get; private set; }
        // Diagnostics need the failing operation and its actual state. Watch
        // can publish only after all checks through the requested position.
        internal Duel Game => game;
        internal Duel VerifiedGame => ready ? game : throw new InvalidDataException("Seek a valid replay position.");

        internal MatchCursor(RecordedMatch source) => match = source;

        public void Seek(int tick, int applied = -1)
        {
            if (applied == -1) applied = match.Position(tick);
            ValidatePosition(tick, applied);
            int mark = 0;
            for (int i = match.Marks.Length - 1; i > 0; --i)
            {
                var candidate = match.Marks[i];
                if (candidate.State != null && candidate.Tick <= tick && candidate.Applied <= applied)
                { mark = i; break; }
            }
            if (!ready || tick < Tick || applied < Applied || match.Marks[mark].Tick > Tick) Restore(mark);
            Advance(tick, applied);
        }

        private void ValidatePosition(int tick, int applied)
        {
            if (applied < match.Position(tick, true) || applied > match.Position(tick))
                throw new ArgumentOutOfRangeException(nameof(applied), "The input position belongs to another tick.");
        }

        private void Restore(int at)
        {
            ready = false;
            var mark = match.Marks[at];
            game = Duel.RestoreState(mark.State ?? throw new InvalidDataException("Missing checkpoint."), match.Scale);
            MatchStream.Check(game.Tick == mark.Tick, "Checkpoint clock disagrees with its index.");
            game.Inherit(match.Staged, match.Seed);
            RestoredTick = mark.Tick;
            Applied = mark.Applied;
            nextMark = at;
            CheckMarks();
            ready = true;
        }

        private InvalidDataException Diverged(string message) =>
            new InvalidDataException($"Replay diverged at tick {Tick}, operation {Applied}. {message}");

        private void CheckMarks()
        {
            while (nextMark < match.Marks.Length)
            {
                var mark = match.Marks[nextMark];
                if (mark.Tick > Tick || mark.Applied > Applied) return;
                if (mark.Tick != Tick || mark.Applied != Applied) throw Diverged("Missed a verification point.");
                var hash = MatchRecording.Fingerprint(game);
                if (!hash.SequenceEqual(mark.Hash))
                    throw Diverged($"Expected {RecordedMatch.Hex(mark.Hash)}, got {RecordedMatch.Hex(hash)}.");
                if (mark.State != null && !MatchRecording.Fingerprint(mark.State).SequenceEqual(hash))
                    throw Diverged("Checkpoint bytes have changed.");
                ++nextMark;
            }
        }

        internal void Advance(int tick, int applied)
        {
            if (!ready) Restore(0);
            // A failing command or fingerprint may already have advanced Tick
            // and Applied. Never reuse that position on a retry, even for a
            // request whose target now happens to match both counters.
            ready = false;
            while (Tick < tick || Applied < applied)
            {
                if (Applied < applied && match.Inputs[Applied].Tick == Tick)
                {
                    var item = match.Inputs[Applied];
                    item.Validate(Applied, game.SeatCount);
                    switch (item.Origin)
                    {
                        case InputOrigin.Decision:
                            game.LoadOpponent(item.Seat, item.Data!);
                            break;
                        case InputOrigin.IdleStep:
                            game.Step();
                            if (Tick != item.Tick) throw Diverged("A held step advanced.");
                            break;
                        case InputOrigin.Fixture:
                            game = Duel.RestoreState(item.Data!, match.Scale);
                            game.Inherit(true, match.Seed);
                            if (Tick != item.Tick) throw Diverged("A fixture changed the simulation clock.");
                            break;
                        default:
                            bool ok = game.Apply(item.Seat, item.Order);
                            if (ok != item.Accepted)
                                throw Diverged($"Seat {item.Seat} {item.Order.Action} expected accepted={item.Accepted}, got {ok}.");
                            break;
                    }
                    ++Applied;
                }
                else
                {
                    int before = Tick;
                    if (before >= tick) throw Diverged("Input tick is out of order.");
                    game.Step();
                    if (Tick != before + 1) throw Diverged("Simulation did not advance.");
                }
                CheckMarks();
            }
            ready = true;
        }
    }
}
