#nullable enable
using System;
using System.Runtime.InteropServices;
using System.Threading;
#if NET7_0_OR_GREATER
using System.Runtime.Intrinsics;
#endif

namespace Crossing
{
    // A grid word covers 32 consecutive actors. Both columns stay owned by
    // the simulation. No allocations, copies of contact rows or pointers
    // escape the synchronous call. A set bit still needs an exact test.
    public sealed class RidgeCandidateKernel
    {
        public const int Width=sizeof(uint)*8;

        [StructLayout(LayoutKind.Sequential)]
        public struct Quad { public int A,B,C,D; }
        [StructLayout(LayoutKind.Sequential)]
        public struct Column { public Quad A,B,C,D,E,F,G,H; }
        [StructLayout(LayoutKind.Sequential)]
        public readonly struct Bounds
        {
            public readonly int Left,Top,Right,Bottom;
            internal Bounds(int x,int y,int reach)
            {
                // Saturating endpoints also cover diagnostic whole-map queries.
                Left=(int)Math.Max(int.MinValue,(long)x-reach);
                Right=(int)Math.Min(int.MaxValue,(long)x+reach);
                Top=(int)Math.Max(int.MinValue,(long)y-reach);
                Bottom=(int)Math.Min(int.MaxValue,(long)y+reach);
            }
            internal bool Contains(int x,int y) => x>=Left && x<=Right && y>=Top && y<=Bottom;
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate uint Processor(in Column x,in Column y,in Bounds bounds,out int compiled);

        private readonly Processor? native;
        private readonly bool trace;
        internal readonly bool Serial;
        private int failed;
        private long scalarWords,vectorWords,burstCombatWords,burstSightWords,combatWords,sightWords;
        internal long VectorWords => Interlocked.Read(ref vectorWords);
        internal long BurstCombatWords => Interlocked.Read(ref burstCombatWords);
        internal long BurstSightWords => Interlocked.Read(ref burstSightWords);
        internal long BurstWords => BurstCombatWords+BurstSightWords;
        internal long CombatWords => Interlocked.Read(ref combatWords);
        internal long SightWords => Interlocked.Read(ref sightWords);
        internal bool Failed => Volatile.Read(ref failed)!=0;

        // Execution policy is process-local and has no place in rules,
        // archives, actor ownership or fingerprints. A duel holds the same
        // processor for its entire lifetime, including concurrent reports.
        public static RidgeCandidateKernel Platform { get; private set; } =
            new RidgeCandidateKernel(null,Control("SERIAL"),Control("TRACE"));

        private static bool Control(string key) =>
            Environment.GetEnvironmentVariable("CROSSING_CANDIDATE_"+key)=="1";

        public static bool BindPlayer(Processor? processor)
        {
            Platform=new RidgeCandidateKernel(processor,Control("SERIAL"),Control("TRACE"));
            return !Platform.Serial && processor!=null && !Platform.Failed;
        }

        internal RidgeCandidateKernel(Processor? processor,bool serial,bool trace)
        {
            Serial=serial;
            this.trace=trace;
            if(serial || processor==null) return;
            native=processor;
            // Refuse managed fallbacks and incomplete lanes before a live
            // cut. The diagnostic execution counters exclude these controls.
            // Exercise the same sliced, non-array boundary as a resident grid.
            // A processor reading from the first word must fail enrollment.
            Span<int> x=stackalloc int[2*Width];
            Span<int> y=stackalloc int[2*Width];
            x.Slice(0,Width).Fill(int.MinValue);
            y.Slice(0,Width).Fill(int.MinValue);
            for(int i=0;i<Width;i++) { x[i+Width]=i-Width/2; y[i+Width]=(i*7)%Width-Width/2; }
            for(int i=0;i<Width;i++)
            {
                var box=new Bounds(x[i+Width],y[i+Width],0);
                if(!TryNative(x,y,Width,box,out uint mask) || mask!=(1u<<i))
                { failed=1; break; }
            }
        }

        public override string ToString() =>
            $"candidate serial={Serial} failed={Failed} scalarWords={Interlocked.Read(ref scalarWords)} " +
            $"vectorWords={VectorWords} burstWords={BurstWords} combatWords={CombatWords} sightWords={SightWords} " +
            $"burstCombatWords={BurstCombatWords} burstSightWords={BurstSightWords}";

        private bool TryNative(ReadOnlySpan<int> x,ReadOnlySpan<int> y,int start,in Bounds bounds,out uint mask)
        {
            try
            {
                ref readonly var xs=ref MemoryMarshal.Cast<int,Column>(x.Slice(start,Width))[0];
                ref readonly var ys=ref MemoryMarshal.Cast<int,Column>(y.Slice(start,Width))[0];
                mask=native!(in xs,in ys,in bounds,out int compiled);
                return compiled==1;
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                mask=0;
                return false;
            }
        }

        private static uint Scalar(ReadOnlySpan<int> x,ReadOnlySpan<int> y,int start,in Bounds box,uint bits)
        {
            uint kept=0;
            while(bits!=0)
            {
                int i=RidgeBits.TakeBit(ref bits);
                if(box.Contains(x[start+i],y[start+i])) kept|=1u<<i;
            }
            return kept;
        }

#if NET7_0_OR_GREATER
        private static uint Packed(ReadOnlySpan<int> x,ReadOnlySpan<int> y,int start,in Bounds box,uint bits)
        {
            var left=Vector128.Create(box.Left);
            var right=Vector128.Create(box.Right);
            var top=Vector128.Create(box.Top);
            var bottom=Vector128.Create(box.Bottom);
            uint kept=0;
            for(int i=0;i<Width;i+=Vector128<int>.Count)
            {
                if(((bits>>i)&15)==0) continue;
                var a=Vector128.LoadUnsafe(ref MemoryMarshal.GetReference(x),(nuint)(start+i));
                var b=Vector128.LoadUnsafe(ref MemoryMarshal.GetReference(y),(nuint)(start+i));
                var row=Vector128.GreaterThanOrEqual(a,left) & Vector128.LessThanOrEqual(a,right) &
                    Vector128.GreaterThanOrEqual(b,top) & Vector128.LessThanOrEqual(b,bottom);
                kept|=row.ExtractMostSignificantBits()<<i;
            }
            return bits&kept;
        }
#endif

        internal uint Select(ReadOnlySpan<int> x,ReadOnlySpan<int> y,int word,in Bounds bounds,uint bits,bool combat)
        {
            if(bits==0) return 0;
            int count=Math.Min(x.Length,y.Length);
            if((uint)word>=(uint)count/Width+(count%Width==0 ? 0u : 1u))
                throw new ArgumentOutOfRangeException(nameof(word));
            int start=word*Width;
            int available=count-start;
            if(available<Width && (bits>>available)!=0)
                throw new ArgumentOutOfRangeException(nameof(bits),"Candidate outside the active roster.");
            if(trace)
            {
                if(combat) Interlocked.Increment(ref combatWords);
                else Interlocked.Increment(ref sightWords);
            }
            // No full-width read across a final partial word. A single
            // candidate already has a scalar slot and needs no packing.
            if(!Serial && (bits&(bits-1))!=0 && available>=Width)
            {
                if(native!=null)
                {
                    if(!Failed)
                    {
                        if(TryNative(x,y,start,bounds,out uint result) &&
                            (!trace || (result&bits)==Scalar(x,y,start,bounds,bits)))
                        {
                            // Attribute only successful packed words, after
                            // the compiled marker and trace comparison pass.
                            if(trace)
                            {
                                if(combat) Interlocked.Increment(ref burstCombatWords);
                                else Interlocked.Increment(ref burstSightWords);
                            }
                            return result&bits;
                        }
                        Interlocked.Exchange(ref failed,1);
                    }
                }
#if NET7_0_OR_GREATER
                else if(Vector128.IsHardwareAccelerated)
                {
                    if(trace) Interlocked.Increment(ref vectorWords);
                    return Packed(x,y,start,bounds,bits);
                }
#endif
            }
            if(trace) Interlocked.Increment(ref scalarWords);
            return Scalar(x,y,start,bounds,bits);
        }
    }
}
