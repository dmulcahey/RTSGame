#nullable enable
using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using Kernel=Crossing.RidgeCandidateKernel;

namespace Crossing
{
    internal static class CandidateKernelChecks
    {
        // Simulate a callback and the uncompiled, corrupt and throwing paths.
        // These controls cannot certify a player Burst invocation.
        private sealed class Callback
        {
            internal bool Omit,Throw,Managed,Short,DropHigh;
            internal ulong Filter(in Kernel.Column xs,in Kernel.Column ys,in Kernel.Column nextX,in Kernel.Column nextY,
                in Kernel.Bounds bounds,ulong lanes,out int compiled)
            {
                if(Throw) throw new InvalidOperationException("Injected worker failure");
                bool pair=lanes>uint.MaxValue;
                compiled=Managed ? 0 : pair && !Short ? 2 : 1;
                ulong mask=Word(xs,ys,bounds);
                if(pair && !DropHigh) mask|=(ulong)Word(nextX,nextY,bounds)<<Kernel.Width;
                return lanes & (Omit ? mask&~1UL : mask);
            }

            private static uint Word(in Kernel.Column xs,in Kernel.Column ys,in Kernel.Bounds bounds)
            {
                var x=xs; var y=ys;
                var a=MemoryMarshal.Cast<Kernel.Column,int>(MemoryMarshal.CreateReadOnlySpan(ref x,1));
                var b=MemoryMarshal.Cast<Kernel.Column,int>(MemoryMarshal.CreateReadOnlySpan(ref y,1));
                uint mask=0;
                for(int i=0;i<Kernel.Width;i++)
                    if(bounds.Contains(a[i],b[i])) mask|=1u<<i;
                return mask;
            }
        }

        internal static Kernel PackedControl() => new Kernel(new Callback().Filter,false,true);

        // Independent form of CandidateGrid.Column/Row. Saturate endpoints
        // before translating them, then truncate a clamped double quotient.
        private static Kernel.SightWindow Reference(int x,int y,in Kernel.WindowGrid g)
        {
            static int Index(long p,int origin,int pitch,int max) =>
                (int)Math.Clamp(((double)Math.Clamp(p,int.MinValue,int.MaxValue)-origin)/pitch,0,max);
            return new Kernel.SightWindow(Index(x,g.Left,g.Pitch,g.MaxC),Index(y,g.Top,g.Pitch,g.MaxR),
                Index((long)x-g.Sight,g.Left,g.Pitch,g.MaxC),Index((long)x+g.Sight,g.Left,g.Pitch,g.MaxC),
                Index((long)y-g.Sight,g.Top,g.Pitch,g.MaxR),Index((long)y+g.Sight,g.Top,g.Pitch,g.MaxR));
        }

        private enum Fault { None,Managed,Short,Skip,Throw,Stale,DropSecond,Stray }
        private sealed class WindowCallback
        {
            internal Fault Failure;
            internal int FailAt,Calls,Pairs;
            private Kernel.WindowGrid prior;
            internal int Run(in Kernel.Column x,in Kernel.Column y,in Kernel.Column nextX,in Kernel.Column nextY,
                in Kernel.WindowGrid grid,int count,ref Kernel.WindowBlock output,ref Kernel.WindowBlock nextOutput)
            {
                var failure=++Calls>FailAt ? Failure : Fault.None;
                var input=failure==Fault.Stale ? prior : grid;
                prior=grid;
                Fill(x,y,input,ref output,failure);
                if(count==2*Kernel.Width)
                {
                    Pairs++;
                    if(failure!=Fault.DropSecond) Fill(nextX,nextY,input,ref nextOutput,failure);
                }
                else if(failure==Fault.Stray) nextOutput.A.A.C=0;
                return failure==Fault.Managed ? 0 : failure==Fault.Short ? count-1 : count;
            }
            private static void Fill(in Kernel.Column x,in Kernel.Column y,in Kernel.WindowGrid input,
                ref Kernel.WindowBlock output,Fault failure)
            {
                var a=x; var b=y;
                var xs=MemoryMarshal.Cast<Kernel.Column,int>(MemoryMarshal.CreateReadOnlySpan(ref a,1));
                var ys=MemoryMarshal.Cast<Kernel.Column,int>(MemoryMarshal.CreateReadOnlySpan(ref b,1));
                var rows=MemoryMarshal.Cast<Kernel.WindowBlock,Kernel.SightWindow>(MemoryMarshal.CreateSpan(ref output,1));
                for(int i=0;i<Kernel.Width;i++)
                {
                    if(i==Kernel.Width/2 && failure==Fault.Skip) continue;
                    rows[i]=Reference(xs[i],ys[i],input);
                    if(failure==Fault.Throw) throw new InvalidOperationException("Interrupted window block.");
                }
            }
        }

