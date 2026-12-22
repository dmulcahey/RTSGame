#nullable enable
using System;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Commands and simulation work can change a destination several times
        // before the next query. Coalesce writes by stable actor slot, never
        // by dense row. A vacancy and its replacement can share a dirty bit.
        private sealed class LaneReservations
        {
            private readonly ActorColumns owner;
            private readonly int pitch;
            private readonly PhaseColumn<uint> dirty=new(ColumnUse.Reservations,bits:true);
            private readonly PhaseList<int> pending=new(ColumnUse.Reservations);
            private readonly PhaseColumn<int> heads=new(ColumnUse.Reservations),hints=new(ColumnUse.Reservations);
            private readonly PhaseColumn<ulong> generation=new(ColumnUse.Reservations);
            private readonly PhaseColumn<Link> links=new(ColumnUse.Reservations);
            private int capacity;
            private bool ready;
            private IActorAllocator? allocator;
#if CROSSING_CHECKS
            internal int Builds,Changes;
#endif
            // Both users share the same slot and bucket machinery. Keep
            // their dirty queues independent. Most matches need only lanes.
            private readonly bool service;
            private const int Destination=0, Berth=1, LaneWidth=Berth+1;
            private const int Repair=0, Delivery=1, Source=2, ServiceWidth=Source+1;
            private int Width => service ? ServiceWidth : LaneWidth;

            // Positive links are one-based. A negative previous link names
            // the bucket head.
            private struct Link
            {
                internal int Previous,Next;
            }

            internal LaneReservations(Duel game,bool service=false)
            {
                owner=game.units.Hot;
                this.service=service;
                if(service) return;
                // Every blocking pair lies in the queried cell or a neighbour.
                // Use the actual scale and both of the game's spacing policies.
                for(Hull a=0;a<=RidgeDesigns.Last;a++)
                for(Hull b=0;b<=a;b++)
                    pitch=Math.Max(pitch,game.layout.WorldScale ? game.Scale.Gap(a,b) : Gap(a,b,game.Scale));
            }

            // Called on attachment, just before release and on changes to
            // TargetX/Y, NodeId, Slot, service claims or a reserved Receiver.
            internal void Changed(ActorColumns columns,Unit actor)
            {
                if(!ready) return;
                var key=actor.Key;
                if(columns!=owner || owner.Resolve(key)!=actor)
                    throw new InvalidOperationException("Invalid destination reservation owner.");
                int slot=key.Slot;
                if(slot>=capacity) { ready=false; return; }
                generation[slot]=key.Generation;
                int word=slot>>5;
                ref var bits=ref dirty[word];
                if(bits==0) pending.Add(word);
                bits|=1u<<(slot&31);
            }

            private void Rebuild(Duel game)
            {
                ready=false;
                // A live key can sit above Count after compaction. Grow from
                // the highest attached slot, including during lease handoff.
                int size=Math.Max(capacity,CandidateGrid.MinRoster);
                foreach(var u in game.units)
                    while(size<=u.Key.Slot) size=checked(2*size);
                capacity=size;
                int pages=CandidateWords(size);
                dirty.Reserve(game,pages).Clear();
                pending.Begin(game,pages);
                heads.Reserve(game,service ? size : checked(size+2*game.SeatCount)).Clear();
                generation.Reserve(game,size).Clear();
                links.Reserve(game,checked(Width*size)).Clear();
                if(!service)
                    hints.Reserve(game,checked(game.SeatCount*game.remaining.Length*RidgeLayout.SlotCount)).Clear();
                foreach(var u in game.units)
                {
                    generation[u.Key.Slot]=u.Key.Generation;
                    Insert(u);
                }
                allocator=owner.Allocator;
                ready=true;
#if CROSSING_CHECKS
                Builds++;
#endif
            }

            internal void Prepare(Duel game)
            {
                if(!ready || allocator!=owner.Allocator) { Rebuild(game); return; }
                foreach(int word in pending.Rows)
                {
                    uint bits=dirty[word];
                    dirty[word]=0;
                    while(bits!=0)
                    {
                        int slot=(word<<5)+RidgeBits.TakeBit(ref bits);
                        for(int i=0;i<Width;i++) Remove(Width*slot+i);
                        var u=Resolve(slot);
                        if(u!=null) Insert(u);
#if CROSSING_CHECKS
                        Changes++;
#endif
                    }
                }
                pending.Clear();
            }

            private void Remove(int row)
            {
                var rows=links.Span;
                ref var link=ref rows[row];
                if(link.Previous==0) return;
                if(link.Previous<0) heads[-link.Previous-1]=link.Next;
                else rows[link.Previous-1].Next=link.Next;
                if(link.Next!=0) rows[link.Next-1].Previous=link.Previous;
                link=default;
            }

            private void Add(int row,int bucket)
            {
                var rows=links.Span;
                ref int first=ref heads[bucket];
                if(first!=0) rows[first-1].Previous=row+1;
                rows[row]=new Link { Previous=-bucket-1,Next=first };
                first=row+1;
            }

            private int Cell(int x) => x<0 ? -1-((-1-x)/pitch) : x/pitch;
            private int Bucket(int seat,int x,int y)
            {
                // Multiplicative cell hash. Aliases only add exact tests.
                uint hash=unchecked((uint)x*0x9e3779b9u ^ (uint)y ^ (uint)seat);
                return (int)(hash%(uint)capacity);
            }

            private void Insert(Unit u)
            {
                int row=Width*u.Key.Slot;
                // Static workshops can also service a moving unit. Claims
                // use the live target id, independent of its current slot.
                if(service)
                {
                    if(u.RepairId>=0) Add(row+Repair,ServiceHead(u.RepairId));
                    if(u.ResupplyId>0)
                    {
                        Add(row+Delivery,ServiceHead(u.ResupplyId));
                        if(u.Receiver>0) Add(row+Source,ServiceHead(u.Receiver));
                    }
                    return;
                }
                if(!RidgeStats.Mobile(u.Kind)) return;
                Add(row+Destination,Bucket(u.Seat,Cell(u.TargetX),Cell(u.TargetY)));
                // A returning worker keeps its berth even when its destination
                // is far away. Cross-bank lanes can share a receiving face.
                if(u.Kind==Hull.Worker && u.NodeId>=0 && u.Slot>=0) Add(row+Berth,PickupHead(u.Seat));
                // A remote vessel can hold a slip even after a redirect.
                // Loading skimmers also reserve the course back from sea.
                else if(RidgeStats.Marine(u.Kind) && (u.Receiver>0 || u.Kind==Hull.Skimmer && u.NodeId>=0))
                    Add(row+Berth,MarineHead(u.Seat));
            }

            private Unit? Resolve(int slot) => owner.Resolve(new ActorKey(owner,slot,generation[slot]));

            internal Span<int> Hints(Duel game,int seat,int node) =>
                hints.Span.Slice((seat*game.remaining.Length+node)*RidgeLayout.SlotCount,RidgeLayout.SlotCount);

            internal Unit? Hint(int entry) => entry==0 ? null : Resolve(entry-1);

            // Only existential queries visit these chains. Decisions involving
            // a tie still iterate the original ordered sites or lane numbers.
            internal struct Candidates
            {
                private readonly LaneReservations index;
                private readonly int seat,x,y;
                private int cell,link;
                // A keyed lookup has no position, physical cell or pitch.
                internal Candidates(LaneReservations index,int seat,int head)
                {
                    this.index=index;
                    this.seat=seat;
                    x=y=0;
                    cell=9;
                    link=index.heads[head];
                }

                internal Candidates(LaneReservations index,int seat,int x,int y)
                {
                    this.index=index;
                    this.seat=seat;
                    this.x=index.Cell(x);
                    this.y=index.Cell(y);
                    cell=0;
                    link=0;
                }

                internal Unit? Next()
                {
                    while(true)
                    {
                        while(link==0)
                        {
                            if(cell==9) return null;
                            link=index.heads[index.Bucket(seat,x+cell%3-1,y+cell/3-1)];
                            cell++;
                        }
                        int row=link-1;
                        link=index.links[row].Next;
                        var u=index.Resolve(index.service ? row/ServiceWidth : row/LaneWidth) ??
                            throw new InvalidOperationException("Stale destination reservation.");
                        if(u.Seat==seat) return u;
                    }
                }
            }

            private int PickupHead(int seat) => capacity+2*seat;
            private int ServiceHead(int target) => (int)((uint)target%(uint)capacity);
            internal Candidates Service(int seat,int target) => new Candidates(this,seat,ServiceHead(target));
            private int MarineHead(int seat) => PickupHead(seat)+1;
            internal Candidates Near(int seat,int x,int y) => new Candidates(this,seat,x,y);
            internal Candidates Pickups(int seat) => new Candidates(this,seat,PickupHead(seat));
            internal Candidates Marine(int seat) => new Candidates(this,seat,MarineHead(seat));
        }

        private LaneReservations? PreparedLanes(bool service=false)
        {
            if(units.Count<CandidateGrid.MinRoster || candidates?.Blockers==false) return null;
            ref var active=ref (service ? ref units.Services : ref units.Reservations);
            var lanes=active??=new LaneReservations(this,service);
            lanes.Prepare(this);
            return lanes;
        }

        private Unit? DestinationBlocker(LaneReservations lanes,Unit mover,int x,int y,Unit? except=null)
        {
            var claims=lanes.Near(mover.Seat,x,y);
            for(var u=claims.Next();u!=null;u=claims.Next())
                if(u!=mover && u!=except && AssignedTarget(mover,u,x,y)) return u;
            return null;
        }
    }
}
