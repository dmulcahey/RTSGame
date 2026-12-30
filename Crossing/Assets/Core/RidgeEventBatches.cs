#nullable enable
using System;

namespace Crossing
{
    // Cumulative producer work. Published counts the logical rows that
    // flat snapshots used to copy. Detached counts explicit array copies.
    internal struct EventHistoryWork
    {
        internal long Rows,Blocks,References,Published,Detached;
    }

    // Only serial order and visible facts are checkpointed. Each viewer
    // has its own writer and blocks. A slot is assigned exactly once. A
    // published block range never changes, even when an unused suffix in
    // its last block subsequently receives a different publication.
    internal sealed class BattleHistory
    {
        // A 64-row block keeps a full volley compact without pinning a
        // whole history for an unread suffix. Only directory slots wrap.
        internal const int BlockSize=64;
        private BattleEvent[][] rows=Array.Empty<BattleEvent[]>();
        private BattleEvent[][]? frozen;
        private int first,count;
        private ReportRows<BattleEvent>? snapshot;
        private EventHistoryWork work;
        internal EventHistoryWork Work => work;
        internal int Count => count;
        internal int LiveBlocks => (first%BlockSize+count+BlockSize-1)/BlockSize;
        internal BattleEvent Peek() => this[0];
        internal BattleEvent this[int i]
        {
            get
            {
                if((uint)i>=(uint)count) throw new ArgumentOutOfRangeException(nameof(i));
                int slot=first+i;
                return rows[slot/BlockSize%rows.Length][slot%BlockSize];
            }
        }

        internal void Clear()
        {
            // Drop writer references only. Returning published blocks to a
            // pool would require knowing the lifetime of every held report.
            int used=LiveBlocks;
            for(int i=0;i<used;i++) rows[(first/BlockSize+i)%rows.Length]=null!;
            frozen=null;
            snapshot=null;
            first=count=0;
        }

        internal void Dequeue()
        {
            if(count==0) throw new InvalidOperationException("Empty event history.");
            if(count==1) { Clear(); return; }
            first++;
            if(first%BlockSize==0)
            {
                rows[first/BlockSize-1]=null!;
                if(first==rows.Length*BlockSize) first=0;
                frozen=null;
            }
            count--;
            snapshot=null;
        }

        private BattleEvent[][] Directory(int start,int length,int capacity)
        {
            var result=new BattleEvent[capacity][];
            for(int i=0;i<length;i++) result[i]=rows[(start+i)%rows.Length];
            work.References+=length;
            return result;
        }

        internal void Enqueue(BattleEvent item,int reserve)
        {
            if(count>=reserve) throw new InvalidOperationException("Event reserve exhausted.");
            if((first+count)%BlockSize==0)
            {
                int blocks=LiveBlocks;
                if(blocks==rows.Length)
                {
                    // A partial head and tail can span one extra block.
                    int limit=1+(reserve-1+BlockSize-1)/BlockSize;
                    int next=Math.Min(limit,Math.Max(1,2*blocks));
                    rows=Directory(first/BlockSize,blocks,next);
                    first%=BlockSize;
                }
                rows[(first/BlockSize+blocks)%rows.Length]=new BattleEvent[BlockSize];
                work.Blocks++;
                frozen=null;
            }
            int slot=first+count;
            rows[slot/BlockSize%rows.Length][slot%BlockSize]=item;
            count++;
            work.Rows++;
            snapshot=null;
        }

        internal BattleEvent[] ToArray(int skip=0)
        {
            if((uint)skip>(uint)count) throw new ArgumentOutOfRangeException(nameof(skip));
            if(skip==count) return Array.Empty<BattleEvent>();
            var result=new BattleEvent[count-skip];
            for(int i=0;i<result.Length;i++) result[i]=this[skip+i];
            work.Detached+=result.Length;
            return result;
        }

        private sealed class Range : ReportRows<BattleEvent>
        {
            private readonly BattleEvent[][] blocks;
            private readonly int start;
            internal Range(BattleEvent[][] blocks,int start,int count) : base(count)
            {
                this.blocks=blocks;
                this.start=start;
                Close(true);
            }
            internal override BattleEvent At(int i)
            {
                // Both checks matter. Other slots in the boundary blocks
                // can contain retired or subsequently appended events.
                if((uint)i>=(uint)Length) throw new ArgumentOutOfRangeException(nameof(i));
                int slot=start+i;
                return blocks[slot/BlockSize][slot%BlockSize];
            }
        }

        private static readonly ReportRows<BattleEvent> empty=new Range(Array.Empty<BattleEvent[]>(),0,0);
        internal ReportRows<BattleEvent> Snapshot() => Suffix(0);
        internal ReportRows<BattleEvent> Suffix(int skip)
        {
            if((uint)skip>(uint)count) throw new ArgumentOutOfRangeException(nameof(skip));
            if(skip==count) return empty;
            if(skip==0 && snapshot!=null) return snapshot;
            int at=first+skip;
            int blocks=(at%BlockSize+count-skip+BlockSize-1)/BlockSize;
            // A narrow cursor pins only intersecting blocks. Publications
            // with unchanged block membership reuse the same frozen directory.
            var pages=blocks==LiveBlocks ? (frozen??=Directory(first/BlockSize,blocks,blocks)) :
                Directory(at/BlockSize,blocks,blocks);
            var next=new Range(pages,at%BlockSize,count-skip);
            work.Published+=next.Length;
            if(skip==0) snapshot=next;
            return next;
        }

