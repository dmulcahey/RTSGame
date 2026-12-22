#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Collections;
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
        private DuelView? activeReport;
        private ulong serial,session,sequence;
        private bool disposed,tailQueued,hasSequence;
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
        internal long TailMarkers,LateInvalidations;
        internal long NativeMirrors,ReleasedMirrors,NativeRows,NativeDirtyRows;
        internal long DensePublishes,DenseExtraRows,DenseExtraBytes,DenseTrimmedBytes,SparsePublishes,StablePublishes;
        internal long DenseSplits,DenseInteriorBytes;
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

        internal bool TryBegin(in RidgePresentationFrame sample)
        {
            if (disposed) throw new ObjectDisposedException(nameof(RidgeMetalFrame));
            if (active!=null) throw new InvalidOperationException("Unfinished walker submission.");
            if (method==Completion.Unsupported || sample.Report==null || sample.Session<session ||
                (sample.Session==session && hasSequence && sample.Sequence<=sequence)) return false;
            if (session!=sample.Session) { Clear(); session=sample.Session; hasSequence=false; }
            int frame=CurrentFrame;
            for (int i=0;i<pages.Length;i++)
            {
                var page=pages[i];
                if (page!=null && !page.Released && !page.TryOpen(frame)) continue;
                if (page==null || page.Released) page=pages[i]=new Page(this,columns);
                active=page;
                activeReport=sample.Report;
                sequence=sample.Sequence;
                hasSequence=true;
                serial++;
                return true;
            }
            Busy++;
            return false;
        }

        internal bool Claim(in RidgePresentationFrame sample,ref ulong written,out IDisposable?[] storage)
        {
            storage=null!;
            if (active==null || session!=sample.Session || sequence!=sample.Sequence ||
                !ReferenceEquals(activeReport,sample.Report) || written==serial) return false;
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
            activeReport=null;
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

        private readonly struct UploadRange
        {
            internal readonly int Start,Length;
            internal UploadRange(int start,int length) { Start=start; Length=length; }
        }

        // One mirror and one range plan per physical input page. Neither is
        // shared with another generation or allocated for GPU-only output.
        private sealed class Storage : IDisposable
        {
            internal readonly GraphicsBuffer Buffer;
            internal NativeArray<T> Prior;
            internal NativeBitArray Dirty;
            internal NativeList<UploadRange> Ranges;
            internal int Valid;
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            private readonly RidgeMetalFrame owner;
#endif
            internal Storage(RidgeMetalFrame owner,GraphicsBuffer.Target target,int count,int stride,bool mirrored)
            {
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                this.owner=owner;
#endif
                Buffer=new GraphicsBuffer(target,count,stride);
                try
                {
                    if (!Buffer.IsValid()) throw new ArgumentException("Invalid walker graphics buffer.");
                    if (!mirrored) return;
                    Prior=new NativeArray<T>(count,Allocator.Persistent);
                    Dirty=new NativeBitArray(count,Allocator.Persistent,NativeArrayOptions.ClearMemory);
                    // Alternating dirty and clean slots maximize the number
                    // of live ranges. Suffix retirement is a separate write.
                    Ranges=new NativeList<UploadRange>((count+1)/2,Allocator.Persistent);
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                    owner.NativeMirrors++;
#endif
                }
                catch { Dispose(); throw; }
            }

            public void Dispose()
            {
                if (Ranges.IsCreated)
                {
                    Ranges.Dispose();
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                    owner.ReleasedMirrors++;
#endif
                }
                if (Dirty.IsCreated) Dirty.Dispose();
                if (Prior.IsCreated) Prior.Dispose();
                Buffer.Dispose();
            }
        }

        internal bool TryUpload(NativeArray<T> rows,int count,in RidgePresentationFrame sample,out GraphicsBuffer buffer)
        {
            buffer=null!;
            return rows.IsCreated && count<=rows.Length && Prepare(rows,count,sample,out buffer);
        }

        // GPU-only outputs have no CPU mirror and are never seeded with
        // visible indices or indirect commands by the upload path.
        internal bool TryOutput(int count,in RidgePresentationFrame sample,out GraphicsBuffer buffer) =>
            Prepare(default,count,sample,out buffer);

        internal static bool Fits(int count,int stride,long bytes) =>
            count>0 && stride>0 && stride%sizeof(uint)==0 && (long)count*stride<=Math.Min(bytes,int.MaxValue);

        private bool Prepare(NativeArray<T> rows,int count,in RidgePresentationFrame sample,out GraphicsBuffer buffer)
        {
            buffer=null!;
            if (!Fits(count,stride,SystemInfo.maxGraphicsBufferSize) ||
                !owner.Claim(sample,ref written,out var storage)) return false;
            bool publishing=false;
            try
            {
                var data=(Storage?)storage[column];
                if (data==null || data.Buffer.count<count || data.Prior.IsCreated!=rows.IsCreated)
                {
                    // Allocate first, so failed growth leaves the completed
                    // page intact. A replacement always starts with Valid=0.
                    var replacement=new Storage(owner,target,count,stride,rows.IsCreated);
                    storage[column]=replacement;
                    data?.Dispose();
                    data=replacement;
                }
                if (rows.IsCreated)
                {
                    publishing=true;
                    Publish(data,rows,count);
                }
                owner.Bind(buffer=data.Buffer);
                return true;
            }
            catch (Exception issue)
            {
                // Never accept a partial upload as the next clean mirror.
                if (publishing)
                {
                    var failed=storage[column];
                    storage[column]=null;
                    failed?.Dispose();
                }
                if (issue is OutOfMemoryException or UnityException or ArgumentException) return false;
                throw;
            }
        }

        private const int WordBits=sizeof(ulong)*8;

        // Only dense poses pay for this scan. One additional SetData can
        // exclude the largest clean gap of at least a whole mask word.
        // Both endpoints are dirty, so the final row bounds the search.
        private static UploadRange Interior(NativeBitArray dirty,int begin,int end)
        {
            UploadRange best=default;
            int cursor=begin+1;
            while (cursor+WordBits<end)
            {
                ulong bits=dirty.GetBits(cursor,WordBits);
                if (bits!=0)
                {
                    // Resume after the last dirty slot, retaining any clean
                    // suffix of this word for a gap across word boundaries.
                    int step=WordBits;
                    while ((bits>>(step-1))==0) step--;
                    cursor+=step;
                    continue;
                }
                int next=cursor+WordBits;
                while (next+WordBits<end && dirty.GetBits(next,WordBits)==0) next+=WordBits;
                while (!dirty.IsSet(next)) next++;
                if (next-cursor>best.Length) best=new UploadRange(cursor,next-cursor);
                cursor=next+1;
            }
            return best;
        }

        private static int Plan(Storage data,NativeArray<T> rows,int count,int stride,out int interior)
        {
            interior=0;
            int shared=Math.Min(count,data.Valid);
            var source=MemoryMarshal.AsBytes(rows.AsReadOnlySpan().Slice(0,shared));
            var previous=MemoryMarshal.AsBytes(data.Prior.AsReadOnlySpan().Slice(0,shared));
            // The completed page, not the report or tick, defines residency.
            // On an exact match avoid rebuilding the entire dirty bitset.
            // Publish still retires a removed suffix, even with a clean prefix.
            data.Ranges.Clear();
            if (shared==count && source.SequenceEqual(previous)) return 0;
            var dirty=data.Dirty;
            // Overwrite every live bit, including previously cleared rows
            // that became visible again. Never read outside the valid prefix.
            const int width=WordBits;
            for (int start=0;start<shared;start+=width)
            {
                int length=Math.Min(width,shared-start);
                ulong bits=0;
                for (int bit=0;bit<length;bit++)
                {
                    int offset=(start+bit)*stride;
                    if (!source.Slice(offset,stride).SequenceEqual(previous.Slice(offset,stride)))
                        bits|=1UL<<bit;
                }
                dirty.SetBits(start,bits,length);
            }
            if (shared<count) dirty.SetBits(shared,true,count-shared);
            int changed=dirty.CountBits(0,count);
            if (changed==count) data.Ranges.AddNoResize(new UploadRange(0,count));
            else
            {
                // Skip clean words and preserve runs across word boundaries.
                int first=-1;
                for (int start=0;start<count;start+=width)
                {
                    int length=Math.Min(width,count-start);
                    ulong bits=dirty.GetBits(start,length);
                    if (bits==0 && first<0) continue;
                    for (int bit=0;bit<length;bit++)
                    {
                        if ((bits & (1UL<<bit))!=0)
                        {
                            if (first>=0) continue;
                            // Keep clean edges resident. A dense pose can
                            // skip one additional interior on this page.
                            if (data.Ranges.Length!=0 && changed>=(count+1)/2)
                            {
                                int begin=data.Ranges[0].Start, end=count;
                                while (end>=width && dirty.GetBits(end-width,width)==0) end-=width;
                                while (!dirty.IsSet(end-1)) end--;
                                data.Ranges.Clear();
                                var gap=typeof(T)==typeof(RidgeMetalPose) && end-begin-changed>=WordBits
                                    ? Interior(dirty,begin,end) : default;
                                if (gap.Length!=0)
                                {
                                    data.Ranges.AddNoResize(new UploadRange(begin,gap.Start-begin));
                                    interior=gap.Length;
                                    begin=gap.Start+interior;
                                }
                                data.Ranges.AddNoResize(new UploadRange(begin,end-begin));
                                return changed;
                            }
                            first=start+bit;
                        }
                        else if (first>=0)
                        {
                            data.Ranges.AddNoResize(new UploadRange(first,start+bit-first));
                            first=-1;
                        }
                    }
                }
                if (first>=0) data.Ranges.AddNoResize(new UploadRange(first,count-first));
            }
            return changed;
        }

        private void Publish(Storage data,NativeArray<T> rows,int count)
        {
            int changed=Plan(data,rows,count,stride,out int interior);
            for (int i=0;i<data.Ranges.Length;i++)
            {
                var range=data.Ranges[i];
                Transfer(data,rows,range.Start,range.Length);
                NativeArray<T>.Copy(rows,range.Start,data.Prior,range.Start,range.Length);
                owner.BytesCopied+=(long)range.Length*stride;
            }
            if (count<data.Valid)
            {
                data.Prior.AsSpan().Slice(count,data.Valid-count).Clear();
                Transfer(data,data.Prior,count,data.Valid-count);
            }
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            owner.NativeRows+=count;
            owner.NativeDirtyRows+=changed;
            if (interior>0 || data.Ranges.Length==1 && (changed==count || data.Ranges[0].Length>changed))
            {
                int transferred=data.Ranges[0].Length;
                if (interior>0)
                {
                    transferred+=data.Ranges[1].Length;
                    owner.DenseSplits++;
                    owner.DenseInteriorBytes+=(long)interior*stride;
                }
                owner.DensePublishes++;
                owner.DenseExtraRows+=transferred-changed;
                owner.DenseExtraBytes+=(long)(transferred-changed)*stride;
                owner.DenseTrimmedBytes+=(long)(count-transferred-interior)*stride;
            }
            else if (changed!=0 || count<data.Valid) owner.SparsePublishes++;
            else owner.StablePublishes++;
#endif
            data.Valid=count;
        }

#if UNITY_EDITOR
        internal Action<int>? InspectTransfer;
#endif
        private void Transfer(Storage data,NativeArray<T> source,int start,int count)
        {
#if UNITY_EDITOR
            InspectTransfer?.Invoke(start);
#endif
            data.Buffer.SetData(source,start,start,count);
            owner.DirtyRanges++;
            owner.BytesUploaded+=(long)count*stride;
        }
    }
}
