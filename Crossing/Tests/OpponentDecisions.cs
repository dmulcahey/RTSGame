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

        private sealed partial class RidgeOpponent
        {
            internal const long TrialAlertSquare=(long)AlertRange*AlertRange;
        }

        internal sealed record OpponentGround(int X,int Y,bool AlongY)
        {
            internal (int X,int Y) Offset(int along,int across=0) =>
                AlongY ? (X+across,Y+along) : (X+along,Y+across);

            internal (int X,int Y) Patrol(int rank,int count,int pitch) =>
                Offset(pitch,(2*rank-count+1)*pitch/2);
        }

        internal (RidgeSite Yard,RidgeSite Front) StaffTrial(int seat, int armed, int tick, int sightings,
            OpponentGround field,int offset)
        {
            using var edit = new Scenario.Edit(this);
            Tick = tick;
            RidgeSite Post(int dx)
            {
                var point=field.Offset(dx);
                return SiteOf(Find(StageLandmarkActor(seat,Hull.Depot,point.X,point.Y))!);
            }
            var first=Post(-offset);
            var second=Post(offset);
            // The old signed-X labels can reverse the posts on a diagonal
            // or displaced river. Name the raid target from the settled
            // geometry while preserving both physical sites and their IDs.
            var known=View(seat);
            var ground=known.Layout;
            long CrossingDistance(RidgeSite site)
            {
                long nearest=long.MaxValue;
                foreach(int span in ground.OpenMask)
                {
                    if(known.Passages[span].Warning>0) continue;
                    var (x,y)=ground.BridgeAnchor(span,RidgeBridgePermit.EndOf(ground,span,site.X,site.Y));
                    long dx=(long)x-site.X,dy=(long)y-site.Y;
                    nearest=Math.Min(nearest,dx*dx+dy*dy);
                }
                return nearest;
            }
            long nearFirst=CrossingDistance(first),nearSecond=CrossingDistance(second);
            if(nearFirst==long.MaxValue || nearSecond==long.MaxValue || nearFirst==nearSecond)
                throw new InvalidOperationException($"No distinct front and inland posts on {ground.Code}");
            var (front,depot)=nearFirst<nearSecond ? (first,second) : (second,first);
            // Keep the force between the two posts, off either muster.
            // Every patrol needs its own legal, unoccupied turning space.
            var guards=units.Where(c=>c.Seat==seat && c.Kind==Hull.Patrol).ToArray();
            int required=armed-units.Count(c=>c.Seat==seat && c.Kind==Hull.Lead);
            int pitch=Scale.Gap(Hull.Patrol,Hull.Patrol);
            for(int i=0;i<required;i++)
            {
                var pos=field.Patrol(i,required,pitch);
                if(i<guards.Length) StageReach(guards[i].Id,pos);
                else StageLandmarkActor(seat,Hull.Patrol,pos.X,pos.Y);
            }
            if(units.Count(c=>c.Seat==seat && (c.Kind is Hull.Lead or Hull.Patrol))!=armed)
                throw new Exception($"Expected {armed} armed on seat {seat}");
            var raiders=units.Where(u=>u.Seat!=seat && u.Kind==Hull.Patrol).Take(2).ToArray();
            if(raiders.Length!=2) throw new Exception("Two raiders required");
            if(sightings!=0)
            {
                // Arrange the stimulus from occupied surfaces and lawful
                // sight. The controller has no say in selecting these stands.
                var producers=View(seat).Units.Where(c=>c.Seat==seat && RidgeStanding.Producer(c.Kind))
                    .Select(c=>(c.Id,Body:RidgeBody.From(c))).ToArray();
                var doors=Enumerable.Range(0,RidgeSite.ExitCount)
                    .Select(i=>RidgeConvoy.Door(depot,Hull.Patrol,i)).ToArray();
                bool Eligible(int id,(int X,int Y) p)
                {
                    if(CurrentPassages.Blocked(p.X,p.Y) || !RidgeOpen(Find(id)!,p.X,p.Y) ||
                        !RidgeVisible(seat,p.X,p.Y)) return false;
                    var patrol=RidgeBody.Point(p.X,p.Y);
                    return producers.All(producer=>
                        (patrol.To(producer.Body).Square<=RidgeOpponent.TrialAlertSquare)==(producer.Id==depot.Id));
                }
                var firstId=raiders[0].Id;
                var secondId=raiders[1].Id;
                int gap=Gap(raiders[0],raiders[1]);
                ((int X,int Y) First,(int X,int Y) Second)? chosen=null;
                foreach(var approach in doors)
                {
                    if(!Eligible(firstId,approach)) continue;
                    foreach(var alternative in doors)
                    {
                        if(Battlefield.Length(approach.X-alternative.X,approach.Y-alternative.Y)<gap ||
                            !Eligible(secondId,alternative)) continue;
                        chosen=(approach,alternative);
                        break;
                    }
                    if(chosen!=null) break;
                }
                if(chosen is not {} pair)
                    throw new InvalidOperationException($"No isolated pair of legal raid approaches at yard {depot.Id} on {layout.Code}");
                if((sightings&1)!=0) StageReach(firstId,pair.First);
                if((sightings&2)!=0) StageReach(secondId,pair.Second);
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
            int[] forces = { 9, 12 };
            var board=Scenario.Situation.DepositSurvey(RidgeMap.Reference,"opponent-retained",
                "RIDGE_SCENARIOS.DuelChecks.OpponentDecisions/retained-authority");
            foreach (int seat in new[] { 0, 1 })
            {
                var brain = Duel.TrialOpponent();
                // Separate two occupied depots by 32 m so a raid can
                // threaten the inland one alone. Reuse the same physical
                // ground across the style, sighting and hidden-start draws.
                int offset=seat==0 ? 16000 : -16000;
                Duel.OpponentGround? field=null;
                Duel.OpponentGround ReserveGround(Duel game)
                {
                    var view=game.View(seat);
                    var map=game.OccupiedFixtureGround;
                    var home=map.Pad(view.HomePad);
                    int leads=view.Units.Count(u=>u.Seat==seat && u.Kind==Hull.Lead);
                    int pitch=map.Scale.Gap(Hull.Patrol,Hull.Patrol);
                    double Distance((int X,int Y) p)=>Battlefield.Length(p.X-home.X,p.Y-home.Y);
                    var centres=map.MainlandSites(view.HomePad).OrderBy(Distance).ToArray();
                    foreach(bool alongY in new[]{false,true})
                    foreach(var (x,y) in centres)
                    {
                        // A north-south pair beside the HQ can crowd the same
                        // receiving frontage. Keep that opportunity beyond one
                        // pair separation from the occupied HQ.
                        if(alongY && Distance((x,y))<2*Math.Abs(offset)) continue;
                        var ground=new Duel.OpponentGround(x,y,alongY);
                        var patrols=forces.SelectMany(armed=>Enumerable.Range(0,armed-leads)
                            .Select(rank=>ground.Patrol(rank,armed-leads,pitch))).Distinct().ToArray();
                        if(patrols.Any(p=>!map.InHomeland(view.HomePad,p.X,p.Y) ||
                            !game.OpenProjectStand(Hull.Patrol,p.X,p.Y))) continue;
                        var first=ground.Offset(-offset);
                        var second=ground.Offset(offset);
                        var a=new RidgeSite(0,seat,Hull.Depot,first.X,first.Y,scale:map.Scale);
                        var b=new RidgeSite(0,seat,Hull.Depot,second.X,second.Y,scale:map.Scale);
                        if(!map.Fits(a) || !map.Fits(b) ||
                            RidgeSiting.InUse(view,a,-1) || RidgeSiting.InUse(view,b,-1)) continue;
                        var posts=map.WithSites(map.Structures.Append(a).Append(b).ToArray(),map.Supports);
                        if(patrols.Any(p=>!RidgeConvoy.Fits(posts,Hull.Patrol,p.X,p.Y))) continue;
                        bool CanMuster(RidgeSite site)
                        {
                            var stations=Enumerable.Range(0,RidgeLayout.BerthCount).Select(site.Muster).ToArray();
                            if(patrols.Any(p=>stations.Contains(p))) return false;
                            var berths=stations.Where(p=>RidgeConvoy.Fits(posts,Hull.Patrol,p.X,p.Y) &&
                                    game.OpenProjectStand(Hull.Patrol,p.X,p.Y)).ToArray();
                            return berths.Length>=forces.Max()-leads && patrols.All(from=>berths.Any(to=>
                                RidgeConvoy.Clear(posts,Hull.Patrol,from.X,from.Y,to.X,to.Y)) ||
                                berths.Any(to=>RidgeConvoy.Plan(posts,Hull.Patrol,from.X,from.Y,to.X,to.Y)!=null));
                        }
                        if(CanMuster(a) && CanMuster(b)) return ground;
                    }
                    throw new InvalidOperationException($"No legal occupied muster opportunity on {map.Code} home {view.HomePad} near {home}");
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
                    field??=ReserveGround(d);
                    var posts=d.StaffTrial(seat, force, tick, sightings,field,offset);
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

                foreach (int force in forces)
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