        public Enumerator GetEnumerator() => new Enumerator(this);
        public struct Enumerator
        {
            private readonly BattleHistory history;
            private int index;
            internal Enumerator(BattleHistory history) { this.history=history; index=-1; }
            public bool MoveNext() => ++index<history.Count;
            public BattleEvent Current => history[index];
        }
    }

    // An immutable seat-only suffix. The consumer advances its
    // cursor to Through only after accepting the whole batch. Retired covers
    // an expired/evicted prefix as well as the explicit revocation fence.
    public readonly struct BattleEventBatch
    {
        public readonly int Seat,Tick;
        public readonly long Through,Retired,Revoked;
        public readonly ReportRows<BattleEvent> Events;

        internal BattleEventBatch(int seat,int tick,long through,long revoked,BattleHistory history,long after)
        {
            if(through<history.Count || (ulong)revoked>(ulong)through ||
                history.Count!=0 && history[history.Count-1].Serial!=through)
                throw new InvalidOperationException("Event cursor disagrees with its history.");
            if((ulong)after>(ulong)through) throw new ArgumentOutOfRangeException(nameof(after));
            Seat=seat; Tick=tick; Through=through; Revoked=revoked;
            long prefix=through-history.Count;
            Retired=Math.Max(revoked,prefix);
            Events=history.Suffix(checked((int)(Math.Max(after,Retired)-prefix)));
        }
    }

    public sealed partial class Duel
    {
        // Read at a committed writer boundary. A cursor belongs to a single
        // match and seat. A lens switch or seek establishes a new fence.
        public long EventsRetired(int seat) => IsParticipantSeat(seat) ? retiredEffects[seat]
            : throw new ArgumentOutOfRangeException(nameof(seat));

        public BattleEventBatch EventsSince(int seat,long after)
        {
            long revoked=EventsRetired(seat);
            return new BattleEventBatch(seat,Tick,shotSerial[seat],revoked,recentShots[seat],after);
        }

        // Capture ownership and visibility at the actual shot. No actor,
        // spatial index, later sight or current state is needed for reduction.
        private readonly struct Impact
        {
            internal readonly BattleEvent Fact;
            internal readonly int Targets,Sources,NeutralX,NeutralY;
            private readonly int launchRow;
            internal Impact(BattleEvent fact,int targets,int sources,int x,int y)
            { Fact=fact; Targets=targets; Sources=sources; NeutralX=x; NeutralY=y; launchRow=-1; }
            internal Impact(BattleEvent fact,int viewers,int row)
            { Fact=fact; Targets=Sources=viewers; NeutralX=NeutralY=0; launchRow=row; }

            internal void Publish(Duel game)
            {
                if(launchRow>=0)
                {
                    game.PublishLaunch(Fact,Targets,launchRow);
                    return;
                }
                game.AudienceEvent(Fact);
                uint seats=(uint)Targets;
                while(seats!=0)
                {
                    int seat=RidgeBits.TakeBit(ref seats);
                    var item=Fact;
                    if((Sources&(1<<seat))==0)
                    {
                        item.Source=-1;
                        item.X=item.TX=NeutralX;
                        item.Y=item.TY=NeutralY;
                    }
                    game.RidgeRecord(seat,item);
                }
            }
        }

        // One slot per shooter in canonical order. A logical partition owns
        // one occupancy word and its corresponding range exclusively. The
        // ordered writer can also fill these ranges synchronously. Damage
        // and deaths remain authoritative simulation writes, outside this log.
        private sealed partial class ImpactBatch
        {
            private readonly PhaseColumn<uint> ready=new(ColumnUse.Impacts,bits:true);
            private readonly PhaseColumn<Impact> records=new(ColumnUse.Impacts);
            private int count;
            private readonly Duel owner;
            private int tick;
            internal ImpactBatch(Duel game) { owner=game; }
            internal void Begin(int actors,int reserve,int? shooters=null)
            {
                int slots=shooters??actors;
                if(count!=0 || slots<=0 || slots>actors || actors>reserve)
                    throw new InvalidOperationException("Invalid volley range.");
                int length=records.Length<slots ? Math.Min(reserve,Math.Max(slots,records.Length*2)) : records.Length;
                records.Reserve(owner,length);
                // Publish the live range only after both backing stores
                // succeeded. No allocator is trusted to return zeroed bits.
                ready.Reserve(owner,CandidateWords(length)).Slice(0,CandidateWords(slots)).Clear();
                count=slots;
                tick=owner.Tick;
            }
            internal void Put(int slot,in Impact hit)
            {
                if((uint)slot>=(uint)count) throw new ArgumentOutOfRangeException(nameof(slot));
                ref uint partition=ref ready[slot>>5];
                uint bit=1u<<(slot&31);
                if((partition&bit)!=0) throw new InvalidOperationException("Duplicate volley slot.");
                records[slot]=hit;
                partition|=bit;
            }
            internal void Commit(Duel game)
            {
                if(count==0 || game!=owner || game.Tick!=tick)
                    throw new InvalidOperationException("No live volley for this match.");
                for(int p=0;p<CandidateWords(count);p++)
                {
                    uint slots=ready[p];
                    while(slots!=0) records[(p<<5)+RidgeBits.TakeBit(ref slots)].Publish(game);
                }
                Release();
            }
            internal void Release()
            {
                if(count==0) return;
                ready.Span.Slice(0,CandidateWords(count)).Clear();
                count=0;
            }
        }
        private ImpactBatch? impacts;
    }
}
