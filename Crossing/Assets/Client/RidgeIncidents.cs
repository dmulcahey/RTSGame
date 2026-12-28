#nullable enable
using System;
using System.Collections.Generic;
using Impact = Crossing.RidgeEffects.OwnImpact;

namespace Crossing
{
    internal enum IncidentUrgency { Information, Moderate, High, Critical }

    // A copied, seat-local summary. Key is the first accepted serial. Serial
    // and Tick track the last hit. AlertSerial identifies the current notice.
    internal struct RidgeIncident
    {
        internal long Key, Serial, AlertSerial;
        internal int Tick, Hits, Losses;
        internal long Damage;
        internal bool Acknowledged;
        internal IncidentUrgency Urgency;
        internal Impact Impact;
    }

    // One per effects cursor. Consume only already-admitted own impacts.
    // Never retain the shooter, contacts, a report, or any world-state index.
    internal sealed class RidgeIncidents
    {
        // Presentation only. Anchor each front to its first strike within a
        // crossing half-span (wire mm). Chained hits cannot walk the anchor
        // onto another approach. Silence for the effects window ends a front.
        private const int Radius = RidgeLayout.Bank;
        private sealed class Front
        {
            internal readonly int X, Y;
            internal RidgeIncident Item;
            internal Impact LastZero, LastThreat, LastHigh;
            internal int ZeroTail, LastLossTick;
            internal bool Pending;
            internal Front? Next;

            internal Front(in Impact first)
            {
                X = first.X;
                Y = first.Y;
                Item.Key = Item.AlertSerial = first.Serial;
            }
        }

        private readonly List<Front> fronts = new();
        private readonly Dictionary<long,int> positions = new();
        private readonly Dictionary<(int,int),Front> cells = new();
        private Dictionary<int,(int Hits,long Damage)>? unresolved;
        private long lastSerial;
        private int nextAlert, oldest = int.MaxValue;
        private ulong generation, cut = 1;

        private static int Cell(int point)
        {
            int cell = Math.DivRem(point, Radius, out int remainder);
            return remainder < 0 ? cell - 1 : cell;
        }

        private void Index(Front front, int position)
        {
            positions.Add(front.Item.Key, position);
            var cell = (Cell(front.X), Cell(front.Y));
            cells.TryGetValue(cell, out front.Next);
            cells[cell] = front;
        }

        private Front Nearby(in Impact hit)
        {
            int x = Cell(hit.X), y = Cell(hit.Y);
            long distance = (long)Radius * Radius;
            Front? best = null;
            for (int i = x - 1; i <= x + 1; i++)
            for (int j = y - 1; j <= y + 1; j++)
            {
                if (!cells.TryGetValue((i,j), out var candidate)) continue;
                for (; candidate != null; candidate = candidate.Next)
                {
                    long dx = (long)hit.X - candidate.X, dy = (long)hit.Y - candidate.Y;
                    long d = dx * dx + dy * dy;
                    if (d > distance || d == distance && best != null && best.Item.Key < candidate.Item.Key)
                        continue;
                    distance = d;
                    best = candidate;
                }
            }
            if (best != null) return best;
            var created = new Front(hit);
            Index(created, fronts.Count);
            fronts.Add(created);
            return created;
        }

        private static IncidentUrgency Danger(in Impact hit) =>
            hit.Harmless ? IncidentUrgency.Information :
            hit.Kind == Hull.Base ? IncidentUrgency.Critical :
            hit.Lost || hit.Brace != GuardBrace.None || hit.Kind == Hull.Worker ||
                RidgeDesigns.Building(hit.Kind) || RidgeDesigns.Industrial(hit.Kind)
                ? IncidentUrgency.High : IncidentUrgency.Moderate;