        private static void SightWindows()
        {
            const int w=Kernel.Width;
            var rng=new Random(2727);
            var xs=new int[4*w+5]; var ys=new int[xs.Length];
            for(int i=0;i<xs.Length;i++)
            {
                xs[i]=(int)rng.NextInt64(int.MinValue,(long)int.MaxValue+1);
                ys[i]=(int)rng.NextInt64(int.MinValue,(long)int.MaxValue+1);
            }
            xs[1]=ys[2]=int.MinValue; xs[2]=ys[1]=int.MaxValue;
            var output=new Kernel.SightWindow[xs.Length];
            var guard=new Kernel.SightWindow(-1,-1,-1,-1,-1,-1);
            var host=new Kernel(null,false,true);
            var serial=new Kernel(null,true,true,new WindowCallback { Failure=Fault.Throw }.Run);
            var callback=new WindowCallback();
            var packed=new Kernel(null,false,true,callback.Run);
            void Check(Kernel kernel,int n,int left,int top,int pitch,int width,int height,int sight)
            {
                Array.Fill(output,guard);
                kernel.SightWindows(xs.AsSpan(1,n),ys.AsSpan(1,n),left,top,pitch,width,height,sight,output.AsSpan(1,n));
                var input=new Kernel.WindowGrid(left,top,pitch,width,height,sight);
                if(!output[0].Same(guard) || !output[n+1].Same(guard))
                    throw new InvalidOperationException("Sight preparation escaped its slice");
                for(int i=1;i<=n;i++)
                    if(!output[i].Same(Reference(xs[i],ys[i],input)))
                        throw new InvalidOperationException($"Wrong cell bounds at {i}/{n}, pitch {pitch}, sight {sight}");
            }
            var quietWorker=new WindowCallback();
            var quiet=new Kernel(null,false,false,quietWorker.Run);
            int before=quietWorker.Calls;
            Check(quiet,w+1,-w,w,3,w,w,w);
            if(quietWorker.Calls!=before+1 || quiet.WindowFailed || quiet.WindowCheckedRows!=0 ||
                quiet.WindowScalarRows!=0 || quiet.WindowBurstRows!=0)
                throw new InvalidOperationException("Untraced window dispatch or counters changed");
            int startCalls=callback.Calls,startPairs=callback.Pairs;
            long full=0,vectors=0,total=0,dispatches=0,pairs=0;
            foreach(int n in new[] { 0,1,3,4,w-1,w,w+1,2*w-1,2*w,2*w+1,3*w+1,xs.Length-2 })
            foreach(int pitch in new[] { 1,2,3,w-1,w,w+1,int.MaxValue })
            foreach(int reach in new[] { 0,1,int.MaxValue })
            {
                foreach(var kernel in new[] { serial,host,packed })
                    Check(kernel,n,int.MinValue,-w,pitch,int.MaxValue,w,reach);
                full+=n/w*w;
                pairs+=n/(2*w);
                dispatches+=(n/w+1)/2;
                vectors+=n/Vector128<int>.Count*Vector128<int>.Count;
                total+=n;
            }
            if(!Vector128.IsHardwareAccelerated) vectors=0;
            if(packed.WindowBurstCalls!=dispatches || callback.Calls-startCalls!=dispatches ||
                callback.Pairs-startPairs!=pairs || pairs==0 || packed.WindowFailed || packed.WindowBurstRows!=full || packed.WindowCheckedRows!=full ||
                packed.WindowScalarRows!=total-full || host.WindowFailed || host.WindowVectorRows!=vectors ||
                host.WindowScalarRows!=total-vectors || host.WindowCheckedRows!=vectors ||
                serial.WindowScalarRows!=total || serial.WindowFailed || serial.WindowCheckedRows!=0)
                throw new InvalidOperationException("Wrong direct window, scalar tail or serial attribution");

            // The effective reach belongs to this cut. Reuse the same input
            // columns and kernel through increases, decreases and restoration.
            int field=RidgeConfig.IndexOf("Scout.sightMm");
            var spec=RidgeConfig.Setting(field);
            var rules=RidgeConfig.Standard;
            int original=rules[field],cell=rules.Sight(Hull.Scout);
            for(int i=1;i<=w;i++) { xs[i]=(i-1)*cell; ys[i]=xs[i]-1; }
            int Reach(int value) => rules.TrySet(field,value,out var next) ? next.Sight(Hull.Scout) :
                throw new InvalidOperationException("Rejected declared sight setting");
            foreach(int value in new[] { original,spec.Max,spec.Min,original })
            {
                foreach(var kernel in new[] { serial,host,packed })
                    Check(kernel,w,0,-cell,cell,w,w,Reach(value));
            }
            if(rules.TrySet(field,spec.Max+1,out _) || rules[field]!=original)
                throw new InvalidOperationException("Invalid sight edit changed the source");
            foreach(var fault in new[] { Fault.Managed,Fault.Short,Fault.Skip,Fault.Throw,Fault.DropSecond })
            {
                if(!new Kernel(null,false,true,new WindowCallback { Failure=fault }.Run).WindowFailed)
                    throw new InvalidOperationException($"Accepted {fault} window processor");
                var test=new WindowCallback();
                var kernel=new Kernel(null,false,true,test.Run);
                test.Failure=fault;
                test.FailAt=test.Calls+1;
                Check(kernel,xs.Length-2,0,-cell,cell,w,w,cell);
                int calls=test.Calls;
                test.Failure=Fault.None;
                Check(kernel,w,0,-cell,cell,w,w,cell);
                if(!kernel.WindowFailed || kernel.WindowBurstRows!=2*w || kernel.WindowScalarRows!=xs.Length-2-w ||
                    kernel.WindowCheckedRows!=2*w || kernel.WindowBurstCalls!=1 || calls!=test.Calls)
                    throw new InvalidOperationException($"Credited or reused {fault} window processor");
            }
            if(!new Kernel(null,false,true,new WindowCallback { Failure=Fault.Stray }.Run).WindowFailed)
                throw new InvalidOperationException("Admitted a write beyond the final unpaired word");
            var stale=new WindowCallback();
            var warmed=new Kernel(null,false,true,stale.Run);
            Check(warmed,w,0,-cell,cell,w,w,Reach(spec.Min));
            stale.Failure=Fault.Stale;
            Check(warmed,w,0,-cell,cell,w,w,Reach(spec.Max));
            if(!warmed.WindowFailed || warmed.WindowBurstRows!=w || warmed.WindowScalarRows!=w)
                throw new InvalidOperationException("Admitted stale sight windows");

            void Reject(Action attempt)
            {
                Array.Fill(output,guard);
                int calls=callback.Calls;
                try { attempt(); throw new InvalidOperationException("Admitted invalid sight range"); }
                catch(ArgumentException) { }
                if(calls!=callback.Calls || output.Any(row=>!row.Same(guard)))
                    throw new InvalidOperationException("Invalid window request touched the result");
            }
            Reject(()=>packed.SightWindows(xs,ys,0,0,0,w,w,cell,output));
            Reject(()=>packed.SightWindows(xs,ys,0,0,1,0,w,cell,output));
            Reject(()=>packed.SightWindows(xs,ys,0,0,1,w,0,cell,output));
            Reject(()=>packed.SightWindows(xs,ys,0,0,1,w,w,-1,output));
            Reject(()=>packed.SightWindows(xs,ys.AsSpan(1),0,0,1,w,w,cell,output));
            Reject(()=>packed.SightWindows(xs,ys,0,0,1,w,w,cell,output.AsSpan(1)));
            Reject(()=>packed.SightWindows(MemoryMarshal.Cast<Kernel.SightWindow,int>(output).Slice(0,ys.Length),
                ys,0,0,1,w,w,cell,output));
            Console.WriteLine($"Direct host windows {host.WindowTrace()}");
        }

