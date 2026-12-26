#nullable enable
using System;
using System.Runtime.InteropServices;
using Unity.Collections;
using UnityEngine;

namespace Crossing.Editor
{
    public sealed class RidgeMetalTableTests
    {
        private static void Check(bool pass,string issue)
        {
            if (!pass) throw new InvalidOperationException(issue);
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void BufferBounds()
        {
            const int size=sizeof(uint);
            Check(RidgeMetalTable<uint>.Fits(2,size,2*size) &&
                !RidgeMetalTable<uint>.Fits(3,size,2*size) &&
                !RidgeMetalTable<uint>.Fits(2,size,2*size-1) &&
                !RidgeMetalTable<uint>.Fits(int.MaxValue,size,long.MaxValue) &&
                !RidgeMetalTable<uint>.Fits(0,size,2*size) &&
                !RidgeMetalTable<uint>.Fits(1,size-1,2*size),"Invalid Metal range admitted.");
        }

        private static void CheckRows(GraphicsBuffer buffer,params uint[] expected) =>
            CheckRows(buffer,expected.AsSpan());

        private static void CheckRows(GraphicsBuffer buffer,ReadOnlySpan<uint> expected)
        {
            var actual=new uint[expected.Length];
            buffer.GetData(actual,0,0,actual.Length);
            for (int i=0;i<expected.Length;i++)
                Check(actual[i]==expected[i],"Wrong walker row at "+i);
        }

        private static RidgePresentationFrame Sample(ulong sequence,ulong session=1) =>
            new(new DuelView(),sequence,session,0,0);

        private static void Transfers()
        {
            using var owner=new RidgeMetalFrame();
            var input=new RidgeMetalTable<uint>(owner);
            var output=new RidgeMetalTable<uint>(owner);
            var commands=new RidgeMetalTable<GraphicsBuffer.IndirectDrawIndexedArgs>(
                owner,GraphicsBuffer.Target.Structured|GraphicsBuffer.Target.IndirectArguments);
            using var rows=new NativeArray<uint>(new uint[]{1,2,3,4,5},Allocator.Temp);
            const ulong session=7;
            ulong sequence=0;
            GraphicsBuffer Publish(int count,int changed,int cleared,int ranges)
            {
                long bytes=owner.BytesUploaded,copied=owner.BytesCopied,writes=owner.DirtyRanges;
                var sample=Sample(++sequence,session);
                Check(owner.TryBegin(sample),"Completed page was not reusable.");
                Check(!input.TryUpload(default,count,sample,out _) &&
                    !input.TryUpload(rows,count,Sample(sequence,session+1),out _) &&
                    !input.TryUpload(rows,count,Sample(sequence,session),out _) &&
                    !input.TryUpload(rows,count,new RidgePresentationFrame(sample.Report,sequence-1,session,0,0),out _) &&
                    !input.TryUpload(rows,rows.Length+1,sample,out _),"Foreign session or short source admitted.");
                Check(input.TryUpload(rows,count,sample,out var buffer),"Walker upload failed.");
                Check(!input.TryUpload(rows,count,sample,out _),"The same active slot was overwritten.");
                Check(output.TryOutput(count,sample,out var visible) && visible!=buffer &&
                    commands.TryOutput(1,sample,out var args) && args.stride==GraphicsBuffer.IndirectDrawIndexedArgs.size,
                    "GPU output storage aliased an input or changed its layout.");
                Check(owner.BytesUploaded-bytes==(changed+cleared)*sizeof(uint) &&
                    owner.BytesCopied-copied==changed*sizeof(uint) && owner.DirtyRanges-writes==ranges,
                    "Transfer counters included unchanged slots or GPU-produced outputs.");
                CheckRows(buffer,rows.AsReadOnlySpan().Slice(0,count));
                owner.CompleteInspection();
                owner.End();
                Check(!input.TryUpload(rows,count,sample,out _) && !owner.TryBegin(sample),
                    "A stale report was replayed after submission.");
                return buffer;
            }
            var original=Publish(rows.Length,rows.Length,0,1);
            Check(Publish(rows.Length,0,0,0)==original,"Stable data replaced a resident buffer.");
            var edit=rows.AsSpan();
            edit[0]=7;
            edit[2]=11;
            edit[3]=9;
            Publish(rows.Length,rows.Length-1,0,1);
            Check(owner.DenseExtraRows==1 && owner.DenseExtraBytes==sizeof(uint) &&
                owner.DenseTrimmedBytes==sizeof(uint),"Dense transfer included its clean suffix or missed the gap.");
            Publish(1,0,rows.Length-1,1);
            CheckRows(original,7,0,0,0,0);
            Publish(rows.Length,rows.Length-1,0,1);
            Check(owner.TryBegin(Sample(0,session+1)) && !original.IsValid(),"A viewer cut inherited another session's buffer.");
            Check(!input.TryUpload(rows,1,Sample(0,session),out _),"A late writer entered the new viewer.");
            owner.End();
            Check(!owner.TryBegin(Sample(++sequence,session)),"A stale session replaced the new viewer.");
            Check(owner.Pending==0,"Empty frame acquired a GPU reader.");
        }

        private static void NativeRangePlan()
        {
            using var owner=new RidgeMetalFrame();
            var input=new RidgeMetalTable<uint>(owner);
            const int word=sizeof(ulong)*8, length=2*word+1;
            using var rows=new NativeArray<uint>(length,Allocator.Temp);
            var edit=rows.AsSpan();
            edit.Fill(1);
            ulong sequence=0;

            GraphicsBuffer Publish(int count,int dirty,int ranges)
            {
                long prior=owner.NativeDirtyRows,writes=owner.DirtyRanges;
                var sample=Sample(++sequence);
                Check(owner.TryBegin(sample),"No native range page.");
                Check(input.TryUpload(rows,count,sample,out var buffer),"Native range upload failed.");
                Check(owner.NativeDirtyRows-prior==dirty && owner.DirtyRanges-writes==ranges,
                    "Dirty rows or contiguous ranges disagree with the edits.");
                CheckRows(buffer,rows.AsReadOnlySpan().Slice(0,count));
                owner.CompleteInspection();
                owner.End();
                return buffer;
            }

            var small=Publish(1,1,1);
            var grown=Publish(length,length,1);
            Check(!small.IsValid() && owner.NativeMirrors==2 && owner.ReleasedMirrors==1,
                "Growth inherited a previous mirror or leaked the smaller page.");
            for (int i=0;i<length;i+=2) edit[i]++;
            int alternating=(length+1)/2;
            Publish(length,alternating,1);
            Check(owner.DenseExtraRows==length-alternating,"Dense publication obscured the true edit count.");
            for (int i=0;i<length-1;i+=2) edit[i]++;
            Publish(length,alternating-1,alternating-1);
            for (int i=word-1;i<=word+1;i++) edit[i]++;
            Publish(length,3,1);
            Publish(length,0,0);
            Check(owner.DensePublishes==3 && owner.SparsePublishes==2 && owner.StablePublishes==1,
                "Dense, sparse and unchanged publications were not distinguished.");

            edit[0]++;
            edit[length-1]++;
            input.InspectTransfer=start=>{
                if (start==length-1) throw new ArgumentException("Injected partial upload.");
            };
            var partial=Sample(++sequence);
            Check(owner.TryBegin(partial) && !input.TryUpload(rows,length,partial,out _) &&
                !grown.IsValid() && owner.ReleasedMirrors==2,"A partial upload survived rejection.");
            owner.End();
            input.InspectTransfer=null;
            Publish(length,length,1);
            Publish(length-1,0,1);
            for (int i=0;i<length-1;i+=2) edit[i]++;
            Publish(length-1,word,1);
            Check(owner.DenseExtraRows==length-alternating+word-1 && owner.DenseTrimmedBytes==sizeof(uint),
                "Half-density edits did not coalesce to their dirty endpoints.");
            // Grow into the last slot, then leave both ends untouched. Read
            // back the whole prefix to catch a clean middle slot overwritten
            // with a shifted source, or a clipped dirty boundary.
            Publish(length,1,1);
            for (int i=1;i<=word;i++) edit[i]++;
            edit[word+2]++;
            long before=owner.BytesUploaded;
            Publish(length,word+1,1);
            Check(owner.BytesUploaded-before==(word+2)*sizeof(uint) &&
                owner.DenseTrimmedBytes==(1+length-(word+2))*sizeof(uint),
                "A split dense transfer recopied the clean ends.");
            Publish(length,0,0);
            owner.Dispose();
            Check(owner.NativeMirrors==owner.ReleasedMirrors,"Unreleased native mirror after recovery.");
        }

        private static void DensePoses()
        {
            using var owner=new RidgeMetalFrame();
            var input=new RidgeMetalTable<RidgeMetalPose>(owner);
            const int word=sizeof(ulong)*8, count=6*word, hole=2*word+3, stride=RidgeMetalPose.Bytes;
            using var rows=new NativeArray<RidgeMetalPose>(count,Allocator.Temp);
            var actual=new RidgeMetalPose[count];
            ulong sequence=0;

            // Tag rows uniquely. Preserve the first and last slots and up
            // to two interior gaps, deliberately misaligned to mask words.
            void Edit(int length,bool earlier=false)
            {
                var words=MemoryMarshal.Cast<RidgeMetalPose,float>(rows.AsSpan());
                for (int i=1;i<count-1;i++)
                {
                    if (i>=hole && i<hole+length || earlier && i>=3 && i<3+word) continue;
                    words[i*(stride/sizeof(float))]+=i+1;
                }
            }

            GraphicsBuffer Publish(int changed,int transferred,int ranges)
            {
                long dirty=owner.NativeDirtyRows, bytes=owner.BytesUploaded, writes=owner.DirtyRanges;
                var sample=Sample(++sequence);
                Check(owner.TryBegin(sample),"No pose page.");
                Check(input.TryUpload(rows,count,sample,out var buffer),"Pose upload failed.");
                Check(owner.NativeDirtyRows-dirty==changed && owner.BytesUploaded-bytes==transferred*stride &&
                    owner.DirtyRanges-writes==ranges,"Incorrect dense pose volume or transfer count.");
                buffer.GetData(actual);
                Check(MemoryMarshal.AsBytes(rows.AsReadOnlySpan()).SequenceEqual(MemoryMarshal.AsBytes(actual.AsSpan())),
                    "Dense pose transfer shifted or lost a slot.");
                owner.CompleteInspection();
                owner.End();
                return buffer;
            }

            Edit(0);
            var original=Publish(count,count,1);
            Edit(word+1,true);
            Publish(count-2-word-(word+1),count-2-(word+1),2);
            Check(owner.DenseSplits==1 && owner.DenseInteriorBytes==(word+1)*stride &&
                owner.DenseTrimmedBytes==2*stride && owner.DenseExtraRows==word && owner.DenseExtraBytes==word*stride,
                "The largest clean interior was missed or double counted.");
            Check(Publish(0,0,0)==original,"A stable pose mirror was replaced.");
            Edit(word-1);
            Publish(count-2-(word-1),count-2,1);
            Edit(word);
            Publish(count-2-word,count-2-word,2);
            Check(owner.DenseSplits==2 && owner.DenseInteriorBytes==(2*word+1)*stride,
                "The clean-word boundary changed.");
            Edit(word);
            input.InspectTransfer=start=>{
                if (start==hole+word) throw new ArgumentException("Injected second pose range failure.");
            };
            var partial=Sample(++sequence);
            Check(owner.TryBegin(partial) && !input.TryUpload(rows,count,partial,out _) && !original.IsValid(),
                "A partial dense pose page survived a failed second transfer.");
            owner.End();
            input.InspectTransfer=null;
            Publish(count,count,1);
            Publish(0,0,0);
        }

        private static void SharedInputs()
        {
            using var owner=new RidgeMetalFrame();
            var table=new RidgeMetalTable<uint>(owner);
            var output=new RidgeMetalTable<uint>(owner);
            using var rows=new NativeArray<uint>(new uint[]{1,2,3},Allocator.Temp);
            ulong sequence=0;
            (GraphicsBuffer Input,GraphicsBuffer Output,Action<bool>? Finish) Submit(bool hold,ulong session=1)
            {
                var sample=Sample(++sequence,session);
                Check(owner.TryBegin(sample),"No input lease.");
                Check(table.TryUpload(rows,rows.Length,sample,out var data),"Missing shared input.");
                Check(output.TryOutput(rows.Length,sample,out var target),"Missing exclusive output.");
                CheckRows(data,rows.AsReadOnlySpan());
                var finish=hold ? owner.HoldReadback() : null;
                owner.CompleteInspection();
                owner.End();
                return (data,target,finish);
            }

            var first=Submit(true);
            long bytes=owner.BytesUploaded;
            var second=Submit(true);
            Check(first.Input==second.Input && first.Output!=second.Output && owner.BytesUploaded==bytes &&
                owner.SharedPublishes==1 && owner.SharedInputBytes==bytes && owner.InputSeeds==1,
                "A held input was recopied or shared writable outputs.");
            first.Finish!(false);
            rows.AsSpan()[0]++;
            var changed=Submit(false);
            Check(changed.Input!=second.Input && owner.InputSeeds==2,"A live input was overwritten.");
            CheckRows(second.Input,1,2,3);
            bytes=owner.BytesUploaded;
            rows.AsSpan()[1]++;
            Check(Submit(false).Input==changed.Input && owner.BytesUploaded-bytes==sizeof(uint),
                "Changing one warm slot reseeded the column.");
            owner.Clear();
            Check(!changed.Input.IsValid() && second.Input.IsValid(),"A cut retired a live input early.");
            Check(Submit(false,2).Input!=second.Input,"A new viewer inherited the earlier page.");
            second.Finish!(false);
            Check(!second.Input.IsValid() && owner.Pending==0 && owner.Waits==0,"Input lease was not retired.");

            foreach (Gap change in Enum.GetValues(typeof(Gap))) BusyInputGap(change);
        }

        private enum Gap { Identical,Current,Previous,Shorter,Viewer,Failed }

        // Keep one lease per output page. A skipped draw may share exact
        // read-only pose bytes across the gap, including the previous pose.
        // Revisit this small Metal control if the pose layout or lease owner changes.
        private static void BusyInputGap(Gap change)
        {
            static RidgeMetalPose Pose(float current,float previous)
            {
                var world=Matrix4x4.identity;
                var prior=Matrix4x4.identity;
                world.m03=current;
                prior.m03=previous;
                return new RidgeMetalPose(world,0,0,0,0,default,default,default,
                    prior,default,default,default,default,default,default,default,false,out _);
            }

            using var owner=new RidgeMetalFrame();
            var poses=new RidgeMetalTable<RidgeMetalPose>(owner);
            var visible=new RidgeMetalTable<uint>(owner);
            var original=new[]{Pose(1,1),Pose(1,1)};
            using var rows=new NativeArray<RidgeMetalPose>(original,Allocator.Temp);
            var read=new RidgeMetalPose[rows.Length];
            ulong sequence=0;
            Action<bool>? failure=null;
            (GraphicsBuffer Input,GraphicsBuffer Output,Action<bool> Finish) Submit(int count,ulong session=1)
            {
                var sample=Sample(++sequence,session);
                Check(owner.TryBegin(sample),"No free output after a reader finished.");
                Check(poses.TryUpload(rows,count,sample,out var input),"Pose lease refused.");
                Check(visible.TryOutput(count,sample,out var output),"Visibility allocation failed.");
                input.GetData(read,0,0,count);
                Check(MemoryMarshal.AsBytes(rows.AsReadOnlySpan().Slice(0,count))
                    .SequenceEqual(MemoryMarshal.AsBytes(read.AsSpan(0,count))),"Incorrect pose bytes after gap.");
                var finish=owner.HoldReadback();
                if (change==Gap.Failed && sequence==(ulong)owner.Depth) failure=owner.HoldReadback();
                owner.CompleteInspection();
                owner.End();
                return (input,output,finish);
            }

            var held=new (GraphicsBuffer Input,GraphicsBuffer Output,Action<bool> Finish)[owner.Depth];
            for (int i=0;i<held.Length;i++) held[i]=Submit(rows.Length);
            var old=held[held.Length-1].Input;
            Check(owner.SharedPublishes==held.Length-1 && !owner.TryBegin(Sample(++sequence)) &&
                owner.Busy==1 && owner.Waits==0,"Expected a nonblocking gap with every output held.");
            long bytes=owner.BytesUploaded,shared=owner.SharedPublishes;
            failure?.Invoke(true); // Poison the last lease while the first page can still reopen.
            held[0].Finish(false);
            float next=BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(1f)+1);
            if (change==Gap.Current) rows.AsSpan()[1]=Pose(next,1);
            if (change==Gap.Previous) rows.AsSpan()[1]=Pose(1,next);
            var resumed=Submit(change==Gap.Shorter ? rows.Length-1 : rows.Length,change==Gap.Viewer ? 2UL : 1UL);
            bool same=change==Gap.Identical;
            Check((resumed.Input==old)==same && owner.SharedPublishes==shared+(same ? 1 : 0) &&
                (owner.BytesUploaded==bytes)==same,"Incorrect sharing after a busy gap: "+change);
            for (int i=1;i<held.Length;i++)
                Check(resumed.Output!=held[i].Output,"A live writable output was reused.");
            old.GetData(read);
            Check(MemoryMarshal.AsBytes(original.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(read.AsSpan())),
                "The older reader saw a later pose.");
            owner.Clear();
            resumed.Finish(false);
            Check(old.IsValid() && resumed.Input.IsValid()==same && !resumed.Output.IsValid(),
                "Out-of-order completion released the wrong input or kept a dead output.");
            for (int i=held.Length-1;i>0;i--) held[i].Finish(false);
            Check(!old.IsValid() && owner.Pending==0 && owner.Errors==(change==Gap.Failed ? 1 : 0) &&
                owner.NativeMirrors==owner.ReleasedMirrors,"A delayed lease leaked or missed quarantine.");
        }

