#nullable enable
using System;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using UnityEngine;

namespace Crossing
{
    // Core and the server share one column implementation. Only the Unity
    // desk owns this allocator. The gameplay writer also owns capacity growth.
    internal sealed class RidgeNativeActors : IActorAllocator
    {
        internal long Allocations { get; private set; }
        internal long BitSets { get; private set; }
        internal long Releases { get; private set; }
        internal long LiveBytes { get; private set; }
        internal long PeakBytes { get; private set; }
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
        // Each independently advancing history cursor owns a distinct pool.
        // Count only lifetime boundaries, never writes in worker hot loops.
        internal sealed class ReviewUsage
        {
            internal long Created,Released;
        }
        internal ReviewUsage? Review;
#endif

        public IActorColumn<T> Allocate<T>(int length,bool bits=false) where T : unmanaged =>
            new Buffer<T>(this,length,bits);

        internal long Lists { get; private set; }
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
        internal long Appends { get; private set; }
#endif
        public IActorList<T> AllocateList<T>(int capacity) where T:unmanaged =>
            new Batch<T>(this,capacity);

        private sealed class Batch<T> : IActorList<T> where T:unmanaged
        {
            private readonly RidgeNativeActors owner;
            private readonly long bytes;
            private NativeList<T> items;
            public int Capacity { get; }
            public int Count => items.Length;
            public ReadOnlySpan<T> Rows => items.AsArray().AsSpan();
            internal Batch(RidgeNativeActors owner,int capacity)
            {
                this.owner=owner;
                Capacity=capacity;
                items=new NativeList<T>(capacity,Allocator.Persistent);
                bytes=(long)UnsafeUtility.SizeOf<T>()*items.Capacity;
                owner.Allocations++;
                owner.Lists++;
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                if(owner.Review is { } usage) System.Threading.Interlocked.Increment(ref usage.Created);
#endif
                owner.LiveBytes+=bytes;
                owner.PeakBytes=Math.Max(owner.PeakBytes,owner.LiveBytes);
            }
            public void Add(T value)
            {
                if(items.Length>=Capacity) throw new InvalidOperationException("Native list exhausted.");
                items.AddNoResize(value);
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                owner.Appends++;
#endif
            }
            public void Clear() => items.Clear();
            public void Dispose()
            {
                if(!items.IsCreated) return;
                items.Dispose();
                owner.LiveBytes-=bytes;
                owner.Releases++;
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                if(owner.Review is { } usage) System.Threading.Interlocked.Increment(ref usage.Released);
#endif
            }
        }

        private sealed class Buffer<T> : IActorColumn<T> where T : unmanaged
        {
            private readonly RidgeNativeActors owner;
            private readonly long bytes;
            private NativeArray<T> rows;
            private NativeBitArray membership;

            internal Buffer(RidgeNativeActors owner,int length,bool bits)
            {
                this.owner=owner;
                bytes=(long)UnsafeUtility.SizeOf<T>()*length;
                if(bits)
                {
                    if(typeof(T)!=typeof(uint) && typeof(T)!=typeof(ulong))
                        throw new ArgumentException("Expected uint or ulong membership words.");
                    membership=new NativeBitArray(checked((int)(bytes*8)),Allocator.Persistent,NativeArrayOptions.ClearMemory);
                    try { rows=membership.AsNativeArray<T>(); }
                    catch { membership.Dispose(); throw; }
                }
                else rows=new NativeArray<T>(length,Allocator.Persistent,NativeArrayOptions.ClearMemory);
                if(!rows.IsCreated) throw new OutOfMemoryException("Native actor column.");
                owner.Allocations++;
                if(bits) owner.BitSets++;
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                if(owner.Review is { } usage) System.Threading.Interlocked.Increment(ref usage.Created);
#endif
                owner.LiveBytes+=bytes;
                owner.PeakBytes=Math.Max(owner.PeakBytes,owner.LiveBytes);
            }

