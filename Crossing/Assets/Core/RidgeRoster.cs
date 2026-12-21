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

            // Kind and seat are fixed at creation. Keep ordered references,
            // never copies of health, orders, production or equipment. A
            // capture, boarding or release changes the roster itself.
            internal sealed class Team
            {
                internal readonly List<Unit> Actors=new(), Depots=new(), Clinics=new(), Wards=new(),
                    Parasols=new(), Thimbles=new(), Industrial=new(), Landmarks=new(), Civic=new();

                private readonly List<Unit> emitters=new();
                private bool changed;

                private CandidateGrid? signals;
                private bool placed;
                private long signalRevision;

                // A single invalidation covers an entire batch of starts or stops.
                internal void Signal() => changed=true;

                internal CandidateGrid? Signals(Duel game)
                {
                    if(emitters.Count<CandidateGrid.MinRoster || !FitsCandidateGrid(emitters.Count)) return null;
                    signals??=new CandidateGrid();
                    if(!placed || signalRevision!=game.Revision)
                    {
                        signals.BuildSignals(game,emitters);
                        signalRevision=game.Revision;
                        placed=true;
                    }
                    return signals;
                }

                internal List<Unit> Emitters()
                {
                    if(changed)
                    {
                        emitters.Clear(); placed=false;
                        foreach(var actor in Actors) if(actor.Emitting) emitters.Add(actor);
                        changed=false;
                    }
                    return emitters;
                }

                internal void Include(Unit u)
                {
                    Actors.Add(u);
                    if(u.Emitting) { emitters.Add(u); placed=false; }
                    switch(u.Kind)
                    {
                        case Hull.Depot: Depots.Add(u); break;
                        case Hull.Clinic: Clinics.Add(u); break;
                        case Hull.Ward: Wards.Add(u); break;
                        case Hull.Parasol: Parasols.Add(u); break;
                        case Hull.Thimble: Thimbles.Add(u); break;
                    }
                    if(RidgeDesigns.Industrial(u.Kind)) Industrial.Add(u);
                    if(RidgeDesigns.Landmark(u.Kind)) Landmarks.Add(u);
                    if(u.Kind is Hull.Ward or Hull.Cradle or Hull.Bailiff) Civic.Add(u);
                }

                internal void Clear()
                {
                    emitters.Clear(); changed=placed=false;
                    Actors.Clear(); Depots.Clear(); Clinics.Clear(); Wards.Clear();
                    Parasols.Clear(); Thimbles.Clear(); Industrial.Clear(); Landmarks.Clear(); Civic.Clear();
                }
            }

            private readonly Team[] teams;
            internal ActorRoster(int count) => teams=new Team[count];
            private bool grouped;

            // Survey geometry and utility allocation must keep the original
            // order across both sides. A stopped worker is never a building.
            private readonly List<Unit> sites=new();
            internal List<Unit> Sites { get { EnsureGroups(); return sites; } }

            private void Include(Unit actor)
            {
                teams[actor.Seat].Include(actor);
                if(!RidgeStats.Mobile(actor.Kind)) sites.Add(actor);
            }

            private void EnsureGroups()
            {
                if(grouped) return;
                for(int i=0;i<teams.Length;i++) teams[i]??=new Team();
                foreach(var actor in ordered) Include(actor);
                grouped=true;
            }

            internal Team ForSeat(int seat)
            {
                EnsureGroups();
                return teams[seat];
            }

            internal void SignalChanged(Unit actor)
            {
                if(grouped) teams[actor.Seat].Signal();
            }

            // A batch of removals needs one new pass, even when many
            // passengers embark together. Keep every list's storage.
            private void Ungroup()
            {
                if(!grouped) return;
                sites.Clear();
                foreach(var team in teams) team.Clear();
                grouped=false;
            }

            // Only travel borrows these links. An assignment may be released
            // during movement, so check its current owner and readiness live.
            private readonly Dictionary<int,int> screens=new(), arrivals=new();
            private readonly List<(int Index,int Next)> links=new();

            internal int PrepareTravel(Span<(double X,double Y)> origins)
            {
                screens.Clear();
                arrivals.Clear();
                links.Clear();
                int moving=0;
                // Prepend in reverse so the first eligible guard to wake
                // is still the first in roster order, independent of Tick.
                for(int i=ordered.Count-1;i>=0;i--)
                {
                    var actor=ordered[i];
                    if(!origins.IsEmpty)
                    {
                        origins[i]=(actor.X,actor.Y);
                        if(actor.Path?.Count>0) ++moving;
                    }
                    if(actor.EscortId>0) Link(screens,actor.EscortId,i);
                    if(actor.State==Work.Board && actor.Receiver>0) Link(arrivals,actor.Receiver,i);
                }
                return moving;
            }

            private void Link(Dictionary<int,int> heads,int id,int index)
            {
                heads.TryGetValue(id,out int head);
                links.Add((index,head));
                heads[id]=links.Count;
            }

            internal int Screen(int id) => screens.Count>0 && screens.TryGetValue(id,out int first) ? first : 0;
            internal int Arrivals(int id) => arrivals.TryGetValue(id,out int first) ? first : 0;

            internal Unit TravelActor(ref int link)
            {
                var row=links[link-1];
                link=row.Next;
                return ordered[row.Index];
            }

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
                if(grouped) Include(actor);
                if (ordered.Count == IndexFrom && !scanOnly) Rebuild();
            }

            internal bool Remove(Unit actor)
            {
                if (!ordered.Remove(actor)) return false;
                Ungroup();
                if (ordered.Count < IndexFrom) byId = null;
                else if (byId != null && !byId.Remove(actor.Id)) UseScan();
                return true;
            }

            internal void Clear()
            {
                ordered.Clear();
                Ungroup();
                byId = null;
            }

            internal int RemoveAll(Predicate<Unit> match)
            {
                int removed = ordered.RemoveAll(match);
                if(removed!=0)
                {
                    Ungroup();
                    if(byId!=null) Rebuild();
                }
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
                Ungroup();
                ordered = rows;
                Rebuild();
            }
        }

        internal (int Field, int Indexed) ActorMembership => (units.Count,units.Indexed);
        internal void UseActorScan() => units.UseScan();
        private Unit? Find(int id) => units.Lookup(id);
    }
}
