#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Crossing
{
    public sealed partial class Duel
    {
        static partial void OrderedActorRead(ActorRoster roster);

        // A crew on a ferry, a resident, a refit donor or a packed building
        // has another owner. It re-enters this list on release. Dead actors
        // stay addressable until the casualty pass removes them.
        private sealed class ActorRoster : IReadOnlyList<Unit>
        {
            // The normal opening is faster with a short ordered scan. Keep
            // that path until the live field can amortize dictionary upkeep.
            internal const int IndexFrom = 32;
            private Dictionary<int,ActorKey>? byId;
            internal readonly ActorColumns Hot;
            internal LaneReservations? Reservations, Services;
            internal readonly ParkedActor Staging=new();
            internal ulong MembershipVersion, SignalVersion;
            private bool scanOnly;

            public int Count => Hot.Count;
            public Unit this[int index]
            {
                get
                {
                    OrderedActorRead(this); // Enumerator.Current reads through the same indexer.
                    return Hot.At(Hot.RosterRow(index));
                }
            }
            public Enumerator GetEnumerator() => new Enumerator(this);
            IEnumerator<Unit> IEnumerable<Unit>.GetEnumerator() => GetEnumerator();
            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
            internal bool Exists(Predicate<Unit> match) => Find(match)!=null;

            internal Unit? Find(Predicate<Unit> match)
            {
                foreach(var actor in this) if(match(actor)) return actor;
                return null;
            }

            internal struct Enumerator : IEnumerator<Unit>
            {
                private readonly ActorRoster roster;
                private readonly ulong version;
                private int index;
                internal Enumerator(ActorRoster roster)
                {
                    this.roster=roster;
                    version=roster.MembershipVersion;
                    index=-1;
                }
                public Unit Current => roster[index];
                object IEnumerator.Current => Current;
                private void CheckMembership()
                {
                    if(version!=roster.MembershipVersion)
                        throw new InvalidOperationException("Actor membership changed during enumeration.");
                }
                public bool MoveNext()
                {
                    CheckMembership();
                    return ++index<roster.Count;
                }

                // An earlier activation may wake or cancel a later rank in
                // the same word. Read the live suffix on every advance.
                internal bool MoveNextIntent()
                {
                    CheckMembership();
                    index=roster.Hot.NextIntent(index+1);
                    return index<roster.Count;
                }
                internal bool MoveNextEscort()
                {
                    CheckMembership();
                    index=roster.Hot.NextEscort(index+1);
                    return index<roster.Count;
                }
                public void Reset() => throw new NotSupportedException();
                public void Dispose() { }
            }
            internal int Indexed => byId?.Count ?? 0;

            // Keep only active references. Removal swaps the last entry
            // into the gap. An order-sensitive reader must project these
            // through roster ranks before acting on them.
            internal sealed class ActiveOrders
            {
                internal readonly List<Unit> Members=new();
                private readonly Dictionary<int,int> slots=new();
                internal void Set(Unit actor,bool active)
                {
                    if(active)
                    {
                        if(slots.TryAdd(actor.Id,Members.Count)) Members.Add(actor);
                    }
                    else if(slots.Remove(actor.Id,out int slot))
                    {
                        int last=Members.Count-1;
                        if(slot!=last)
                        {
                            Members[slot]=Members[last];
                            slots[Members[slot].Id]=slot;
                        }
                        Members.RemoveAt(last);
                    }
                }

                internal void Clear()
                {
                    Members.Clear();
                    slots.Clear();
                }
            }

            // Kind and seat are fixed at creation. Keep ordered references,
            // never copies of health, orders, production or equipment. A
            // capture, boarding or release changes the roster itself.
            internal sealed class Team
            {
                internal readonly List<Unit> Actors=new(), Sites=new(), Depots=new(), Clinics=new(), Wards=new(),
                    Parasols=new(), Thimbles=new(), Industrial=new(), Landmarks=new(), Civic=new(), Producers=new();

                // Only a repair or salvage order may hide its destination.
                // Keep the exceptional members compact, even just after mass
                // cancellation. Their order is immaterial to a blocked stand.
                private readonly ActiveOrders sensitive=new();
                internal List<Unit> Sensitive => sensitive.Members;
                internal void RefreshDestination(Unit u)
                {
#if CROSSING_CHECKS
                    DestinationRefreshes++;
#endif
                    sensitive.Set(u,SensitiveDestination(u) && RidgeHarvestFacts.Stand.Reserves(u.Kind));
                }

                // Valid only for the owning StandingStep after its first
                // producer. Never used for a later pass or a manual order.
                internal RidgeRecruitment Standing;
                internal ServiceMap? Approaches;
                private readonly List<Unit> emitters=new();
                private bool changed;

                private CandidateGrid? signals;
                private bool placed;
                // Only the emitter membership and positions enter the grid.
                // Range, life and precise disclosure are checked on use.
                internal void Moved() => placed=false;
#if CROSSING_CHECKS
                internal int SignalBuilds,DestinationRefreshes;
#endif

                // A single invalidation covers an entire batch of starts or stops.
                internal void Signal() => changed=true;
                internal bool SignalWorkPending => changed || !placed &&
                    emitters.Count>=CandidateGrid.MinRoster && FitsCandidateGrid(emitters.Count);

                internal CandidateGrid? Signals(Duel game,SurveyCost? cost=null)
                {
                    if(emitters.Count<CandidateGrid.MinRoster || !FitsCandidateGrid(emitters.Count)) return null;
                    signals??=new CandidateGrid();
                    if(!placed)
                    {
                        signals.BuildPoints(game,emitters);
                        if(cost!=null) CountQuery(ref cost.Queries.SignalPoints,emitters.Count);
#if CROSSING_CHECKS
                        ++SignalBuilds;
#endif
                        placed=true;
                    }
                    return signals;
                }

                internal List<Unit> Emitters(SurveyCost? cost=null)
                {
                    if(changed)
                    {
                        emitters.Clear(); placed=false;
                        if(cost!=null) CountQuery(ref cost.Queries.SignalRows,Actors.Count);
                        foreach(var actor in Actors) if(actor.Emitting) emitters.Add(actor);
                        changed=false;
                    }
                    return emitters;
                }

                internal void Include(Unit u)
                {
                    Actors.Add(u);
                    if(!RidgeStats.Mobile(u.Kind)) Sites.Add(u);
                    if(RidgeStanding.Producer(u.Kind)) Producers.Add(u);
                    if(SensitiveDestination(u)) RefreshDestination(u);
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
                    Producers.Clear(); sensitive.Clear();
                    Approaches=null;
                    Actors.Clear(); Sites.Clear(); Depots.Clear(); Clinics.Clear(); Wards.Clear();
                    Parasols.Clear(); Thimbles.Clear(); Industrial.Clear(); Landmarks.Clear(); Civic.Clear();
                }
            }

            private readonly Team[] teams;
            internal ActorRoster(int count)
            {
                Hot=new ActorColumns(this);
                teams=new Team[count];
            }
            private bool grouped;

            // Survey geometry and utility allocation must keep the original
            // order across both sides. A stopped worker is never a building.
            private readonly List<Unit> sites=new();
            internal List<Unit> Sites { get { EnsureGroups(); return sites; } }

            // The same feature may be under fire or being cleared. These
            // memberships only select candidates. The phase owns visibility,
            // eligibility and the exact completion or cancellation.
            private readonly ActiveOrders terrainOrders=new(), spanOrders=new();
            internal List<Unit>? FieldOrders(bool spans) =>
                grouped ? (spans ? spanOrders : terrainOrders).Members : null;

            internal void FieldChanged(Unit actor,bool spans)
            {
                if(!grouped) return;
                if(spans) spanOrders.Set(actor,actor.Span>=0);
                else terrainOrders.Set(actor,actor.AimSite>=0 || actor.State==Work.Fell);
            }

            // Landing checks need all seats, in live roster order. Include
            // traveling crews too. Only the exact live predicate can tell
            // whether work has actually started or the deck moved.
            private readonly List<Unit> bridgeCrews=new();
            internal List<Unit>? BridgeCrews => grouped ? bridgeCrews : null;
            internal void EngineeringChanged(Unit actor,Work next)
            {
                if(!grouped) return;
                if(next!=Work.Engineer) { bridgeCrews.Remove(actor); return; }
                int rank=Hot.Rank(actor.Row), index=bridgeCrews.Count;
                while(index>0 && Hot.Rank(bridgeCrews[index-1].Row)>rank) index--;
                bridgeCrews.Insert(index,actor);
            }

            private void Include(Unit actor)
            {
                teams[actor.Seat].Include(actor);
                if(actor.State==Work.Engineer) bridgeCrews.Add(actor);
                if(actor.Span>=0) spanOrders.Set(actor,true);
                if(actor.AimSite>=0 || actor.State==Work.Fell) terrainOrders.Set(actor,true);
                if(!RidgeStats.Mobile(actor.Kind)) sites.Add(actor);
            }

            private void EnsureGroups()
            {
                if(grouped) return;
                for(int i=0;i<teams.Length;i++) teams[i]??=new Team();
                foreach(var actor in this) Include(actor);
                grouped=true;
            }

            internal void PrepareGroups(ref QueryWork work)
            {
                if(grouped) return;
                CountQuery(ref work.GroupRows,Count);
                EnsureGroups();
            }

            internal Team ForSeat(int seat,SurveyCost? cost=null)
            {
                if(cost==null) EnsureGroups();
                else PrepareGroups(ref cost.Queries);
                return teams[seat];
            }

            internal void DestinationChanged(Unit actor)
            {
                if(grouped) teams[actor.Seat].RefreshDestination(actor);
            }

            internal void SignalMoved(Unit actor)
            {
                SignalVersion++;
                if(grouped) teams[actor.Seat].Moved();
            }

            internal void SignalChanged(Unit actor)
            {
                SignalVersion++;
                if(grouped) teams[actor.Seat].Signal();
            }

            // A batch of removals needs one new pass, even when many
            // passengers embark together. Keep every list's storage.
            private void Ungroup()
            {
                if(!grouped) return;
                sites.Clear();
                bridgeCrews.Clear();
                terrainOrders.Clear();
                spanOrders.Clear();
                foreach(var team in teams) team.Clear();
                grouped=false;
            }

            // Only travel borrows these links. An assignment may be released
            // during movement, so check its current owner and readiness live.
            private readonly Dictionary<int,int> screens=new(), arrivals=new();
            private readonly List<(int Index,int Next)> links=new();

            internal int PrepareTravel(Span<(double X,double Y)> origins,MarchBatch? plans=null)
            {
                plans?.RequireOrigins(origins,Count);
                screens.Clear();
                arrivals.Clear();
                links.Clear();
                int moving=0;
                if(Count==0) return moving;
                var x=Hot.X;
                var y=Hot.Y;
                var speeds=Hot.Speed;
                var health=Hot.Health;
                var states=Hot.State;
                var escorts=Hot.EscortId;
                var receivers=Hot.Receiver;
                Span<int> slots=plans==null ? default : plans.Slots;
                Span<uint> masks=plans==null ? default : plans.Masks;
                int words=CandidateWords(Count),handlers=0;
                uint pending=0,sea=0,land=0;
                // Prepend in reverse so the first eligible guard to wake
                // is still the first in roster order, independent of Tick.
                for(int i=Count-1;i>=0;i--)
                {
                    int row=Hot.RosterRow(i);
                    var state=states[row];
                    if(!origins.IsEmpty)
                    {
                        origins[i]=(x[row],y[row]);
                        var actor=Hot.At(row);
                        var path=actor.Path;
                        bool routed=path?.Count>0;
                        if(routed) ++moving;
                        if(plans!=null)
                        {
                            // An empty path can finish a move, land a ferry
                            // or be resumed by the northern safety review.
                            // Earlier escort checks only wake a guard's
                            // future steering. No slot gains a path here
                            // from another actor's movement.
                            int slot=routed || state==Work.Move || state==Work.Land || actor.RouteHeld ? -1 : 0;
                            uint bit=1u<<(i&31);
                            int speed=speeds[row];
                            if(speed>0)
                            {
                                if(RidgeStats.Marine(actor.Kind)) sea|=bit;
                                else
                                {
                                    land|=bit;
                                    if(routed && health[row]>0) slot=plans.Add(i,actor,speed,path!.Peek());
                                }
                            }
                            slots[i]=slot;
                            if(slot!=0) { pending|=bit; ++handlers; }
                            // Descending ranks fully overwrite every live
                            // word, including a partial tail after shrink.
                            if((i&31)==0)
                            {
                                int word=i>>5;
                                masks[word]=pending;
                                masks[words+word]=sea;
                                masks[2*words+word]=land;
                                pending=sea=land=0;
                            }
                        }
                    }
                    int guard=escorts[row];
                    if(guard>0) Link(screens,guard,i);
                    if(state==Work.Board && receivers[row]>0) Link(arrivals,receivers[row],i);
                }
                plans?.Gathered(handlers);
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
                return this[row.Index];
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            internal Unit? Scan(int id,SurveyCost? lab=null)
            {
                if (id > 0)
                    foreach (var u in this)
                    {
                        if(lab!=null) CountQuery(ref lab.Queries.LabRows);
                        if (u.Id == id) return u;
                    }
                return null;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            internal Unit? Lookup(int id,SurveyCost? lab=null)
            {
                if (byId == null) return Scan(id,lab);
                if(lab!=null && id>0) CountQuery(ref lab.Queries.LabRows);
                if (id <= 0) return null;
                Unit? actor=byId.TryGetValue(id,out var key) ? Hot.Resolve(key) : null;
#if CROSSING_ROSTER_SHADOW
                if (actor != Scan(id) || byId.Count != Count)
                    throw new InvalidOperationException($"Roster mismatch for actor {id}.");
#endif
                return actor;
            }

            internal void Add(Unit actor)
            {
                if (!actor.Detached || actor.Id<=0 || (uint)actor.Seat>=(uint)teams.Length ||
                    (byId!=null ? byId.ContainsKey(actor.Id) : Scan(actor.Id)!=null))
                    throw new InvalidOperationException($"Invalid or duplicate actor {actor.Id}.");
                Hot.Add(actor);
                Reservations?.Changed(Hot,actor);
                Services?.Changed(Hot,actor);
                Staging.Values=default;
                MembershipVersion++;
                if(grouped) Include(actor);
                if(byId!=null) byId.Add(actor.Id,actor.Key);
                else if(Count==IndexFrom && !scanOnly) Rebuild();
            }

            internal bool Remove(Unit actor)
            {
                if(Hot.Resolve(actor.Key)!=actor) return false;
                Hot.Remove(actor);
                MembershipVersion++;
                Ungroup();
                if(Count<IndexFrom) byId=null;
                else if(byId!=null && !byId.Remove(actor.Id)) UseScan();
                return true;
            }

            internal void Clear()
            {
                if(Count!=0) MembershipVersion++;
                Hot.Clear();
                Ungroup();
                byId=null;
            }

            // Boarding and tests can reattach detached actors. Casualties
            // retire permanently, without allocating a row for each death.
            internal int RemoveAll(Predicate<Unit> match) => Compact(match);
            internal int RetireDead() => Compact(null);

            private int Compact(Predicate<Unit>? match)
            {
                int removed=Hot.Compact(match);
                if(removed==0) return 0;
                MembershipVersion++;
                Ungroup();
                if(byId!=null) Rebuild();
                return removed;
            }

            private void Rebuild()
            {
                if (scanOnly || Count < IndexFrom) { byId = null; return; }
                byId ??= new Dictionary<int,ActorKey>(Count);
                byId.Clear();
                foreach (var actor in this) byId.Add(actor.Id,actor.Key);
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
                if(!stream.Reading)
                {
                    stream.Count(Count,limit);
                    foreach(var actor in this) transfer(actor);
                    return;
                }
                var rows = new List<Unit>();
                stream.List(rows,transfer,limit);
                Hot.Reserve(rows.Count);
                Hot.Clear();
                Ungroup();
                foreach(var row in rows)
                {
                    Hot.Add(row);
                    Reservations?.Changed(Hot,row);
                    Services?.Changed(Hot,row);
                }
                MembershipVersion++;
                Rebuild();
            }
        }

        internal (int Field, int Indexed) ActorMembership => (units.Count,units.Indexed);
        internal void UseActorScan() => units.UseScan();
        private Unit? Find(int id) => units.Lookup(id);
    }
}