        private static void Pairs()
        {
            const int w=Kernel.Width;
            const ulong bits=(1UL<<63)|(7UL<<w)|0x80000003u;
            // Two nonadjacent, unaligned words, a poisoned gap and a tail.
            var xs=new int[3*w+5]; var ys=new int[xs.Length];
            var x=xs.AsSpan(1,xs.Length-2); var y=ys.AsSpan(1,x.Length);
            x.Slice(w,w).Fill(int.MaxValue);
            x[1]=int.MinValue; y[w-1]=int.MaxValue;
            x[2*w]=-1; y[2*w+1]=2; x[2*w+2]=1;
            var box=new Kernel.Bounds(0,0,1);
            var reference=new Kernel(null,true,true);
            var vector=new Kernel(null,false,true);
            var kernel=PackedControl();
            const ulong expected=1UL|(5UL<<w)|(1UL<<63);
            if(reference.SelectBatch(x,y,0,2,box,bits,true)!=expected ||
                vector.SelectBatch(x,y,0,2,box,bits,true)!=expected ||
                kernel.SelectBatch(x,y,0,2,box,bits,false)!=expected ||
                kernel.Failed || kernel.BurstSightWords!=2 || kernel.BurstPairs!=1 ||
                kernel.BurstCalls!=1 || kernel.BurstLanes!=7 || reference.BurstPairs!=0 ||
                vector.VectorPairs!=(Vector128.IsHardwareAccelerated ? 1 : 0))
                throw new InvalidOperationException("Incomplete, displaced or unbatched candidate pair");
            foreach(var (first,next,lanes) in new[] { (2,0,bits), (0,0,bits), (0,3,bits),
                (0,2,(1UL<<w)|3UL), (0,2,(3UL<<w)|1UL) })
            {
                try
                {
                    kernel.SelectBatch(x,y,first,next,box,lanes,true);
                    throw new InvalidOperationException("Invalid or partial pair admitted");
                }
                catch(ArgumentOutOfRangeException error) when(error.ParamName=="next") { }
            }
            if(!new Kernel(new Callback { Short=true }.Filter,false,true).Failed ||
                !new Kernel(new Callback { DropHigh=true }.Filter,false,true).Failed)
                throw new InvalidOperationException("Incomplete pair accepted during enrollment");
            for(int failure=0;failure<3;failure++)
            {
                var callback=new Callback();
                var faulty=new Kernel(callback.Filter,false,true);
                callback.Short=failure==0;
                callback.DropHigh=failure==1;
                callback.Throw=failure==2;
                if(faulty.SelectBatch(x,y,0,2,box,bits,true)!=expected || !faulty.Failed ||
                    faulty.BurstPairs!=0 || faulty.BurstWords!=0 || faulty.BurstCalls!=0)
                    throw new InvalidOperationException("Partial result credited or returned after failure");
                callback.Short=callback.DropHigh=callback.Throw=false;
                if(faulty.SelectBatch(x,y,0,2,box,bits,true)!=expected || faulty.BurstCalls!=0)
                    throw new InvalidOperationException("Used a retired candidate processor");
            }
        }