        // The cursor admits only fresh, ordered rows. A casualty can vanish
        // before earlier hits in this receipt are presented. Hold their totals
        // until an authorized loss of that same body, never a sound or pose.
        internal RidgeEffects.ListenerEvent Observe(DuelView view, DuelView? previous, int row)
        {
            var cue = RidgeEffects.ListenerEvent.Hit(view, previous, row);
            if (cue.Allows(view)) Add(view, cue);
            else if (previous != null && !view.PublicAudience && (uint)row < (uint)view.Events.Length)
            {
                var shot = view.Events[row];
                if (!shot.Lethal && !shot.IsRepair &&
                    shot.Phase is RidgeEventPhase.Instant or RidgeEventPhase.Impact &&
                    shot.Serial > lastSerial && shot.Serial > previous.EventSerial &&
                    previous.Tick <= shot.Tick && RidgeSelection.Find(view, shot.Target) == null &&
                    RidgeSelection.Find(previous, shot.Target) is { } prior &&
                    Impact.Owned(view, prior.Seat) && prior.InSighting(shot) &&
                    RidgeCombatProfile.ValidBraces(prior.Kind, shot.Brace) &&
                    RidgeSelection.SameSession(previous, view))
                {
                    lastSerial = shot.Serial;
                    unresolved ??= new();
                    unresolved.TryGetValue(shot.Target, out var sum);
                    unresolved[shot.Target] = (sum.Hits + 1, sum.Damage + shot.Damage);
                }
            }
            return cue;
        }

        private void Add(DuelView view, in RidgeEffects.ListenerEvent cue)
        {
            var hit = default(Impact).Observe(view, cue);
            if (hit.Serial <= lastSerial || !hit.Visible(view)) return;
            lastSerial = hit.Serial;
            // A late packet can contain a timely continuation. Evaluate each
            // interval in event time before advancing to the report tick.
            Expire(hit.Tick);
            var front = Nearby(hit);
            ref var item = ref front.Item;
            var danger = Danger(hit);
            bool escalated = danger > item.Urgency;
            // Losses counts the whole front. Only a recent loss can coalesce
            // this warning, even if ordinary hits keep the front alive.
            bool newLoss = hit.Lost && (item.Losses == 0 ||
                hit.Tick - front.LastLossTick > BattleEvent.PresentationTicks);
            if (escalated || newLoss)
            {
                item.AlertSerial = hit.Serial;
                item.Acknowledged = false;
                front.Pending = true;
                nextAlert = Math.Min(nextAlert, positions[item.Key]);
            }
            if (escalated || danger == item.Urgency && (!item.Impact.Lost || hit.Lost))
                item.Impact = hit;
            if (escalated) item.Urgency = danger;
            if (hit.Harmless)
            {
                front.LastZero = hit;
                front.ZeroTail++;
            }
            else
            {
                front.LastThreat = hit;
                if (danger >= IncidentUrgency.High) front.LastHigh = hit;
                if (front.ZeroTail != 0) front.LastZero = default;
                front.ZeroTail = 0;
            }
            item.Tick = hit.Tick;
            item.Serial = hit.Serial;
            item.Hits++;
            if (hit.Lost)
            {
                if (unresolved != null && unresolved.TryGetValue(hit.Id, out var sum))
                {
                    item.Hits += sum.Hits;
                    item.Damage += sum.Damage;
                    unresolved.Remove(hit.Id);
                }
                front.LastLossTick = hit.Tick;
                item.Losses++;
            }
            item.Damage += hit.Damage;
            oldest = Math.Min(oldest, hit.Tick);
        }