        private static void StagedInputs<T>(RidgeWalkerCompute compute) where T:unmanaged
        {
            using var owner=new RidgeMetalFrame();
            var table=new RidgeMetalTable<T>(owner,compute:compute);
            const int count=8*sizeof(ulong)*8+1;
            int stride=Unity.Collections.LowLevel.Unsafe.UnsafeUtility.SizeOf<T>();
            using var rows=new NativeArray<T>(count,Allocator.Temp);
            var read=new T[count];
            ulong sequence=0;

            void Edit(int step)
            {
                var words=MemoryMarshal.Cast<T,float>(rows.AsSpan());
                for (int i=0;i<count;i+=step)
                    for (int j=0;j<stride/sizeof(float);j++)
                        words[i*(stride/sizeof(float))+j]+=i+j+1;
            }

            GraphicsBuffer Submit()
            {
                var sample=Sample(++sequence);
                Check(owner.TryBegin(sample),"No staged page.");
                Check(table.TryUpload(rows,count,sample,out var buffer),"Could not publish staged changes.");
                buffer.GetData(read);
                Check(MemoryMarshal.AsBytes(rows.AsReadOnlySpan()).SequenceEqual(MemoryMarshal.AsBytes(read.AsSpan())),
                    "Patch payload, destination indices or preserved rows disagree.");
                owner.CompleteInspection();
                owner.End();
                return buffer;
            }

            Edit(1);
            var initial=Submit();
            compute.Strategy=RidgeWalkerCompute.Upload.Merge;
            Edit(3);
            Submit();
            Check(owner.MergedRanges>0 && owner.MergeExtraBytes>0 && owner.PatchDispatches==0,
                "Small gaps were not merged.");
            compute.Strategy=RidgeWalkerCompute.Upload.Scatter;
            Edit(3);
            long bytes=owner.BytesUploaded,calls=owner.DirtyRanges;
            Submit();
            int edits=(count+2)/3;
            Check(owner.PatchDispatches==1 && owner.PatchRows==edits && owner.PatchIndexBytes==edits*sizeof(uint) &&
                owner.DirtyRanges-calls==2 && owner.BytesUploaded-bytes==edits*(stride+sizeof(uint)),
                "Fragmented edits were not gathered exactly once.");
            Edit(2);
            Submit();
            bytes=owner.BytesUploaded;
            Check(Submit()==initial && owner.PatchDispatches==2 && owner.PatchObserved==2 &&
                owner.BytesUploaded==bytes && owner.StagingMisses==0,
                "A dense or stable patch missed completion or was resubmitted.");

            // Fail after an actual GPU write. The queued patch and all its
            // staging storage stay pinned until the final reader returns.
            Edit(3);
            table.InspectPatch=()=>throw new ArgumentException("Injected queued patch failure.");
            var failed=Sample(++sequence);
            Check(owner.TryBegin(failed) && !table.TryUpload(rows,count,failed,out _),
                "A failed GPU patch was published.");
            var release=owner.HoldReadback();
            initial.GetData(read);
            owner.CompleteInspection();
            owner.End();
            owner.Clear();
            Check(initial.IsValid(),"A failed patch released a pending buffer.");
            release(false);
            table.InspectPatch=null;
            Check(!initial.IsValid() && Submit()!=initial && owner.InputSeeds==2,
                "A failed patch survived a cut or contaminated a replacement.");
        }

