#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Crossing
{
    // A job may execute several batches on one thread. Attribute the
    // existing joined sample to its caller, never to the worker identity.
    public enum PreparationSite : byte { Other, Windows, Targets, Survey, Routes }

    // The writer freezes the inputs until Run returns. Workers own disjoint
    // output ranges. Only the caller can validate and commit ordered effects.
    internal static class RidgePreparation
    {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
        // Synchronous producer scopes only. Each thread validates its own
        // counter once. Retain no game, delegate or report between samples.
        internal sealed class Allocations : IDisposable
        {
            [ThreadStatic] private static Allocations? local, active;
            private long start,nested;
            private int missing;
            private Allocations() { }

#if ENABLE_IL2CPP
            // Unity 6000.7 libil2cpp marks the per-thread icall unimplemented.
            // Never issue the call or treat its fallback zero as evidence.
            private static long Counter() => -1;
#else
            [ThreadStatic] private static int support;

            private static long Counter()
            {
                if(support<0) return -1;
                try
                {
                    long before=GC.GetAllocatedBytesForCurrentThread();
                    if(support!=0) return before;
                    // Some runtimes provide the API but always return zero.
                    var probe=new object();
                    long after=GC.GetAllocatedBytesForCurrentThread();
                    GC.KeepAlive(probe);
                    support=after>before ? 1 : -1;
                    return support>0 ? after : -1;
                }
                catch(Exception e) when(e is NotSupportedException or NotImplementedException or
                    MissingMethodException or EntryPointNotFoundException)
                {
                    support=-1;
                    return -1;
                }
            }

#endif

            private static long Delta(long before,long after) => before<0 || after<before ? -1 : after-before;
            internal static long Sum(long a,long b) => a<0 || b<0 ? -1 : checked(a+b);

            internal static Allocations Begin()
            {
                if(active!=null) throw new InvalidOperationException("Overlapping allocation samples.");
                var sample=local??=new Allocations();
                sample.start=Counter();
                sample.nested=sample.missing=0;
                return active=sample;
            }

            // Split only on the owner after every preparation has joined.
            internal (long Producer,long Nested) Split()
            {
                long end=Counter();
                long bytes=Delta(start,end), children=bytes<0 || missing!=0 ? -1 : nested;
                start=end;
                nested=missing=0;
                return (bytes,children);
            }

            public void Dispose() => active=null;

            internal static Action<int> Track(Action<int> body) =>
                active!=null && active.start>=0 ? active.Wrap(body) : body;
            private Action<int> Wrap(Action<int> body) => index=>
            {
                // Inline ranges, including work on a nested caller, are
                // already included in that thread's enclosing interval.
                if(active==this) { body(index); return; }
                var prior=active;
                long before=Counter();
                active=this;
                try { body(index); }
                finally
                {
                    active=prior;
                    long bytes=Delta(before,Counter());
                    if(bytes<0) System.Threading.Interlocked.Exchange(ref missing,1);
                    else System.Threading.Interlocked.Add(ref nested,bytes);
                }
            };
        }
#endif

        // All matches share a budget for helpers. Keep the requesting
        // writer productive under contention. No producer waits for another
        // producer's permits, and no worker opens a second parallel region.
        private static readonly int processors=Math.Max(1,Environment.ProcessorCount);
        private static int helpers;
        [ThreadStatic] private static Batch? writer,current;
        internal static bool InRange => current!=null;

#if CROSSING_CHECKS
        // Scoped to a test's execution context, including its Watch producer.
        private static readonly AsyncLocal<Policy?> policy=new();
        private sealed class Policy : IDisposable
        {
            internal readonly int Workers;
            internal readonly bool Reverse;
            private readonly Policy? previous;
            internal Policy(int workers,bool reverse)
            {
                if(workers<=0) throw new ArgumentOutOfRangeException(nameof(workers));
                Workers=Math.Min(workers,processors);
                Reverse=reverse;
                previous=policy.Value;
                policy.Value=this;
            }
            public void Dispose() => policy.Value=previous;
        }
        internal static IDisposable Control(int workers,bool reverse=false) => new Policy(workers,reverse);
#endif

        internal static int Lanes(int count)
        {
            if(count<0) throw new ArgumentOutOfRangeException(nameof(count));
            int limit=processors;
#if CROSSING_CHECKS
            limit=policy.Value?.Workers??limit;
#endif
            return Math.Min(count,InRange ? 1 : limit);
        }

        private static int Reserve(int wanted)
        {
            int used;
            do
            {
                used=Volatile.Read(ref helpers);
                wanted=Math.Min(wanted,processors-1-used);
                if(wanted<=0) return 0;
            }
            while(Interlocked.CompareExchange(ref helpers,used+wanted,used)!=used);
            return wanted;
        }

        internal static void Run(int count,Action<int> prepare,Action discard,
            PreparationSite site=PreparationSite.Other) =>
            Schedule(count,Lanes(count),prepare,null,discard,site);

        // The caller sizes persistent scratch by Lanes, but owns output by
        // logical block. Lane numbers never enter a tie-break or a commit.
        internal static void RunBlocks(int blocks,int lanes,Action<int,int> prepare,Action discard,
            PreparationSite site=PreparationSite.Other) =>
            Schedule(blocks,lanes,null,prepare,discard,site);

        private static void Schedule(int blocks,int lanes,Action<int>? one,Action<int,int>? split,Action discard,PreparationSite site)
        {
            if(blocks<0 || lanes<0 || blocks>0 && lanes==0) throw new ArgumentOutOfRangeException(nameof(blocks));
            if(blocks==0) return;
            var parent=current;
            if(parent!=null)
            {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                Interlocked.Increment(ref parent.nested);
#endif
                // The enclosing transaction owns rollback and the single
                // ordered retry. An inner failure must not multiply retries.
                Ordered(blocks,one,split,discard,nested:true);
                return;
            }
            var batch=writer??=new Batch();
            batch.Execute(blocks,Math.Min(lanes,Lanes(blocks)),one,split,discard,site);
        }

        // Nested scopes always release their local scratch on unwind.
        // The writer must skip recovery for fatal causes on either attempt.
        private static void Ordered(int blocks,Action<int>? one,Action<int,int>? split,Action discard,bool nested)
        {
            try
            {
                for(int i=0;i<blocks;i++)
                    if(one!=null) one(i); else split!(0,i);
            }
            catch(Exception error) when(nested || CanDiscard(error,out _)) { discard(); throw; }
        }

#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
        // A joined sample is local to the calling producer. Count actual
        // threads separately from lane assignments. Time is diagnostic only.
        internal struct Sample
        {
            internal int Blocks,Completed,Requested,Lanes,Threads,Peak,Smallest,Largest,Nested;
            internal bool Retried,Failed;
            internal long BusyTicks,ElapsedTicks;
        }
        [ThreadStatic] private static Sample latest;
        internal static Sample Last => latest;
#endif

        private sealed class Batch
        {
            private readonly ParallelOptions options=new() { TaskScheduler=TaskScheduler.Default };
            private readonly Action<int> dispatch;
            private Action<int>? one;
            private Action<int,int>? split;
            private int blocks,next;
            private bool reverse;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
            // Workers publish once at exit. No per-row shared counters.
            private readonly (int Thread,int Count,long Ticks)[] loads=new (int,int,long)[processors];
            internal int nested;
            private int active,peak;
            private Sample sample;
#endif
            internal Batch() => dispatch=Lane;

            internal void Execute(int count,int wanted,Action<int>? single,Action<int,int>? ranges,Action discard,PreparationSite site)
            {
                blocks=count;
                one=single;
                split=ranges;
                reverse=false;
#if CROSSING_CHECKS
                reverse=policy.Value?.Reverse??false;
#endif
                int borrowed=Reserve(wanted-1);
                int width=1+borrowed;
                next=width-1;
                current=this;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                long start=System.Diagnostics.Stopwatch.GetTimestamp();
#endif
                try
                {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    nested=peak=active=0;
                    sample=new Sample { Blocks=count,Requested=wanted,Lanes=width,Failed=true };
                    Array.Clear(loads,0,width);
#endif
                    try
                    {
                        if(width==1) Lane(0);
                        else
                        {
                            // Each lane owns its first block. Smaller blocks
                            // thereafter go to whichever core is ready next.
                            options.MaxDegreeOfParallelism=width;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                            Parallel.For(0,width,options,Allocations.Track(dispatch));
#else
                            Parallel.For(0,width,options,dispatch);
#endif
                        }
                    }
                    catch(Exception error) when(CanDiscard(error,out bool cancelled))
                    {
                        // All admitted lanes have joined. No failed partial
                        // result is read, even when only one worker faulted.
                        discard();
                        if(cancelled) throw;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                        sample.Retried=true;
#endif
                        Ordered(count,single,ranges,discard,nested:false);
                    }
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    sample.Failed=false;
#endif
                }
                finally
                {
                    current=null;
                    one=null;
                    split=null;
                    if(borrowed>0) Interlocked.Add(ref helpers,-borrowed);
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    sample.ElapsedTicks=System.Diagnostics.Stopwatch.GetTimestamp()-start;
                    sample.Nested=nested;
                    sample.Peak=peak;
                    sample.Smallest=int.MaxValue;
                    for(int i=0;i<width;i++)
                    {
                        var entry=loads[i];
                        if(entry.Thread==0) continue;
                        bool first=true;
                        for(int j=0;j<i;j++) if(loads[j].Thread==entry.Thread) { first=false; break; }
                        if(first) sample.Threads++;
                        sample.Completed+=entry.Count;
                        sample.Smallest=Math.Min(sample.Smallest,entry.Count);
                        sample.Largest=Math.Max(sample.Largest,entry.Count);
                        sample.BusyTicks+=entry.Ticks;
                    }
                    if(sample.Threads==0) sample.Smallest=0;
                    latest=sample;
                    Duel.RecordPreparation(sample,site);
#endif
                }
            }

            private void Lane(int lane)
            {
                var previous=current;
                current=this;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                int count=0;
                long start=System.Diagnostics.Stopwatch.GetTimestamp();
                int live=Interlocked.Increment(ref active);
                int old;
                while((old=Volatile.Read(ref peak))<live && Interlocked.CompareExchange(ref peak,live,old)!=old) { }
#endif
                try
                {
                    for(int index=lane;(uint)index<(uint)blocks;index=Interlocked.Increment(ref next))
                    {
                        int block=reverse ? blocks-1-index : index;
                        if(one!=null) one(block); else split!(lane,block);
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                        count++;
#endif
                    }
                }
                finally
                {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    Interlocked.Decrement(ref active);
                    loads[lane]=(Environment.CurrentManagedThreadId,count,System.Diagnostics.Stopwatch.GetTimestamp()-start);
#endif
                    current=previous;
                }
            }
        }

        // Cancellation still owns partial output but must never retry.
        // Inspect every cause before cleanup so a fatal sibling takes priority.
        private static bool CanDiscard(Exception error,out bool cancelled)
        {
            cancelled=false;
            if(error is OutOfMemoryException or StackOverflowException or AccessViolationException or
                System.Runtime.InteropServices.SEHException or System.Threading.ThreadAbortException or
                AppDomainUnloadedException or BadImageFormatException or InvalidProgramException) return false;
            if(error is AggregateException group)
            {
                foreach(var cause in group.InnerExceptions)
                {
                    if(!CanDiscard(cause,out bool innerCancelled)) return false;
                    cancelled|=innerCancelled;
                }
            }
            else if(error.InnerException!=null && !CanDiscard(error.InnerException,out cancelled)) return false;
            if(error is OperationCanceledException) cancelled=true;
            return true;
        }
    }
}
