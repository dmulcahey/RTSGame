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
        internal long Releases { get; private set; }
        internal long LiveBytes { get; private set; }
        internal long PeakBytes { get; private set; }

        public IActorColumn<T> Allocate<T>(int length) where T : unmanaged =>
            new Buffer<T>(this,length);

        private sealed class Buffer<T> : IActorColumn<T> where T : unmanaged
        {
            private readonly RidgeNativeActors owner;
            private readonly long bytes;
            private NativeArray<T> rows;

            internal Buffer(RidgeNativeActors owner,int length)
            {
                this.owner=owner;
                bytes=(long)UnsafeUtility.SizeOf<T>()*length;
                rows=new NativeArray<T>(length,Allocator.Persistent,NativeArrayOptions.ClearMemory);
                if(!rows.IsCreated) throw new OutOfMemoryException("Native actor column.");
                owner.Allocations++;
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
                rows.Dispose();
                owner.LiveBytes-=bytes;
                owner.Releases++;
            }
        }
    }

    internal sealed class RidgeWatchActors : IDisposable
    {
        internal RidgeWatch? Current { get; private set; }
        private Duel.ActorLease? lease;
        internal RidgeNativeActors? Storage { get; private set; }

        internal void Replace(RidgeWatch? watch)
        {
            if(Current==watch) return;
            if(watch==null) { Dispose(); return; }
            // Bind first. A rejected new world must not detach a valid owner.
            var storage=new RidgeNativeActors();
            var next=watch.OwnActorColumns(storage);
            try { Dispose(); }
            catch { next.Dispose(); throw; }
            Current=watch;
            Storage=storage;
            lease=next;
        }

        public void Dispose()
        {
            var old=lease;
            if(old==null) return;
            var storage=Storage!;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            bool playback=Current!.Playback;
#endif
            Current=null;
            Storage=null;
            lease=null;
            try { old.Dispose(); }
            finally
            {
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                Debug.Log($"Watch native actors playback={playback} worlds={old.Worlds} rows={old.Rows} positionWrites={old.PositionWrites} vitalWrites={old.VitalWrites} allocations={storage.Allocations} releases={storage.Releases} peakBytes={storage.PeakBytes} liveBytes={storage.LiveBytes}");
#endif
                if(storage.LiveBytes!=0 || storage.Allocations!=storage.Releases)
                    throw new InvalidOperationException("Native actor columns survived retirement.");
            }
        }
    }
}
