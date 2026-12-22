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
        public delegate ulong Processor(in Column x,in Column y,in Column nextX,in Column nextY,
            in Bounds bounds,ulong lanes,out int compiledWords);

        private readonly Processor? native;
        private readonly bool trace;
        internal readonly bool Serial;
        private int failed;
        private long scalarWords,vectorWords,burstCombatWords,burstSightWords,combatWords,sightWords;
        // A pair packs two occupied words into the native 64-bit return
        // register. The words may be far apart. Borrow both directly.
        private long combatPairs,sightPairs,readCombat,readSight,burstPairs,vectorPairs,burstCalls,burstLanes;
        internal long VectorPairs => Interlocked.Read(ref vectorPairs);
        internal long BurstPairs => Interlocked.Read(ref burstPairs);
        internal long ReadCombat => Interlocked.Read(ref readCombat);
        internal long ReadSight => Interlocked.Read(ref readSight);
        internal long BurstCalls => Interlocked.Read(ref burstCalls);
        internal long BurstLanes => Interlocked.Read(ref burstLanes);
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
            // A single read skips the first word. A paired read must
            // distinguish the two words, whose matching bits are mirrored.
            Span<int> x=stackalloc int[2*Width];
            Span<int> y=stackalloc int[2*Width];
            for(int i=0;i<Width;i++)
            {
                int other=Width-1-i;
                x[i+Width]=x[other]=i-Width/2;
                y[i+Width]=y[other]=(i*7)%Width-Width/2;
            }
            for(int i=0;i<Width;i++)
            {
                var box=new Bounds(x[i+Width],y[i+Width],0);
                ulong one=1UL<<i, both=(one<<Width)|(1UL<<(Width-1-i));
                if(!TryNative(x,y,1,1,box,uint.MaxValue,out ulong single) || single!=one ||
                    !TryNative(x,y,0,1,box,ulong.MaxValue,out ulong pair) || pair!=both ||
                    !TryNative(x,y,0,1,box,~both,out ulong hole) || hole!=0)
                { failed=1; break; }
            }
        }

        public string BatchTrace() =>
            $"Candidate batches combatPairs={Interlocked.Read(ref combatPairs)} sightPairs={Interlocked.Read(ref sightPairs)} " +
            $"readCombat={ReadCombat} readSight={ReadSight} burstPairs={BurstPairs} vectorPairs={VectorPairs} " +
            $"burstCalls={BurstCalls} burstLanes={BurstLanes}";

        internal void Consume(bool combat)
        {
            if(!trace) return;
            if(combat) Interlocked.Increment(ref readCombat);
            else Interlocked.Increment(ref readSight);
        }

        public override string ToString() =>
            $"candidate serial={Serial} failed={Failed} scalarWords={Interlocked.Read(ref scalarWords)} " +
            $"vectorWords={VectorWords} burstWords={BurstWords} combatWords={CombatWords} sightWords={SightWords} " +
            $"burstCombatWords={BurstCombatWords} burstSightWords={BurstSightWords}";

        private bool TryNative(ReadOnlySpan<int> x,ReadOnlySpan<int> y,int word,int next,
            in Bounds bounds,ulong lanes,out ulong mask)
        {
            try
            {
                var xs=MemoryMarshal.Cast<int,Column>(x);
                var ys=MemoryMarshal.Cast<int,Column>(y);
                mask=native!(in xs[word],in ys[word],in xs[next],in ys[next],in bounds,lanes,out int compiled);
                return compiled==(lanes>uint.MaxValue ? 2 : 1) && (mask&~lanes)==0;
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
        private static ulong Packed(ReadOnlySpan<int> x,ReadOnlySpan<int> y,int start,int other,in Bounds box,ulong bits)
        {
            var left=Vector128.Create(box.Left);
            var right=Vector128.Create(box.Right);
            var top=Vector128.Create(box.Top);
            var bottom=Vector128.Create(box.Bottom);
            ulong kept=0;
            int count=bits>uint.MaxValue ? 2*Width : Width;
            for(int i=0;i<count;i+=Vector128<int>.Count)
            {
                if(((bits>>i)&15)==0) continue;
                nuint at=(nuint)(i<Width ? start+i : other+(i-Width));
                var a=Vector128.LoadUnsafe(ref MemoryMarshal.GetReference(x),at);
                var b=Vector128.LoadUnsafe(ref MemoryMarshal.GetReference(y),at);
                var row=Vector128.GreaterThanOrEqual(a,left) & Vector128.LessThanOrEqual(a,right) &
                    Vector128.GreaterThanOrEqual(b,top) & Vector128.LessThanOrEqual(b,bottom);
                kept|=(ulong)row.ExtractMostSignificantBits()<<i;
            }
            return bits&kept;
        }
#endif

        internal static bool Eligible(int count,int word,uint bits) =>
            bits!=0 && (bits&(bits-1))!=0 && (uint)word<(uint)(count/Width);

        internal uint Select(ReadOnlySpan<int> x,ReadOnlySpan<int> y,int word,in Bounds bounds,uint bits,bool combat) =>
            (uint)SelectBatch(x,y,word,word,bounds,bits,combat);

        private static ulong Exact(ReadOnlySpan<int> x,ReadOnlySpan<int> y,int start,int other,in Bounds bounds,ulong bits)
        {
            ulong first=Scalar(x,y,start,bounds,(uint)bits);
            if(bits<=uint.MaxValue) return first;
            return first|((ulong)Scalar(x,y,other,bounds,(uint)(bits>>Width))<<Width);
        }

        internal ulong SelectBatch(ReadOnlySpan<int> x,ReadOnlySpan<int> y,int word,int next,
            in Bounds bounds,ulong bits,bool combat)
        {
            if(bits==0) return 0;
            int count=Math.Min(x.Length,y.Length);
            if((uint)word>=(uint)count/Width+(count%Width==0 ? 0u : 1u))
                throw new ArgumentOutOfRangeException(nameof(word));
            int start=word*Width;
            int available=count-start;
            if(available<Width && (bits>>available)!=0)
                throw new ArgumentOutOfRangeException(nameof(bits),"Candidate outside the active roster.");
            bool pair=bits>uint.MaxValue;
            bool eligible=Eligible(count,word,(uint)bits);
            if(pair ? next<=word || !eligible || !Eligible(count,next,(uint)(bits>>Width)) : next!=word)
                throw new ArgumentOutOfRangeException(nameof(next),"Expected ordered, complete candidate words.");
            int other=next*Width;
            int words=pair ? 2 : 1;
            if(trace)
            {
                if(combat) Interlocked.Add(ref combatWords,words);
                else Interlocked.Add(ref sightWords,words);
                if(pair)
                {
                    if(combat) Interlocked.Increment(ref combatPairs);
                    else Interlocked.Increment(ref sightPairs);
                }
            }
            if(!Serial && eligible)
            {
                if(native!=null)
                {
                    if(!Failed)
                    {
                        if(TryNative(x,y,word,next,bounds,bits,out ulong result) &&
                            (!trace || result==Exact(x,y,start,other,bounds,bits)))
                        {
                            if(trace)
                            {
                                if(combat) Interlocked.Add(ref burstCombatWords,words);
                                else Interlocked.Add(ref burstSightWords,words);
                                if(pair) Interlocked.Increment(ref burstPairs);
                                Interlocked.Increment(ref burstCalls);
                                int lanes=0;
                                for(ulong active=bits;active!=0;active&=active-1) ++lanes;
                                Interlocked.Add(ref burstLanes,lanes);
                            }
                            return result;
                        }
                        // Never publish a partial result. Retry the complete
                        // request on the ordered scalar path and retire Burst.
                        Interlocked.Exchange(ref failed,1);
                    }
                }
#if NET7_0_OR_GREATER
                else if(Vector128.IsHardwareAccelerated)
                {
                    if(trace)
                    {
                        Interlocked.Add(ref vectorWords,words);
                        if(pair) Interlocked.Increment(ref vectorPairs);
                    }
                    return Packed(x,y,start,other,bounds,bits);
                }
#endif
            }
            if(trace) Interlocked.Add(ref scalarWords,words);
            return Exact(x,y,start,other,bounds,bits);
        }
    }
}