        // Only readback devices have independently counted overlapping tails.
        // Hold one observer on each side of the actual GPU completion marks.
        private static void BusyRedraw(bool olderFirst)
        {
            if (RidgePlantSubmission.DeviceCompletion!=RidgePlantSubmission.Completion.Readback) return;
            using var owner=new RidgeMetalFrame { InspectionFrame=0 };
            var table=new RidgeMetalTable<uint>(owner);
            var output=new RidgeMetalTable<uint>(owner);
            using var rows=new NativeArray<uint>(new uint[]{1,2,3},Allocator.Temp);
            var watch=new RidgeWatch(Side.Custodians,RidgeConfig.Standard,RidgeMap.Generate(68231),7);
            var report=watch.Observe(RidgeWatch.All);
            ulong sequence=0;
            RidgePresentationFrame Next()
            {
                owner.InspectionFrame++;
                return new RidgePresentationFrame(report,++sequence,1,0,0);
            }
            var readers=new Action<bool>?[owner.Depth+1];
            void Complete(int i)
            {
                readers[i]?.Invoke(false);
                readers[i]=null;
            }
            GraphicsBuffer input=null!,commands=null!;
            try
            {
                for (int i=0;i<owner.Depth;i++)
                {
                    var sample=Next();
                    Check(owner.TryBegin(sample,true) && !owner.Redraw,"Read-only page chosen before saturation.");
                    Check(table.TryUpload(rows,rows.Length,sample,out input) &&
                        output.TryOutput(rows.Length,sample,out commands),"Could not fill the output ring.");
                    owner.BorrowMaterials();
                    readers[i]=owner.HoldReadback();
                    owner.Drawn(sample);
                    owner.End();
                    owner.InspectTail();
                }
                var next=Next();
                Check(owner.TryBegin(next,true) && owner.Redraw,"An adjacent held output was not readable.");
                Check(!table.TryUpload(rows,rows.Length,next,out _) && !output.TryOutput(rows.Length,next,out _),
                    "A new writer claimed a read-only page.");
                Check(table.TryRetain(rows.Length,next,out var same) && input==same &&
                    output.TryReadOutput(rows.Length,next,out var prior) && commands==prior,
                    "The retained input/output pair was not the last submitted generation.");
                readers[owner.Depth]=owner.HoldReadback();
                owner.Drawn(next);
                owner.End();
                owner.InspectTail();
                Complete(olderFirst ? owner.Depth-1 : owner.Depth);
                Check(!owner.TryBegin(Next(),true) && input.IsValid() && commands.IsValid() &&
                    owner.TailMarkers==owner.Depth+1 && owner.Waits==0,
                    "One completion unlocked another camera reader or extended a redraw chain.");
            }
            finally
            {
                for (int i=0;i<readers.Length;i++) Complete(i);
            }
            owner.FinishMarkers();
            owner.Clear();
            Check(!input.IsValid() && !commands.IsValid() && owner.Pending==0 &&
                owner.NativeMirrors==owner.ReleasedMirrors && owner.Errors==0,
                "Overlapping tails leaked storage or released an input twice.");
        }

