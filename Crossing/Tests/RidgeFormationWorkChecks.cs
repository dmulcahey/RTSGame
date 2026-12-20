#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Member = Crossing.RidgeFormation.Member;

namespace Crossing
{
    public static partial class DuelChecks
    {
        private static void FormationWork(RidgeScaleSnapshot scale,int pitch)
        {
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
