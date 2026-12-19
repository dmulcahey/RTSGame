#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Crossing
{
    public sealed partial class Duel
    {
        // A crew on a ferry, a resident, a refit donor or a packed building
        // has another owner. It re-enters this list on release. Dead actors
        // stay addressable until the casualty pass removes them.
        private sealed class ActorRoster : IReadOnlyList<Unit>
        {
            private List<Unit> ordered = new();
            // The normal opening is faster with a short ordered scan. Keep
            // that path until the live field can amortize dictionary upkeep.
            internal const int IndexFrom = 32;
            private Dictionary<int,Unit>? byId;
            private bool scanOnly;

            public int Count => ordered.Count;
            public Unit this[int index] => ordered[index];
            public List<Unit>.Enumerator GetEnumerator() => ordered.GetEnumerator();
            IEnumerator<Unit> IEnumerable<Unit>.GetEnumerator() => GetEnumerator();
            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
            internal bool Exists(Predicate<Unit> match) => ordered.Exists(match);
            internal Unit? Find(Predicate<Unit> match) => ordered.Find(match);
            internal int Indexed => byId?.Count ?? 0;

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            internal Unit? Scan(int id)
            {
                if (id > 0)
                    foreach (var u in ordered)
                        if (u.Id == id) return u;
                return null;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            internal Unit? Lookup(int id)
            {
                if (byId == null) return Scan(id);
                if (id <= 0) return null;
                byId.TryGetValue(id, out var actor);
#if CROSSING_ROSTER_SHADOW
                if (actor != Scan(id) || byId.Count != ordered.Count)
                    throw new InvalidOperationException($"Roster mismatch for actor {id}.");
#endif
                return actor;
            }

            internal void Add(Unit actor)
            {
                if (actor.Id <= 0 || (byId != null ? !byId.TryAdd(actor.Id,actor) : Scan(actor.Id) != null))
                    throw new InvalidOperationException($"Invalid or duplicate actor {actor.Id}.");
                ordered.Add(actor);
                if (ordered.Count == IndexFrom && !scanOnly) Rebuild();
            }

            internal bool Remove(Unit actor)
            {
                if (!ordered.Remove(actor)) return false;
                if (ordered.Count < IndexFrom) byId = null;
                else if (byId != null && !byId.Remove(actor.Id)) UseScan();
                return true;
            }

            internal void Clear()
            {
                ordered.Clear();
                byId = null;
            }

            internal int RemoveAll(Predicate<Unit> match)
            {
                int removed = ordered.RemoveAll(match);
                if (removed != 0 && byId != null) Rebuild();
                return removed;
            }

            private void Rebuild()
            {
                if (scanOnly || ordered.Count < IndexFrom) { byId = null; return; }
                byId ??= new Dictionary<int,Unit>(ordered.Count);
                byId.Clear();
                foreach (var actor in ordered) byId.Add(actor.Id,actor);
            }

            internal void UseScan()
            {
                scanOnly = true;
                byId = null;
            }

            // The archive has only the original ordered rows. Decode into a
            // new list so a failed actor definition cannot detach old IDs.
            internal void Transfer(MatchStream stream, Func<Unit,Unit> transfer, int limit)
            {
                if (!stream.Reading) { stream.List(ordered,transfer,limit); return; }
                var rows = new List<Unit>();
                stream.List(rows,transfer,limit);
                ordered = rows;
                Rebuild();
            }
        }

        internal (int Field, int Indexed) ActorMembership => (units.Count,units.Indexed);
        internal void UseActorScan() => units.UseScan();
        private Unit? Find(int id) => units.Lookup(id);
    }
}