        private static void LastReader()
        {
            var owner=new RidgeMetalFrame();
            var inputs=new RidgeMetalTable<uint>(owner);
            ulong sequence=0;
            var live=new GraphicsBuffer[owner.Depth];
            var readers=new Action<bool>[owner.Depth];
            try
            {
                Action<bool> Issue(int ordinal,ulong session)
                {
                    var sample=Sample(++sequence,session);
                    Check(owner.TryBegin(sample),"Failed to acquire a free walker slot.");
                    using var rows=new NativeArray<uint>(new[]{(uint)ordinal},Allocator.Temp);
                    Check(inputs.TryUpload(rows,1,sample,out live[ordinal]),"Missing walker row.");
                    CheckRows(live[ordinal],rows.AsReadOnlySpan());
                    var ticket=owner.HoldReadback();
                    owner.CompleteInspection();
                    owner.End();
                    return ticket;
                }
                for (int i=0;i<live.Length;i++) readers[i]=Issue(i,1);
                Check(owner.Pending==live.Length && !owner.TryBegin(Sample(++sequence)) && owner.Busy==1 && owner.Waits==0,
                    "A full queue blocked or reused in-flight storage.");
                Check(owner.Readbacks==0 && owner.MarkerBytes==0 && owner.Witnesses==live.Length,
                    "External leases were counted as GPU marker transfers.");
                int cuts=0,releases=0;
                owner.Clear(()=>cuts++);
                Check(cuts==0 && !owner.TryBegin(Sample(++sequence,2)) && owner.ReleasedMirrors==0 &&
                    owner.NativeMirrors==live.Length,"Pressure freed an occupied slot.");
                var old=live[0];
                readers[0](false);
                Check(!old.IsValid() && live[1].IsValid(),"The first completion released an unrelated slot.");
                var late=Issue(0,2);
                bool rejected=false;
                try { readers[0](false); } catch(InvalidOperationException) { rejected=true; }
                Check(rejected && live[0].IsValid() && owner.Pending==live.Length,
                    "An old callback released a reused slot.");
                owner.Dispose(()=>releases++);
                for (int i=1;i<readers.Length;i++) readers[i](i==1);
                Check(cuts==1 && releases==0 && owner.Errors==1 && live[0].IsValid() && owner.Pending==1,
                    "A late failure crossed the viewer cut or lost an existing barrier.");
                late(false);
                Check(releases==1 && !live[0].IsValid() && owner.Pending==0 &&
                    owner.NativeMirrors==owner.ReleasedMirrors,
                    "The last reader did not release all shared resources.");
                rejected=false;
                try { owner.TryBegin(Sample(++sequence,3)); } catch(ObjectDisposedException) { rejected=true; }
                Check(rejected,"A disposed frame returned graphics storage.");
            }
            finally { owner.Dispose(); }
        }