        internal static void Run()
        {
            Pairs();
            SightWindows();
            var scalar=new Kernel(null,true,true);
            var automatic=new Kernel(null,false,true);
            var rng=new Random(37183);
            int[] x=new int[Kernel.Width*2+3],y=new int[x.Length];
            for(int i=0;i<x.Length;i++) { x[i]=rng.Next(-256,257); y[i]=rng.Next(-256,257); }
            x[0]=int.MinValue; x[1]=int.MaxValue; y[0]=y[1]=0;
            for(int trial=0;trial<Kernel.Width*2;trial++)
            {
                int cx=x[trial],cy=y[trial],radius=trial%3==0 ? 0 : trial%3==1 ? int.MaxValue : rng.Next(256);
                var box=new Kernel.Bounds(cx,cy,radius);
                for(int word=0;word<=2;word++)
                {
                    int start=word*Kernel.Width;
                    uint bits=word==2 ? 7u : trial%2==0 ? uint.MaxValue : (uint)rng.NextInt64(1L<<Kernel.Width);
                    uint expected=0;
                    for(int i=0;i<Kernel.Width;i++)
                        if((bits & (1u<<i))!=0 && Math.Abs((long)x[start+i]-cx)<=radius &&
                            Math.Abs((long)y[start+i]-cy)<=radius) expected|=1u<<i;
                    if(scalar.Select(x,y,word,box,bits,true)!=expected ||
                        automatic.Select(x,y,word,box,bits,true)!=expected)
                        throw new InvalidOperationException($"Inclusive bounds drift at word {word}, trial {trial}");
                }
            }
            if(Vector128.IsHardwareAccelerated && automatic.VectorWords==0 || scalar.VectorWords!=0)
                throw new InvalidOperationException("Wrong vector/serial control");
            if(!new Kernel(new Callback { Omit=true }.Filter,false,true).Failed ||
                !new Kernel(new Callback { Managed=true }.Filter,false,true).Failed)
                throw new InvalidOperationException("Incomplete or uncompiled callback admitted");

            var callback=new Callback();
            var injected=new Kernel(callback.Filter,false,true);
            var all=new Kernel.Bounds(0,0,int.MaxValue);
            uint control=scalar.Select(x,y,0,all,uint.MaxValue,false);
            if(injected.Select(x,y,0,all,uint.MaxValue,false)!=control ||
                injected.BurstSightWords!=1 || injected.BurstCombatWords!=0 ||
                injected.Select(x,y,0,all,uint.MaxValue,true)!=control ||
                injected.BurstCombatWords!=1 || injected.BurstWords!=2 ||
                !injected.ToString().Contains("burstCombatWords=1 burstSightWords=1"))
                throw new InvalidOperationException("Packed callback attributed to the wrong phase");
            // The tail is the active roster, even when the backing allocation
            // still holds a second full word from an earlier larger force.
            var tail=x.AsSpan(1,Kernel.Width+2);
            var ty=y.AsSpan(1,tail.Length);
            if(injected.Select(tail,ty,1,all,3u,true)!=scalar.Select(tail,ty,1,all,3u,true) ||
                injected.BurstWords!=2)
                throw new InvalidOperationException("Packed a partial active word");
            try
            {
                injected.Select(tail,ty,1,all,7u,true);
                throw new InvalidOperationException("Read an inactive candidate lane");
            }
            catch(ArgumentOutOfRangeException error) when(error.ParamName=="bits") { }
            var quiet=new Kernel(callback.Filter,false,false);
            var managed=new Kernel(callback.Filter,false,true);
            if(quiet.Select(x,y,0,all,uint.MaxValue,true)!=control || quiet.BurstWords!=0 ||
                injected.Select(x,y,0,all,2,true)!=(control&2) || injected.BurstWords!=2)
                throw new InvalidOperationException("Untraced or single-candidate word counted as packed");
            callback.Managed=true;
            if(managed.Select(x,y,0,all,uint.MaxValue,true)!=control || !managed.Failed || managed.BurstWords!=0)
                throw new InvalidOperationException("Uncompiled callback counted as packed combat");
            callback.Throw=true;
            if(injected.Select(x,y,0,all,uint.MaxValue,false)!=control || !injected.Failed || injected.BurstWords!=2)
                throw new InvalidOperationException("Worker failure did not recover the full word");

            DuelChecks.CandidateKernelComparison(new Callback().Filter);
        }
    }

