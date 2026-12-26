#nullable enable
using System;

namespace Crossing
{
    public sealed partial class Duel
    {
        // These names describe the actual borrower, independent of its
        // element type. They never participate in match or save identity.
        [Flags]
        public enum ColumnUse
        {
            None=0, Due=1, Spatial=2, Movement=4, Routing=8, Knowledge=16,
            Planning=32, Reservations=64, Threats=128, Combat=256, Impacts=512, Publication=1024
        }

        // A bounded batch is consumed before its next Begin. It has no
        // historical readers. Growth and late attachment copy no prior rows.
        private sealed class PhaseList<T> : IDisposable where T:unmanaged
        {
            private IActorList<T>? store;
            private readonly ColumnUse use;
            internal PhaseList(ColumnUse use) => this.use=use;
            private ActorColumns? owner;
            private int bound;
            private bool resident,disposed;
            internal int Count => store?.Count ?? 0;
            internal ReadOnlySpan<T> Rows => disposed ? throw new ObjectDisposedException(nameof(PhaseList<T>)) :
                store!=null ? store.Rows : default;

            // Match actor storage growth when the same writer needs more
            // space. Spare rows never raise the batch's logical bound.
            internal static int Reservation(int required,int previous) =>
                previous<=int.MaxValue/2 ? Math.Max(required,previous*2) : required;

            internal void Begin(Duel game,int capacity)
            {
                if(disposed) throw new ObjectDisposedException(nameof(PhaseList<T>));
                if(capacity<0) throw new ArgumentOutOfRangeException(nameof(capacity));
                var directory=game.units.Hot;
                if(owner!=null && owner!=directory) throw new InvalidOperationException("Foreign phase list.");
                var allocator=directory.Allocator;
                bool attach=!resident && allocator!=null;
                if(capacity>0 && (store==null || capacity>store.Capacity || attach))
                {
                    int size=store==null || attach ? capacity : Reservation(capacity,store.Capacity);
                    var next=allocator==null ? new WorkRows<T>(size) : allocator.AllocateList<T>(size);
                    try
                    {
                        if(next.Capacity<size || next.Count!=0)
                            throw new InvalidOperationException("Invalid phase list storage.");
                        if(attach) directory.Retain(this);
                    }
                    catch { next.Dispose(); throw; }
                    var old=store;
                    store=next;
                    resident=allocator!=null;
                    old?.Dispose();
                }
                else store?.Clear();
                owner=directory;
                bound=capacity;
            }
            internal void Clear()
            {
                if(disposed) throw new ObjectDisposedException(nameof(PhaseList<T>));
                store?.Clear();
            }
            internal void Add(T value)
            {
                if(disposed) throw new ObjectDisposedException(nameof(PhaseList<T>));
                if(store==null || Count>=bound) throw new InvalidOperationException("Phase list exhausted.");
                store.Add(value);
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR || CROSSING_CHECKS
                if(resident && store.Count==1) owner!.WrittenLists|=use;
#endif
            }
            public void Dispose()
            {
                if(disposed) return;
                disposed=true;
                store?.Dispose();
                store=null;
                owner=null;
            }
        }

        // The NativeAOT host keeps a single contiguous batch. Retired
        // prefixes are inaccessible even when the storage is reused.
        private sealed class WorkRows<T> : IActorList<T> where T:unmanaged
        {
            private T[]? storage;
            private readonly IActorColumn<T>? block;
            private Span<T> Buffer => block!=null ? block.Span :
                storage!=null ? storage.AsSpan() : throw new ObjectDisposedException(nameof(WorkRows<T>));
            internal WorkRows(int size) => storage=new T[size];
            internal WorkRows(IActorColumn<T> column) => block=column;
            public int Capacity => Buffer.Length;
            public int Count { get; private set; }
            public void Clear() => Count=0;
            public ReadOnlySpan<T> Rows => Buffer.Slice(0,Count);
            public void Add(T value)
            {
                Buffer[Count]=value;
                Count++;
            }
            public void Dispose()
            {
                Count=0;
                storage=null;
                block?.Dispose();
            }
        }

        // A phase column has exactly one owner and no second writable image.
        // Reserve on the writer before scheduling. Joins retire all borrowed
        // spans before growth, reassignment, replay replacement or game exit.
        private sealed class PhaseColumn<T> : IDisposable where T : unmanaged
        {
            private T[]? managed;
            private IActorColumn<T>? native;
            private ActorColumns? owner;
            private bool disposed;
            private readonly bool bits;
            private readonly ColumnUse use;
            internal PhaseColumn(ColumnUse use,bool bits=false)
            {
                if(bits && typeof(T)!=typeof(uint) && typeof(T)!=typeof(ulong)) throw new ArgumentException("Membership requires unsigned 32- or 64-bit words.");
                this.bits=bits;
                this.use=use;
            }
            internal Span<T> Span
            {
                get
                {
                    if(disposed) throw new ObjectDisposedException(nameof(PhaseColumn<T>));
                    return native!=null ? native.Span : managed.AsSpan();
                }
            }
            internal int Length => Span.Length;
            internal ref T this[int i] => ref Span[i];

            // Preserve only the declared live prefix during a growth or the
            // first handoff from opening setup. Scratch can discard all rows.
            internal Span<T> Reserve(Duel game,int length,int keep=0)
            {
                var directory=game.units.Hot;
                if(owner!=null && owner!=directory) throw new InvalidOperationException("Phase column belongs to a different match.");
                if(length<0 || keep<0 || keep>length) throw new ArgumentOutOfRangeException(nameof(length));
                var before=Span;
                if(keep>before.Length) throw new ArgumentOutOfRangeException(nameof(keep));
                var allocator=directory.Allocator;
                if(length<=before.Length && (allocator==null || native!=null || length==0))
                    return before.Slice(0,length);
                int capacity=Math.Max(length,before.Length);
                T[]? next=null;
                IActorColumn<T>? block=null;
                try
                {
                    if(allocator==null) next=new T[capacity];
                    else block=allocator.Allocate<T>(capacity,bits);
                    var dest=block!=null ? block.Span : next.AsSpan();
                    if(dest.Length!=capacity) throw new InvalidOperationException("Incomplete phase column.");
                    before.Slice(0,keep).CopyTo(dest);
                    if(native==null && block!=null) directory.Retain(this);
                }
                catch { block?.Dispose(); throw; }
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR || CROSSING_CHECKS
                if(block!=null)
                {
                    directory.AttachedColumns|=use;
                    directory.PhaseCopyBytes+=System.Runtime.InteropServices.MemoryMarshal.AsBytes(before.Slice(0,keep)).Length;
                }
#endif
                var old=native;
                managed=next;
                native=block;
                owner=directory;
                old?.Dispose();
                return Span.Slice(0,length);
            }
            public void Dispose()
            {
                if(disposed) return;
                disposed=true;
                managed=null;
                native?.Dispose();
                native=null;
                owner=null;
            }
        }
    }
}
