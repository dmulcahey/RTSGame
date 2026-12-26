#nullable enable
using System;
using System.IO;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal const int ActiveWindow = 4;

        internal (int Pitch,int Start,int Travel,int UpperBound) ActiveGrid(int? ticks = null)
        {
            int pitch = layout.Scale.Gap(Hull.Worker, Hull.Worker) + 200;
            // Keep the existing six-metre control while it fits. When even
            // obstacle-free banks would be too small, use one second of travel
            // and extend the grid inland from the river's sight buffer.
            int rows = (layout.Bottom - layout.Top - pitch - 1) / pitch;
            int Bound(int start,int travel) => rows * ((layout.Margin - start - 1) / (pitch + travel));
            int start = 90000, travel = 6000;
            if (ticks.HasValue || Config.Capacity > Bound(start,travel))
            {
                int speed = sides.Max(side => Config.Speed(Hull.Worker,side));
                travel = (speed * (ticks ?? Rate) + Rate - 1) / Rate;
                start = RidgeLayout.Bank + Config.Sight(Hull.Worker);
            }
            return (pitch,start,travel,Bound(start,travel));
        }

        // Stage workers on clear, disjoint lanes. Retain the deployed buildings.
        // All movement, queued orders and reports thereafter use normal play.
        internal int StageActiveRoster()
        {
            using var edit = new Scenario.Edit(this);
            // Coast and obstacles can leave too few lanes despite the rectangular
            // bound. Prove both banks fit before replacing a single actor. Keep
            // the longest clear layout and at least one tick beyond both windows.
            var lanes = new (int X,int Y)[RidgeCapacity.PairedSeats,Config.Capacity];
            var grids = new[] {ActiveGrid(),ActiveGrid(Rate),ActiveGrid(2*ActiveWindow+1)};
            foreach (var (pitch,start,travel,limit) in grids.Distinct())
            {
                if (Config.Capacity > limit) continue;
                bool fits = true;
                for (int seat = 0; seat < RidgeCapacity.PairedSeats; seat++)
                {
                    int sign = seat == 0 ? -1 : 1, placed = 0;
                    for (int y = layout.Top + pitch; y < layout.Bottom - pitch && placed < Config.Capacity; y += pitch)
                    for (int offset = start; offset < layout.Margin - pitch - travel && placed < Config.Capacity;
                        offset += pitch + travel)
                    {
                        int x = RidgeLayout.OriginX + sign * offset;
                        int target = x + sign * travel;
                        // A bare survey omits structures. Check the authoritative
                        // field and the exact map used to accept the seat's order.
                        if (!ClearWatchLane(seat,Hull.Worker,x,y,target,y)) continue;
                        lanes[seat,placed++] = (x,y);
                    }
                    if (placed == Config.Capacity) continue;
                    Console.WriteLine($"Only {placed} clear {travel} mm lanes on bank {seat}");
                    fits = false;
                    break;
                }
                if (!fits) continue;
                units.RemoveAll(u => RidgeStats.Mobile(u.Kind));
                for (int seat = 0; seat < RidgeCapacity.PairedSeats; seat++)
                for (int i=0; i<Config.Capacity; ++i)
                    RidgeAdd(seat,Hull.Worker,lanes[seat,i]);
                RefreshBuildings();
                return travel;
            }
            throw new InvalidOperationException($"Cannot stage {Config.Capacity} disjoint lanes per bank");
        }
    }

    public static partial class DuelChecks
    {
        private static void ActiveScale(Duel game)
        {
            const int seed = ScenarioRules.DefaultSeed;
            int bound = game.ActiveGrid().UpperBound;
            if (game.Config.Capacity > bound)
            {
                Require(RidgeMap.TryRollBoard(seed,false,game.Config.CoverCount,null,out var board),
                    "No playable current survey for this seed");
                game = CapacityGame(game.Config,solo:false,survey:board);
            }
            CapacityStart(game);
            int travel = game.StageActiveRoster();
            var map = game.View(0).Layout;
            game.MarkStagedFixture(map.SourceSeed ?? throw new InvalidDataException("Expected a generated trial survey."));
            Scenario.Audience(game);
            using var recording = Scenario.Record(game, 30, 2, seed:game.SourceSeed);
            int tick = game.Tick, count = game.Config.Capacity;
            Require(count == RidgeCapacity.Mobile && game.Config.Fog, "Expected full roster and filtered reports");
            if (count > byte.MaxValue) Scenario.Isolated(RosterCounts);
            int accepted = 0;
            for (int seat = 0; seat < RidgeCapacity.PairedSeats; seat++)
            {
                var view = game.View(seat);
                var roster = RidgeRecruitment.From(view);
                var workers = view.Units.Where(c => c.Seat == seat && c.Kind == Hull.Worker).ToArray();
                Require(workers.Length == count && roster.Mobile == count && roster.Full &&
                    roster.Housed == 0 && roster.Queued == 0, "Field roster includes inactive reservations");
                int baseId = Own(game,seat,Hull.Base).Id;
                Scenario.Order(game, seat, new Directive(Maneuver.Maintain, baseId, (int)Hull.Worker, count));
                int stock = view.Stock;
                Require(!game.Apply(seat,new Directive(Maneuver.Train,baseId,(int)Hull.Worker)) &&
                    game.View(seat).Stock == stock, "Over-cap recruit was accepted or charged");
                var plan = new PlanRow();
                foreach (var c in workers)
                {
                    int x = c.X + (seat == 0 ? -travel : travel);
                    plan.Orders.Add(new Directive(Maneuver.March, c.Id, x, c.Y, flags:OrderFlags.Direct));
                    plan.Orders.Add(new Directive(Maneuver.March, c.Id, c.X, c.Y, flags:OrderFlags.Direct | OrderFlags.Append));
                }
                var bytes = PlanRow.Encode(new[] {plan});
                if (seat == 0) PlanCountBoundaries(plan, bytes);
                using var reader = new BinaryReader(new MemoryStream(bytes));
                var orders = PlanRow.Read(reader).Single().Orders;
                Require(orders.SequenceEqual(plan.Orders) && reader.BaseStream.Position == bytes.Length,
                    "Full plan changed a destination or lost a member");
#if !CROSSING_PROBE && !CROSSING_ROSTER_SHADOW
                using (var work=new Duel.OrderReads(game))
                {
#endif
                foreach (var order in orders)
                {
                    Scenario.Order(game,seat,order);
                    accepted++;
                }
#if !CROSSING_PROBE && !CROSSING_ROSTER_SHADOW
                    Require(work.SharedPass(work.Rows), $"March traversal, seat {seat}, ordered reads {work.Rows}");
                    Console.WriteLine($"ROSTER march seat={seat} orderedReads={work.Rows}");
                }
#endif
                ActiveHistoryPacket(game.View(seat));
            }

            var halfway = new System.Collections.Generic.Dictionary<int,int>();
            byte[][] Reports(Duel d, int elapsed)
            {
                Require(d.Tick == tick + elapsed && d.Winner < 0, $"Simulation stopped at {d.Tick}");
                Require(d.CanWatch, $"Missing inspection audience at {d.Tick}");
                var all = d.WatchReport(RidgeWatch.All);
                Require(all.PublicAudience && all.Units.Count(c => c.Kind == Hull.Worker) == count*RidgeCapacity.PairedSeats,
                    "Incomplete local observer roster");
                RejectRecording(() => SeatPacket(all), "omniscient observer report on the seat wire");
                var packets = new byte[RidgeCapacity.PairedSeats][];
                for (int seat = 0; seat < packets.Length; seat++)
                {
                    packets[seat] = SeatPacket(d.View(seat), out var report);
                    Require(packets[seat].SequenceEqual(SeatPacket(d.WatchReport(seat))),
                        $"Observer did not preserve seat {seat} visibility");
                    var workers = report.Units.Where(c => c.Kind == Hull.Worker).ToArray();
                    Require(workers.Length == count && workers.Select(c => c.Id).Distinct().Count() == count &&
                        workers.All(c => c.Seat == seat && c.Health > 0 && c.State == Work.Move && c.Orders.Length == 1) &&
                        report.Units.Single(c => c.Seat == seat && c.Kind == Hull.Base).Maintain == count,
                        $"Lost worker, pending order, maintenance target or filtered contact at {d.Tick}, seat {seat}");
                    int moved = workers.Count(c => c.Orders[0].Unit == c.Id && c.Y == c.Orders[0].Y &&
                        Math.Abs(c.TargetX - c.Orders[0].X) == travel &&
                        Math.Abs(c.TargetX - c.X) < (elapsed == Duel.ActiveWindow ? travel : halfway[c.Id]));
                    Require(moved == count, $"Only {moved}/{count} moving on seat {seat}, tick {d.Tick}");
                    if (elapsed == Duel.ActiveWindow)
                        foreach (var c in workers) halfway.Add(c.Id, Math.Abs(c.TargetX - c.X));
                }
                return packets;
            }

            Scenario.Advance(game, Duel.ActiveWindow);
            Reports(game,Duel.ActiveWindow);
            var state = game.SaveState();
            var restored = Duel.RestoreState(state);
            Require(state.SequenceEqual(restored.SaveState()), "Active checkpoint round trip");
            Scenario.Advance(game, Duel.ActiveWindow);
            Scenario.Advance(restored, Duel.ActiveWindow);
            var live = Reports(game,2*Duel.ActiveWindow);
            byte[] archive = recording.Capture().Encode();
            var history = RecordedMatch.Read(archive);
            history.Verify();
            Require(history.Staged && history.Inputs.Count(i => i.Accepted && i.Origin == InputOrigin.Player &&
                i.Order.Action == Maneuver.March) == accepted, "Lost active commands on replay");
            foreach (var copy in new[] {restored, history.Fork(game.Tick)})
            {
                var replayed = Reports(copy,2*Duel.ActiveWindow);
                Require(copy.SaveState().SequenceEqual(game.SaveState()) &&
                    replayed.Select((p,seat) => p.SequenceEqual(live[seat])).All(same => same),
                    "Checkpoint or playback changed state or seat reports");
            }
            Console.WriteLine($"PASS staged {count} per seat, {count*RidgeCapacity.PairedSeats} moving, {accepted} accepted marches, " +
                $"seed {game.SourceSeed}, board {game.BoardAgreement:X8} {map.Width}x{map.Height} m, original lane bound {bound}, " +
                $"tick {tick} to {game.Tick}, {travel} mm lanes, checkpoint {state.Length}, recording {archive.Length}, " +
                $"local audience and filtered seat bytes {string.Join(',',live.Select(p => p.Length))}, fingerprint {history.FinalFingerprint}");
        }

        private static void PlanCountBoundaries(PlanRow plan, byte[] encoded)
        {
            const int offset = sizeof(byte) + 2 * sizeof(int);
            foreach (int n in new[] {PlanRow.CompactOrders-1, PlanRow.CompactOrders, PlanRow.CompactOrders+1})
            {
                if (n > plan.Orders.Count) continue;
                var row = new PlanRow();
                row.Orders.AddRange(plan.Orders.Take(n));
                var frame = PlanRow.Encode(new[] {row});
                using var reader = new BinaryReader(new MemoryStream(frame));
                Require(PlanRow.Read(reader).Single().Orders.SequenceEqual(row.Orders) &&
                    reader.BaseStream.Position == frame.Length, $"Wrong private plan width at {n}");
            }
            if (plan.Orders.Count <= PlanRow.CompactOrders) return;
            // A zero compact count denotes 256. In a wide row it is invalid.
            foreach (ushort bad in new ushort[] {0, ushort.MaxValue})
            {
                var damaged = (byte[])encoded.Clone();
                System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(damaged.AsSpan(offset), bad);
                using var input = new BinaryReader(new MemoryStream(damaged));
                RejectRecording(() => PlanRow.Read(input), $"invalid wide row count {bad}");
            }
        }

        // Codec-only boundary. Never publish the fabricated events to the match.
        private static void ActiveHistoryPacket(DuelView view)
        {
            var worker = view.Units.First(c => c.Kind == Hull.Worker);
            int size=BattleEvent.HistoryLimit(true,view.CombatRules);
            view.EventSerial = size;
            view.Events = Enumerable.Range(1,size).Select(s => new BattleEvent {
                Serial=s, Tick=view.Tick, Source=-1, Target=worker.Id, Damage=1,
                X=worker.X, TX=worker.X, Y=worker.Y, TY=worker.Y
            }).ToArray();
            SeatPacket(view,out var packet);
            Require(packet.Events.SequenceEqual(view.Events), "Full event history lost on the wire");
            view.Events = view.Events.Append(view.Events[^1]).ToArray();
            RejectRecording(() => SeatPacket(view), "overflowing event history");
        }
    }
}