    public sealed partial class Duel
    {
        // Return slices with a nonzero offset just as the native adapter
        // supplies spans with no implicit conversion to managed arrays.
        internal sealed class GridAllocator : IActorAllocator
        {
            internal int Live,Issued,Masks;
            internal bool ShortMask;
            public IActorList<T> AllocateList<T>(int capacity) where T:unmanaged =>
                new WorkRows<T>(Allocate<T>(capacity));
            public IActorColumn<T> Allocate<T>(int length,bool bits=false) where T:unmanaged
            {
                if(bits)
                {
                    if(typeof(T)!=typeof(uint) && typeof(T)!=typeof(ulong)) throw new InvalidOperationException("Wrong mask word type");
                    Masks++;
                    if(ShortMask) { ShortMask=false; length--; }
                }
                Live++;
                Issued++;
                return new Block<T>(this,length);
            }

            private sealed class Block<T> : IActorColumn<T> where T:unmanaged
            {
                private readonly GridAllocator owner;
                private T[]? storage;
                public Span<T> Span => storage==null ? throw new ObjectDisposedException("Grid column") :
                    storage.AsSpan(1,storage.Length-2);
                internal Block(GridAllocator owner,int size)
                {
                    this.owner=owner;
                    storage=new T[size+2];
                }
                public void Dispose()
                {
                    if(storage==null) throw new InvalidOperationException("Repeated column release");
                    storage=null;
                    owner.Live--;
                }
            }
        }

