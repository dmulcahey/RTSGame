#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;
using Completion=Crossing.RidgePlantSubmission.Completion;

namespace Crossing
{
    // All inputs and GPU outputs of one dispatch travel together. A slot is
    // reusable only after the final camera AND every asynchronous observer.
    // Unity's queue depth bounds residency, never establishes completion.
    internal sealed class RidgeMetalFrame : IDisposable
    {
        private readonly Completion method=RidgePlantSubmission.DeviceCompletion;
        private readonly Page?[] pages=new Page?[Math.Max(1,QualitySettings.maxQueuedFrames)+1];
        private Page? active;
        private int columns;
        private ulong serial,session;
        private bool disposed,tailQueued;
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
        internal long TailMarkers,LateInvalidations;
#endif
#if UNITY_EDITOR
        internal int? InspectionFrame;
        private int CurrentFrame=>InspectionFrame ?? Time.frameCount;
#else
        private int CurrentFrame=>Time.frameCount;
#endif
        internal long BytesCopied,BytesUploaded,DirtyRanges,Busy,Readbacks,Witnesses,Fences,Errors;
        // One completion marker reads one word. An external witness ticket
        // may cover multiple reads, counted at its own request sites.
        internal long MarkerBytes=>Readbacks*sizeof(uint);
        internal long Pending
        {
            get
            {
                int frame=CurrentFrame;
                long count=0;
                foreach (var page in pages) if (page!=null) count+=page.Pending(frame);
                return count;
            }
        }
        // No host wait on a busy page. The caller retains its ordinary path.
        internal long Waits=>0;
        internal int Depth=>pages.Length;

        internal RidgeMetalFrame() => RenderPipelineManager.endContextRendering+=ContextEnded;

        internal int Register()
        {
            if (disposed || serial!=0) throw new InvalidOperationException("Register walker buffers before submission.");
            return columns++;
        }

        internal bool TryBegin(ulong generation)
        {
            if (disposed) throw new ObjectDisposedException(nameof(RidgeMetalFrame));
            if (active!=null) throw new InvalidOperationException("Unfinished walker submission.");
            if (method==Completion.Unsupported || generation<session) return false;
            if (session!=generation) { Clear(); session=generation; }
            int frame=CurrentFrame;
            for (int i=0;i<pages.Length;i++)
            {
                var page=pages[i];
                if (page!=null && !page.Released && !page.TryOpen(frame)) continue;
                if (page==null || page.Released) page=pages[i]=new Page(this,columns);
                active=page;
                serial++;
                return true;
            }
            Busy++;
            return false;
        }

        internal bool Claim(ulong generation,ref ulong written,out IDisposable?[] storage)
        {
            storage=null!;
            if (active==null || session!=generation || written==serial) return false;
            written=serial;
            storage=active.Storage;
            return true;
        }

        internal void Bind(GraphicsBuffer buffer) => active!.Source=buffer;

        internal Action<bool> HoldReadback()
        {
            var page=active ?? throw new InvalidOperationException("No active walker submission.");
            return page.Hold();
        }

        internal void End()
        {
            var page=active ?? throw new InvalidOperationException("No active walker submission.");
            active=null;
            if (page.Source==null) return;
            int frame=CurrentFrame;
            page.Frame=frame;
            if (!tailQueued && Application.isPlaying) AfterCameras(frame);
        }

        // One owner callback covers every page issued in this frame. Explicit
        // render requests can split, reorder or repeat the camera contexts.
        // Even a compute-only page needs a marker when no camera ran.
        private async void AfterCameras(int frame)
        {
            tailQueued=true;
            try { await Awaitable.EndOfFrameAsync(Application.exitCancellationToken); }
            catch (OperationCanceledException) { return; }
            finally { tailQueued=false; }
            SealFrame(frame);
        }

        private void SealFrame(int frame)
        {
            foreach (var page in pages)
            {
                if (page==null || page.Retiring || page.Frame!=frame || !page.Signal()) continue;
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                TailMarkers++;
#endif
            }
        }

