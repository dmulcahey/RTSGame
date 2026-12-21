#nullable enable
using System;
using System.Threading.Tasks;

namespace Crossing
{
    // The writer freezes the inputs until Run returns. Workers own disjoint
    // output ranges. Only the caller can validate and commit ordered effects.
    internal static class RidgePreparation
    {
        internal static void Run(int count,Action<int> prepare,Action discard)
        {
            try
            {
                Parallel.For(0,count,prepare);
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
