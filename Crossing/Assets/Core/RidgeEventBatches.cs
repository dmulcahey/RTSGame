#nullable enable
using System;

namespace Crossing
{
    // Retained facts are checkpointed in serial order. Ring position,
    // allocation and the immutable publication are local derived storage.
    internal sealed class BattleHistory
    {
        private BattleEvent[] rows=Array.Empty<BattleEvent>();
        private int first,count;
        private ReportRows<BattleEvent>? snapshot;
        internal int Count => count;
        internal BattleEvent Peek() => this[0];
        internal BattleEvent this[int i] => (uint)i<(uint)count ? rows[(first+i)%rows.Length]
            : throw new ArgumentOutOfRangeException(nameof(i));

        internal void Clear()
        {
            snapshot=null;
            first=count=0;
        }

        internal void Dequeue()
        {
            if(count==0) throw new InvalidOperationException("Empty event history.");
            first=(first+1)%rows.Length;
            count--;
            snapshot=null;
        }

        internal void Enqueue(BattleEvent item,int reserve)
        {
            if(count>=reserve) throw new InvalidOperationException("Event reserve exhausted.");
            if(count==rows.Length)
            {
                var next=new BattleEvent[Math.Min(reserve,Math.Max(1,2*count))];
                Copy(0,next);
                rows=next;
                first=0;
            }
            rows[(first+count++)%rows.Length]=item;
            snapshot=null;
        }

        private void Copy(int skip,Span<BattleEvent> destination)
        {
            if(count==skip) return;
            int at=(first+skip)%rows.Length;
            int n=Math.Min(count-skip,rows.Length-at);
            rows.AsSpan(at,n).CopyTo(destination);
            rows.AsSpan(0,count-skip-n).CopyTo(destination.Slice(n));
        }

        internal BattleEvent[] ToArray(int skip=0)
        {
            if((uint)skip>(uint)count) throw new ArgumentOutOfRangeException(nameof(skip));
            if(skip==count) return Array.Empty<BattleEvent>();
            var result=new BattleEvent[count-skip];
            Copy(skip,result);
            return result;
        }

        internal ReportRows<BattleEvent> Snapshot()
        {
            if(snapshot!=null) return snapshot;
            ReportRows<BattleEvent> next=ToArray();
            next.Close(true);
            return snapshot=next;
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

    // A detached seat-only suffix. The caller owns Events and advances its
    // cursor to Through only after accepting the whole batch. Retired covers
    // an expired/evicted prefix as well as the explicit revocation fence.
    public readonly struct BattleEventBatch
    {
        public readonly int Seat,Tick,Through,Retired,Revoked;
        public readonly BattleEvent[] Events;

        internal BattleEventBatch(int seat,int tick,int through,int revoked,BattleHistory history,int after)
        {
            if((uint)after>(uint)through) throw new ArgumentOutOfRangeException(nameof(after));
            Seat=seat; Tick=tick; Through=through; Revoked=revoked;
            int prefix=through-history.Count;
            Retired=Math.Max(revoked,prefix);
            Events=history.ToArray(Math.Max(after,Retired)-prefix);
        }
    }

    public sealed partial class Duel
    {
        // Read at a committed writer boundary. A cursor belongs to a single
        // match and seat. A lens switch or seek establishes a new fence.
        public int EventsRetired(int seat) => Player(seat) ? retiredEffects[seat]
            : throw new ArgumentOutOfRangeException(nameof(seat));

        public BattleEventBatch EventsSince(int seat,int after)
        {
            int revoked=EventsRetired(seat);
            return new BattleEventBatch(seat,Tick,shotSerial[seat],revoked,recentShots[seat],after);
        }

        // Capture ownership and visibility at the actual shot. No actor,
        // spatial index, later sight or current state is needed for reduction.
        private readonly struct Impact
        {
            internal readonly BattleEvent Fact;
            internal readonly int Targets,Sources,NeutralX,NeutralY;
            internal Impact(BattleEvent fact,int targets,int sources,int x,int y)
            { Fact=fact; Targets=targets; Sources=sources; NeutralX=x; NeutralY=y; }

            internal void Publish(Duel game)
            {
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

        // One local slot per potential shooter. A logical partition owns
        // one occupancy word and its corresponding range exclusively. The
        // ordered writer can also fill these ranges synchronously. Damage
        // and deaths remain authoritative simulation writes, outside this log.
        private sealed class ImpactBatch
        {
            private readonly PhaseColumn<uint> ready=new(ColumnUse.Impacts,bits:true);
            private readonly PhaseColumn<Impact> records=new(ColumnUse.Impacts);
            private int count;
            private readonly Duel owner;
            private int tick;
            internal ImpactBatch(Duel game) { owner=game; }
            internal void Begin(int actors,int reserve)
            {
                if(count!=0 || actors<=0 || actors>reserve)
                    throw new InvalidOperationException("Invalid volley range.");
                int length=records.Length<actors ? Math.Min(reserve,Math.Max(actors,records.Length*2)) : records.Length;
                records.Reserve(owner,length);
                // Publish the live range only after both backing stores
                // succeeded. No allocator is trusted to return zeroed bits.
                ready.Reserve(owner,CandidateWords(length)).Slice(0,CandidateWords(actors)).Clear();
                count=actors;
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