        // A later end-of-frame subscriber can still render explicitly. The
        // earlier marker remains an outstanding reader, but cannot prove that
        // later context complete. TryOpen/Pending will seal the final work.
        private void ContextEnded(ScriptableRenderContext context,List<Camera> cameras)
        {
            int frame=CurrentFrame;
            foreach (var page in pages)
            {
                if (page==null || page.Retiring || page.Frame!=frame || !page.Invalidate()) continue;
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                LateInvalidations++;
#endif
            }
        }

        internal void Clear(Action? release=null)
        {
            if (active!=null) End();
            // Include earlier, already detached generations in this owner's
            // last-reader barrier. New submissions cannot extend that barrier.
            int pending=1;
            void Done() { if (--pending==0) release?.Invoke(); }
            foreach (var page in pages)
            {
                if (page==null || page.Released) continue;
                if (release!=null) { pending++; page.OnReleased+=Done; }
                page.Retire();
            }
            Done();
        }

        public void Dispose()=>Dispose(null);
        internal void Dispose(Action? release)
        {
            if (disposed) return;
            disposed=true;
            RenderPipelineManager.endContextRendering-=ContextEnded;
            Clear(release);
        }

#if UNITY_EDITOR
        // Only for synchronous editor inspection in lieu of a render. This
        // cannot bypass a real observer's outstanding readback.
        internal void CompleteInspection() => active!.Source=null;
        internal void InspectFinal(Action<Action<bool>> issue) => active!.Readers.InspectFinal=issue;
        internal void InspectContext(params Camera[] cameras) => ContextEnded(default,new List<Camera>(cameras));
        internal void InspectTail() => SealFrame(CurrentFrame);
        internal void FinishMarkers()
        {
            foreach (var page in pages)
                if (page!=null && !page.Retiring && page.Source!=null)
                    page.Readers.FinishProbe(page.Source);
        }
#endif

        private sealed class Page
        {
            private readonly RidgeMetalFrame owner;
            internal readonly RidgePlantSubmission.Consumption Readers;
            private bool signalled;
            internal readonly IDisposable?[] Storage;
            internal GraphicsBuffer? Source;
            internal int? Frame;
            internal bool Retiring,Released;
            internal Action? OnReleased;

            internal Page(RidgeMetalFrame owner,int columns)
            {
                this.owner=owner;
                Storage=new IDisposable?[columns];
                Readers=new RidgePlantSubmission.Consumption(kind=>{
                    if(kind==Completion.Fence) owner.Fences++;
                    else owner.Readbacks++;
                },()=>owner.Errors++);
            }

            internal bool TryOpen(int frame)
            {
                if (Retiring || Frame==frame) return false;
                // A missed frame tail or a late context still needs proof.
                if (Source!=null && !signalled) Signal();
                if (Readers.Retired) { Retire(); return false; }
                if (!Readers.Complete) return false;
                signalled=false;
                Frame=null;
                Source=null;
                return true;
            }

            internal int Pending(int frame)
            {
                if (Released) return 0;
                if (Source==null) return Readers.Pending;
                if (!Retiring && Frame.HasValue && Frame!=frame)
                {
                    if (!signalled) Signal();
                    // A failed final frame may have no subsequent TryBegin.
                    if (Readers.Retired) Retire();
                    if (Released) return 0;
                }
                bool queued=Frame==frame || !signalled || Readers.Retired ||
                    (owner.method==Completion.Fence && !Readers.Complete);
                return Math.Max(Retiring ? 1 : 0,Readers.Pending+(queued ? 1 : 0));
            }

            internal Action<bool> Hold()
            {
                owner.Witnesses++;
                return Readers.Hold();
            }

            internal bool Signal()
            {
                if (signalled || Readers.Retired) return false;
                return signalled=Readers.Seal(Source!);
            }

            internal bool Invalidate()
            {
                if (!signalled) return false;
                signalled=false;
                return true;
            }

            internal void Retire()
            {
                if (Retiring) return;
                Retiring=true;
                // Only an already completed marker after the final camera
                // permits immediate release. A failed marker requires recovery.
                bool queued=Frame==owner.CurrentFrame;
                bool seal=Source!=null && (queued || !signalled || !Readers.Complete);
                Readers.Retire(seal ? Source : null,queued,Release);
            }

            private void Release()
            {
                foreach (var item in Storage) item?.Dispose();
                Array.Clear(Storage,0,Storage.Length);
                Source=null;
                Released=true;
                var release=OnReleased;
                OnReleased=null;
                release?.Invoke();
            }
        }
    }

