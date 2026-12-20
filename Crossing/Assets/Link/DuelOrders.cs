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
        private readonly Queue<(long Sequence, Directive Order)> outgoing = new Queue<(long, Directive)>();
        private readonly Queue<OrderReceipt> receipts = new Queue<OrderReceipt>();
        private readonly (Directive Order, long Enqueued)[] waiting = new (Directive, long)[Window];
        private long received;
        private int unreadDecisions;
        internal long Submitted { get; private set; }
        internal int Count => outgoing.Count;

        internal bool Fits(int count) => count > 0 && count <= RidgeCapacity.Wire.Orders - Count &&
            count <= Window - (Submitted - received) && Submitted <= long.MaxValue - count &&
            count <= DecisionLimit - unreadDecisions - (Submitted - received) &&
            2 * (Submitted - received + count) <= OutcomeLimit - TransitionReserve - receipts.Count;

        internal long Enqueue(Directive order)
        {
            long sequence = ++Submitted;
            waiting[sequence % Window] = (order, Stopwatch.GetTimestamp());
            outgoing.Enqueue((sequence, order));
            return sequence;
        }

        internal (long Sequence, Directive Order) Dequeue() => outgoing.Dequeue();

        internal bool Retry(long sequence)
        {
            if (sequence <= received || sequence > Submitted || Count >= RidgeCapacity.Wire.Orders) return false;
            outgoing.Enqueue((sequence, waiting[sequence % Window].Order));
            return true;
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
            foreach (var (sequence, result) in batch)
            {
                if (result.Seat != view.Seat || result.Tick < 0 || result.Tick > view.Tick || sequence < 0)
                    throw new InvalidDataException();
                if (sequence > 0)
                {
                    if (sequence <= through) continue;
                    if (sequence != through + 1 || sequence > Submitted ||
                        result.Unit != waiting[sequence % Window].Order.Unit)
                        throw new InvalidDataException();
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
                    var input = waiting[sequence % Window];
                    receipts.Enqueue(new OrderReceipt(sequence, input.Order, input.Enqueued, result));
                    unreadDecisions++;
                    received = sequence;
                }
            }
        }
    }
}