        internal ActorLease CheckGridAttachment(GridAllocator allocator)
        {
            var grid=candidates!;
            grid.Build(this,RidgePhase.Combat);
            grid.VolleyOrigins(this);
            var x=grid.X.ToArray();
            var owners=grid.ExcludeNonHostile(0).ToArray();
            var points=grid.Points.ToArray();
            var rows=grid.Selection();
            grid.Targets(rows,0,0,int.MaxValue);
            var expected=rows.ToArray();
            var lease=OwnActorColumns(allocator);
            try
            {
                int before=allocator.Masks;
                allocator.ShortMask=true;
                try
                {
                    grid.Enroll(this);
                    throw new InvalidOperationException("An undersized phase column was accepted");
                }
                catch(InvalidOperationException error) when(error.Message=="Incomplete phase column.") { }

                // Retry through the actual cache-hit path. No invalidated grid
                // or second authoritative roster should be needed to recover.
                grid.BuildSensors(this,null);
                if(allocator.Masks<before+4 || !grid.X.SequenceEqual(x) ||
                    !grid.ExcludeNonHostile(0).SequenceEqual(owners) || !grid.Points.SequenceEqual(points))
                    throw new InvalidOperationException("Late enrollment lost coordinates or masks");
                rows=grid.Selection();
                grid.Targets(rows,0,0,int.MaxValue);
                if(!rows.SequenceEqual(expected)) throw new InvalidOperationException("Lost candidate cell range");
                int issued=allocator.Issued;
                grid.BuildSensors(this,null);
                if(allocator.Issued!=issued) throw new InvalidOperationException("Reallocated unchanged grid");
                return lease;
            }
            catch { lease.Dispose(); throw; }
        }

        internal void CheckOrderedBatch(Kernel kernel,bool callback)
        {
            const int w=Kernel.Width;
            using var edit=new Scenario.Edit(this);
            units.Clear();
            int x=RidgeLayout.OriginX,y=layout.MainY;
            for(int i=0;i<3*w+3;i++)
                RidgeAdd(0,i==1 ? Hull.Base : Hull.Patrol,(x+(i&1),y));
            CandidateKernel=kernel;
            var grid=new CandidateGrid();
            grid.Build(this,RidgePhase.Combat);
            var rows=grid.Selection();
            grid.Targets(rows,x,y,int.MaxValue);
            var excluded=new uint[CandidateWords(units.Count)];
            excluded[1]=uint.MaxValue; // separated words in one summary
            excluded[2]=1u;
            var early=new CandidateRows(rows,units.Count,excluded,new CandidateWindow(grid,x,y,0,true));
            if(early.Next()!=0 || kernel.CombatWords!=2 || kernel.ReadCombat!=0)
                throw new InvalidOperationException("Early exit counted an unused high word");
            foreach(bool combat in new[] { true,false })
            {
                var scan=new CandidateRows(rows,units.Count,excluded,new CandidateWindow(grid,x,y,0,combat));
                for(int i=0;i<units.Count;i++)
                {
                    if(i>=w && i<=2*w) continue;
                    if((i&1)==0 || (combat && i==1)) // combat retains the base surface
                        if(scan.Next()!=i) throw new InvalidOperationException($"Lost ordered candidate {i}");
                }
                if(scan.Next()!=-1 || !scan.OccupiedCells)
                    throw new InvalidOperationException("Duplicate candidate or missing occupancy");
            }
            var misses=new CandidateRows(rows,units.Count,excluded,new CandidateWindow(grid,x,y+1,0,false));
            int burst=callback ? 4 : 0;
            int vectors=!callback && !kernel.Serial && Vector128.IsHardwareAccelerated ? 4 : 0;
            if(misses.Next()!=-1 || !misses.OccupiedCells || kernel.BurstPairs!=burst || kernel.BurstCalls!=burst ||
                kernel.VectorPairs!=vectors || kernel.ReadCombat!=1 || kernel.ReadSight!=2 || kernel.Failed)
                throw new InvalidOperationException("Paired misses, partial tail or high-word consumption changed");
        }

