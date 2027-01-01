#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Compare one peak against exactly the same secondary work six ticks later.
        // Absolute simulation ticks are preserved in each arm's own verified archive.
        private const int Together = 1, Apart = 7, End = Apart + 12;
        private sealed class Peak
        {
            internal readonly Duel Game;
            internal Action<int> Before = _ => { };
            internal Action<int,DuelView,DuelView> After = (_,_,_) => { };
            internal Action<int> BeforeReport = _ => { };
            internal Cost? Sample;
            internal Segment Time(Part part) => new(Sample,part);
            internal int PeakCount, OtherCount, Backlog, Pending, Bytes;
            internal string Detail = "";
            internal Peak(Duel game) => Game = game;
        }

        private sealed class Arm
        {
            internal byte[] Opening = Array.Empty<byte>(), Inputs = Array.Empty<byte>();
            internal (int peak,int other,int events,int backlog) Work;
            internal string Archive = "";
            internal long HeapStart, HeapHigh;
            internal int Payload, Drain;
            internal ArmFacts? Facts;
            internal readonly List<(int tick,int cursor,byte[] state,byte[] west,byte[] east)> Frames = new();
        }

        private sealed record ArmFacts(string Map, int? Seed, int PeakTick, int OtherTick, int ThroughTick,
            int PeakCount, int OtherCount, int EventCount, int Backlog, int PendingEnd, int DrainTick, int QuietTicks,
            string OpeningFingerprint, string PlayerInputsFingerprint, string StateFingerprint,
            string ArchiveFingerprint, int ReplayFramesVerified);

        internal static void Contention(int pair)
        {
            var mode = ContentionMode();
            // Realize the private geology once. Each schedule gets a new
            // world and recording on that same authority-owned survey.
            var survey = (pair is 2 or 7 ? RidgeMap.Generate(68231) : RidgeMap.Reference).WithPrivateDeposits();
            var same = Exercise(pair, Together, survey);
            var offset = Exercise(pair, Apart, survey);
            Require(same.Opening.SequenceEqual(offset.Opening), $"Pair {pair} mismatched initial state");
            // Player gestures must retain their values, ownership, order and decision.
            // Shifting a march, attack or AI encounter can change actual settlement.
            Require(same.Inputs.SequenceEqual(offset.Inputs), $"Pair {pair} player input drift");
            Require(same.Work == offset.Work, $"Pair {pair} workload changed {same.Work} to {offset.Work}");
            bool shifted = pair is 3 or 4 or 7;
            Require((same.Archive != offset.Archive) == shifted, $"Pair {pair} unexpected archive identity");
            int drift = same.Frames.FindIndex(a =>
            {
                var b = offset.Frames[a.tick - same.Frames[0].tick];
                return !a.state.SequenceEqual(b.state) || !a.west.SequenceEqual(b.west) || !a.east.SequenceEqual(b.east);
            });
            Require(shifted ? drift == 0 : drift < 0, $"Pair {pair} unexpected cross-arm drift at index {drift}");
            if (mode.HasValue) SamplePair(pair,same,offset,mode.Value,survey);
            int firstDifferentTick = drift < 0 ? -1 : same.Frames[drift].tick;
            Scenario.ObserveOutcome("ContentionMatch", new
            {
                Pair = pair, FrameCount = same.Frames.Count, FirstDifferentTick = firstDifferentTick,
                IntentionalShift = shifted, Same = same.Facts, Offset = offset.Facts
            });
            Console.WriteLine($"PASS pair={pair} firstDifferentTick={firstDifferentTick} " +
                $"intentional={shifted} controls={same.Frames.Count} commonOpening={same.Facts!.OpeningFingerprint}");
        }

        private static Arm Exercise(int pair, int scheduled, RidgeMap survey, Cost[]? samples = null)
        {
            var peak = ContentionStart(pair,scheduled,survey);
            var d = peak.Game;
            var capture = d.Recording!;
            var arm = new Arm { Opening = d.SaveState() };
            int start = d.Tick, events = 0, lastDamage = -1, lastPressure = 0, lastEvent = 0;
            long[] serial = { d.View(0).EventSerial, d.View(1).EventSerial };
            int drain = -1;
            long producer = 0, nested = 0, producerMax = 0, nestedMax = 0;
            long baseline = GC.GetTotalMemory(false), maxHeap = baseline;
            for (int t = 1; t <= End; ++t)
            {
                peak.Sample = samples?[t - 1];
                using var meter = samples == null ? RidgePreparation.Allocations.Begin() : null;
                bool waiting = peak.Pending != 0;
                peak.Before(t);
                using (peak.Time(Part.Step))
                {
                    if (pair == 7) d.WatchTick(); else d.Step();
                }
                peak.BeforeReport(t);
                DuelView west, east;
                using (peak.Time(Part.Views))
                {
                    west = d.View(0);
                    east = d.View(1);
                }
                peak.After(t, west, east);
                if (peak.Sample != null) peak.Sample.Pending = peak.Pending;
                if (meter != null)
                {
                    var bytes = meter.Split();
                    producer = RidgePreparation.Allocations.Sum(producer,bytes.Producer);
                    nested = RidgePreparation.Allocations.Sum(nested,bytes.Nested);
                    producerMax = producer < 0 ? -1 : Math.Max(producerMax,bytes.Producer);
                    nestedMax = nested < 0 ? -1 : Math.Max(nestedMax,bytes.Nested);
                }
                maxHeap = Math.Max(maxHeap,GC.GetTotalMemory(false));
                Require(d.Tick == start + t && d.Winner < 0, $"Pair {pair} lost step {t} after {start}");
                foreach (var view in new[]{west,east})
                {
                    Require(!view.IsAllSeatsObserver && view.Units.Where(c => c.Seat != view.Seat)
                        .All(c => c.Sighting > 0 && c.Orders.Length == 0 && c.Jobs.Length == 0),
                        $"Pair {pair} private plan leaked at {d.Tick}");
                    foreach(var e in view.Events.Where(e => e.Tick == d.Tick))
                    {
                        Require(e.Serial == ++serial[view.Seat], $"Pair {pair} event gap on seat {view.Seat}");
                        if (e.Damage > 0) lastDamage = t;
                        lastEvent = t;
                        events++;
                    }
                    Require(view.EventSerial == serial[view.Seat], $"Pair {pair} dropped an outcome at tick {d.Tick}");
                }
                if (peak.Pending > 0) lastPressure = t;
                if (waiting && peak.Pending == 0) drain = d.Tick;
                arm.Frames.Add((d.Tick,capture.InputCount,d.SaveState(),SeatPacket(west),SeatPacket(east)));
            }
            // Quiet means no new combat/service records or undrained delivery.
            // It does not imply idle AI, empty movement routes or spare CPU time.
            int quiet = End - Math.Max(Math.Max(scheduled + (pair == 6 ? 2 : 0), lastPressure), lastEvent);
            Require(peak.PeakCount > 0 && peak.OtherCount > 0 && peak.Pending == 0 && quiet >= 10 &&
                (pair != 5 || drain == start + scheduled), $"Pair {pair} missing peak, secondary, drain or quiet tail");
            arm.Work = (peak.PeakCount,peak.OtherCount,events,peak.Backlog);
            var bytesOnDisk = capture.Capture().Encode();
            var history = RecordedMatch.Read(bytesOnDisk);
            Require(history.Staged && history.EndTick == d.Tick && history.InputCount == capture.InputCount,
                $"Pair {pair} stale capture");
            // Advance from the opening, never seek past a divergent mark. The in-tick
            // cursor excludes the next step's scheduled inputs at this same tick.
            var replay = new MatchCursor(history);
            foreach (var row in arm.Frames)
            {
                replay.Advance(row.tick,row.cursor);
                Require(replay.Game.SaveState().SequenceEqual(row.state) &&
                    SeatPacket(replay.Game.View(0)).SequenceEqual(row.west) &&
                    SeatPacket(replay.Game.View(1)).SequenceEqual(row.east),
                    $"Pair {pair} replay diverged at {row.tick}/{row.cursor}");
            }
            using var input = new MemoryStream();
            using var writer = new BinaryWriter(input);
            foreach(var order in history.Inputs.Where(order => order.Origin == InputOrigin.Player))
            {
                writer.Write(order.Seat);
                writer.Write(order.Accepted);
                DirectiveCodec.Write(writer,order.Order);
            }
            arm.Inputs = input.ToArray();
            arm.Archive = RecordedMatch.Hex(MatchRecording.Fingerprint(bytesOnDisk));
            (arm.HeapStart,arm.HeapHigh,arm.Payload,arm.Drain) = (baseline,maxHeap,peak.Bytes,drain);
            if (samples != null) return arm;
            arm.Facts = new ArmFacts(d.BoardCode, history.Seed, start + Together, start + scheduled, d.Tick,
                peak.PeakCount, peak.OtherCount, events, peak.Backlog, peak.Pending, drain, quiet,
                RecordedMatch.Hex(MatchRecording.Fingerprint(arm.Opening)),
                RecordedMatch.Hex(MatchRecording.Fingerprint(arm.Inputs)), history.FinalFingerprint, arm.Archive,
                arm.Frames.Count);
            Console.WriteLine($"CONTROL pair={pair} mode={(scheduled==Together?"same":"offset")} map={d.BoardCode} seed={history.Seed?.ToString() ?? "reference"} " +
                $"peak={start+Together} other={start+scheduled} through={d.Tick} peakCount={peak.PeakCount} otherCount={peak.OtherCount} " +
                $"deliveries={events} lastDamage={(lastDamage < 0 ? -1 : lastDamage+start)} pendingEnd={peak.Pending} " +
                $"backlog={peak.Backlog} drain={drain} quiet={quiet} " +
                $"payloadBytes={peak.Bytes} stateBytes={arm.Frames[^1].state.Length} recordingBytes={bytesOnDisk.Length} " +
                $"producerAllocated={producer} nestedAllocated={nested} producerMaxTick={producerMax} nestedMaxTick={nestedMax} " +
                $"heapStart={baseline} heapHigh={maxHeap} " +
                $"hash={history.FinalFingerprint} archive={arm.Archive} {peak.Detail}");
            return arm;
        }

        private static Peak ContentionStart(int pair, int scheduled, RidgeMap survey)
        {
            if (pair == 5) return DeliveryPeak(scheduled,survey);
            var d = new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,RidgeConfig.Standard,false,survey);
            Scenario.Record(d,watch:true);
            if (pair == 7) return EconomyPeak(d,scheduled,survey);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready), "Contention admission");
            if (pair != 3) d.StageScaleDuel();
            var p = new Peak(d);
            switch (pair)
            {
                case 1: BridgePeak(p,scheduled); break;
                case 2: SeaPeak(p,scheduled); break;
                case 3: ReinforcementPeak(p,scheduled); break;
                case 4: YardPeak(p,scheduled); break;
                case 6: RevealPeak(p,scheduled); break;
                default: throw new ArgumentException("Unknown pair");
            }
            return p;
        }
    }
}
