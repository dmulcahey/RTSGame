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

        // SCALE pins the existing 12x12 search order, including all four
        // corners and the radius change one member beyond a full square.
        // Revisit this independent fixture if the placement policy changes.
        private static void FormationRings()
        {
            const int side=12, area=side*side;
            var scale=RidgeScale.Default;
            int gap=scale.Gap(Hull.Worker,Hull.Worker);
            static Member Worker(int id,int x=0)=>new Member(id,Hull.Worker,x,0);
            foreach(var (count,radius) in new[]{(1,1),(area,1),(area+1,2),(64*area+1,9)})
            {
                var members=Enumerable.Range(1,count).Select(i=>Worker(i)).ToArray();
                int pitch=gap+radius;
                const int aimX=-127,aimY=339;
                var expected=new List<(int,int)>();
                void Add(int rx,int ry)
                {
                    for(int y=-side/2;y<side/2;y++)
                    for(int x=-side/2;x<side/2;x++)
                        expected.Add((aimX+(rx*side+x)*pitch,aimY+(ry*side+y)*pitch));
                }
                Add(0,0);
                for(int r=1;r<=radius;r++)
                for(int k=-r;k<r;k++)
                {
                    Add(r,k); Add(-k,r); Add(-r,-k); Add(k,-r);
                }
                int probe=0;
                bool Closed(Hull kind,int x,int y)
                {
                    int i=probe++-count;
                    if((x,y)!=(i<0 ? (aimX,aimY) : expected[i]))
                        throw new InvalidOperationException($"Formation region order changed at {count}/{i}");
                    return false;
                }
                var plan=RidgeFormation.Assign(scale,pitch,members,Array.Empty<Member>(),Closed,0,0,aimX,aimY);
                Require(probe==count+expected.Count && plan.Probes==probe && plan.Comparisons==0 &&
                    plan.RepairRegions==expected.Count/area && plan.Unassigned.SequenceEqual(Enumerable.Range(1,count)),
                    $"Formation exhausted the wrong footprint for {count} members");
            }

            // One beyond a full square enables ring two. Reverse which
            // kind finds the closer slot. Even after a heavy exhausts its
            // search, the worker resumes in its own productive region.
            for(int ring=1;ring<=2;ring++)
            {
                int pitch=Math.Max(gap,Math.Max(scale.Gap(Hull.Heavy,Hull.Heavy),scale.Gap(Hull.Worker,Hull.Heavy)));
                int span=side*pitch,w=ring*span,h=(3-ring)*span;
                var members=Enumerable.Range(1,area+1).Select(i=>i switch
                {
                    1 or 4=>Worker(i), 2 or 3=>new Member(i,Hull.Heavy,0,0),
                    _=>Worker(i,3*span+2*i*pitch)
                }).ToArray();
                bool Open(Hull kind,int x,int y)=>x>3*span || (kind==Hull.Heavy
                    ? (x,y)==(h,-h) : y==-w && (x==w || x==w+2*pitch));
                var plan=RidgeFormation.Assign(scale,pitch,members,Array.Empty<Member>(),Open,0,0,0,0);
                var assigned=new[]{new Member(1,Hull.Worker,w,-w),new Member(2,Hull.Heavy,h,-h),
                    new Member(4,Hull.Worker,w+2*pitch,-w)}.Concat(members.Skip(4));
                int earlier=(2*ring-1)*(2*ring-1);
                int workerSlots=earlier*area+side/2*side+side/2+3;
                const int heavyRegions=5*5;
                Require(plan.Assigned.SequenceEqual(assigned) && plan.Displaced.SequenceEqual(new[]{1,2,4}) &&
                    plan.Unassigned.SequenceEqual(new[]{3}) && plan.RepairRegions==heavyRegions+earlier+1 &&
                    plan.Probes==members.Length+heavyRegions*area+workerSlots && plan.Comparisons==0,
                    "Interleaved kinds skipped or repeated a productive overflow region");
                Console.WriteLine($"PASS formation interleaved worker ring {ring} after heavy success and exhaustion");
            }

            // Exactly one worker needs the first overflow slot. Subtract
            // intact plan storage at the same population. A materialized
            // square of unused regions grows even for this constant repair.
            long Extra(int count)
            {
                var members=Enumerable.Range(1,count).Select(i=>Worker(i,i==1 ? 0 : 2*(side+i)*gap)).ToArray();
                int edge=side/2*gap;
                bool Fits(Hull kind,int x,int y)=>x>2*edge || (x,y)==(edge,-3*edge);
                long Bytes(Func<Hull,int,int,bool> fits,bool repair)
                {
                    long least=long.MaxValue;
                    for(int trial=0;trial<4;trial++)
                    {
                        long start=GC.GetAllocatedBytesForCurrentThread();
                        var plan=RidgeFormation.Assign(scale,gap,members,Array.Empty<Member>(),fits,0,0,0,0);
                        long bytes=GC.GetAllocatedBytesForCurrentThread()-start;
                        if(trial>0) least=Math.Min(least,bytes);
                        Require(plan.Assigned.Count==count && plan.Comparisons==0 &&
                            plan.Probes==count+(repair ? area+1 : 0) && plan.RepairRegions==(repair ? 2 : 0) &&
                            (plan.Assigned[0].X,plan.Assigned[0].Y)==(repair ? (edge,-3*edge) : (0,0)),
                            "Formation repair allocation control changed placement or work");
                    }
                    return least;
                }
                return Bytes(Fits,true)-Bytes((_,_,_)=>true,false);
            }
            const int large=64*area+1;
            long smallBytes=Extra(1),largeBytes=Extra(large);
            Require(largeBytes<=smallBytes,$"One overflow repair grew from {smallBytes} to {largeBytes} bytes");
            Console.WriteLine($"PASS formation ordered rings, one overflow at 1/{large} members {smallBytes}/{largeBytes} extra bytes");
        }

        private static void FormationWork(RidgeScaleSnapshot scale,int pitch)
        {
            ScratchChecks();
            FormationStorage(scale,pitch);
            WithColdRules("cold formation",assembly=>assembly.GetType(typeof(DuelChecks).FullName!,true)!
                .GetMethod(nameof(FormationRings),System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)!
                .CreateDelegate<Action>()());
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