    // One column per shader binding. Changed ranges are relative to the
    // completed physical page, which need not be the previous presentation.
    internal sealed class RidgeMetalTable<T> where T:unmanaged
    {
        private readonly RidgeMetalFrame owner;
        private readonly GraphicsBuffer.Target target;
        private readonly int column,stride=Unity.Collections.LowLevel.Unsafe.UnsafeUtility.SizeOf<T>();
        private ulong written;

        internal RidgeMetalTable(RidgeMetalFrame owner,GraphicsBuffer.Target target=GraphicsBuffer.Target.Structured)
        {
            this.owner=owner;
            this.target=target;
            column=owner.Register();
        }

        private sealed class Storage : IDisposable
        {
            internal readonly GraphicsBuffer Buffer;
            internal readonly T[]? Prior;
            internal int Valid;
            internal Storage(GraphicsBuffer.Target target,int count,int stride,bool mirrored)
            {
                if (mirrored) Prior=new T[count];
                Buffer=new GraphicsBuffer(target,count,stride);
            }
            public void Dispose()=>Buffer.Dispose();
        }

        internal bool TryUpload(T[] rows,int count,ulong session,out GraphicsBuffer buffer)
        {
            buffer=null!;
            return count<=rows.Length && Prepare(rows,count,session,out buffer);
        }

        // GPU-only outputs have no CPU mirror and are never seeded with
        // visible indices or indirect commands by the upload path.
        internal bool TryOutput(int count,ulong session,out GraphicsBuffer buffer) =>
            Prepare(null,count,session,out buffer);

        internal static bool Fits(int count,int stride,long bytes) =>
            count>0 && stride>0 && stride%sizeof(uint)==0 && (long)count*stride<=Math.Min(bytes,int.MaxValue);

        private bool Prepare(T[]? rows,int count,ulong session,out GraphicsBuffer buffer)
        {
            buffer=null!;
            if (!Fits(count,stride,SystemInfo.maxGraphicsBufferSize) ||
                !owner.Claim(session,ref written,out var storage)) return false;
            try
            {
                var data=(Storage?)storage[column];
                if (data==null || data.Buffer.count<count || (data.Prior==null)!=(rows==null))
                {
                    var replacement=new Storage(target,count,stride,rows!=null);
                    if (!replacement.Buffer.IsValid()) { replacement.Dispose(); return false; }
                    data?.Dispose();
                    storage[column]=data=replacement;
                }
                if (rows!=null) Publish(data,rows,count);
                owner.Bind(buffer=data.Buffer);
                return true;
            }
            catch (Exception issue) when (issue is OutOfMemoryException or UnityException or ArgumentException)
            {
                // A partial update cannot become the next page's clean mirror.
                storage[column]?.Dispose();
                storage[column]=null;
                return false;
            }
        }

        private void Publish(Storage data,T[] rows,int count)
        {
            var prior=data.Prior!;
            var source=MemoryMarshal.AsBytes(rows.AsSpan(0,count));
            var previous=MemoryMarshal.AsBytes(prior.AsSpan(0,count));
            int first=-1;
            for (int i=0;i<count;i++)
            {
                int offset=i*stride;
                if (i>=data.Valid || !source.Slice(offset,stride).SequenceEqual(previous.Slice(offset,stride)))
                {
                    if (first<0) first=i;
                }
                else if (first>=0)
                {
                    Transfer(data,rows,first,i-first);
                    first=-1;
                }
            }
            if (first>=0) Transfer(data,rows,first,count-first);
            // Do not retain an old viewer-visible pose in the unused suffix.
            if (count<data.Valid)
            {
                Array.Clear(prior,count,data.Valid-count);
                Transfer(data,prior,count,data.Valid-count);
            }
            data.Valid=count;
        }

        private void Transfer(Storage data,T[] source,int start,int count)
        {
            data.Buffer.SetData(source,start,start,count);
            long bytes=(long)count*stride;
            owner.DirtyRanges++;
            owner.BytesUploaded+=bytes;
            if (source==data.Prior) return;
            Array.Copy(source,start,data.Prior!,start,count);
            owner.BytesCopied+=bytes;
        }
    }
}
