#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Crossing
{
    // A stamp from an earlier publication can be resolved in a newer
    // prefix of that journal. Equal numbers from another match cannot.
    public readonly struct MatchPosition
    {
        internal readonly object Source;
        public readonly int Tick,Applied;
        internal MatchPosition(object source,int tick,int applied)
        { Source=source; Tick=tick; Applied=applied; }
    }

    // Derived only. Never put knowledge into canonical simulation state.
    // A private clip can start mid-match, so retain its opening separately. Bound
    // subsequent immutable checkpoints to one state budget. On eviction
    // a reader replays from the nearest earlier retained checkpoint.
    internal sealed partial class MatchKnowledge
    {
        private readonly Dictionary<int,Duel.KnowledgeSnapshot> saved=new();
        private readonly Queue<int> order=new();
        private long bytes;
        internal Duel.KnowledgeSnapshot? At(int mark)
        {
            lock(saved) return saved.TryGetValue(mark,out var snapshot) ? snapshot : null;
        }

        internal void Remember(int mark,Duel game)
        {
            if(At(mark)!=null) return;
            var snapshot=game.CaptureKnowledge();
            if(mark!=0 && snapshot.Bytes>Duel.StateLimit) return;
            lock(saved)
            {
                if(saved.ContainsKey(mark)) return;
                if(mark!=0)
                {
                    while(bytes+snapshot.Bytes>Duel.StateLimit)
                    {
                        int expired=order.Dequeue();
                        bytes-=saved[expired].Bytes;
                        saved.Remove(expired);
                    }
                    order.Enqueue(mark);
                    bytes+=snapshot.Bytes;
                }
                saved.Add(mark,snapshot);
            }
        }

        // Recording a continuation starts a separate append-only branch.
        internal MatchKnowledge Fork()
        {
            var copy=new MatchKnowledge(window);
            if(At(0) is { } opening) copy.saved.Add(0,opening);
            return copy;
        }
    }

    public sealed class MatchTimeline
    {
        private readonly object source;
        private readonly ArraySegment<MatchInput> inputs;
        internal readonly ArraySegment<MatchMark> Marks;
        internal readonly MatchKnowledge Knowledge;
        internal readonly RidgeScaleSnapshot Scale;
        internal readonly int? Seed;
        internal readonly bool Staged;
        private readonly bool packed;
        private readonly int interval,frequency;
        public int StartTick => Marks[0].Tick;
        public MatchPosition End { get; }

        internal MatchTimeline(object identity,ArraySegment<MatchInput> entries,ArraySegment<MatchMark> marks,
            int tick,bool staged,int? seed,RidgeScaleSnapshot scale,MatchKnowledge knowledge,int snapshot,int fingerprint,
            bool packed=false)
        {
            source=identity;
            inputs=entries;
            Marks=marks;
            Staged=staged;
            this.packed=packed;
            Seed=seed;
            Scale=scale;
            Knowledge=knowledge;
            End=new MatchPosition(identity,tick,entries.Count);
            interval=snapshot;
            frequency=fingerprint;
        }

        internal int InputTick(int index) => inputs[index].Tick;
        internal MatchInput Input(int index) => packed ? MatchRecording.ReplayInput(inputs,index) : inputs[index];

        internal int Position(int tick,bool beforeOrders=false)
        {
            if(tick<StartTick || tick>End.Tick) throw new ArgumentOutOfRangeException(nameof(tick));
            int left=0,right=inputs.Count;
            while(left<right)
            {
                int mid=left+(right-left)/2;
                int at=inputs[mid].Tick;
                if(at<tick || !beforeOrders && at==tick) left=mid+1;
                else right=mid;
            }
            return left;
        }

        public MatchPosition At(int tick,int applied=-1)
        {
            int last=Position(tick);
            if(applied==-1) applied=last;
            if(applied>last || applied<Position(tick,true))
                throw new ArgumentOutOfRangeException(nameof(applied),"The input position belongs to another tick.");
            return Stamp(tick,applied);
        }
        internal MatchPosition Stamp(int tick,int applied) => new MatchPosition(source,tick,applied);
        internal void Check(MatchPosition point)
        {
            if(point.Source!=source || point.Tick>End.Tick || point.Applied>End.Applied)
                throw new ArgumentException("Position outside this published history.",nameof(point));
        }

        public MatchCursor Open(MatchPosition point)
        {
            var cursor=new MatchCursor(this);
            cursor.Seek(point);
            return cursor;
        }

        // Issue capture from a live publication. The owner may already
        // be advancing. Materialize only the entries this reader can see.
        internal RecordedMatch Export()
        {
            var rows=packed ? MatchRecording.Snapshot(inputs) : inputs.ToArray();
            var marks=Marks.ToArray();
            var last=marks[marks.Length-1];
            if(last.Tick!=End.Tick || last.Applied!=End.Applied)
            {
                var hash=MatchRecording.Fingerprint(Open(End).VerifiedGame);
                Array.Resize(ref marks,marks.Length+1);
                marks[marks.Length-1]=new MatchMark(End.Tick,End.Applied,hash,null);
            }
            return new RecordedMatch(rows,marks,interval,frequency,Seed,Staged,Scale,Knowledge);
        }
    }

    public sealed partial class RidgeWatch
    {
        // Never reach past the displayed generation into a worker's journal.
        public MatchTimeline History => archive?.Timeline ??
            (shown!=null ? shown.History : live?.Recording?.PublishTimeline()) ??
            throw new InvalidOperationException("Watch has no published recording.");
        public MatchPosition Position => cursor?.Position ?? History.End;
    }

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
        public MatchTimeline Timeline { get; }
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
            bool stagedAtStart = false, RidgeScaleSnapshot? scale = null, MatchKnowledge? knowledge=null)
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
            Timeline=new MatchTimeline(new object(),new ArraySegment<MatchInput>(Inputs),
                new ArraySegment<MatchMark>(Marks),EndTick,Staged,Seed,Scale,knowledge??new MatchKnowledge(),
                SnapshotEvery,FingerprintEvery);
        }

        public int Position(int tick, bool beforeOrders = false) => Timeline.Position(tick,beforeOrders);

        // The archive is immutable. Every fork reconstructs its own mutable
        // objects, including unit references, previous orders and AI memories.
        public Duel Fork(int tick, int applied = -1) => Open(tick, applied).Game;

        public MatchCursor Open(int tick, int applied = -1) => Timeline.Open(Timeline.At(tick,applied));

        public void Verify()
        {
            // Do not skip a command by using a later checkpoint when validating.
            var cursor = new MatchCursor(this);
            cursor.Advance(EndTick, InputCount);
        }
    }

    public sealed class MatchCursor
    {
        private readonly MatchTimeline match;
        private int nextMark;
        private bool ready;
        private Duel game = null!;
        internal Duel.ActorLease? Columns { get; set; }

        private void Install(Duel replacement)
        {
            RestoredWorlds++;
            Columns?.Replace(replacement);
            game=replacement;
        }
        internal int RestoredWorlds { get; private set; }
        public int Tick => game.Tick;
        public int Applied { get; private set; }
        public int RestoredTick { get; private set; }
        // Diagnostics need the failing operation and its actual state. Watch
        // can publish only after all checks through the requested position.
        internal Duel Game => game;
        internal Duel VerifiedGame => ready ? game : throw new InvalidDataException("Seek a valid replay position.");

        internal MatchCursor(RecordedMatch source) : this(source.Timeline) { }
        internal MatchCursor(MatchTimeline source) => match = source;
        public MatchPosition Position => match.Stamp(VerifiedGame.Tick,Applied);
        private readonly RidgeWatch.Reports reports=new RidgeWatch.Reports();
        public DuelView Observe(int pov) => reports.Read(VerifiedGame,pov);

        public void Seek(int tick, int applied = -1) => Seek(match.At(tick,applied));

        public void Seek(MatchPosition point)
        {
            match.Check(point);
            int tick=point.Tick,applied=point.Applied;
            int mark=0,right=match.Marks.Count;
            while(mark+1<right)
            {
                int mid=mark+(right-mark)/2;
                var candidate=match.Marks[mid];
                if(candidate.Tick<=tick && candidate.Applied<=applied) mark=mid;
                else right=mid;
            }
            while(mark>0 && match.Marks[mark].State==null) --mark;
            if (!ready || tick < Tick || applied < Applied || match.Marks[mark].Tick > Tick) Restore(mark);
            Advance(tick, applied);
        }

        private void Restore(int at)
        {
            var mark = match.Marks[at];
            var snapshot=match.Knowledge.At(at);
            if(at>0 && snapshot==null)
            {
                // A decoded save has canonical state but no derived terrain
                // history. Warm the missing prefix with this cursor itself,
                // checking every intervening digest before using any result.
                int start=at-1;
                Duel.KnowledgeSnapshot? basis;
                while((basis=match.Marks[start].State==null ? null : match.Knowledge.At(start))==null && start>0)
                    --start;
                if(!ready || Tick>mark.Tick || Applied>mark.Applied || match.Marks[start].Tick>Tick)
                    LoadCheckpoint(start,basis);
                Advance(mark.Tick,mark.Applied);
                // Advance verified both canonical state and checkpoint bytes.
                // Keep that exact world, its knowledge and its next mark.
                RestoredTick=mark.Tick;
                return;
            }
            LoadCheckpoint(at,snapshot);
        }

        private void LoadCheckpoint(int at,Duel.KnowledgeSnapshot? snapshot)
        {
            ready = false;
            var mark=match.Marks[at];
            Install(Duel.RestoreState(mark.State ?? throw new InvalidDataException("Missing checkpoint."), match.Scale));
            MatchStream.Check(game.Tick == mark.Tick, "Checkpoint clock disagrees with its index.");
            game.Inherit(match.Staged, match.Seed);
            if(snapshot!=null) game.RestoreKnowledge(snapshot);
            else game.PrepareKnowledge();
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
            while (nextMark < match.Marks.Count)
            {
                var mark = match.Marks[nextMark];
                if (mark.Tick > Tick || mark.Applied > Applied) return;
                if (mark.Tick != Tick || mark.Applied != Applied) throw Diverged("Missed a verification point.");
                var hash = MatchRecording.Fingerprint(game);
                if (!hash.SequenceEqual(mark.Hash))
                    throw Diverged($"Expected {RecordedMatch.Hex(mark.Hash)}, got {RecordedMatch.Hex(hash)}.");
                if (mark.State != null && !MatchRecording.Fingerprint(mark.State).SequenceEqual(hash))
                    throw Diverged("Checkpoint bytes have changed.");
                if(mark.State!=null) match.Knowledge.Remember(nextMark,game);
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
                if (Applied < applied && match.InputTick(Applied) == Tick)
                {
                    var item = match.Input(Applied);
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
                            var previous=game.CaptureKnowledge();
                            Install(game.RestoreFixture(item,match.Scale,out var replaced));
                            game.Inherit(true, match.Seed);
                            if (Tick != item.Tick) throw Diverged("A fixture changed the simulation clock.");
                            game.RestoreKnowledge(previous,replaced);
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