        private void Expire(int tick)
        {
            if (tick - oldest <= BattleEvent.PresentationTicks) return;
            oldest = int.MaxValue;
            nextAlert = 0;
            positions.Clear();
            cells.Clear();
            int count = 0;
            for (int i = 0; i < fronts.Count; i++)
            {
                var front = fronts[i];
                ref var item = ref front.Item;
                if (tick - item.Tick > BattleEvent.PresentationTicks) continue;
                if (tick - item.Impact.Tick > BattleEvent.PresentationTicks)
                {
                    // A harmless follow-up cannot inherit a loss or keep a
                    // threat alive. A brace failure may be the only threat
                    // on the front even when the hull total is still zero.
                    if (item.Impact.Harmless) item.Impact = front.LastZero;
                    else if (tick - front.LastThreat.Tick <= BattleEvent.PresentationTicks)
                    {
                        // A continuing skirmish must not pin an expired HQ
                        // or casualty priority and suppress the next attack.
                        item.Impact = front.LastHigh.Serial > 0 &&
                            tick - front.LastHigh.Tick <= BattleEvent.PresentationTicks
                            ? front.LastHigh : front.LastThreat;
                        var current = Danger(item.Impact);
                        if (current != item.Urgency)
                        {
                            item.Urgency = current;
                            item.AlertSerial = item.Serial;
                            front.Pending = false;
                        }
                    }
                    else
                    {
                        item = new RidgeIncident
                        {
                            Key = item.Key, Acknowledged = item.Acknowledged,
                            Serial = item.Serial, AlertSerial = item.Serial, Tick = item.Tick,
                            Impact = front.LastZero, Hits = front.ZeroTail, Urgency = IncidentUrgency.Information
                        };
                        front.LastHigh = front.LastThreat = default;
                        front.Pending = false;
                    }
                }
                oldest = Math.Min(oldest, item.Impact.Tick);
                fronts[count] = front;
                Index(front, count++);
            }
            fronts.RemoveRange(count, fronts.Count - count);
        }

        internal void Publish(int tick)
        {
            unresolved?.Clear();
            Expire(tick);
            generation++;
        }

        internal void Clear()
        {
            generation++;
            cut++;
            fronts.Clear();
            cells.Clear();
            positions.Clear();
            unresolved?.Clear();
            lastSerial = nextAlert = 0;
            oldest = int.MaxValue;
        }

        // Read handles expire on every publication and cut. Copies of a
        // handle share the attention cursor, including when sound is muted.
        internal readonly struct Read
        {
            private readonly RidgeIncidents? owner;
            private readonly ulong generation;
            internal Read(RidgeIncidents source)
            {
                owner = source;
                generation = source.generation;
            }
            private bool Live => owner != null && owner.generation == generation;
            // A valid empty publication still identifies its listener. Zero
            // is reserved for a stale handle or an unpresented viewpoint.
            internal ulong Cut => Live ? owner!.cut : 0;
            internal int Count => Live ? owner!.fronts.Count : 0;

            internal bool TryAt(int index, out RidgeIncident item)
            {
                if ((uint)index < (uint)Count)
                {
                    item = owner!.fronts[index].Item;
                    return true;
                }
                item = default;
                return false;
            }

            internal bool TryGet(long key, out RidgeIncident item)
            {
                if (Live && owner!.positions.TryGetValue(key, out int index))
                    return TryAt(index, out item);
                item = default;
                return false;
            }

            internal bool TryTop(out RidgeIncident item)
            {
                item = default;
                if (!Live) return false;
                foreach (var front in owner!.fronts)
                {
                    ref readonly var next = ref front.Item;
                    if (next.Acknowledged || next.Urgency < item.Urgency ||
                        next.Urgency == item.Urgency && next.AlertSerial < item.AlertSerial) continue;
                    item = next;
                }
                return item.Key > 0;
            }

            internal bool TryNext(long afterKey, out RidgeIncident item)
            {
                if (Live && owner!.positions.TryGetValue(afterKey, out int index))
                    return TryAt((index + 1) % Count, out item);
                return TryTop(out item) || TryAt(0, out item);
            }

            internal bool Acknowledge(long key, long alertSerial)
            {
                if (!Live || !owner!.positions.TryGetValue(key, out int index)) return false;
                var front = owner.fronts[index];
                if (front.Item.AlertSerial != alertSerial || front.Item.Acknowledged) return false;
                front.Item.Acknowledged = true;
                front.Pending = false;
                return true;
            }

            internal bool TakeAlert(out RidgeIncident item)
            {
                while (Live && owner!.nextAlert < owner.fronts.Count)
                {
                    var front = owner.fronts[owner.nextAlert++];
                    if (!front.Pending) continue;
                    front.Pending = false;
                    item = front.Item;
                    return true;
                }
                item = default;
                return false;
            }
        }
    }
}
