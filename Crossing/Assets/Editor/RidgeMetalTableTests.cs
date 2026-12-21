#nullable enable
using System;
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

        private static void CheckRows(GraphicsBuffer buffer,params uint[] expected)
        {
            var actual=new uint[expected.Length];
            buffer.GetData(actual,0,0,actual.Length);
            for (int i=0;i<expected.Length;i++)
                Check(actual[i]==expected[i],"Wrong walker row at "+i);
        }

        private static void Transfers()
        {
            using var owner=new RidgeMetalFrame();
            var input=new RidgeMetalTable<uint>(owner);
            var output=new RidgeMetalTable<uint>(owner);
            var commands=new RidgeMetalTable<GraphicsBuffer.IndirectDrawIndexedArgs>(
                owner,GraphicsBuffer.Target.Structured|GraphicsBuffer.Target.IndirectArguments);
            var rows=new uint[]{1,2,3,4,5};
            const ulong session=7;
            GraphicsBuffer Publish(int count,int changed,int cleared,int ranges)
            {
                long bytes=owner.BytesUploaded,copied=owner.BytesCopied,writes=owner.DirtyRanges;
                Check(owner.TryBegin(session),"Completed page was not reusable.");
                Check(!input.TryUpload(rows,count,session+1,out _) &&
                    !input.TryUpload(rows,rows.Length+1,session,out _),"Foreign session or short source admitted.");
                Check(input.TryUpload(rows,count,session,out var buffer),"Walker upload failed.");
                Check(!input.TryUpload(rows,count,session,out _),"The same active slot was overwritten.");
                Check(output.TryOutput(count,session,out var visible) && visible!=buffer &&
                    commands.TryOutput(1,session,out var args) && args.stride==GraphicsBuffer.IndirectDrawIndexedArgs.size,
                    "GPU output storage aliased an input or changed its layout.");
                Check(owner.BytesUploaded-bytes==(changed+cleared)*sizeof(uint) &&
                    owner.BytesCopied-copied==changed*sizeof(uint) && owner.DirtyRanges-writes==ranges,
                    "Transfer counters included unchanged slots or GPU-produced outputs.");
                CheckRows(buffer,rows.AsSpan(0,count).ToArray());
                owner.CompleteInspection();
                owner.End();
                Check(!input.TryUpload(rows,count,session,out _),"Write after submission succeeded.");
                return buffer;
            }
            var original=Publish(rows.Length,rows.Length,0,1);
            Check(Publish(rows.Length,0,0,0)==original,"Stable data replaced a resident buffer.");
            rows[0]=7;
            rows[2]=11;
            rows[3]=9;
            Publish(rows.Length,3,0,2);
            Publish(1,0,rows.Length-1,1);
            CheckRows(original,7,0,0,0,0);
            Publish(rows.Length,rows.Length-1,0,1);
            Check(owner.TryBegin(session+1) && !original.IsValid(),"A viewer cut inherited another session's buffer.");
            Check(!input.TryUpload(rows,1,session,out _),"A late writer entered the new viewer.");
            owner.End();
            Check(!owner.TryBegin(session),"A stale session replaced the new viewer.");
            Check(owner.Pending==0,"Empty frame acquired a GPU reader.");
        }

        private static void LastReader()
        {
            var owner=new RidgeMetalFrame();
            var inputs=new RidgeMetalTable<uint>(owner);
            var live=new GraphicsBuffer[owner.Depth];
            var readers=new Action<bool>[owner.Depth];
            try
            {
                Action<bool> Issue(int ordinal,ulong session)
                {
                    Check(owner.TryBegin(session),"Failed to acquire a free walker slot.");
                    var rows=new[]{(uint)ordinal};
                    Check(inputs.TryUpload(rows,1,session,out live[ordinal]),"Missing walker row.");
                    CheckRows(live[ordinal],rows);
                    var ticket=owner.HoldReadback();
                    owner.CompleteInspection();
                    owner.End();
                    return ticket;
                }
                for (int i=0;i<live.Length;i++) readers[i]=Issue(i,1);
                Check(owner.Pending==live.Length && !owner.TryBegin(1) && owner.Busy==1 && owner.Waits==0,
                    "A full queue blocked or reused in-flight storage.");
                Check(owner.Readbacks==0 && owner.MarkerBytes==0 && owner.Witnesses==live.Length,
                    "External leases were counted as GPU marker transfers.");
                int cuts=0,releases=0;
                owner.Clear(()=>cuts++);
                Check(cuts==0 && !owner.TryBegin(2),"Pressure freed an occupied slot.");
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
                Check(releases==1 && !live[0].IsValid() && owner.Pending==0,
                    "The last reader did not release all shared resources.");
                rejected=false;
                try { owner.TryBegin(3); } catch(ObjectDisposedException) { rejected=true; }
                Check(rejected,"A disposed frame returned graphics storage.");
            }
            finally { owner.Dispose(); }
        }

        private static void RecoverLastCamera()
        {
            using var owner=new RidgeMetalFrame();
            var input=new RidgeMetalTable<uint>(owner);
            Check(owner.TryBegin(1),"Could not acquire a walker page.");
            Check(input.TryUpload(new uint[]{7},1,1,out var buffer),"Walker upload failed.");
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
            LastReader();
            RecoverLastCamera();
        }

        public static void Run()
        {
            var tests=new RidgeMetalTableTests();
            tests.BufferBounds();
            tests.PersistentRowsAndReaders();
            Debug.Log("Walker GPU table ranges, viewer cuts and last-reader retirement passed.");
        }
    }
}
