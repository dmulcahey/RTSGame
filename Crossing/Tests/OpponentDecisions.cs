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

        internal (RidgeSite Yard,RidgeSite Front) StaffTrial(int seat, int armed, int tick, int sightings,
            (int X,int Y) centre,int offset)
        {
            using var edit = new Scenario.Edit(this);
            Tick = tick;
            RidgeSite Post(int dx) => SiteOf(Find(StageLandmarkActor(seat,Hull.Depot,centre.X+dx,centre.Y))!);
            var depot=Post(-offset);
            var front=Post(offset);
            // Keep the force between the two posts, off either muster.
            // Every patrol needs its own legal, unoccupied turning space.
            var guards=units.Where(c=>c.Seat==seat && c.Kind==Hull.Patrol).ToArray();
            int required=armed-units.Count(c=>c.Seat==seat && c.Kind==Hull.Lead);
            int pitch=Scale.Gap(Hull.Patrol,Hull.Patrol);
            for(int i=0;i<required;i++)
            {
                var pos=(X:centre.X,Y:centre.Y+(2*i-required+1)*pitch/2);
                if(i<guards.Length) StageReach(guards[i].Id,pos);
                else StageLandmarkActor(seat,Hull.Patrol,pos.X,pos.Y);
            }
            if(units.Count(c=>c.Seat==seat && (c.Kind is Hull.Lead or Hull.Patrol))!=armed)
                throw new Exception($"Expected {armed} armed on seat {seat}");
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
                    if(CurrentPassages.Blocked(p.X,p.Y) || !RidgeOpen(raiders[count],p.X,p.Y) ||
                        !RidgeVisible(seat,p.X,p.Y)) continue;
                    if(count>0 && Battlefield.Length(p.X-posts[0].X,p.Y-posts[0].Y)<gap) continue;
                    posts[count++]=p;
                }
                if(count!=posts.Length) throw new Exception($"No clear pair at yard {depot.Id} on {layout.Code}");
                for(int i=0;i<posts.Length;i++)
                    if((sightings&(1<<i))!=0) StageReach(raiders[i].Id,posts[i]);
            }
            var observed=View(seat).Units.Where(c=>c.Seat!=seat).Select(c=>c.Id).OrderBy(id=>id);
            var expected=raiders.Where((u,i)=>(sightings&(1<<i))!=0).Select(u=>u.Id).OrderBy(id=>id);
            if(!observed.SequenceEqual(expected)) throw new Exception($"Unexpected contacts for seat {seat} mask {sightings}");
            return (depot,front);
        }
    }

    public static partial class DuelChecks
    {
        private static void ObserveFocusEngineering(string family,string name,object facts) =>
            Scenario.ObserveOutcome(name,facts,$"RIDGE_SCENARIOS.DuelChecks.{family}");

        internal static void OpponentDecisions()
        {
            foreach (int seat in new[] { 0, 1 })
            {
                var brain = Duel.TrialOpponent();
                var board=RidgeMap.Reference.WithPrivateDeposits();
                // Separate two occupied depots by 32 m so a raid can
                // threaten the inland one alone. Reuse the same physical
                // ground across the style, sighting and hidden-start draws.
                int offset=seat==0 ? 16000 : -16000;
                (int X,int Y)? field=null;
                (int X,int Y) ReserveGround(RidgeMap map)
                {
                    const int length=30000,width=15000;
                    return OpenStrip(map,length,width,across:true,anchor:FleetOrigin(map,seat),accept:(x,y)=>
                    {
                        var strip=new RidgeSite(-1,seat,Hull.Patrol,x,y,length,width);
                        bool Fits(int px)=>map.Fits(new RidgeSite(0,seat,Hull.Depot,px,y,scale:map.Scale));
                        return map.SiteObstaclesClear(strip) && map.GroundBox(x,y,length,width,map.TurnGrade(Hull.Patrol)) &&
                            Fits(x-offset) && Fits(x+offset);
                    });
                }
                // Unit ids, own producers and current orders are identical
                // across comparison branches. Only the controller remembers.
                (int Home, int Yard, Directive[] Orders, byte[] Input) Decision(int force, int style,
                    int tick = 1, int sightings = 0, int memory = 900, bool otherStart = false)
                {
                    var c = Preset((GridField("aiStyle"), style), (GridField("aiMemory"), memory),
                        (GridField("attackStrength"), 7), (GridField("weatherTicks"), 0));
                    int pair=0;
                    if(otherStart)
                    {
                        var side=RidgeRoster.Pair(Side.FarShore,Side.Custodians,false);
                        var control=RidgeDeployment.CreatePair(side,board,c,0);
                        int pivot=control[seat].Pad;
                        var found=false;
                        foreach(int pad in board.Homelands)
                        {
                            if(pad==pivot || pad==control[1-seat].Pad) continue;
                            pair=seat==0 ? RidgeDeployment.PairedDraw(board,pivot,pad) :
                                RidgeDeployment.PairedDraw(board,pad,pivot);
                            var trial=RidgeDeployment.CreatePair(side,board,c,pair);
                            if(trial[seat].Pad!=pivot || trial[1-seat].Pad==control[1-seat].Pad) continue;
                            found=true;
                            break;
                        }
                        Require(found,"No independent hidden rival start");
                    }
                    var d = Scenario.Open(Arena.Ridge, Side.FarShore, Side.Custodians, c, false, board, pair);
                    Require(d.Apply(0, Ready) && d.Apply(1, Ready), "Opponent readiness");
                    field??=ReserveGround(d.View(seat).Layout);
                    var posts=d.StaffTrial(seat, force, tick, sightings,field.Value,offset);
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
                        Require(moves.Length==force-1 && moves.Select(o => o.Unit).Distinct().Count()==force-1 &&
                            moves.All(o=>RidgeConvoy.Fits(v.Layout,Hull.Patrol,o.X,o.Y)),
                            $"Seat {seat} style {style} at {field} tick {tick} accepted {moves.Length} of {force - 1} guard moves on clear ground");
                    }
                    // An attacking patrol can spend several legs on its
                    // own bank. Only a real posting at a producer is a hold.
                    int Posted(RidgeSite post) => moves.Count(o=>Enumerable.Range(0,RidgeLayout.BerthCount)
                        .Any(n=>post.Muster(n)==(o.X,o.Y)));
                    int held=Posted(posts.Yard);
                    return (Posted(posts.Front)+held, held, sent.ToArray(), input);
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
                        ObserveFocusEngineering(nameof(OpponentDecisions),$"OpponentDecisions/force-{force}-style-{style}/seat-{seat}",
                            new { Seat=seat,Force=force,Style=style,sample.Home,sample.Yard,
                                Attacks=sample.Orders.Count(o=>o.Action==Maneuver.Attack) });
                    }
                }
                const int count = 12;
                brain = Duel.TrialOpponent();
                var control = Decision(count, 0, 61);
                brain = Duel.TrialOpponent();
                var secret = Decision(count, 0, 61, otherStart: true);
                Require(control.Input.SequenceEqual(secret.Input) && control.Orders.SequenceEqual(secret.Orders),
                    "Hidden opposing deployment influenced a decision");
                ObserveFocusEngineering(nameof(OpponentDecisions),$"OpponentDecisions/hidden-start-twin/seat-{seat}",
                    new { Seat=seat,SameReports=control.Input.SequenceEqual(secret.Input),
                        SameOrders=control.Orders.SequenceEqual(secret.Orders),secret.Home,secret.Yard });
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
                ObserveFocusEngineering(nameof(OpponentDecisions),$"OpponentDecisions/same-vs-distinct-observers/seat-{seat}",
                    new { Seat=seat,SameReports=diversion.Input.SequenceEqual(repeat.Input),
                        RepeatHome=repeat.Home,RepeatYard=repeat.Yard,DistinctHome=diversion.Home,DistinctYard=diversion.Yard });
                var expired = Decision(count, 0, 931);
                Require(expired.Home == 4 && expired.Yard == 0, "Calm observation failed to release the reserve");
                ObserveFocusEngineering(nameof(OpponentDecisions),$"OpponentDecisions/expiry/seat-{seat}",
                    new { Seat=seat,expired.Home,expired.Yard });
                brain = Duel.TrialOpponent();
                Decision(count, 0, 1, 3);
                Decision(count, 0, 31, memory: 0);
                var reset = Decision(count, 0, 61);
                Require(reset.Yard == 0 && reset.Home == 4, "Disabled memory returned when re-enabled");
                ObserveFocusEngineering(nameof(OpponentDecisions),$"OpponentDecisions/memory-reset/seat-{seat}",
                    new { Seat=seat,reset.Home,reset.Yard });
                Console.WriteLine($"PASS seat {seat}: three solo styles, 9/12 armed, hidden start, repeated observer, two raiders, six to inland yard, expiry and reset");
            }
        }
    }
}