            // The caller borrows this span only until the phase joins. A
            // released generation cannot resolve a subsequent allocation.
            public Span<T> Span => rows.IsCreated ? rows.AsSpan() :
                throw new ObjectDisposedException(nameof(Buffer<T>));

            public void Dispose()
            {
                if(!rows.IsCreated) return;
                if(membership.IsCreated) membership.Dispose();
                else rows.Dispose();
                rows=default;
                owner.LiveBytes-=bytes;
                owner.Releases++;
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                if(owner.Review is { } usage) System.Threading.Interlocked.Increment(ref usage.Released);
#endif
            }
        }
    }

    internal sealed class RidgeWatchActors : IDisposable
    {
        internal RidgeWatch? Current { get; private set; }
        private Duel.ActorLease? lease;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
        private Duel.PreparationMetrics start;
        private Duel.PreparationMetrics[] before=Array.Empty<Duel.PreparationMetrics>();
#endif
        internal RidgeNativeActors? Storage { get; private set; }
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
        internal RidgeNativeActors.ReviewUsage? Review { get; private set; }
#endif

        internal void Replace(RidgeWatch? watch)
        {
            if(Current==watch) return;
            if(watch==null) { Dispose(); return; }
            // Bind first. A rejected new world must not detach a valid owner.
            var storage=new RidgeNativeActors();
            Duel.ActorLease? next=null;
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            var review=new RidgeNativeActors.ReviewUsage();
#endif
            try
            {
                next=watch.OwnActorColumns(storage);
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                if(!watch.Playback) watch.ConfigureReview(()=>new RidgeNativeActors { Review=review });
#else
                if(!watch.Playback) watch.ConfigureReview(()=>new RidgeNativeActors());
#endif
                Dispose();
            }
            catch
            {
                try { next?.Dispose(); }
                finally { watch.ClosePlayback(); }
                throw;
            }
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            before=Duel.PreparationProfile(out start);
#endif
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            Review=review;
#endif
            Current=watch;
            Storage=storage;
            lease=next;
        }

        public void Dispose()
        {
            var old=lease;
            if(old==null) return;
            var storage=Storage!;
            var source=Current!;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            bool playback=Current!.Playback;
#endif
            Current=null;
            Storage=null;
            lease=null;
            try
            {
                try { if(!source.Playback) source.DrainReview(); }
                finally
                {
                    try { old.Dispose(); }
                    finally { source.ClosePlayback(); }
                }
            }
            finally
            {
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                var after=Duel.PreparationProfile(out var total);
                Debug.Log($"preparation {total.Since(start)}");
                for(int i=0;i<after.Length;i++)
                    Debug.Log($"dispatch {(PreparationSite)i} {after[i].Since(before[i])}");
                static string Uses(Duel.ColumnUse uses) => uses.ToString().Replace(", ", "|");
                Debug.Log($"Watch native actors playback={playback} worlds={old.Worlds} rows={old.Rows} positionWrites={old.PositionWrites} vitalWrites={old.VitalWrites} allocations={storage.Allocations} releases={storage.Releases} peakBytes={storage.PeakBytes} liveBytes={storage.LiveBytes} bitSets={storage.BitSets} nativeLists={storage.Lists} appends={storage.Appends} columns={(int)old.AttachedColumns} writtenLists={(int)old.WrittenLists} phaseCopyBytes={old.PhaseCopyBytes} attachedUses={Uses(old.AttachedColumns)} appendedUses={Uses(old.WrittenLists)}");
#endif
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                if(Review is { } counts && counts.Created!=counts.Released)
                    throw new InvalidOperationException("Native history columns survived retirement.");
                Review=null;
#endif
                if(storage.LiveBytes!=0 || storage.Allocations!=storage.Releases)
                    throw new InvalidOperationException("Native actor columns survived retirement.");
            }
        }
    }
}
