#nullable enable
using System;
using System.Threading.Tasks;

namespace Crossing
{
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

        internal static void Run(int count,Action<int> prepare,Action discard)
        {
            try
            {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                Parallel.For(0,count,Allocations.Track(prepare));
#else
                Parallel.For(0,count,prepare);
#endif
                return;
            }
            catch(Exception error) when((error is AggregateException or TaskSchedulerException) &&
                Recoverable(error))
            {
                // Parallel.For joins even on a worker failure. Retire all
                // tentative output, including ranges that finished normally.
                discard();
            }
            // One attempt on the writer. Its failure must reach the caller.
            for(int i=0;i<count;++i) prepare(i);
        }

        private static bool Recoverable(Exception error)
        {
            if(error is OutOfMemoryException or StackOverflowException or AccessViolationException or
                System.Runtime.InteropServices.SEHException or System.Threading.ThreadAbortException or
                AppDomainUnloadedException or BadImageFormatException or InvalidProgramException or
                OperationCanceledException) return false;
            if(error is AggregateException group)
            {
                foreach(var cause in group.InnerExceptions)
                    if(!Recoverable(cause)) return false;
                return true;
            }
            return error.InnerException==null || Recoverable(error.InnerException);
        }
    }
}
