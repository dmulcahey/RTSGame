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
            internal bool Omit,Throw,Managed;
            internal uint Filter(in Kernel.Column xs,in Kernel.Column ys,in Kernel.Bounds bounds,out int compiled)
            {
                if(Throw) throw new InvalidOperationException("Injected worker failure");
                compiled=Managed ? 0 : 1;
                var x=xs; var y=ys;
                var a=MemoryMarshal.Cast<Kernel.Column,int>(MemoryMarshal.CreateReadOnlySpan(ref x,1));
                var b=MemoryMarshal.Cast<Kernel.Column,int>(MemoryMarshal.CreateReadOnlySpan(ref y,1));
                uint mask=0;
                for(int i=0;i<Kernel.Width;i++)
                    if(bounds.Contains(a[i],b[i])) mask|=1u<<i;
                return Omit ? mask&~1u : mask;
            }
        }

        internal static Kernel PackedControl() => new Kernel(new Callback().Filter,false,true);

        internal static void Run()
        {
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
    }

    public static partial class DuelChecks
    {
        internal static void CandidateKernelComparison(Kernel.Processor callback)
        {
            static Duel Open(bool serial,Kernel.Processor? processor=null)
            {
                var game=MatchFixtures.Create(4);
                game.CandidateKernel=new Kernel(processor,serial,true);
                CommitRoster(game);
                game.StageEngagementComparison(false);
                return game;
            }
            var reference=Open(true,callback);
            var parallel=Open(false);
            var bound=Open(false,callback);
            var allocator=new Duel.GridAllocator();
            using var lease=bound.CheckGridAttachment(allocator);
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
            Require(!packed.Failed && packed.BurstCombatWords>0 && packed.BurstCombatWords<=packed.CombatWords &&
                packed.BurstSightWords>0 && packed.BurstSightWords<=packed.SightWords &&
                actual.BurstWords==0 && reference.CandidateKernel.BurstWords==0,
                "Wrong callback counts for live combat, sight, host or serial execution");
            Require(actual.CombatWords>0 && actual.SightWords>0 &&
                (!Vector128.IsHardwareAccelerated || actual.VectorWords>0) && reference.CandidateKernel.VectorWords==0,
                "Missing real combat, sight or serial control");
            lease.Dispose();
            Require(allocator.Live==0,"Candidate columns survived the last reader");
            MatchFixtures.Create(4).CheckRangeBoundary();
            Console.WriteLine($"PASS Real candidate masks, signed edges, tail, worker recovery, serial match and views. {actual}");
        }
    }
}
