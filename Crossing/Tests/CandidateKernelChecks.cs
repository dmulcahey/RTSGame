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
            MatchFixtures.Create(4).CheckRangeBoundary();
            Console.WriteLine($"PASS Real candidate masks, signed edges, tail, worker recovery, serial match and views. {actual}");
        }
    }
}
