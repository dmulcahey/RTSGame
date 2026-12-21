#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Member = Crossing.RidgeFormation.Member;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static void ScratchChecks()
        {
            var game=CapacityGame(solo:false);
            game.CheckDetourScratch();
            var view=game.View(0);
            int count=RidgeFormation.RegionalMinimum*16;
            var team=Enumerable.Range(1,count).Select(i=>new Contact(view.Layout.Scale)
                { Id=i,Seat=0,Kind=Hull.Worker,Health=1 }).ToArray();
            // Interleave idle reservations and reverse report order. A blocked
            // aim exercises the complete repair queue without terrain noise.
            var rows=team.SelectMany(c=>new[]{c,new Contact(view.Layout.Scale)
                { Id=count+c.Id,Seat=0,Kind=Hull.Worker,Health=1 }}).Reverse().ToArray();
            view.Units=rows;
            RidgeFormation.Result Prepare(Contact[] selected) =>
                RidgeFormation.Prepare(view,selected,int.MinValue/2,0,RidgeFormation.DefaultPitch);
            bool Rejected(params Contact[] selected)
            {
                try { Prepare(selected); return false; }
                catch(ArgumentException) { return true; }
            }
            Require(Rejected(team[0],team[0]) && Rejected(new Contact(view.Layout.Scale)
                { Id=team[0].Id,Seat=0,Kind=Hull.Worker,Health=1 }),"Accepted repeated or stale membership");
            long least=long.MaxValue;
            for(int trial=0;trial<4;trial++)
            {
                var pool=System.Buffers.ArrayPool<bool>.Shared;
                var dirty=pool.Rent(rows.Length);
                Array.Fill(dirty,true);
                pool.Return(dirty);
                long start=GC.GetAllocatedBytesForCurrentThread();
                var plan=Prepare(team);
                long bytes=GC.GetAllocatedBytesForCurrentThread()-start;
                if(trial>0) least=Math.Min(least,bytes);
                Require(plan.Assigned.Count==0 && plan.Unassigned.SequenceEqual(Enumerable.Range(1,count)) &&
                    plan.Probes<12L*count,"Poisoned formation selection or repair rows changed work or outcome");
            }
            // Allow the result's member capacity, refusal IDs, and one more
            // member buffer for dictionaries and runtime variation.
            long budget=(2*System.Runtime.CompilerServices.Unsafe.SizeOf<Member>()+sizeof(int))*(long)count;
            Require(least<=budget,$"Warmed formation preparation used {least} bytes, budget {budget}");
            Console.WriteLine($"PASS scratch detour overlap and unwind, {count} prepared refusals {least}/{budget} bytes");
        }

        private static void FormationStorage(RidgeScaleSnapshot scale,int pitch)
        {
            // One-based links must keep both endpoints. Four total rows put
            // the origin and the sites eight cells east and west in the same
            // initial bucket. Both occupied points must survive collisions.
            static Member Worker(int id,int x)=>new Member(id,Hull.Worker,x,0);
            var group=new[]{Worker(9,0),Worker(1,0),Worker(4,8*pitch)};
            var held=new[]{Worker(2,-8*pitch)};
            bool Fits(Hull kind,int x,int y)=>y==0 && (x==0 || Math.Abs(x)==8*pitch);
            var placed=RidgeFormation.Assign(scale,pitch,group,held,Fits,0,0,0,0);
            Require(placed.Assigned.SequenceEqual(new[]{group[1],group[2]}) &&
                placed.Unassigned.SequenceEqual(new[]{9}) && group[0].Id==9,
                "Cell collision lost a reservation or changed input order");
            bool nested=false;
            bool Reenter(Hull kind,int x,int y)
            {
                if(x!=0 && !nested)
                {
                    nested=true;
                    var inner=RidgeFormation.Assign(scale,pitch,group,held,(_,_,_)=>false,0,0,0,0);
                    Require(inner.Assigned.Count==0 && inner.Unassigned.SequenceEqual(new[]{1,4,9}),
                        "Nested assignment retained a stale slot");
                }
                return Fits(kind,x,y);
            }
            var again=RidgeFormation.Assign(scale,pitch,group,held,Reenter,0,0,0,0);
            Require(nested && again.Assigned.SequenceEqual(placed.Assigned) &&
                again.Unassigned.SequenceEqual(placed.Unassigned),"Overlapping plans shared scratch storage");

            // Compare warmed work against the payload of the returned rows.
            // Allow two additional complete row buffers for runtime variance.
            // Per-cell list creation exceeds this even on an open translation.
            const int side=64;
            var field=Enumerable.Range(0,side*side).Select(i=>
                new Member(i+1,Hull.Worker,i%side*pitch,i/side*pitch)).ToArray();
            long rowBytes=System.Runtime.CompilerServices.Unsafe.SizeOf<Member>()*(long)field.Length;
            long least=long.MaxValue;
            for(int trial=0;trial<4;++trial)
            {
                long start=GC.GetAllocatedBytesForCurrentThread();
                var plan=RidgeFormation.Assign(scale,pitch,field,Array.Empty<Member>(),(_,_,_)=>true,0,0,0,0);
                long bytes=GC.GetAllocatedBytesForCurrentThread()-start;
                if(trial!=0) least=Math.Min(least,bytes);
                Require(plan.Assigned.SequenceEqual(field) && plan.Unassigned.Count==0,
                    "Reused formation storage changed a translated slot");
            }
            Require(least<=3*rowBytes,$"Formation allocation grew to {least} bytes for {rowBytes} output bytes");
            Console.WriteLine($"PASS formation storage {field.Length} members {least} bytes for {rowBytes} output bytes");
        }

        private static void FormationWork(RidgeScaleSnapshot scale,int pitch)
        {
            ScratchChecks();
            FormationStorage(scale,pitch);
            // On the same crowded workload, allow region edges to cost extra
            // but reject a return to scanning all pairs (roughly 4x per doubling).
            static bool WithinBudget(long prior,long next) => prior>0 && next>0 && next<=3*prior;
            static long AllPairs(long n) => n*(n-1)/2;
            Require(WithinBudget(128,256) && !WithinBudget(AllPairs(128),AllPairs(256)),
                "Formation growth guard must accept linear work and reject all-pairs work");
            var counts=new List<string>();
            long probes=0,pairs=0;
            for (int n=128;n<=4096;n*=2)
            {
                var group=Enumerable.Range(1,n).Select(id=>new Member(id,Hull.Worker,0,0)).ToArray();
                var plan=RidgeFormation.Assign(scale,pitch,group,Array.Empty<Member>(),(_,_,_)=>true,0,0,0,0);
                counts.Add($"{n}/{plan.Probes}/{plan.Comparisons}");
                Require(plan.Assigned.Count==n && plan.Unassigned.Count==0 &&
                    (n==128 || WithinBudget(probes,plan.Probes) && WithinBudget(pairs,plan.Comparisons)),
                    $"Formation work exceeded budget or lost members at {n}: probes {probes}->{plan.Probes}, " +
                    $"pairs {pairs}->{plan.Comparisons}");
                probes=plan.Probes;
                pairs=plan.Comparisons;
            }
            Console.WriteLine("PASS formation n/probes/pairs "+string.Join(" ",counts)+" quadratic rejected");

            // Every subset of six sites in one repair region. The origin is
            // blocked. Restart a full row-major scan for each member, testing
            // every reservation directly, without buckets or shared cursors.
            var members=new[]{new Member(3,Hull.Worker,0,0),new Member(2,Hull.Heavy,0,0),
                new Member(1,Hull.Worker,0,0)};
            var sites=(from y in new[]{-pitch,pitch} from x in new[]{-pitch,0,pitch} select (x,y)).ToArray();
            int gap=scale.Gap(Hull.Worker,Hull.Procession);
            int masks=1<<sites.Length;
            for (int inset=0;inset<=1;inset++)
            for (int mask=0;mask<masks;mask++)
            {
                var held=new Member(4,Hull.Procession,-pitch-gap+inset,-pitch);
                bool Open(Hull kind,int x,int y)
                {
                    int i=Array.IndexOf(sites,(x,y));
                    return i>=0 && (mask & (1<<i))!=0;
                }
                var plan=RidgeFormation.Assign(scale,pitch,members,new[]{held},Open,0,0,0,0);
                var expected=new List<Member>();
                var refused=new List<int>();
                foreach (var member in members.OrderBy(m=>m.Id))
                {
                    bool placed=false;
                    for (int i=0;i<sites.Length;i++)
                    {
                        if ((mask & (1<<i))==0) continue;
                        var (x,y)=sites[i];
                        bool Clear(Member other)
                        {
                            long dx=x-other.X,dy=y-other.Y;
                            long distance=Math.Max(pitch,scale.Gap(member.Kind,other.Kind));
                            return dx*dx+dy*dy>=distance*distance;
                        }
                        if (!Clear(held) || !expected.All(Clear)) continue;
                        expected.Add(new Member(member.Id,member.Kind,x,y));
                        placed=true;
                        break;
                    }
                    if (!placed) refused.Add(member.Id);
                }
                Require(plan.Assigned.SequenceEqual(expected) && plan.Displaced.SequenceEqual(expected.Select(m=>m.Id)) &&
                    plan.Unassigned.SequenceEqual(refused),$"Formation exhaustive mismatch mask={mask} inset={inset}");
            }
            Console.WriteLine($"PASS formation brute-force oracle {2*masks} mixed problems including exact and short gaps");
        }
    }
}