        private static void CameraContexts(Camera main,Camera mirror)
        {
            using var owner=new RidgeMetalFrame();
            var input=new RidgeMetalTable<uint>(owner);
            int frame=Time.frameCount;
            owner.InspectionFrame=frame;
            void Advance() => owner.InspectionFrame=++frame;
            long Markers() => owner.Fences+owner.Readbacks;
            GraphicsBuffer Issue(uint row)
            {
                var sample=Sample(row);
                Check(owner.TryBegin(sample),"Could not acquire a camera page.");
                using var rows=new NativeArray<uint>(new[]{row},Allocator.Temp);
                Check(input.TryUpload(rows,1,sample,out var buffer),"Missing camera row.");
                CheckRows(buffer,row);
                owner.End();
                return buffer;
            }

            var original=Issue(1);
            owner.InspectContext(mirror);
            owner.InspectContext(main);
            owner.InspectContext(mirror,main);
            Check(Markers()==0 && owner.Pending>0,"An intermediate context issued a completion marker.");
            owner.InspectTail();
            owner.InspectTail();
            owner.FinishMarkers();
            Check(Markers()==1 && owner.TailMarkers==1 && owner.Pending>0,
                "A split or repeated camera list produced multiple markers or unlocked the current frame.");

            // A late subscriber renders again after the first proof completed.
            owner.InspectContext(main);
            owner.InspectContext(mirror);
            Check(owner.LateInvalidations==1 && Markers()==1 && owner.Pending>0,
                "A late context kept the earlier proof or immediately issued duplicate markers.");
            Advance();
            _=owner.Pending;
            owner.FinishMarkers();
            Check(Markers()==2 && owner.Pending==0,"The last camera was not covered by a fresh marker.");

            Check(Issue(2)==original,"A completed camera page was not reused.");
            owner.InspectContext(main);
            Check(Issue(3)!=original,"A second submission overwrote a current-frame page.");
            owner.InspectContext(mirror);
            owner.InspectTail();
            Advance();
            owner.FinishMarkers();
            Check(Markers()==4 && owner.TailMarkers==3 && owner.Pending==0,
                "The shared frame tail skipped or duplicated a submitted page.");

            // Neither disabled camera submits. A missing tail must still
            // leave the page protected until a later frame can signal it.
            Issue(4);
            owner.InspectTail();
            Advance();
            owner.FinishMarkers();
            Check(Markers()==5 && owner.Pending==0,"A camera-less page lost its frame-tail proof.");
            Issue(5);
            Advance();
            _=owner.Pending;
            owner.FinishMarkers();
            Check(Markers()==6 && owner.TailMarkers==4 && owner.Pending==0 && owner.Errors==0 &&
                owner.Busy==0 && owner.Waits==0,"Missing-tail recovery lost a page or blocked.");
        }

