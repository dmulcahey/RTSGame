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

        // Pair adjacent full words within one caller range. Inputs and outputs
        // borrow complete, nonoverlapping slices of the current generation.
        [StructLayout(LayoutKind.Sequential)]
        public struct SightWindow
        {
            public int C,R,A,B,First,Last;
            public SightWindow(int c,int r,int a,int b,int first,int last)
            { C=c; R=r; A=a; B=b; First=first; Last=last; }
            internal bool Same(in SightWindow other) => C==other.C && R==other.R && A==other.A &&
                B==other.B && First==other.First && Last==other.Last;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct WindowQuad { public SightWindow A,B,C,D; }
        [StructLayout(LayoutKind.Sequential)]
        public struct WindowBlock { public WindowQuad A,B,C,D,E,F,G,H; }

        [StructLayout(LayoutKind.Sequential)]
        public readonly struct WindowGrid
        {
            public readonly int Left,Top,Pitch,MaxC,MaxR,Sight;
            public readonly uint Scale;
            internal WindowGrid(int left,int top,int pitch,int width,int height,int sight)
            {
                Left=left; Top=top; Pitch=pitch; MaxC=width-1; MaxR=height-1; Sight=sight;
                // For any unsigned distance d the high half of d*Scale is
                // floor(d/Pitch) or one less. Scale is within one of 2^32/Pitch
                // and d < 2^32. Correct once if the remainder reaches Pitch.
                Scale=uint.MaxValue/(uint)pitch;
            }

            private int Cell(long value,int origin,int last)
            {
                long point=Math.Min(int.MaxValue,Math.Max(int.MinValue,value));
                return (int)Math.Min(last,Math.Max(0L,point-origin)/Pitch);
            }

            internal SightWindow Exact(int x,int y) => new SightWindow(
                Cell(x,Left,MaxC),Cell(y,Top,MaxR),
                Cell((long)x-Sight,Left,MaxC),Cell((long)x+Sight,Left,MaxC),
                Cell((long)y-Sight,Top,MaxR),Cell((long)y+Sight,Top,MaxR));
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int WindowProcessor(in Column x,in Column y,in Column nextX,in Column nextY,
            in WindowGrid grid,int count,ref WindowBlock output,ref WindowBlock nextOutput);
        private readonly WindowProcessor? windows;
        private int windowFailed;
        private long windowCalls,windowRows,windowBurstCalls,burstRows,vectorRows,scalarRows,checkedRows;
        internal bool WindowFailed => Volatile.Read(ref windowFailed)!=0;
        internal long WindowBurstCalls => Interlocked.Read(ref windowBurstCalls);
        internal long WindowBurstRows => Interlocked.Read(ref burstRows);
        internal long WindowVectorRows => Interlocked.Read(ref vectorRows);
        internal long WindowScalarRows => Interlocked.Read(ref scalarRows);
        internal long WindowCheckedRows => Interlocked.Read(ref checkedRows);

        public string WindowTrace() =>
            $"Candidate windows serial={Serial} ready={windows!=null && !WindowFailed} failed={WindowFailed} " +
            $"calls={Interlocked.Read(ref windowCalls)} rows={Interlocked.Read(ref windowRows)} " +
            $"burstCalls={WindowBurstCalls} burstRows={WindowBurstRows} vectorRows={WindowVectorRows} " +
            $"scalarRows={WindowScalarRows} checkedRows={WindowCheckedRows}";

        private bool ProbeWindows()
        {
            Span<int> xs=stackalloc int[2*Width],ys=stackalloc int[2*Width];
            for(int i=0;i<xs.Length;i++)
            {
                xs[i]=i*3-Width;
                ys[i]=Width*2-i*5;
            }
            xs[Width]=ys[2*Width-1]=int.MinValue;
            ys[Width]=xs[2*Width-1]=int.MaxValue;
            Span<WindowBlock> output=stackalloc WindowBlock[3];
            var all=MemoryMarshal.Cast<WindowBlock,SightWindow>(output);
            if(all.Length!=3*Width || MemoryMarshal.Cast<int,Column>(xs).Length!=2) return false;
            var guard=new SightWindow(-1,-1,-1,-1,-1,-1);
            all.Fill(guard);
            var rows=all.Slice(1,Width);
            if(DispatchWindows(xs.Slice(Width),ys.Slice(Width),new WindowGrid(-Width,-Width,3,Width,Width+1,4),
                rows,true,out int calls)!=Width || calls!=1 || !all[0].Same(guard) || !all[Width+1].Same(guard))
                return false;
            rows=all.Slice(1,2*Width);
            return DispatchWindows(xs,ys,new WindowGrid(int.MinValue,-1,1,int.MaxValue,Width,int.MaxValue),
                rows,true,out calls)==2*Width && calls==1 && all[0].Same(guard) && all[2*Width+1].Same(guard);
        }

        private static bool Matches(ReadOnlySpan<int> x,ReadOnlySpan<int> y,in WindowGrid grid,
            ReadOnlySpan<SightWindow> rows,int start,int count)
        {
            for(int i=start;i<start+count;i++)
                if(!grid.Exact(x[i],y[i]).Same(rows[i])) return false;
            return true;
        }

        private int DispatchWindows(ReadOnlySpan<int> x,ReadOnlySpan<int> y,in WindowGrid grid,
            Span<SightWindow> output,bool verify,out int calls)
        {
            var xs=MemoryMarshal.Cast<int,Column>(x);
            var ys=MemoryMarshal.Cast<int,Column>(y);
            var blocks=MemoryMarshal.Cast<SightWindow,WindowBlock>(output);
            int done=0;
            calls=0;
            try
            {
                // Pass each word by its own valid reference. Neither the
                // marshaller nor Burst has to infer adjacent memory. The
                // unused odd-word destination never aliases the live result.
                WindowBlock spare=default;
                if(verify) spare.A.A.C=spare.H.D.C=-1;
                for(int i=0;i<blocks.Length;i+=2)
                {
                    bool pair=i+1<blocks.Length;
                    int next=pair ? i+1 : i;
                    int count=pair ? 2*Width : Width;
                    ref var other=ref (pair ? ref blocks[next] : ref spare);
                    if(verify) output.Slice(done,count).Fill(new SightWindow(-1,-1,-1,-1,-1,-1));
                    int written=windows!(in xs[i],in ys[i],in xs[next],in ys[next],in grid,count,
                        ref blocks[i],ref other);
                    if(written!=count || verify && (spare.A.A.C!=-1 || spare.H.D.C!=-1 ||
                        !Matches(x,y,grid,output,done,count))) break;
                    done+=written;
                    if(verify) calls++;
                }
            }
            catch(Exception error) when(error is not OutOfMemoryException) { }
            if(done!=blocks.Length*Width) Interlocked.Exchange(ref windowFailed,1);
            return done;
        }

#if NET7_0_OR_GREATER
        private static Vector128<int> Cells(Vector128<int> p,int origin,int last,in WindowGrid grid)
        {
            var start=Vector128.Create(origin);
            var d=(Vector128.Max(p,start)-start).AsUInt32();
            var multiplier=Vector128.Create((ulong)grid.Scale);
            var q=Vector128.Narrow((Vector128.WidenLower(d)*multiplier)>>32,
                (Vector128.WidenUpper(d)*multiplier)>>32);
            var pitch=Vector128.Create((uint)grid.Pitch);
            q-=Vector128.GreaterThanOrEqual(d-q*pitch,pitch);
            return Vector128.Min(q,Vector128.Create((uint)last)).AsInt32();
        }

        private static int VectorWindows(ReadOnlySpan<int> x,ReadOnlySpan<int> y,in WindowGrid grid,
            Span<SightWindow> output)
        {
            var reach=Vector128.Create(grid.Sight);
            var low=Vector128.Create(int.MinValue+grid.Sight);
            var high=Vector128.Create(int.MaxValue-grid.Sight);
            int i=0;
            for(;i<=x.Length-Vector128<int>.Count;i+=Vector128<int>.Count)
            {
                var u=Vector128.LoadUnsafe(ref MemoryMarshal.GetReference(x),(nuint)i);
                var v=Vector128.LoadUnsafe(ref MemoryMarshal.GetReference(y),(nuint)i);
                var c=Cells(u,grid.Left,grid.MaxC,grid);
                var r=Cells(v,grid.Top,grid.MaxR,grid);
                var a=Cells(Vector128.Max(u,low)-reach,grid.Left,grid.MaxC,grid);
                var b=Cells(Vector128.Min(u,high)+reach,grid.Left,grid.MaxC,grid);
                var first=Cells(Vector128.Max(v,low)-reach,grid.Top,grid.MaxR,grid);
                var last=Cells(Vector128.Min(v,high)+reach,grid.Top,grid.MaxR,grid);
                for(int j=0;j<Vector128<int>.Count;j++)
                    output[i+j]=new SightWindow(c[j],r[j],a[j],b[j],first[j],last[j]);
            }
            return i;
        }
#endif

        internal void SightWindows(ReadOnlySpan<int> x,ReadOnlySpan<int> y,int left,int top,int pitch,
            int width,int height,int sight,Span<SightWindow> output)
        {
            if(pitch<=0) throw new ArgumentOutOfRangeException(nameof(pitch));
            if(width<=0) throw new ArgumentOutOfRangeException(nameof(width));
            if(height<=0) throw new ArgumentOutOfRangeException(nameof(height));
            if(sight<0) throw new ArgumentOutOfRangeException(nameof(sight));
            if(x.Length!=y.Length || x.Length!=output.Length)
                throw new ArgumentException("Sight window ranges must match.");
            if(x.IsEmpty) return;
            var memory=MemoryMarshal.Cast<SightWindow,int>(output);
            if(x.Overlaps(memory) || y.Overlaps(memory))
                throw new ArgumentException("Sight windows overlap input columns.");
            var grid=new WindowGrid(left,top,pitch,width,height,sight);
            int packed=0,vector=0,calls=0;
            if(!Serial && !WindowFailed)
            {
                if(windows!=null)
                    packed=DispatchWindows(x,y,grid,output,trace,out calls);
#if NET7_0_OR_GREATER
                else if(Vector128.IsHardwareAccelerated)
                {
                    vector=VectorWindows(x,y,grid,output);
                    if(trace && !Matches(x,y,grid,output,0,vector))
                    {
                        Interlocked.Exchange(ref windowFailed,1);
                        vector=0;
                    }
                }
#endif
            }
            // A short/failed block may have written part of its destination.
            // Overwrite the entire unverified suffix before returning it.
            int done=packed+vector;
            for(int i=done;i<x.Length;i++) output[i]=grid.Exact(x[i],y[i]);
            if(!trace) return;
            Interlocked.Increment(ref windowCalls);
            Interlocked.Add(ref windowRows,x.Length);
            Interlocked.Add(ref windowBurstCalls,calls);
            Interlocked.Add(ref burstRows,packed);
            Interlocked.Add(ref vectorRows,vector);
            Interlocked.Add(ref scalarRows,x.Length-done);
            Interlocked.Add(ref checkedRows,done);
        }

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

        public static bool BindPlayer(Processor? processor,WindowProcessor? windows)
        {
            Platform=new RidgeCandidateKernel(processor,Control("SERIAL"),Control("TRACE"),windows);
            return !Platform.Serial && processor!=null && !Platform.Failed;
        }

        internal RidgeCandidateKernel(Processor? processor,bool serial,bool trace,WindowProcessor? windows=null)
        {
            Serial=serial;
            this.trace=trace;
            if(serial) return;
            this.windows=windows;
            if(windows!=null && !ProbeWindows()) windowFailed=1;
            if(processor==null) return;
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
