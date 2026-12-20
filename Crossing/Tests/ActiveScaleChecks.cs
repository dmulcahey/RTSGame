#nullable enable
using System;
using System.IO;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal (int Pitch,int Start,int Travel,int UpperBound) ActiveGrid()
        {
            int pitch = layout.Scale.Gap(Hull.Worker, Hull.Worker) + 200;
            // Keep the existing six-metre control while it fits. When even
            // obstacle-free banks would be too small, use one second of travel
            // and extend the grid inland from the river's sight buffer.
            int rows = (layout.Bottom - layout.Top - pitch - 1) / pitch;
            int Bound(int start,int travel) => rows * ((layout.Margin - start - 1) / (pitch + travel));
            int start = 90000, travel = 6000;
            if (Config.Capacity > Bound(start,travel))
            {
                travel = sides.Max(side => Config.Speed(Hull.Worker,side));
                start = RidgeLayout.Bank + Config.Sight(Hull.Worker);
            }
            return (pitch,start,travel,Bound(start,travel));
        }

        // Stage workers on clear, disjoint lanes. Retain the deployed buildings.
        // All movement, queued orders and reports thereafter use normal play.
        internal int StageActiveRoster()
        {
            using var edit = new Scenario.Edit(this);
            var (pitch,start,travel,limit) = ActiveGrid();
            if (Config.Capacity > limit) throw new InvalidOperationException($"At most {limit} lanes per bank before obstacles");
            units.RemoveAll(u => RidgeStats.Mobile(u.Kind));
            for (int seat = 0; seat < RidgeMap.Players; seat++)
            {
                int sign = seat == 0 ? -1 : 1, placed = 0;
                var map = TravelFor(seat);
                for (int y = layout.Top + pitch; y < layout.Bottom - pitch && placed < Config.Capacity; y += pitch)
                for (int offset = start; offset < layout.Margin - pitch - travel && placed < Config.Capacity;
                    offset += pitch + travel)
                {
                    int x = RidgeLayout.OriginX + sign * offset;
                    int target = x + sign * travel;
                    // The bare survey omits deployed structures. Require a
                    // straight route on both authoritative and known ground.
                    if (!RidgeConvoy.Clear(CurrentPassages,Hull.Worker,x,y,target,y) ||
                        !RidgeConvoy.Clear(map,Hull.Worker,x,y,target,y)) continue;
                    RidgeAdd(seat, Hull.Worker, (x,y));
                    placed++;
                }
                if (placed != Config.Capacity) throw new InvalidOperationException($"Only {placed} clear lanes on bank {seat}");
            }
            RefreshBuildings();
            return travel;
        }
    }

    public static partial class DuelChecks
    {
        private static void ActiveScale(Duel game)
        {
            const int seed = 68231;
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
            game.Inherit(true, map.SourceSeed ?? seed);
            using var recording = Scenario.Record(game, 30, 2, seed:game.SourceSeed);
            int tick = game.Tick, count = game.Config.Capacity;
            Require(count == RidgeCapacity.Mobile && game.Config.Fog, "Expected full roster and filtered reports");
            if (count > byte.MaxValue) Scenario.Isolated(RosterCounts);
            int accepted = 0;
            for (int seat = 0; seat < RidgeMap.Players; seat++)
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
                foreach (var order in orders)
                {
                    Scenario.Order(game,seat,order);
                    accepted++;
                }
                ActiveHistoryPacket(game.View(seat));
            }

            var halfway = new System.Collections.Generic.Dictionary<int,int>();
            byte[][] Reports(Duel d, int elapsed)
            {
                Require(d.Tick == tick + elapsed && d.Winner < 0, $"Simulation stopped at {d.Tick}");
                var packets = new byte[RidgeMap.Players][];
                for (int seat = 0; seat < packets.Length; seat++)
                {
                    packets[seat] = SeatPacket(d.View(seat), out var report);
                    var workers = report.Units.Where(c => c.Kind == Hull.Worker).ToArray();
                    Require(workers.Length == count && workers.Select(c => c.Id).Distinct().Count() == count &&
                        workers.All(c => c.Seat == seat && c.Health > 0 && c.State == Work.Move && c.Orders.Length == 1) &&
                        report.Units.Single(c => c.Seat == seat && c.Kind == Hull.Base).Maintain == count,
                        $"Lost worker, pending order, maintenance target or filtered contact at {d.Tick}, seat {seat}");
                    int moved = workers.Count(c => c.Orders[0].Unit == c.Id && c.Y == c.Orders[0].Y &&
                        Math.Abs(c.TargetX - c.Orders[0].X) == travel &&
                        Math.Abs(c.TargetX - c.X) < (elapsed == 4 ? travel : halfway[c.Id]));
                    Require(moved == count, $"Only {moved}/{count} moving on seat {seat}, tick {d.Tick}");
                    if (elapsed == 4)
                        foreach (var c in workers) halfway.Add(c.Id, Math.Abs(c.TargetX - c.X));
                }
                return packets;
            }

            Scenario.Advance(game, 4);
            Reports(game,4);
            var state = game.SaveState();
            var restored = Duel.RestoreState(state);
            Require(state.SequenceEqual(restored.SaveState()), "Active checkpoint round trip");
            Scenario.Advance(game, 4);
            Scenario.Advance(restored, 4);
            var live = Reports(game,8);
            byte[] archive = recording.Capture().Encode();
            var history = RecordedMatch.Read(archive);
            history.Verify();
            Require(history.Staged && history.Inputs.Count(i => i.Accepted && i.Origin == InputOrigin.Player &&
                i.Order.Action == Maneuver.March) == accepted, "Lost active commands on replay");
            foreach (var copy in new[] {restored, history.Fork(game.Tick)})
            {
                var replayed = Reports(copy,8);
                Require(copy.SaveState().SequenceEqual(game.SaveState()) &&
                    replayed.Select((p,seat) => p.SequenceEqual(live[seat])).All(same => same),
                    "Checkpoint or playback changed state or seat reports");
            }
            Console.WriteLine($"PASS staged {count} per seat, {count*RidgeMap.Players} moving, {accepted} accepted marches, " +
                $"seed {game.SourceSeed}, board {game.BoardAgreement:X8} {map.Width}x{map.Height} m, original lane bound {bound}, " +
                $"tick {tick} to {game.Tick}, {travel} mm lanes, checkpoint {state.Length}, recording {archive.Length}, " +
                $"seat bytes {string.Join(',',live.Select(p => p.Length))}, fingerprint {history.FinalFingerprint}");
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
            view.EventSerial = BattleEvent.HistoryLimit(true);
            view.Events = Enumerable.Range(1,view.EventSerial).Select(s => new BattleEvent {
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