        private static void FailedLastFrame()
        {
            using var owner=new RidgeMetalFrame();
            var input=new RidgeMetalTable<uint>(owner);
            var sample=Sample(1);
            Check(owner.TryBegin(sample),"Missing final walker page.");
            using var rows=new NativeArray<uint>(new uint[]{9},Allocator.Temp);
            Check(input.TryUpload(rows,1,sample,out var buffer),"Missing final walker row.");
            CheckRows(buffer,9);
            var failed=owner.HoldReadback();
            var older=owner.HoldReadback();
            Action<bool>? complete=null;
            owner.InspectFinal(done=>complete=done);
            owner.End();
            failed(true);
            owner.InspectContext();
            owner.InspectTail();
            Check(owner.Pending>0 && complete==null,"Failed observer bypassed the final camera.");
            owner.InspectionFrame=Time.frameCount+1;
            Check(owner.Pending>0 && complete!=null && buffer.IsValid() && owner.Errors==1,
                "A failed final observer was not retired without another submission.");
            owner.InspectContext();
            owner.InspectTail();
            complete!(false);
            Check(buffer.IsValid() && owner.Pending>0 && owner.TailMarkers==0,
                "A late tail or retirement marker bypassed the outstanding observer.");
            older(false);
            Check(owner.Pending==0 && !buffer.IsValid(),"The last retired observer leaked its page.");
        }

