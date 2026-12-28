#nullable enable
using System;
using Clock=System.Diagnostics.Stopwatch;
using Upload=Crossing.RidgeWalkerCompute.Upload;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using Completion=Crossing.RidgePlantSubmission.Completion;

namespace Crossing
{
    // Each page owns exclusive outputs and leases immutable input columns.
    // Writes require completion from the final camera and every observer.
    // Unity's queue depth bounds residency, never establishes completion.
    internal sealed class RidgeMetalFrame : IDisposable
    {
        internal interface InputLease : IDisposable { void Retire(); }
        internal event Action? ResetInputs;
        private readonly Completion method=RidgePlantSubmission.DeviceCompletion;
        private readonly Page?[] pages=new Page?[Math.Max(1,QualitySettings.maxQueuedFrames)+1];
        private Page? active,drawn;
        private RidgePresentationFrame lastDraw;
        internal bool Redraw { get; private set; }
        private RidgeMetalMaterials? materials;
        private int columns;
        private DuelView? activeReport;
        private ulong serial,session,sequence;
        private bool disposed,tailQueued,hasSequence;
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
        internal long TailMarkers,LateInvalidations,ResolvedReadbacks;
        internal long NativeMirrors,ReleasedMirrors,NativeRows,NativeDirtyRows;
        internal long DensePublishes,DenseExtraRows,DenseExtraBytes,DenseTrimmedBytes,SparsePublishes,StablePublishes;
        internal long DenseSplits,DenseInteriorBytes;
        internal long SharedPublishes,SharedInputBytes,InputSeeds;
        internal long MergedRanges,MergeExtraBytes,PatchDispatches,PatchRows,PatchIndexBytes,PatchCopyBytes;
        internal long PlanTicks,CopyTicks,SetDataTicks,PatchTicks,PatchObserved,PatchObservedTicks;
        internal long StagingMisses,AcquireTicks,PoseCalls,SweepCalls,PoseBytes,SweepBytes,PatchCompletedPages;
        internal void Dispatched() => active!.Dispatched();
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

        internal bool TryBegin(in RidgePresentationFrame sample,bool allowRedraw=false)
        {
            if (disposed) throw new ObjectDisposedException(nameof(RidgeMetalFrame));
            if (active!=null) throw new InvalidOperationException("Unfinished walker submission.");
            if (method==Completion.Unsupported || sample.Report==null || sample.Session<session ||
                (sample.Session==session && hasSequence && sample.Sequence<=sequence)) return false;
            if (session!=sample.Session) { Clear(); session=sample.Session; hasSequence=false; }
            int frame=CurrentFrame;
            // Consume the offer even on refusal. One additional read per
            // generated page bounds overlapping tails without growing a ring.
            var previous=drawn;
            var prior=lastDraw;
            drawn=null;
            lastDraw=default;
            for (int i=0;i<pages.Length;i++)
            {
                var page=pages[i];
                if (page!=null && !page.Released && !page.TryOpen(frame)) continue;
                if (page==null || page.Released) page=pages[i]=new Page(this,columns);
                return Begin(page,sample,false);
            }
            // Consumption counts outstanding readbacks independently, including
            // out-of-order callbacks. Its single fence cannot prove two tails.
            if (allowRedraw && method==Completion.Readback && previous!=null &&
                sample.Follows(prior) && ReferenceEquals(sample.Report,prior.Report) &&
                sample.Report.IsPublished && sample.Delta==0 && sample.Seconds==prior.Seconds &&
                previous.TryRedraw(frame)) return Begin(previous,sample,true);
            Busy++;
            return false;
        }

        private bool Begin(Page page,in RidgePresentationFrame sample,bool redraw)
        {
            active=page;
            Redraw=redraw;
            activeReport=sample.Report;
            sequence=sample.Sequence;
            hasSequence=true;
            serial++;
            return true;
        }

        // Only a complete set of generated bins, after every lens submitted,
        // can be offered to the immediately following presentation.
        internal void Drawn(in RidgePresentationFrame sample)
        {
            if (active==null || sequence!=sample.Sequence || session!=sample.Session ||
                !ReferenceEquals(activeReport,sample.Report)) throw new InvalidOperationException("Stale walker draw.");
            if (Redraw) return;
            drawn=active;
            lastDraw=sample;
        }

