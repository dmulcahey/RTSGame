#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace Crossing
{
    // All times are local Stopwatch timestamps. A decision is synchronized
    // with a seat view. Later job transitions carry a ticket, no new input.
    public readonly struct OrderReceipt
    {
        public readonly long Sequence, EnqueuedAt, ReceivedAt;
        public readonly Directive Order;
        public readonly RidgeOrderResult Result;
        public bool Decision => Sequence > 0;

        internal OrderReceipt(long sequence, Directive order, long enqueued, RidgeOrderResult result)
        {
            Sequence = sequence;
            Order = order;
            EnqueuedAt = enqueued;
            ReceivedAt = Stopwatch.GetTimestamp();
            Result = result;
        }
    }

    // Per link. The link holds this monitor for queue operations, never I/O.
    // The save fence counts original submissions, including refused ones.
    internal sealed class DuelOrders
    {
        internal const int Window = 2 * RidgeCapacity.Wire.Orders;
        // Allow one completed window while the next is submitted. Stop at
        // admission instead of discarding a decision already made by the host.
        internal const int DecisionLimit = 2 * Window;
        // Each order can produce a further transition. Allow for the jobs
        // and routes already active before the client stopped draining too.
        internal const int TransitionReserve = 3 * RidgeCapacity.Wire.Mobile;
        internal const int OutcomeLimit = 2 * DecisionLimit + TransitionReserve;
        private readonly Queue<(long Sequence, Directive Order, bool Pair)> outgoing = new();
        private readonly HashSet<int> formation = new();
        private readonly Queue<OrderReceipt> receipts = new Queue<OrderReceipt>();
        // Keep the full retry horizon, but allocate rows only for sequences
        // actually issued on this connection. Neither endpoint stores a
        // roster or full-match history here. One page stays below 32 KiB
        // for both current record types.
        internal sealed class RetryWindow<T> where T : struct
        {
            private const int Width=256;
            private readonly T[]?[] pages=new T[(Window+Width-1)/Width][];
            internal ref T this[long sequence]
            {
                get
                {
                    if(sequence<=0) throw new ArgumentOutOfRangeException(nameof(sequence));
                    int slot=(int)((sequence-1)%Window);
                    var page=pages[slot/Width]??=new T[Width];
                    return ref page[slot%Width];
                }
            }
        }
        private readonly RetryWindow<(Directive Order,long Enqueued)> waiting=new();
        private readonly RetryWindow<RidgeOrderResult> settled=new();
        private long received;
        private int unreadDecisions;
        internal long Submitted { get; private set; }
        internal int Count => outgoing.Count;

        internal bool Fits(int count) => count > 0 && count <= RidgeCapacity.Wire.Orders - Count &&
            count <= Window - (Submitted - received) && Submitted <= long.MaxValue - count &&
            count <= DecisionLimit - unreadDecisions - (Submitted - received) &&
            2 * (Submitted - received + count) <= OutcomeLimit - TransitionReserve - receipts.Count;

        internal long Enqueue(Directive order) => Enqueue(order, false);

        private long Enqueue(Directive order, bool pair)
        {
            if(!Fits(1)) throw new InvalidOperationException("No free command sequence.");
            long sequence = ++Submitted;
            waiting[sequence] = (order, Stopwatch.GetTimestamp());
            outgoing.Enqueue((sequence, order, pair));
            return sequence;
        }

        // Reserve per member, including the unpaired last slot under pressure.
        // Only mark pairs belonging to the same completed plan. A retry always
        // addresses one original sequence, independently of the other member.
        internal int EnqueueFormation(IReadOnlyList<Directive> orders, out long first)
        {
            first = 0;
            if (orders == null || orders.Count < 2 || orders.Count > RidgeCapacity.Walkers || !Fits(1)) return 0;
            formation.Clear();
            for (int i = 0; i < orders.Count; i++)
                if (!DuelTransport.FormationMember(orders[i]) || orders[i].Flags != orders[0].Flags ||
                    !formation.Add(orders[i].Unit)) return 0;
            first = Submitted + 1;
            int sent = 0;
            while (sent < orders.Count && Fits(1))
            {
                bool pair = sent + 1 < orders.Count && Fits(2);
                Enqueue(orders[sent++], pair);
                if (pair) Enqueue(orders[sent++]);
            }
            return sent;
        }

        internal (long Sequence, Directive Order, bool Pair) Dequeue() => outgoing.Dequeue();

        internal void WriteNext(BinaryWriter writer, int epoch)
        {
            var next = Dequeue();
            if (next.Pair) DuelTransport.WritePair(writer, epoch, next.Sequence, next.Order, Dequeue().Order);
            else DuelTransport.WriteCommand(writer, epoch, next.Sequence, next.Order);
        }

        internal bool Retry(long sequence)
        {
            if (sequence <= received || sequence > Submitted || Count >= RidgeCapacity.Wire.Orders) return false;
            outgoing.Enqueue((sequence, waiting[sequence].Order, false));
            return true;
        }

        // The paired view is still held by the link. Copy into the caller's
        // scratch before removing any entry, even if the buffer must grow.
        internal void Drain(List<OrderReceipt> batch)
        {
            foreach (var receipt in receipts) batch.Add(receipt);
            receipts.Clear();
            unreadDecisions = 0;
        }

        internal bool TryRead(out OrderReceipt receipt)
        {
            if (receipts.Count == 0) { receipt = default; return false; }
            receipt = receipts.Dequeue();
            if (receipt.Decision) unreadDecisions--;
            return true;
        }

        // Validate the whole batch before exposing a single outcome. A replay
        // can repeat a decision if the original arrived during a retry.
        internal void Publish((long Sequence, RidgeOrderResult Result)[] batch, DuelView view)
        {
            long through = received;
            int additions = 0;
            int[]? firstDecisions = null;
            for (int i = 0; i < batch.Length; i++)
            {
                var (sequence, result) = batch[i];
                if (result.Seat != view.Seat || result.Tick < 0 || result.Tick > view.Tick || sequence < 0)
                    throw new InvalidDataException();
                if (sequence > 0)
                {
                    if (sequence <= through)
                    {
                        if (through - sequence >= Window) throw new InvalidDataException();
                        if (sequence <= received)
                        {
                            if (!result.Equals(settled[sequence])) throw new InvalidDataException();
                            continue;
                        }
                        // Only an in-batch retry needs the first occurrence
                        // of each new decision before committing the batch.
                        if (firstDecisions == null)
                        {
                            firstDecisions = new int[Math.Min(batch.Length, Window)];
                            long firstThrough = received;
                            for (int j = 0; j < i; j++)
                            {
                                long original = batch[j].Sequence;
                                if (original <= firstThrough) continue;
                                firstDecisions[(int)(original - received - 1)] = j;
                                firstThrough = original;
                            }
                        }
                        int first = firstDecisions[(int)(sequence - received - 1)];
                        if (!result.Equals(batch[first].Result)) throw new InvalidDataException();
                        continue;
                    }
                    if (sequence != through + 1 || sequence > Submitted)
                        throw new InvalidDataException();
                    var order=waiting[sequence].Order;
                    if (result.Unit != order.Unit ||
                        result.Reason == RidgeReason.SearchIncomplete && order.Action != Maneuver.March)
                        throw new InvalidDataException();
                    if (firstDecisions != null)
                        firstDecisions[(int)(sequence - received - 1)] = i;
                    through = sequence;
                }
                additions++;
            }
            if (additions > OutcomeLimit - receipts.Count) throw new InvalidDataException();
            foreach (var (sequence, result) in batch)
            {
                if (sequence == 0) receipts.Enqueue(new OrderReceipt(0, default, 0, result));
                else if (sequence > received)
                {
                    var input = waiting[sequence];
                    receipts.Enqueue(new OrderReceipt(sequence, input.Order, input.Enqueued, result));
                    settled[sequence] = result;
                    unreadDecisions++;
                    received = sequence;
                }
            }
        }
    }
}