        private static void RecoverLastCamera()
        {
            using var owner=new RidgeMetalFrame();
            var input=new RidgeMetalTable<uint>(owner);
            var sample=Sample(1);
            Check(owner.TryBegin(sample),"Could not acquire a walker page.");
            using var rows=new NativeArray<uint>(new uint[]{7},Allocator.Temp);
            Check(input.TryUpload(rows,1,sample,out var buffer),"Walker upload failed.");
            CheckRows(buffer,7);
            var older=owner.HoldReadback();
            int attempts=0,releases=0;
            Action<bool>? recover=null;
            owner.InspectFinal(done=>{
                if(++attempts==1) throw new InvalidOperationException("Rejected final walker marker.");
                recover=done;
            });
            owner.End();
            owner.Dispose(()=>releases++);
            older(false);
            Check(attempts==2 && recover!=null && releases==0 && owner.Errors==1 &&
                buffer.IsValid() && owner.Pending>0 && owner.Waits==0,
                "A failed last marker returned a walker page to the pool.");
            recover!(false);
            Check(!buffer.IsValid() && owner.Pending==0 && releases==1,
                "The recovered walker page did not release exactly once.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
        [NUnit.Framework.Explicit("Requires offscreen Metal graphics buffers.")]
#endif
        public void PersistentRowsAndReaders()
        {
            Transfers();
            NativeRangePlan();
            DensePoses();
            SharedInputs();
            var compute=new RidgeWalkerCompute();
            StagedInputs<RidgeMetalPose>(compute);
            StagedInputs<RidgeWalkerCompute.Input>(compute);
            BusyRedraw(true);
            BusyRedraw(false);
            LastReader();
            RecoverLastCamera();
            FailedLastFrame();
            var main=new GameObject("Walker primary control");
            var mirror=new GameObject("Walker reflection control");
            try
            {
                main.SetActive(false);
                mirror.SetActive(false);
                CameraContexts(main.AddComponent<Camera>(),mirror.AddComponent<Camera>());
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(mirror);
                UnityEngine.Object.DestroyImmediate(main);
            }
        }

        public static void Run()
        {
            var tests=new RidgeMetalTableTests();
            tests.BufferBounds();
            tests.PersistentRowsAndReaders();
            Debug.Log("Walker GPU table ranges, frame-tail camera markers, viewer cuts and last-reader retirement passed.");
        }
    }
}