        internal bool Claim(in RidgePresentationFrame sample,ref ulong written,out IDisposable?[] storage,bool readOnly=false)
        {
            storage=null!;
            if (active==null || readOnly!=Redraw || session!=sample.Session || sequence!=sample.Sequence ||
                !ReferenceEquals(activeReport,sample.Report) || written==serial) return false;
            written=serial;
            storage=active.Storage;
            return true;
        }

        internal void Bind(GraphicsBuffer buffer)
        {
            if (Redraw) throw new InvalidOperationException("Read-only walker page.");
            active!.Source=buffer;
        }

        // All lenses and families submitted on a page borrow one set. Record
        // it before dispatch so an interrupted submission is also covered.
        internal RidgeMetalMaterials BorrowMaterials()
        {
            var page=active ?? throw new InvalidOperationException("No active walker submission.");
            if (Redraw) return page.Materials!;
            return page.Materials=materials ??= new RidgeMetalMaterials();
        }

        internal Action<bool> HoldReadback()
        {
            var page=active ?? throw new InvalidOperationException("No active walker submission.");
            return page.Hold();
        }

        internal void End()
        {
            var page=active ?? throw new InvalidOperationException("No active walker submission.");
            active=null;
            Redraw=false;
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
            drawn=null;
            lastDraw=default;
            ResetInputs?.Invoke();
            // Owner disposal spans all pages. Each material set must wait
            // only for its own borrowers, including any already retiring
            // after a fault. A stalled older set cannot pin later cuts.
            var held=materials;
            materials=null;
            int pending=1,borrowers=1;
            void Done() { if (--pending==0) release?.Invoke(); }
            void Drop() { if (--borrowers==0) held!.Dispose(); }
            foreach (var page in pages)
            {
                if (page==null || page.Released) continue;
                if (held!=null && page.Materials==held) { borrowers++; page.OnReleased+=Drop; }
                if (release!=null) { pending++; page.OnReleased+=Done; }
                page.Retire();
            }
            if (held!=null) Drop();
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

        // A later failed disposer must never retry a successful shared
        // lease. The page and its charge survive until every column releases.
        internal static void ReleaseColumns(IDisposable?[] storage)
        {
            for(int i=0;i<storage.Length;i++)
            {
                storage[i]?.Dispose();
                storage[i]=null;
            }
        }

        private sealed class Page
        {
            private readonly RidgeMetalFrame owner;
            internal readonly RidgePlantSubmission.Consumption Readers;
            private bool signalled;
            internal readonly IDisposable?[] Storage;
            internal RidgeMetalMaterials? Materials;
            internal GraphicsBuffer? Source;
            internal int? Frame;
            internal bool Retiring,Released;
            internal Action? OnReleased;
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            private int patches;
            private long issued;
            internal void Dispatched()
            {
                if (patches++==0) issued=Clock.GetTimestamp();
            }

            // CPU delay to observed final camera completion includes
            // queueing and polling. This is not a GPU kernel timer.
            private void Observe()
            {
                if (patches==0) return;
                owner.PatchObserved+=patches;
                owner.PatchCompletedPages++;
                owner.PatchObservedTicks+=Clock.GetTimestamp()-issued;
                patches=0;
            }
#endif

            internal Page(RidgeMetalFrame owner,int columns)
            {
                this.owner=owner;
                Storage=new IDisposable?[columns];
                Readers=new RidgePlantSubmission.Consumption(kind=>{
                    if(kind==Completion.Fence) owner.Fences++;
                    else owner.Readbacks++;
                },()=>{
                    // Faults can arrive before this page is next polled.
                    // Quarantine its inputs immediately, including aliases.
                    owner.Errors++;
                    foreach (var item in Storage) if (item is InputLease lease) lease.Retire();
                });
            }

            internal bool TryOpen(int frame)
            {
                if (Retiring || Frame==frame) return false;
                // A missed frame tail or a late context still needs proof.
                if (Source!=null && !signalled) Signal();
                if (Readers.Retired) { Retire(); return false; }
                if (!Readers.Complete) return false;
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                Observe();
#endif
                for (int i=0;i<Storage.Length;i++)
                    if (Storage[i] is InputLease lease)
                    {
                        Storage[i]=null;
                        lease.Dispose();
                    }
                signalled=false;
                Frame=null;
                Materials=null;
                Source=null;
                return true;
            }

            // Preserve every column and its input lease. Re-arm only the
            // camera tail, never the allocation or any prior reader's proof.
            internal bool TryRedraw(int frame)
            {
                if (Retiring || Released || Readers.Retired || Readers.Pending==0 || !signalled ||
                    !Frame.HasValue || Frame.Value>=frame || Source==null || Materials==null ||
                    Materials!=owner.materials) return false;
                Frame=frame;
                signalled=false;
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
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                if (patches!=0 && !queued && Readers.Complete) Observe();
#endif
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
                foreach (var column in Storage) if (column is InputLease lease) lease.Retire();
                // Only an already completed marker after the final camera
                // permits immediate release. A failed marker requires recovery.
                bool queued=Frame==owner.CurrentFrame;
                bool seal=Source!=null && (queued || !signalled || !Readers.Complete);
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                if (!seal && Readers.Complete) Observe();
#endif
                Readers.Retire(seal ? Source : null,queued,Release);
            }

            private void Release()
            {
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                Observe();
#endif
                ReleaseColumns(Storage);
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                if(!Released) owner.ResolvedReadbacks+=Readers.Resolved;
#endif
                Materials=null;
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
        private Resident?[]? pool;
        private Resident? recent;
        private readonly RidgeWalkerCompute? compute;
        private NativeArray<T> changedRows;
        private NativeArray<uint> changedSlots;

        internal RidgeMetalTable(RidgeMetalFrame owner,GraphicsBuffer.Target target=GraphicsBuffer.Target.Structured,
            RidgeWalkerCompute? compute=null)
        {
            this.owner=owner;
            this.target=target;
            this.compute=compute;
            column=owner.Register();
        }

        private readonly struct UploadRange
        {
            internal readonly int Start,Length;
            internal UploadRange(int start,int length) { Start=start; Length=length; }
        }

        // One entry per live physical input, bounded by output-page depth.
        // Reusing an exact match is read-only. A changed generation can
        // write only a warm idle mirror or a new one. A cut detaches both.
        private sealed class Resident : RidgeMetalFrame.InputLease
        {
            internal readonly Storage Data;
            internal int Readers;
            internal ulong Sequence;
            internal bool Retired;
            internal Resident(Storage data) => Data=data;

            public void Retire()
            {
                if (Retired) return;
                Retired=true;
                if (Readers==0) Data.Dispose();
            }

            public void Dispose()
            {
                if (Readers==0) throw new InvalidOperationException("Duplicate walker input release.");
                if (Readers==1 && Retired) Data.Dispose();
                Readers--;
            }
        }

        private void Reset()
        {
            recent=null;
            if (changedRows.IsCreated) changedRows.Dispose();
            if (changedSlots.IsCreated) changedSlots.Dispose();
            if (pool==null) return;
            foreach (var item in pool) item?.Retire();
            Array.Clear(pool,0,pool.Length);
        }

        // Each physical input owns its CPU mirror and dirty plan.
        private sealed class Storage : IDisposable
        {
            internal readonly GraphicsBuffer Buffer;
            internal NativeArray<T> Prior;
            internal NativeBitArray Dirty;
            internal NativeList<UploadRange> Ranges;
            internal int Valid;
            internal GraphicsBuffer? Patches,Slots;
            internal bool Submitted;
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
                Patches?.Dispose();
                Patches=null;
                Slots?.Dispose();
                Slots=null;
                Buffer.Dispose();
            }
        }

        internal bool TryUpload(NativeArray<T> rows,int count,in RidgePresentationFrame sample,out GraphicsBuffer buffer)
        {
            buffer=null!;
            return rows.IsCreated && count<=rows.Length && Prepare(rows,count,sample,out buffer);
        }

        // A fresh output page takes an input lease even on an idle resident.
        // A read-only redraw already holds the lease through both tails.
        internal bool TryRetain(int count,in RidgePresentationFrame sample,out GraphicsBuffer buffer)
        {
            buffer=null!;
            var input=recent;
            if (input==null || input.Retired || input.Sequence+1!=sample.Sequence || input.Data.Valid!=count ||
                !owner.Claim(sample,ref written,out var storage,owner.Redraw)) return false;
            if (owner.Redraw)
            {
                if (storage[column]!=input || input.Readers==0 || !input.Data.Buffer.IsValid()) return false;
            }
            else
            {
                storage[column]?.Dispose();
                storage[column]=input;
            }
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            Stable(count,input.Readers!=0);
#endif
            if (!owner.Redraw)
            {
                input.Readers++;
                owner.Bind(input.Data.Buffer);
            }
            input.Sequence=sample.Sequence;
            buffer=input.Data.Buffer;
            return true;
        }

#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
        private void Stable(int count,bool shared)
        {
            owner.NativeRows+=count;
            owner.StablePublishes++;
            if (!shared) return;
            owner.SharedPublishes++;
            owner.SharedInputBytes+=(long)count*stride;
        }
#endif

        // GPU-only outputs have no CPU mirror and are never seeded with
        // visible indices or indirect commands by the upload path.
        internal bool TryOutput(int count,in RidgePresentationFrame sample,out GraphicsBuffer buffer) =>
            Prepare(default,count,sample,out buffer);

        internal bool TryReadOutput(int count,in RidgePresentationFrame sample,out GraphicsBuffer buffer)
        {
            buffer=null!;
            if (!owner.Claim(sample,ref written,out var storage,true) || storage[column] is not Storage output ||
                output.Valid!=count || !output.Buffer.IsValid()) return false;
            buffer=output.Buffer;
            return true;
        }

        internal static bool Fits(int count,int stride,long bytes) =>
            count>0 && stride>0 && stride%sizeof(uint)==0 && (long)count*stride<=Math.Min(bytes,int.MaxValue);

        private bool Prepare(NativeArray<T> rows,int count,in RidgePresentationFrame sample,out GraphicsBuffer buffer)
        {
            buffer=null!;
            if (!Fits(count,stride,SystemInfo.maxGraphicsBufferSize) ||
                !owner.Claim(sample,ref written,out var storage)) return false;
            try
            {
                if (rows.IsCreated)
                {
                    if (pool==null)
                    {
                        pool=new Resident?[owner.Depth];
                        owner.ResetInputs+=Reset;
                    }
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                    long acquire=Clock.GetTimestamp();
#endif
                    var input=Acquire(rows,count,sample.Sequence);
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                    owner.AcquireTicks+=Clock.GetTimestamp()-acquire;
#endif
                    if (input==null) return false;
                    storage[column]?.Dispose(); // only a former output can remain
                    storage[column]=input;
                    if (input.Readers++==0)
                    {
                        input.Data.Submitted=false;
                        try { Publish(input.Data,rows,count); }
                        catch
                        {
                            // A failed dispatch might have reached the queue.
                            // Keep every associated buffer pinned to its proof.
                            input.Retire();
                            if (input.Data.Submitted) owner.Bind(input.Data.Buffer);
                            else { storage[column]=null; input.Dispose(); }
                            throw;
                        }
                    }
                    input.Sequence=sample.Sequence;
                    recent=input;
                    buffer=input.Data.Buffer;
                }
                else
                {
                    var output=(Storage?)storage[column];
                    if (output==null || output.Buffer.count<count)
                    {
                        var fresh=new Storage(owner,target,count,stride,false);
                        storage[column]=fresh;
                        output?.Dispose();
                        output=fresh;
                    }
                    output.Valid=count;
                    buffer=output.Buffer;
                }
                owner.Bind(buffer);
                return true;
            }
            catch (Exception issue) when (issue is OutOfMemoryException or UnityException or ArgumentException)
            {
                return false;
            }
        }

        private Resident? Acquire(NativeArray<T> rows,int count,ulong sequence)
        {
            var last=recent;
            // Exact row bytes include current, interpolation, previous pose,
            // motion validity and cut zeros. Never alias a different prefix.
            // A busy page can skip a submission. The new sample has already
            // rebuilt its motion history. Cuts detach the resident in Reset.
            if (last!=null && !last.Retired && last.Readers>0 && sequence>last.Sequence &&
                last.Data.Valid==count && MemoryMarshal.AsBytes(rows.AsReadOnlySpan().Slice(0,count))
                    .SequenceEqual(MemoryMarshal.AsBytes(last.Data.Prior.AsReadOnlySpan().Slice(0,count))))
            {
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                Stable(count,true);
#endif
                return last;
            }

            int idle=-1,spare=-1;
            var slots=pool!;
            for (int i=0;i<slots.Length;i++)
            {
                var item=slots[i];
                if (item==null || item.Retired) { spare=i; continue; }
                if (item.Readers!=0) continue;
                if (item.Data.Buffer.count<count) { spare=i; continue; }
                if (idle<0 || item.Sequence>slots[idle]!.Sequence) idle=i;
            }
            // A failed GPU marker quarantines its storage through terminal
            // proof. Refuse without waiting if no reusable slot remains.
            if (idle<0 && spare<0) return null;
            if (idle<0)
            {
                idle=spare;
                var seed=new Resident(new Storage(owner,target,count,stride,true));
                slots[idle]?.Retire();
                slots[idle]=seed;
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                owner.InputSeeds++;
#endif
            }
            return slots[idle];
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

        // Compare merging adjacent transfers with gathering exact edits.
        // Both paths use the physical mirror's dirty mask and coalesce only
        // inside the live prefix. A retired suffix remains a separate clear.
        // Provisional crossover for the matched Direct/Merge/Scatter
        // comparison, expressed in transfer bytes per SetData call.
        private const int CallBytes=4096;

        private int Merge(Storage data)
        {
            var ranges=data.Ranges;
            int used=1,extra=0;
            var current=ranges[0];
            for (int i=1;i<ranges.Length;i++)
            {
                var next=ranges[i];
                int gap=next.Start-current.Start-current.Length;
                if (gap*stride<=CallBytes)
                {
                    extra+=gap;
                    current=new UploadRange(current.Start,next.Start+next.Length-current.Start);
                    continue;
                }
                ranges[used-1]=current;
                current=next;
                used++;
            }
            ranges[used-1]=current;
            ranges.ResizeUninitialized(used);
            return extra;
        }

        // CPU scratch can be reused immediately after SetData. GPU patch
        // sources live on the same lease as their destination through the
        // final reader. Growth happens only on an exclusive page.
        private bool Stage(Storage data,int changed)
        {
            int n=Math.Min(data.Buffer.count,Mathf.NextPowerOfTwo(changed));
            try
            {
                if (!changedRows.IsCreated || changedRows.Length<changed)
                {
                    if (changedRows.IsCreated) changedRows.Dispose();
                    changedRows=new NativeArray<T>(n,Allocator.Persistent,NativeArrayOptions.UninitializedMemory);
                }
                if (!changedSlots.IsCreated || changedSlots.Length<changed)
                {
                    if (changedSlots.IsCreated) changedSlots.Dispose();
                    changedSlots=new NativeArray<uint>(n,Allocator.Persistent,NativeArrayOptions.UninitializedMemory);
                }
                if (data.Patches==null || data.Patches.count<changed)
                {
                    data.Patches?.Dispose();
                    data.Patches=null;
                    data.Patches=new GraphicsBuffer(GraphicsBuffer.Target.Structured,n,stride);
                }
                if (data.Slots==null || data.Slots.count<changed)
                {
                    data.Slots?.Dispose();
                    data.Slots=null;
                    data.Slots=new GraphicsBuffer(GraphicsBuffer.Target.Structured,n,sizeof(uint));
                }
                if (data.Patches.IsValid() && data.Slots.IsValid()) return true;
            }
            catch (Exception issue) when (issue is OutOfMemoryException or UnityException or ArgumentException) { }
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            owner.StagingMisses++;
#endif
            return false;
        }

        private void Gather(Storage data,NativeArray<T> rows,int count,int changed)
        {
            var from=rows.AsReadOnlySpan();
            var prior=data.Prior.AsSpan();
            var payload=changedRows.AsSpan();
            var slots=changedSlots.AsSpan();
            int n=0;
            for (int start=0;start<count;start+=WordBits)
            {
                int length=Math.Min(WordBits,count-start);
                ulong bits=data.Dirty.GetBits(start,length);
                for (int bit=0;bits!=0;bit++,bits>>=1)
                {
                    if ((bits&1)==0) continue;
                    int slot=start+bit;
                    slots[n]=(uint)slot;
                    payload[n++]=prior[slot]=from[slot];
                }
            }
            if (n!=changed) throw new InvalidOperationException("Invalid walker patch membership.");
        }

        private void Publish(Storage data,NativeArray<T> rows,int count)
        {
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            long stamp=Clock.GetTimestamp(), calls=owner.DirtyRanges, bytes=owner.BytesUploaded;
#endif
            int changed=Plan(data,rows,count,stride,out int interior);
            var ranges=data.Ranges;
            int original=ranges.Length;
            bool dense=interior>0 || original==1 && (changed==count || ranges[0].Length>changed);
            var mode=compute?.Strategy ?? Upload.Direct;
            int extra=0,edges=0;
            if (dense)
            {
                int transferred=ranges[0].Length+(interior>0 ? ranges[1].Length : 0);
                extra=transferred-changed;
                edges=count-transferred-interior;
            }
            else if (original>1 && mode!=Upload.Direct) extra=Merge(data);
            // Two staged uploads, index words and one dispatch must cost
            // less than the redundant bytes and calls they replace.
            bool patch=mode==Upload.Scatter && changed>0 && changed<count &&
                (long)extra*stride+(long)ranges.Length*CallBytes >
                    (long)changed*sizeof(uint)+3L*CallBytes && Stage(data,changed);
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            owner.PlanTicks+=Clock.GetTimestamp()-stamp;
            stamp=Clock.GetTimestamp();
#endif
            if (patch)
            {
                Gather(data,rows,count,changed);
                owner.BytesCopied+=(long)changed*stride;
            }
            else
            {
                for (int i=0;i<ranges.Length;i++)
                {
                    var range=ranges[i];
                    NativeArray<T>.Copy(rows,range.Start,data.Prior,range.Start,range.Length);
                    owner.BytesCopied+=(long)range.Length*stride;
                }
            }
            if (count<data.Valid) data.Prior.AsSpan().Slice(count,data.Valid-count).Clear();
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            owner.CopyTicks+=Clock.GetTimestamp()-stamp;
            stamp=Clock.GetTimestamp();
#endif
            if (count<data.Valid) Transfer(data,data.Prior,count,data.Valid-count);
            if (patch)
            {
                data.Patches!.SetData(changedRows,0,0,changed);
                data.Slots!.SetData(changedSlots,0,0,changed);
                owner.DirtyRanges+=2;
                owner.BytesUploaded+=(long)changed*(stride+sizeof(uint));
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                owner.SetDataTicks+=Clock.GetTimestamp()-stamp;
                stamp=Clock.GetTimestamp();
#endif
                data.Submitted=true;
                compute!.Patch(data.Buffer,data.Patches,data.Slots,changed,count);
#if UNITY_EDITOR
                InspectPatch?.Invoke();
#endif
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                owner.PatchTicks+=Clock.GetTimestamp()-stamp;
                owner.Dispatched();
                owner.PatchDispatches++;
                owner.PatchRows+=changed;
                owner.PatchIndexBytes+=(long)changed*sizeof(uint);
                owner.PatchCopyBytes+=(long)changed*(stride+sizeof(uint));
#endif
            }
            else
            {
                for (int i=0;i<ranges.Length;i++)
                {
                    var range=ranges[i];
                    Transfer(data,rows,range.Start,range.Length);
                }
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                owner.SetDataTicks+=Clock.GetTimestamp()-stamp;
                if (!dense)
                {
                    owner.MergedRanges+=original-ranges.Length;
                    owner.MergeExtraBytes+=(long)extra*stride;
                }
#endif
            }
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            if (typeof(T)==typeof(RidgeMetalPose))
            {
                owner.PoseCalls+=owner.DirtyRanges-calls;
                owner.PoseBytes+=owner.BytesUploaded-bytes;
            }
            else if (typeof(T)==typeof(RidgeWalkerCompute.Input))
            {
                owner.SweepCalls+=owner.DirtyRanges-calls;
                owner.SweepBytes+=owner.BytesUploaded-bytes;
            }
            owner.NativeRows+=count;
            owner.NativeDirtyRows+=changed;
            if (dense && !patch)
            {
                if (interior>0)
                {
                    owner.DenseSplits++;
                    owner.DenseInteriorBytes+=(long)interior*stride;
                }
                owner.DensePublishes++;
                owner.DenseExtraRows+=extra;
                owner.DenseExtraBytes+=(long)extra*stride;
                owner.DenseTrimmedBytes+=(long)edges*stride;
            }
            else if (changed!=0 || count<data.Valid) owner.SparsePublishes++;
            else owner.StablePublishes++;
#endif
            data.Valid=count;
        }

#if UNITY_EDITOR
        internal Action<int>? InspectTransfer;
        internal Action? InspectPatch;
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
