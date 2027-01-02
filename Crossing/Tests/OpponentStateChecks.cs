#nullable enable
using System;
using System.IO;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Exercise memories that are not all populated in a short opening.
        internal void StageOpponent() => opponents[0] = RidgeOpponent.Sample();
        internal bool OpponentMatches(int contacts = 0) => opponents[0]?.MatchesSample(contacts) == true;

        internal static int ScoutMemoryBytes(int pads,int slots) => RidgeOpponent.CheckMemory(pads,slots);

        private sealed partial class RidgeOpponent
        {
            // Exercise both ends of the active prefix without creating a
            // second match. Unused storage is deliberately nonzero.
            internal static int CheckMemory(int pads,int slots)
            {
                var source=Sample();
                source.inspected[pads-1]=123;
                source.lastOccupied[pads-1]=source.exhausted[slots-1]=true;
                if(pads<source.inspected.Length)
                {
                    source.inspected[pads]=456;
                    source.lastOccupied[pads]=true;
                }
                if(slots<source.exhausted.Length) source.exhausted[slots]=true;
                using var bytes=new MemoryStream();
                using var writer=new BinaryWriter(bytes);
                source.Transfer(new MatchStream(writer),slots,pads);
                // Bids may point at a persisted observation. Warm every
                // report-only field and require the exact same archive.
                source.districts.Add(source.search[1].Point);
                source.prospector=7;
                source.prospectTiles.Add(source.search[1].Point);
                source.inspections.Add(source.search[0].Point);
                source.search[1].Prospect=true;
                using var warm=new MemoryStream();
                using var output=new BinaryWriter(warm);
                source.Transfer(new MatchStream(output),slots,pads);
                if(!bytes.ToArray().SequenceEqual(warm.ToArray()))
                    throw new InvalidOperationException("Report-local scout bids changed recorded memory");
                bytes.Position=0;
                using var reader=new BinaryReader(bytes);
                var restored=new RidgeOpponent();
                restored.Transfer(new MatchStream(reader),slots,pads);
                if(source.districts.Count!=1 || restored.districts.Count!=0 ||
                    restored.prospector!=0 || restored.prospectTiles.Count!=0 || restored.inspections.Count!=0 ||
                    restored.search.Count!=source.search.Count || restored.search[1].Point!=source.search[1].Point ||
                    restored.search[1].Prospect || !source.search[1].Prospect ||
                    restored.search[1].Last!=source.search[1].Last || restored.search[0].RetryAfter!=source.search[0].RetryAfter ||
                    bytes.Position!=bytes.Length || restored.inspected[pads-1]!=123 ||
                    !restored.lastOccupied[pads-1] || !restored.exhausted[slots-1] ||
                    pads<restored.inspected.Length && (restored.inspected[pads]!=0 || restored.lastOccupied[pads]) ||
                    slots<restored.exhausted.Length && restored.exhausted[slots])
                    throw new InvalidOperationException("Scout memory escaped its survey or lost the last active row");
                return checked((int)bytes.Length);
            }

            internal static RidgeOpponent Sample()
            {
                var a = new RidgeOpponent { advancing = true, sweeping = true, observedTick = 230,
                    bayMarch = (23, 35, -900, 100) };
                a.inspected[3] = 91;
                a.lastOccupied[1] = a.exhausted[2] = true;
                a.watches[11] = new Watch { First = 13, Second = 27, Last = 120, Heavy = true };
                a.pickups[5] = (1, (-77, 98));
                a.priorPickups[5] = (2, (80, -75));
                a.returns[7] = (45, 86, 230, 15);
                a.lastReturns[7] = (-44, 89, 215, 14);
                a.search.Add(new Observation(50, -12, 19) { Last = 80, RetryAfter = 260 });
                a.search.Add(new Observation(15, 30) { Last = 80 });
                a.reconsider[Hull.Crane] = 250;
                a.reconsider[Hull.Hall] = 270;
                a.waitingCarriers.Add(new Contact());
                return a;
            }

            internal bool MatchesSample(int contacts) =>
                advancing && sweeping && observedTick == 230 && bayMarch == (23, 35, -900, 100) &&
                inspected[3] == 91 && lastOccupied[1] && exhausted[2] &&
                watches[11] is { First: 13, Second: 27, Last: 120, Heavy: true } &&
                pickups[5] == (1, (-77, 98)) && priorPickups[5] == (2, (80, -75)) &&
                returns[7] == (45, 86, 230, 15) && lastReturns[7] == (-44, 89, 215, 14) &&
                search.Count == 2 && search[0].Point == (50, -12) && search[0].BuildingId == 19 &&
                search[0].Last == 80 && search[0].RetryAfter == 260 && search[1].Point == (15, 30) &&
                reconsider[Hull.Crane] == 250 && reconsider[Hull.Hall] == 270 && waitingCarriers.Count == contacts;
        }
    }

    public static partial class DuelChecks
    {
        internal static void OpponentStateChecks()
        {
            var map=RidgeMap.Generate(68231,false).WithPrivateDeposits();
            var narrow=map.Survey.WithCapacity(RidgeCapacity.PairedSeats);
            int active=Duel.ScoutMemoryBytes(narrow.ActivePads,narrow.SiteTotal);
            int full=Duel.ScoutMemoryBytes(RidgeLayout.PadCount,RidgeLayout.MaxSites);
            Require(narrow.ActivePads<RidgeLayout.PadCount && narrow.SiteTotal<RidgeLayout.MaxSites &&
                full-active==(RidgeLayout.PadCount-narrow.ActivePads)*(sizeof(int)+sizeof(byte))+
                (RidgeLayout.MaxSites-narrow.SiteTotal)*sizeof(byte),"Inactive rows changed opponent memory length");
            var rules = Preset((GridField("thinkTicks"), 15));
            // Compare controller state on one realized world, including all hidden yields.
            Duel Open() => new Duel(Arena.Ridge, Side.FarShore, Side.Custodians, rules,survey:map);
            var uninterrupted = Open();
            var branch = Open();
            Require(uninterrupted.ResourceFixtureMap.SameDeposits(branch.ResourceFixtureMap) &&
                uninterrupted.SaveState().SequenceEqual(branch.SaveState()),"Opponent branches differ at opening");
            var absent = branch.OpponentBytes(0);
            branch.StageOpponent();
            var sample = branch.OpponentBytes(0);
            Require(branch.OpponentMatches(1), "Writing opponent memory changed the live controller");
            branch.LoadOpponent(0, sample);
            Require(branch.OpponentMatches() && branch.OpponentBytes(0).SequenceEqual(sample),
                "Lost opponent memory, search order, or retained transient contacts");

            void Reject(byte[] bad, int seat = 0)
            {
                try { branch.LoadOpponent(seat, bad); }
                catch (Exception e) when (e is InvalidDataException or EndOfStreamException)
                {
                    Require(branch.OpponentMatches(), "Invalid input partially replaced an opponent");
                    return;
                }
                throw new InvalidOperationException("Accepted malformed opponent");
            }
            Reject(sample, -1);
            Reject(sample, 2);
            Reject(new byte[] { 2 });
            Reject(sample[..^1]);
            Reject(sample.Append((byte)0).ToArray());
            // Last table contains two (Hull code, retry tick) pairs.
            byte[] Corrupt(int fromEnd, int value)
            {
                var bad = sample.ToArray();
                using var writer = new BinaryWriter(new MemoryStream(bad));
                writer.BaseStream.Position = bad.Length - sizeof(int) * fromEnd;
                writer.Write(value);
                return bad;
            }
            Reject(Corrupt(5, int.MaxValue));
            Reject(Corrupt(2, (int)Hull.Hall));
            Reject(Corrupt(2, 256 + (int)Hull.Crane));
            branch.LoadOpponent(0, absent);
            Require(branch.OpponentBytes(0).SequenceEqual(absent), "Null controller did not replace live memory");

            using var live = Scenario.Record(uninterrupted);
            using var restored = Scenario.Record(branch);
            // Cold-decode each independent branch and seat. Subsequent
            // packets keep that receiver's validated public survey.
            var readers=Enumerable.Range(0,uninterrupted.SeatCount)
                .Select(_=>(Live:new SeatReceiver(),Restored:new SeatReceiver())).ToArray();
            // Both worlds use only ordinary AI decisions and legal host input.
            // Replace both controllers on the branch before each new plan.
            int comparisons=0;
            for (int tick = 0; tick <= 361; tick++)
            {
                for (int seat = 0; seat < readers.Length; seat++)
                {
                    if (tick > 1 && rules.PlanDue(tick))
                    {
                        using var edit = new Scenario.Edit(branch);
                        branch.LoadOpponent(seat, absent);
                        branch.LoadOpponent(seat, uninterrupted.OpponentBytes(seat));
                    }
                    uninterrupted.Think(seat);
                    branch.Think(seat);
                    if (rules.PlanDue(tick))
                    {
                        Require(uninterrupted.OpponentBytes(seat).SequenceEqual(branch.OpponentBytes(seat)) &&
                            readers[seat].Live.ReadSnapshot(uninterrupted.View(seat)).SequenceEqual(
                                readers[seat].Restored.ReadSnapshot(branch.View(seat))),
                            $"Restored opponent diverged at {tick}, seat {seat}");
                        comparisons++;
                    }
                }
                uninterrupted.Step();
                branch.Step();
            }
            Require(uninterrupted.Tick == 362 && branch.Tick == 362, "Opponent test failed to advance");
            Scenario.ObserveOutcome("two-seat-controller-restore",new {
                uninterrupted.SeatCount, Live = uninterrupted.Tick, Restored = branch.Tick,
                Compared = comparisons, live.InputCount, RestoredInputs = restored.InputCount
            });
        }
    }
}
