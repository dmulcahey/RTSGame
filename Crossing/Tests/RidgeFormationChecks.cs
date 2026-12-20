#nullable enable
using System;
using System.Linq;
using Member = Crossing.RidgeFormation.Member;
using Plan = Crossing.RidgeFormation.Result;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Synthetic destination problems only. Do not populate a live roster,
        // change the installed capacity, or infer a route across a crossing.
        private static void FormationDestinations()
        {
            Require(RidgeFormation.RegionalMinimum>1 && RidgeFormation.RegionalMinimum<=RidgeCapacity.Mobile,
                "Regional assignment is unreachable from the installed mobile roster");
            var scale=RidgeScale.Default;
            int pitch=scale.Gap(Hull.Worker,Hull.Worker);
            var empty=Array.Empty<Member>();
            static bool Open(Hull kind,int x,int y) => true;
            foreach (var (count,columns) in new[]{(1000,40),(4000,80),(10000,100)})
            {
                var members=Enumerable.Range(0,count).Select(i=>new Member(i+1,Hull.Worker,
                    (i%columns-columns/2)*pitch,(i/columns-count/columns/2)*pitch)).ToArray();
                var moved=RidgeFormation.Assign(scale,pitch,members,empty,Open,0,0,-13271,4958);
                Require(moved.Assigned.Count==count && moved.Unassigned.Count==0 && moved.Displaced.Count==0 &&
                    moved.Probes==count && moved.Comparisons<12L*count &&
                    moved.Assigned.SequenceEqual(members.Select(m=>new Member(m.Id,m.Kind,m.X-13271,m.Y+4958))),
                    "Intact formation changed or rescanned distant reservations");
                Array.Reverse(members);
                var turned=RidgeFormation.Assign(scale,pitch,members,empty,Open,0,0,711,-1223,1);
                Require(turned.Assigned.SequenceEqual(members.Reverse().Select(m=>new Member(m.Id,m.Kind,711-m.Y,m.X-1223))),
                    "Quarter turn lost orientation, identity or stable order");

                // The existing diamond inspects every pending member for each
                // successful candidate. This is its exact open equal-gap case,
                // before counting reservation comparisons and removals.
                int rings=RidgeFormation.DiamondRings;
                int slots=Math.Min(count,1+2*rings*(rings+1));
                long visits=(long)slots*(2*count-slots+1)/2;
                var crowded=members.Select(m=>new Member(m.Id,m.Kind,0,0)).ToArray();
                var spread=RidgeFormation.Assign(scale,pitch,crowded,empty,Open,0,0,0,0);
                Require(spread.Assigned.Count==count && spread.Unassigned.Count==0 &&
                    spread.Displaced.SequenceEqual(Enumerable.Range(2,count-1)) &&
                    spread.Probes<=2L*count+1 && spread.RepairRegions>1 &&
                    Separated(spread.Assigned.ToArray(),scale,pitch),"Regional overflow overlapped or omitted a member");
                var closed=RidgeFormation.Assign(scale,pitch,crowded,empty,(_,_,_)=>false,0,0,0,0);
                Require(closed.Assigned.Count==0 && closed.Displaced.Count==0 && closed.Probes<12L*count &&
                    closed.Unassigned.SequenceEqual(Enumerable.Range(1,count)),"Blocked region lost IDs or rescanned exhausted slots");
                Console.WriteLine($"Formation solver only n={count} diamondOpenSlots={slots} pendingVisits={visits} " +
                    $"translatedProbes={moved.Probes} translatedPairs={moved.Comparisons} " +
                    $"crowdedRegions={spread.RepairRegions} crowdedProbes={spread.Probes} crowdedPairs={spread.Comparisons} " +
                    $"displaced={spread.Displaced.Count} overlaps=0 unassigned=0 closedUnassigned=1..{count}");
            }

            // A repair may not steal a later member's unchanged point. A new
            // reinforcement has the same problem as a blocked arrival.
            var held=new[]{new Member(91,Hull.Procession,-1,0)};
            int end=scale.Gap(Hull.Procession,Hull.Worker)+4*pitch;
            var line=new[]{new Member(7,Hull.Heavy,-pitch,0),new Member(8,Hull.Worker,end,0),
                new Member(9,Hull.Worker,-end,0)};
            bool Crossing(Hull kind,int x,int y) => y==0 && Math.Abs(x)<=end+2*pitch;
            Plan Arrange(Member[] group) => RidgeFormation.Assign(scale,pitch,group,held,Crossing,0,0,0,0);
            var repaired=Arrange(line);
            Require(repaired.Displaced.SequenceEqual(new[]{7}) && repaired.Unassigned.Count==0 &&
                repaired.Assigned.Skip(1).SequenceEqual(line.Skip(1)) &&
                repaired.Assigned.All(m=>Crossing(m.Kind,m.X,m.Y)) &&
                Separated(repaired.Assigned.Concat(held).ToArray(),scale,pitch),"Mixed crossing violated clearance or moved intact members");
            var joined=repaired.Assigned.Append(new Member(10,Hull.Worker,end,0)).Reverse().ToArray();
            var next=Arrange(joined);
            Require(next.Assigned.Take(3).SequenceEqual(repaired.Assigned) &&
                next.Displaced.SequenceEqual(new[]{10}) && next.Unassigned.Count==0 &&
                Separated(next.Assigned.Concat(held).ToArray(),scale,pitch),"Reinforcement moved existing members");
            var scarce=RidgeFormation.Assign(scale,pitch,joined,held,
                (_,x,y)=>y==0 && Math.Abs(x)==end,0,0,0,0);
            Require(scarce.Assigned.SequenceEqual(line.Skip(1)) && scarce.Unassigned.SequenceEqual(new[]{7,10}),
                "Scarce crossing changed winners or lost failures");
            Require(!Separated(line.Concat(held).ToArray(),scale,pitch),"Test failed to detect an overlapping mixed pair");
            bool rejected=false;
            try { Arrange(new[]{line[0],line[0]}); }
            catch (ArgumentException) { rejected=true; }
            Require(rejected,"Duplicate ID accepted");
            Console.WriteLine("PASS formation solver translation, rotation, mixed clearances, crossing, reinforcement and refusal IDs");
            FormationWork(scale,pitch);
        }

        // Independent x sweep. Check the test fixture itself catches overlap.
        private static bool Separated(Member[] slots,RidgeScaleSnapshot scale,int pitch)
        {
            var kinds=slots.Select(m=>m.Kind).Distinct().ToArray();
            int widest=Math.Max(pitch,kinds.Max(a=>kinds.Max(b=>scale.Gap(a,b))));
            Array.Sort(slots,(a,b)=>a.X.CompareTo(b.X));
            for (int i=0;i<slots.Length;i++)
            for (int j=i+1;j<slots.Length && slots[j].X-slots[i].X<widest;j++)
            {
                long x=slots[i].X-slots[j].X,y=slots[i].Y-slots[j].Y;
                long gap=Math.Max(pitch,scale.Gap(slots[i].Kind,slots[j].Kind));
                if (x*x+y*y<gap*gap) return false;
            }
            return true;
        }
    }
}