        internal void CheckRangeBoundary()
        {
            using var edit=new Scenario.Edit(this);
            units.Clear();
            var grid=new CandidateGrid();
            int x=RidgeLayout.OriginX,y=layout.MainY,reach=Config.Reach(Hull.Patrol);
            var gun=RidgeAdd(0,Hull.Patrol,(x,y));
            var other=RidgeAdd(2,Hull.Patrol,(x+reach+1,y));
            void AssertRow(int expected)
            {
                grid.Build(this,RidgePhase.Combat);
                var rows=grid.Selection();
                grid.Targets(rows,x,y,reach);
                var scan=new CandidateRows(rows,units.Count,grid.ExcludeNonHostile(gun.Seat),
                    new CandidateWindow(grid,x,y,reach,true));
                if(scan.Next()!=expected || !scan.OccupiedCells || scan.Next()!=-1)
                    throw new InvalidOperationException("Range filtering changed a broad-phase deadline or boundary");
            }
            AssertRow(-1);
            other.X--;
            AssertRow(1);
            units.Remove(other);
            // A base's centre is out of range. Its near face remains legal.
            var hq=RidgeAdd(2,Hull.Base,(x+reach+1,y));
            AssertRow(1);
            if(!InFireRange(gun,hq)) throw new InvalidOperationException("Missing surface control");
        }

        internal void StageKernelCombatWord(int shooterId,int priorId)
        {
            using var edit=new Scenario.Edit(this);
            var shooter=Find(shooterId)!;
            var prior=Find(priorId)!;
            if(units.Hot.Rank(prior.Row)/Kernel.Width!=units.Count/Kernel.Width)
                throw new InvalidOperationException("The reserve would split the two combat candidates");
            int gap=Scale.Gap(Hull.Patrol,Hull.Patrol);
            long earlier=RidgeSpan(shooter.MapX,shooter.MapY,prior.MapX,prior.MapY);
            var range=LiveFireRange(shooter);
            // The previous cue narrows the ordered search to the prior
            // target's distance. Put the alternate inside that square and
            // keep the original, nearer target first in firing order.
            foreach(int offset in new[]{gap,-gap})
            {
                int x=prior.MapX,y=prior.MapY+offset;
                var shot=new RidgeShotLine(shooter.MapX,shooter.MapY,x,y);
                if(shot.Square<=earlier || Math.Abs((long)y-shooter.MapY)>Math.Sqrt(earlier) ||
                    !range.Contains(Config,CurrentPassages,shot.X,shot.Y,shot) ||
                    !CurrentPassages.FireLine(shot.X,shot.Y,x,y) ||
                    !OpenProjectStand(Hull.Patrol,x,y)) continue;
                RidgeAdd(prior.Seat,Hull.Patrol,(x,y)).Fire=FirePolicy.Hold;
                CompleteEngagementWord();
                return;
            }
            throw new InvalidOperationException("No legal alternate inside the prior combat search");
        }

        private void CompleteEngagementWord()
        {
            // The central engagement is staged after the sensor reserve.
            // Complete its final active word with distant held actors so
            // combat can read full columns without moving or rekeying actors.
            int pending=(Kernel.Width-units.Count%Kernel.Width)%Kernel.Width;
            if(pending==0) return;
            const Hull kind=Hull.Patrol;
            int gap=Scale.Gap(kind,kind);
            int isolation=RidgeTactics.MaximumSight(Config,Config.Sight(kind))+
                Config.Reach(Hull.Heavy)+gap;
            for(int dx=isolation;dx<layout.Margin-gap && pending>0;dx+=gap)
            for(int y=layout.Top+gap;y<layout.Bottom-gap && pending>0;y+=gap)
            {
                int x=RidgeLayout.OriginX-dx;
                if(!OpenProjectStand(kind,x,y)) continue;
                RidgeAdd(0,kind,(x,y)).Fire=FirePolicy.Hold;
                pending--;
            }
            if(pending!=0) throw new InvalidOperationException("No isolated ground to complete the combat word");
            InvalidateDerived();
        }
    }

