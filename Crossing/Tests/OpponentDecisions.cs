#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Compare the same force at successive decisions with controlled
        // sightings. Only the existing per-seat controller spans decisions.
        // Each action goes through a fresh matching authority's real Apply.
        internal static Action<DuelView, Func<int, Directive, bool>> TrialOpponent()
        {
            var bot = new RidgeOpponent();
            return (view,submit)=>bot.Think(view,submit);
        }

        internal void StaffTrial(int seat, int armed, int tick, int sightings)
        {
            using var edit = new Scenario.Edit(this);
            Tick = tick;
            int pad = RidgeLayout.Yard(seat);
            var depot=SiteOf(Find(ExtraWorks(seat))!);
            FieldDepot(seat, true);
            var witness = units.First(c => c.Seat == seat && c.Kind == Hull.Patrol);
            int have = units.Count(c => c.Seat == seat && (c.Kind == Hull.Patrol || c.Kind == Hull.Lead));
            for (int i = 0; have < armed && i < RidgeLayout.BerthCount; ++i)
            {
                var pos = layout.Muster(pad, i);
                if (!RidgeOpen(witness, pos.X, pos.Y)) continue;
                RidgeAdd(seat, Hull.Patrol, pos);
                ++have;
            }
            if (have != armed) throw new Exception("Insufficient guard staging space");
            var raiders=units.Where(u=>u.Seat!=seat && u.Kind==Hull.Patrol).Take(2).ToArray();
            if(raiders.Length!=2) throw new Exception("Two raiders required");
            if(sightings!=0)
            {
                // Pick both depot approaches before applying the mask so
                // each intruder holds the same ground alone and in a pair.
                var posts=new (int X,int Y)[raiders.Length];
                int count=0, gap=Gap(raiders[0],raiders[1]);
                for(int i=0;i<RidgeSite.ExitCount && count<posts.Length;i++)
                {
                    var p=RidgeConvoy.Door(depot,Hull.Patrol,i);
                    if(layout.Blocked(p.X,p.Y) || !RidgeOpen(raiders[count],p.X,p.Y) ||
                        !RidgeVisible(seat,p.X,p.Y)) continue;
                    if(count>0 && Battlefield.Length(p.X-posts[0].X,p.Y-posts[0].Y)<gap) continue;
                    posts[count++]=p;
                }
                if(count!=posts.Length) throw new Exception($"No clear pair at yard {pad} on {layout.Code}");
                for(int i=0;i<posts.Length;i++)
                    if((sightings&(1<<i))!=0) SetObserverFixture(raiders[i].Id,posts[i]);
            }
            var observed=View(seat).Units.Where(c=>c.Seat!=seat).Select(c=>c.Id).OrderBy(id=>id);
            var expected=raiders.Where((u,i)=>(sightings&(1<<i))!=0).Select(u=>u.Id).OrderBy(id=>id);
            if(!observed.SequenceEqual(expected)) throw new Exception($"Unexpected contacts for seat {seat} mask {sightings}");
        }
    }

    public static partial class DuelChecks
    {
        internal static void OpponentDecisions()
        {
            foreach (int seat in new[] { 0, 1 })
            {
                var brain = Duel.TrialOpponent();
                // Unit ids, own producers and current orders are identical
                // across comparison branches. Only the controller remembers.
                (int Home, int Yard, Directive[] Orders, byte[] Input) Decision(int force, int style,
                    int tick = 1, int sightings = 0, int memory = 900, bool otherStart = false)
                {
                    var c = Preset((GridField("aiStyle"), style), (GridField("aiMemory"), memory),
                        (GridField("attackStrength"), 7), (GridField("weatherTicks"), 0));
                    int pair = otherStart ? (seat == 0 ? RidgeMap.StartsPerBank : 1) : 0;
                    var d = Scenario.Open(Arena.Ridge, Side.FarShore, Side.Custodians, c, false, RidgeMap.Reference, pair, freePlacement:false);
                    Require(d.Apply(0, Ready) && d.Apply(1, Ready), "Opponent readiness");
                    d.StaffTrial(seat, force, tick, sightings);
                    Order(d, seat, Maneuver.Gather, Own(d, seat, Hull.Worker).Id, RidgeLayout.HomeNode(d.View(seat).HomePad));
                    var v = d.View(seat);
                    var input = SeatPacket(v);
                    var sent = new List<Directive>();
                    var guards = v.Units.Where(u => u.Seat == seat && u.Kind == Hull.Patrol).Select(u => u.Id).ToArray();
                    brain(v, (owner, order) =>
                    {
                        Require(owner == seat, "Control escaped its seat");
                        bool legal = d.Apply(owner, order);
                        if (legal) sent.Add(order);
                        return legal;
                    });
                    var moves = sent.Where(a => a.Action == Maneuver.March && Array.IndexOf(guards, a.Unit) >= 0).ToArray();
                    if (sightings == 0)
                    {
                        Require(!sent.Any(a => a.Action == Maneuver.Attack), "Attacked a remembered target");
                        Require(moves.Select(o => o.Unit).Distinct().Count() == force - 1,
                            $"Seat {seat} style {style} accepted {moves.Length} of {force - 1} guard moves");
                    }
                    int own = moves.Count(o => seat == 0 ? o.X < RidgeLayout.OriginX : o.X > RidgeLayout.OriginX);
                    var yard = v.Layout.Pad(RidgeLayout.Yard(seat));
                    int held = moves.Count(o => Math.Abs(o.X - yard.X) <= 16000);
                    return (own, held, sent.ToArray(), input);
                }

                foreach (int force in new[] { 9, 12 })
                {
                    var expected = force == 9 ? new[] { 3, 1, 8 } : new[] { 4, 2, 6 };
                    for (int style = 0; style < expected.Length; ++style)
                    {
                        brain = Duel.TrialOpponent();
                        var sample = Decision(force, style);
                        Require(sample.Home == expected[style] && sample.Yard == 0,
                            $"Seat {seat}, force {force}, style {style} retained {sample.Home}, inland {sample.Yard}");
                    }
                }
                const int count = 12;
                brain = Duel.TrialOpponent();
                var control = Decision(count, 0, 61);
                brain = Duel.TrialOpponent();
                var secret = Decision(count, 0, 61, otherStart: true);
                Require(control.Input.SequenceEqual(secret.Input) && control.Orders.SequenceEqual(secret.Orders),
                    "Hidden opposing deployment influenced a decision");
                brain = Duel.TrialOpponent();
                Decision(count, 0, 1, 1);
                Decision(count, 0, 31, 1);
                var repeat = Decision(count, 0, 61);
                Require(repeat.Home == 4 && repeat.Yard == 0, "One id caused a lasting diversion");
                brain = Duel.TrialOpponent();
                Decision(count, 0, 1, 1);
                Decision(count, 0, 31, 2);
                var diversion = Decision(count, 0, 61);
                Require(diversion.Input.SequenceEqual(repeat.Input) && diversion.Home == 6 && diversion.Yard == 6,
                    $"Repeated observed incursions retained {diversion.Home} with {diversion.Yard} at the yard");
                var expired = Decision(count, 0, 931);
                Require(expired.Home == 4 && expired.Yard == 0, "Calm observation failed to release the reserve");
                brain = Duel.TrialOpponent();
                Decision(count, 0, 1, 3);
                Decision(count, 0, 31, memory: 0);
                var reset = Decision(count, 0, 61);
                Require(reset.Yard == 0 && reset.Home == 4, "Disabled memory returned when re-enabled");
                Console.WriteLine($"PASS seat {seat}: three solo styles, 9/12 armed, hidden start, repeated observer, two raiders, six to inland yard, expiry and reset");
            }
        }
    }
}