    public static partial class DuelChecks
    {
        internal static void CandidateKernelComparison(Kernel.Processor callback)
        {
            // Deployments normally draw independent private deposits. Give
            // each kernel its own game on one authoritative survey.
            var roster=new RidgeRoster(MatchFixtures.People(4));
            var survey=RidgeMap.Reference.ForRoster(roster).WithPrivateDeposits();
            Duel Open(bool serial,Kernel.Processor? processor=null)
            {
                var game=new Duel(new RidgeDeployment(roster,survey,MatchFixtures.Rules(roster.Count)));
                game.CandidateKernel=new Kernel(processor,serial,true);
                CommitRoster(game);
                var (shooter,prior)=game.StageEngagementComparison(false);
                game.StageKernelCombatWord(shooter,prior);
                return game;
            }
            var reference=Open(true,callback);
            var parallel=Open(false);
            var bound=Open(false,callback);
            var initial=reference.SaveState();
            Require(parallel.SaveState().SequenceEqual(initial) && bound.SaveState().SequenceEqual(initial),
                "Candidate kernels started from different states");
            var allocator=new Duel.GridAllocator();
            using var lease=bound.CheckGridAttachment(allocator);
            int start=reference.Tick;
            for(int i=0;i<2;i++)
            {
                parallel.Step();
                bound.Step();
                reference.Step();
                var expected=reference.SaveState();
                Require(parallel.SaveState().SequenceEqual(expected) && bound.SaveState().SequenceEqual(expected),
                    "Candidate kernel changed state");
                for(int seat=0;seat<parallel.SeatCount;seat++)
                {
                    var view=SeatPacket(reference.View(seat));
                    Require(SeatPacket(parallel.View(seat)).SequenceEqual(view) &&
                        SeatPacket(bound.View(seat)).SequenceEqual(view),
                        $"Candidate kernel changed private view {seat}");
                }
            }
            var actual=parallel.CandidateKernel;
            var packed=bound.CandidateKernel;
            Console.WriteLine($"Live serial {reference.CandidateKernel} {reference.CandidateKernel.BatchTrace()}");
            Console.WriteLine($"Live host {actual} {actual.BatchTrace()}");
            Console.WriteLine($"Live callback {packed} {packed.BatchTrace()}");
            Require(!packed.Failed && packed.BurstCombatWords>0 && packed.BurstCombatWords<=packed.CombatWords &&
                packed.BurstSightWords>0 && packed.BurstSightWords<=packed.SightWords &&
                actual.BurstWords==0 && reference.CandidateKernel.BurstWords==0,
                "Wrong callback counts for live combat, sight, host or serial execution");
            Require(actual.CombatWords>0 && actual.SightWords>0 &&
                (!Vector128.IsHardwareAccelerated || actual.VectorWords>0) && reference.CandidateKernel.VectorWords==0,
                "Missing real combat, sight or serial control");
            lease.Dispose();
            Require(allocator.Live==0,"Candidate columns survived the last reader");
            Scenario.ObserveDirectOutcome("CANDIDATE_KERNEL","live-kernel-parity",
                new { StartTick=start, SerialTick=reference.Tick, HostTick=parallel.Tick, PackedTick=bound.Tick,
                    SeatCount=reference.SeatCount, CombatWords=packed.BurstCombatWords,
                    SightWords=packed.BurstSightWords, Failed=packed.Failed, Live=allocator.Live });
            MatchFixtures.Create(4).CheckRangeBoundary();
            var orderedVector=new Kernel(null,false,true);
            foreach(var kernel in new[] { new Kernel(null,true,true), orderedVector, CandidateKernelChecks.PackedControl() })
            {
                var ordered=MatchFixtures.Create(4);
                using(ordered.OwnActorColumns(allocator))
                    ordered.CheckOrderedBatch(kernel,!kernel.Serial && kernel!=orderedVector);
                Require(allocator.Live==0,"Paired scan retained a grid column");
            }
            Scenario.ObserveDirectOutcome("CANDIDATE_KERNEL","ordered-kernel-column-release",
                new { Live=allocator.Live, HostBurst=orderedVector.BurstWords });
            Console.WriteLine($"Ordered host scan {orderedVector.BatchTrace()}");
            Console.WriteLine($"PASS Real candidate masks, signed edges, tail, worker recovery, serial match and views. {actual}");
        }
    }
}
