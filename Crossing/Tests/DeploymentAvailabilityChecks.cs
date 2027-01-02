#nullable enable
using System;
using System.Linq;
using System.Collections;

namespace Crossing
{
    public sealed partial class RidgeHomestead
    {
        [ThreadStatic] private static SearchSample? sample;

        internal sealed class SearchSample : IDisposable
        {
            internal bool Direct;
            internal int Fields;
            internal readonly System.Collections.Generic.List<(int Seat,int X,int Y,bool Accepted)> Trials=new();
            internal (int Grounds,int Fields,int Points) Work => (Grounds,Fields,Points);
            internal Hull Previous;
            internal int Grounds,Points;
            internal SearchSample() => sample=this;
            public void Dispose() => sample=null;
        }

        static partial void ColdGround(ref RidgeMap? land)
        {
            if(sample is { Direct:true }) land=null;
        }

        // Observe completed builds. A warm input alone does not prove reuse.
        static partial void GroundProbe(RidgeMap source,RidgeMap ground)
        {
            if(sample!=null && !ReferenceEquals(source,ground)) sample.Grounds++;
        }

        static partial void MusterProbe(Hull role,ref int flank,ref int berth)
        {
            if(sample is not { } cost) return;
            if(cost.Direct) flank=berth=0;
            if(cost.Previous!=role && (flank!=0 || berth!=0))
                throw new Exception("Deployment inherited berths from a different clearance");
            cost.Previous=role;
        }

        static partial void TrialProbe(int seat,int x,int y,bool accepted) =>
            sample?.Trials.Add((seat,x,y,accepted));

        static partial void FieldProbe(RidgeMap land,RidgeMap field)
        {
            if(sample!=null && !ReferenceEquals(land,field)) sample.Fields++;
        }

        static partial void CrewProbe()
        {
            if(sample!=null) sample.Points++;
        }
    }

    public sealed partial class Duel
    {
        internal int CrewBlocker(int id,int x,int y) =>
            ConflictRows(Find(id)!,x,y,false,default,null)?.Id??0;

        // Deliberate invalid control. A normal private order cannot move
        // this far. Check joint rejection independently of that earlier gate.
        internal void StageCrowdedFounder(int id,int x,int y)
        {
            using var edit=new Scenario.Edit(this);
            var actor=Find(id)!;
            actor.X=actor.TargetX=x; actor.Y=actor.TargetY=y;
            InvalidateDerived();
        }
    }

    public static partial class DuelChecks
    {
        // Exercise the production host, including its public survey. A
        // different pad ID on top of an existing deposit is not a new start.
        private static void CheckIndependentDistricts(RidgeDeployment deployment)
        {
            var roster=deployment.Roster;
            var map=deployment.Map;
            var seats=Enumerable.Range(0,roster.Count).ToArray();
            Require(map.AutomaticDistricts && map.Capacity>=roster.Count &&
                map.Homelands.ToArray().Distinct().Count()==map.Capacity,
                $"Missing independent opportunities for {roster.Count} seats");
            var nodes=seats.Select(i=>RidgeLayout.HomeNode(deployment[i].Pad)).ToArray();
            Require(nodes.Distinct().Count()==roster.Count && nodes.Select(id=>map.Site(id)).Select(s=>(s.X,s.Y))
                .Distinct().Count()==roster.Count,$"Automatic founders share starting ore in {string.Join(",",nodes)}");
            foreach(int i in seats)
            {
                int node=nodes[i];
                var site=map.Site(node);
                Require(map.AcceptsHome(deployment[i].Pad) && site.Type==0 &&
                    Duel.InitialDeposit(map,deployment.Config,node,roster.Count)>0 && Enumerable.Range(0,RidgeLayout.SlotCount)
                        .Any(slot=>map.PickupAt(node,slot)==deployment.Home(i).Pickup),
                    $"Seat {i} lacks a working pickup at its starting deposit {node}");
            }
        }

        // A crowded deployment once trapped six crew members despite valid
        // single-HQ rehearsals. Keep the occupied shared-district control
        // separate from the ordinary independent starts on this draw.
        private static void OpeningTravelClearance(RidgeDeployment deployment)
        {
            int count=deployment.Roster.Count;
            var game=new Duel(deployment);
            game.OpenAudience();
            var roster=deployment.Roster;
            var map=deployment.Map;
            var seats=Enumerable.Range(0,count);
            var starts=seats.Select(i=>deployment[i]).ToArray();
            var field=map.WithSites(seats.Select(i=>deployment.Home(i).Site).ToArray(),map.Supports);
            foreach(int seat in seats)
            {
                var crew=deployment.Home(seat).Crew;
                for(int i=0;i<crew.Length;i++)
                {
                    if(!RidgeHomestead.Included(deployment.Config,i)) continue;
                    var p=crew[i];
                    Require(RidgeConvoy.Fits(field,RidgeHomestead.Role(i),p.X,p.Y),
                        $"Blocked opening at seat {seat}, crew {i}, {p}");
                }
            }

            // The nearest pickup can be clear to the infantry survey but
            // too tight for a worker. Isolate one blocked edge in a copy and
            // require the same neighbouring lane the live order can reach.
            bool AlternateLane()
            {
                var rules=deployment.Config;
                if(!rules.TrySet(RidgeConfig.IndexOf("startingWorkers"),1,out var solo) ||
                    !solo.TrySet(RidgeConfig.IndexOf("startingGuards"),0,out var crewRules))
                    throw new Exception("Missing single-worker opening rules");
                // On the stock profile the generic and worker walls are
                // equal. Rebuild the survey for a deliberately wider worker.
                var role=field.Scale.For(Side.FarShore,Hull.Worker);
                var wider=field.Scale.With(new RidgeScaleEdit(role.Key,width:2*RidgeLayout.Clearance));
                int wall=wider.Wall(Hull.Worker);
                Require(wall>RidgeLayout.Clearance,"No independent worker sweep in the staged profile");
                var survey=field.Survey.WithScale(wider).ForDeployment();
                foreach(int pad in survey.Homelands)
                foreach(int edge in new[]{0,RidgeLayout.SlotCount-1})
                {
                    var home=RidgeHomestead.Opening(survey,0,pad,crewRules);
                    if(!home.Allowed) continue;
                    var occupied=survey.WithSites(new[]{home.Site},survey.Supports);
                    int node=RidgeLayout.HomeNode(pad);
                    var point=occupied.PickupAt(node,edge);
                    int next=edge==0 ? 1 : edge-1;
                    var second=occupied.PickupAt(node,next);
                    int outward=Math.Sign(point.X-second.X);
                    // Use the exact outer turn boundary. One millimetre
                    // towards the row leaves a viable worker position.
                    int x=point.X-outward,y=point.Y;
                    var crew=((int X,int Y)[])home.Crew.Clone();
                    crew[1]=(x,y);
                    if(!RidgeHomestead.WorkingLane(occupied,home.Site,node,crewRules,crew,out var first,out _) ||
                        first!=point) continue;
                    int post=wider.Site(Hull.Tower).HalfX;
                    var barrier=new RidgeSite(0,home.Site.Seat,Hull.Tower,point.X+outward*(post+wall),y,scale:wider);
                    var cut=occupied.WithSites(new[]{home.Site,barrier},occupied.Supports);
                    if(cut.Blocked(point.X,y) || RidgeConvoy.Fits(cut,Hull.Worker,point.X,y) ||
                        !RidgeConvoy.Clear(cut,Hull.Worker,x,y,second.X,second.Y)) continue;
                    if(RidgeHomestead.WorkingLane(cut,home.Site,node,crewRules,crew,out var choice,out _) &&
                        choice==second) return true;
                }
                return false;
            }
            Require(AlternateLane(),"A blocked worker turn hid the neighbouring pickup");

            // Find a real pair of supported sites at the worker's clearance
            // boundary. A new survey can move either side of this witness.
            (int Seat,RidgeStart Blocked) Neighbor()
            {
                foreach(int first in seats)
                {
                    var anchor=starts[first];
                    int next=Array.FindLastIndex(starts,s=>s.Pad==anchor.Pad);
                    if(first==next) continue;
                    int pad=anchor.Pad;
                    var prior=deployment.Home(first).Site;
                    int gap=Math.Abs(prior.Muster(0).X-anchor.X)+prior.HalfX+map.Scale.Wall(Hull.Worker);
                    foreach(int sign in new[]{1,-1})
                    for(int dy=0;dy<=prior.HalfY*2;dy+=RidgeLayout.Clearance)
                    foreach(int side in new[]{1,-1})
                    {
                        int x=anchor.X+sign*gap,y=anchor.Y+side*dy;
                        var alone=RidgeHomestead.Survey(map,next,pad,deployment.Config,x,y,0,
                            RidgeHomestead.InitialHQ(next,false));
                        if(!alone.Allowed || prior.Overlaps(alone.Site)) continue;
                        var pair=map.WithSites(new[]{prior,alone.Site},map.Supports);
                        if(Enumerable.Range(0,alone.Crew.Length).Any(i=>
                            RidgeHomestead.Included(deployment.Config,i) && RidgeHomestead.Role(i)==Hull.Worker &&
                            !Duel.IndustryOverlap(prior,roster[next].Faction,Hull.Worker,alone.Crew[i].X,alone.Crew[i].Y,0) &&
                            !RidgeConvoy.Fits(pair,Hull.Worker,alone.Crew[i].X,alone.Crew[i].Y)))
                            return (next,new RidgeStart(anchor.Pad,x,y));
                    }
                }
                throw new Exception("Lost the clear-body, blocked-movement witness");
            }
            var (next,blocked)=Neighbor();
            starts[next]=blocked;
            bool rejected=false;
            try { _=RidgeDeployment.Restore(roster,map,deployment.Config,starts); }
            catch(ArgumentException e) when(e.Message.Contains("footprints overlap")) { rejected=true; }
            Require(rejected,"Restored a deployment trapping another participant's crew");

            CommitRoster(game);
            Require(game.GuardRoundsForCheck()==0 && seats.All(i=>!game.View(i).Events.Any(e=>e.Tick==game.Tick)),
                "Constrained starts exchanged fire before the first player order.");
            int accepted=0;
            foreach(int seat in seats)
            {
                var home=deployment[seat];
                int node=RidgeLayout.HomeNode(home.Pad);
                foreach(var worker in game.View(seat).Units.Where(u=>u.Seat==seat && u.Kind==Hull.Worker))
                {
                    Require(game.Apply(seat,new Directive(Maneuver.Gather,worker.Id,node,flags:OrderFlags.Direct)),
                        $"Rejected opening harvest for seat {seat}, worker {worker.Id}");
                    ++accepted;
                }
            }
            Require(accepted==count*deployment.Config.StartingWorkers,"Missing initial workers");
            Scenario.ObserveOutcome("OpeningTravelClearance",new { Seats=count, Workers=accepted, game.Tick });
        }

        // A Watch opening rejected a staged body inside a worker's
        // sweep. The actual deployment order must use that same boundary
        // without reading a rival's private position in its preview.
        private static void CrewStandClearance()
        {
            var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,RidgeConfig.Standard,
                survey:RidgeMap.Generate(47));
            game.OpenAudience();
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                var own=game.View(seat);
                var scale=own.Layout.Scale;
                int gap=scale.Gap(Hull.Patrol,Hull.Worker);
                foreach(var guard in own.Units.Where(c=>c.Kind==Hull.Patrol))
                foreach(var worker in own.Units.Where(c=>c.Kind==Hull.Worker))
                foreach(var (dx,dy) in new[]{(1,0),(-1,0),(0,1),(0,-1)})
                {
                    int x=worker.X+dx*gap,y=worker.Y+dy*gap;
                    int nearX=x-dx,nearY=y-dy;
                    if(game.CrewBlocker(guard.Id,x,y)!=0 ||
                        game.CrewBlocker(guard.Id,nearX,nearY)!=worker.Id ||
                        !RidgeConvoy.Fits(own.Layout,Hull.Patrol,nearX,nearY) ||
                        !RidgeHomestead.CanPlaceCrew(own,guard.Id,x,y)) continue;
                    Directive Stand(int a,int b)=>new Directive(Maneuver.FoundHome,guard.Id,a,b,flags:OrderFlags.Exact);
                    var prior=SeatPacket(own);
                    bool offered=RidgeHomestead.CanPlaceCrew(own,guard.Id,nearX,nearY);
                    bool accepted=game.Apply(seat,Stand(nearX,nearY));
                    int blocker=game.CrewBlocker(guard.Id,nearX,nearY);
                    Console.WriteLine($"crew {own.Layout.Code} seat={seat} Patrol={guard.Id} Worker={worker.Id} "+
                        $"at=({nearX},{nearY}) gap={gap} distance={gap-1} blockedBy={blocker} preview={offered} applied={accepted}");
                    Require(!offered && !accepted && blocker==worker.Id &&
                        prior.SequenceEqual(SeatPacket(game.View(seat))),
                        "A blocked crew destination was offered, committed or changed the private opening");
                    Require(game.Apply(seat,Stand(x,y)) && game.CrewBlocker(guard.Id,x,y)==0 &&
                        game.View(seat).Units.Any(c=>c.Id==guard.Id && c.X==x && c.Y==y) &&
                        game.Apply(seat,Ready) && game.Apply(1-seat,Ready) && game.AllActiveSeatsReady,
                        "An exactly clear crew position could not deploy");
                    Scenario.ObserveOutcome("CrewStandClearance",new { Seat=seat,Guard=guard.Id,Worker=worker.Id,
                        RequiredGap=gap,BlockedBy=blocker });
                    return;
                }
            }
            throw new InvalidOperationException("Missing a physically open Patrol / Worker clearance boundary");
        }

        // The opponent's unseen HQ cannot influence the private rehearsal.
        // At commitment the body fits but its travel envelope touches the HQ.
        private static void CrewCommitClearance()
        {
            var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,RidgeConfig.Standard);
            game.OpenAudience();
            var own=game.View(0);
            var other=game.View(1);
            var worker=own.Units.First(c=>c.Kind==Hull.Worker);
            var hq=other.Layout.Structures.Single();
            int x=hq.X+hq.HalfX+hq.Scale.Wall(worker.Kind), y=hq.Y;
            Require(!Duel.IndustryOverlap(hq,own.Own,worker.Kind,x,y,0) &&
                !RidgeConvoy.Fits(other.Layout,worker.Kind,x,y) &&
                other.Units.Where(c=>RidgeStats.Mobile(c.Kind)).All(c=>
                {
                    long dx=(long)x-c.X,dy=(long)y-c.Y,gap=hq.Scale.Gap(worker.Kind,c.Kind);
                    return dx*dx+dy*dy>=gap*gap;
                }),"Missing a clear body at the rival HQ's movement boundary");
            Directive Place(int px,int py)=>new Directive(Maneuver.FoundHome,worker.Id,px,py,flags:OrderFlags.Exact);
            var preview=SeatPacket(own);
            Require(!RidgeHomestead.CanPlaceCrew(own,worker.Id,x,y) && !game.Apply(0,Place(x,y)) &&
                preview.SequenceEqual(SeatPacket(game.View(0))),"A remote crew proposal escaped the public homeland");
            game.StageCrowdedFounder(worker.Id,x,y);
            Require(game.Apply(0,Ready) && !game.View(0).DeploymentConflict &&
                game.Apply(1,Ready) && !game.AllActiveSeatsReady && game.View(0).DeploymentConflict && game.View(1).DeploymentConflict,
                "A joint clearance conflict leaked early or accepted trapped crew");
            Require(game.Apply(0,Place(worker.X,worker.Y)) && game.Apply(1,Ready) && game.Apply(0,Ready) && game.AllActiveSeatsReady,
                "Restored crew position failed to commit");
            Scenario.ObserveOutcome("CrewCommitClearance",new { Worker=worker.Id,RivalHQ=hq.Id,game.SeatCount });
        }

        // Verify the measured arrangement rather than the order in which
        // candidates were considered. Every observer here is a test-only
        // independent seat. Never give their combined data to a planner.
        private static void CheckHostileStarts(RidgeDeployment deployment)
        {
            var rules=deployment.Config;
            var game=new Duel(deployment);
            var views=Enumerable.Range(0,game.SeatCount).Select(game.View).ToArray();
            foreach(var view in views)
            {
                int i=view.Seat;
                Require(view.Units.All(c=>c.Seat==i) && view.HomePads.Where((_,j)=>j!=i).All(p=>p<0),
                    "An uncommitted start disclosed another crew or district");
                foreach(var other in views.Where(v=>v.Seat<i && view.Hostile(v.Seat)))
                {
                    var a=deployment[i];
                    var b=deployment[other.Seat];
                    long dx=(long)a.X-b.X,dy=(long)a.Y-b.Y;
                    long envelope=Math.Max(rules.Sight(Hull.Base),RidgeHomestead.Radius);
                    Require(dx*dx+dy*dy>4*envelope*envelope,"Hostile starting districts share a work area");
                    foreach(var actor in view.Units)
                    foreach(var target in other.Units)
                    {
                        long reach=Math.Max(actor.Damage>0 ? rules.Range(actor.Kind) : 0,
                            target.Damage>0 ? rules.Range(target.Kind) : 0);
                        Require(reach==0 || RidgeTargeting.Line(actor,target).Square>reach*reach,
                            $"Hostile founders {actor.Id} and {target.Id} could exchange opening fire");
                    }
                }
            }
            CommitRoster(game);
            Require(game.GuardRoundsForCheck()==0 && views.All(v=>!game.View(v.Seat).Events.Any(e=>
                e.Tick==game.Tick && e.Phase is RidgeEventPhase.Launch or RidgeEventPhase.Instant)),
                "Hostile starts exchanged fire at commitment");
        }

        // A recording cannot recast two close neutral or friendly neighbours
        // as enemies. Positions come from the real host rehearsal. The sole
        // invalid change is the relationship, never a fabricated collision.
        private static void OpeningFireSeparation()
        {
            var map=RidgeMap.Reference.WithCapacity(3).WithPrivateDeposits();
            var rules=MatchFixtures.Rules(3);
            var people=MatchFixtures.People(3);
            foreach(int count in new[]{2,3})
            {
                var host=new RidgeDeployment(new RidgeRoster(people[..count]),map,rules);
                CheckHostileStarts(host);
                var exact=Enumerable.Range(0,count).Select(i=>host[i]).ToArray();
                var restored=RidgeDeployment.Restore(host.Roster,map,rules,exact);
                Require(exact.Select((p,i)=>p.Equals(restored[i])).All(s=>s),"A valid restore relocated an HQ");
            }

            var allied=MatchFixtures.People(3,teamSize:2);
            var neutral=(RidgeParticipant[])people.Clone();
            for(int i=0;i<2;i++)
            {
                var p=people[i];
                neutral[i]=new RidgeParticipant(i,i,p.Faction,p.Controller,neutral:1<<(1-i));
            }
            var friends=new RidgeRoster(allied);
            var close=new RidgeDeployment(friends,map,rules);
            var sites=Enumerable.Range(0,3).Select(i=>close[i]).ToArray();
            var anchor=sites[0];
            int pad=anchor.Pad;
            bool Witness(RidgeHomestead home)
            {
                long dx=(long)home.Site.X-anchor.X,dy=(long)home.Site.Y-anchor.Y;
                long diameter=2*rules.Sight(Hull.Base);
                if(dx*dx+dy*dy>diameter*diameter) return false;
                sites[1]=new RidgeStart(anchor.Pad,home.Site.X,home.Site.Y,home.Site.Heading);
                try { _=RidgeDeployment.Restore(friends,map,rules,sites); }
                catch(ArgumentException) { return false; }
                return true;
            }
            bool Nearby()
            {
                // Probe supported physical sites independently of the
                // recommendation order. An exact restore is authoritative.
                int step=RidgeLayout.Clearance;
                for(int ring=step;ring<=2*rules.Sight(Hull.Base);ring+=step)
                for(int t=0;t<ring;t+=step)
                foreach(var (dx,dy) in new[]{(t,ring-t),(ring-t,-t),(-t,t-ring),(t-ring,t)})
                {
                    int x=anchor.X+dx,y=anchor.Y+dy;
                    if(close.Home(0).Site.Overlaps(new RidgeSite(0,1,Hull.Base,x,y,scale:map.Scale))) continue;
                    var candidate=RidgeHomestead.Survey(close.Map,1,pad,rules,x,y,0,RidgeHomestead.InitialHQ(1,false));
                    if(candidate.Allowed && Witness(candidate)) return true;
                }
                return false;
            }
            Require(Nearby(),"Missing two legal nearby allied sites");
            CheckHostileStarts(RidgeDeployment.Restore(new RidgeRoster(neutral),map,rules,sites));
            CheckHostileStarts(RidgeDeployment.Restore(friends,map,rules,sites));
            foreach(int count in new[]{2,3})
            {
                bool denied=false;
                try { _=RidgeDeployment.Restore(new RidgeRoster(people[..count]),map,rules,sites[..count]); }
                catch(ArgumentException e) when(e.Message.Contains("Hostile")) { denied=true; }
                Require(denied,$"A {count}-seat restore admitted or relocated close hostile neighbours");
            }

            // A rotated HQ presents a different face. Keep the actual edge
            // inclusive at configured range, and preserve the next millimetre.
            int sight=RidgeConfig.IndexOf("sightPercent");
            Require(rules.TrySet(sight,RidgeConfig.Setting(sight).Max,out var longer),
                "Cannot exercise configured sight");
            int edgeMm=2*Math.Max(Math.Max(rules.Sight(Hull.Base),RidgeHomestead.Radius),map.Scale.Sweep(Hull.Base))+1;
            Require(RidgeDeployment.Separated(map,rules,0,0,edgeMm,0) &&
                !RidgeDeployment.Separated(map,longer,0,0,edgeMm,0),
                "A standard-only separation was accepted at the current sight radius");
            int distance=rules.Range(Hull.Base);
            foreach(int heading in new[]{0,900})
            {
                var body=RidgeBody.From(Hull.Base,anchor.X,anchor.Y,heading,0,0,people[0].Faction,map.Scale);
                var edge=body.Nearest(anchor.X+body.Core.HalfX+distance,anchor.Y);
                var last=RidgeBody.Point(edge.X+distance,edge.Y);
                var outside=RidgeBody.Point(edge.X+distance+1,edge.Y);
                Require(RidgeDeployment.InOpeningRange(rules,Hull.Base,body,Hull.Worker,last) &&
                    RidgeDeployment.InOpeningRange(rules,Hull.Worker,last,Hull.Base,body) &&
                    !RidgeDeployment.InOpeningRange(rules,Hull.Base,body,Hull.Worker,outside),
                    "The hostile opening test missed the configured edge of a rotated HQ");
            }
            Scenario.ObserveOutcome("OpeningFireSeparation",new { Board=map.Code,SightBoundary=edgeMm,Range=distance });
        }

        // Exercise the production reservation walk independently of terrain.
        // A different survey must never turn this adversarial case vacuous.
        private static void OpeningReservations()
        {
            var selected=new int[2];
            var wide=new BitArray(new[]{true,true});
            var confined=new BitArray(new[]{true,false});
            bool Distinct(int a,int x,int b,int y)=>x!=y;
            (int,long,int) PreferFirst(int seat,int k)=>(0,0L,k);
            const int all=2*2*2; // two founders and every ordered pair
            int first=-1;
            var valid=RidgeDeployment.Reserve(new[]{wide,confined},selected,all,
                (a,x,b,y)=>{ if(first<0) first=a; return Distinct(a,x,b,y); },()=>true,PreferFirst);
            Require(valid==RidgeDeployment.SearchResult.Found && first==1 &&
                selected.SequenceEqual(new[]{1,0}) && wide[0] && wide[1] && confined[0],
                "A flexible founder took the only legal site of another");
            int commits=0;
            var retried=RidgeDeployment.Reserve(new[]{wide,wide},selected,all,Distinct,
                ()=>{ commits++;return selected[0]==1; },PreferFirst);
            Require(retried==RidgeDeployment.SearchResult.Found && commits==2 &&
                selected.SequenceEqual(new[]{1,0}),"A blocked joint haul retained an earlier reservation");
            var impossible=RidgeDeployment.Reserve(new[]{confined,confined},selected,all,Distinct,
                ()=>throw new Exception("A dead branch escaped the forward check"),PreferFirst);
            Require(impossible==RidgeDeployment.SearchResult.Impossible && selected.All(k=>k<0),
                "A proven conflict leaked a reservation or was reported as search exhaustion");
            var limited=RidgeDeployment.Reserve(new[]{wide,wide},selected,1,Distinct,()=>true,PreferFirst);
            Require(limited==RidgeDeployment.SearchResult.Exhausted && selected.All(k=>k<0),
                "An incomplete search was called impossible or silently assigned a site");
            foreach(var reason in new[]{impossible,limited})
            {
                var unavailable=new RidgeDeployment.Unavailable(reason);
                Require(RidgeMap.IsUnavailable(unavailable) && unavailable.Result==reason,
                    "The host lost the reason an opening was unavailable");
            }
            Console.WriteLine("PASS constrained first, alternate after blocked haul, impossible and unproved distinguished");
        }

        internal static void DeploymentAvailability()
        {
            using var timing=Scenario.MeasureTiming("ROSTER_AVAILABILITY");
            OpeningReservations();
            OpeningFireSeparation();
            CrewStandClearance();
            CrewCommitClearance();
            // Force sharing only on an explicitly constrained survey.
            const int count=RidgeCapacity.Participants,last=count-1;
            var people=MatchFixtures.People(count);
            var roster=new RidgeRoster(people);
            var rules=MatchFixtures.Rules(count);
            var land=RidgeMap.Reference;
            var scale=land.Scale;
            var pair=RidgeRoster.Pair(Side.Custodians,Side.FarShore,false);
            bool bad=false;
            try { _=RidgeDeployment.CreatePair(pair,land,RidgeConfig.Standard,land.PairedDrawCount); }
            catch(ArgumentException e) when(!RidgeMap.IsUnavailable(e)) { bad=true; }
            Require(bad,"Invalid draw was searched, remapped or called an unavailable landscape");
            RidgeMap Authored(int capacity)
            {
                var board=land.WithCapacity(capacity);
                Require(RidgeMap.TryBlueprint(board.Blueprint(),out var loaded) && board.SameSurvey(loaded),
                    $"Rejected authored survey with {capacity} homelands");
                return loaded.WithScale(scale).WithPrivateDeposits();
            }
            var full=Authored(count-1);
            var reduced=Authored(full.Capacity-1);
            Require(reduced.WithCapacity(full.Capacity).SameSurvey(full) &&
                reduced.Capacity==full.Capacity-1 && RidgeCapacity.Admits(count,rules,scale.Profile),
                "Survey or roster capacity changed unexpectedly");
            var automatic=new RidgeDeployment(roster,land,rules);
            CheckIndependentDistricts(automatic);
            CheckHostileStarts(automatic);
            Require(land.ForRoster(roster).SameSurvey(automatic.Map) &&
                full.ForRoster(roster).SameSurvey(full) && !automatic.Map.SameSurvey(full),
                "Automatic and explicitly limited surveys lost their distinction");

            RidgeDeployment Search(bool direct,out RidgeHomestead.SearchSample trace)
            {
                using var sample=new RidgeHomestead.SearchSample { Direct=direct };
                trace=sample;
                return new RidgeDeployment(roster,full,rules);
            }
            // Recompute the same private geometry and compare all accepted
            // and refused proposals. The solver must not mutate the survey.
            var reference=Search(true,out var original);
            var admitted=Search(false,out var cold);
            var repeated=Search(false,out var warm);
            Require(Enumerable.Range(0,count).All(i=>cold.Trials.Any(t=>t.Seat==i && t.Accepted &&
                    t.X==admitted[i].X && t.Y==admitted[i].Y)) && cold.Trials.Any(t=>!t.Accepted),
                "Missing an assigned HQ proposal or the rejected candidate control");
            Require(original.Trials.SequenceEqual(cold.Trials) && cold.Trials.SequenceEqual(warm.Trials),
                "Deployment proposal or rejection order changed");
            Require(cold.Work==warm.Work && cold.Grounds>0 && cold.Grounds<original.Grounds &&
                cold.Fields==original.Fields && cold.Fields>=count && cold.Points>0 && cold.Points<original.Points,
                $"Deployment work {original.Work} -> {cold.Work} -> {warm.Work}");
            for(int i=0;i<count;i++)
            {
                var expected=reference.Home(i);
                foreach(var trial in new[]{admitted,repeated})
                {
                    var home=trial.Home(i);
                    Require(trial[i].Equals(reference[i]) && home.Hauler==expected.Hauler &&
                        home.Haul==expected.Haul && home.Pickup==expected.Pickup &&
                        home.Receiver==expected.Receiver && home.Crew.SequenceEqual(expected.Crew),
                        $"Deployment order changed for {i}");
                }
            }
            Console.WriteLine($"Deployment ground builds, fields and crew probes {original.Work} -> {cold.Work} -> {warm.Work}");
            OpeningTravelClearance(admitted);
            var starts=Enumerable.Range(0,count).Select(i=>admitted[i]).ToArray();
            var site=starts[last];
            // A valid prefix does not entitle the last founder to a site
            // which works in isolation but is already occupied. Likewise a
            // withdrawn district cannot silently reassign a recorded HQ.
            var prefix=RidgeDeployment.Restore(new RidgeRoster(people[..last]),full,rules,starts[..last]);
            const int prior=0;
            var before=prefix[prior];
            var alone=RidgeHomestead.Survey(prefix.Map,last,before.Pad,rules,
                before.X,before.Y,before.Heading,RidgeHomestead.InitialHQ(last,false));
            Require(alone.Allowed && alone.Site.Overlaps(prefix.Home(prior).Site),
                "Missing individually viable occupied site");
            void Reject(RidgeMap survey,int i,RidgeStart invalid,string reason)
            {
                var copy=(RidgeStart[])starts.Clone();
                copy[i]=invalid;
                try { _=RidgeDeployment.Restore(roster,survey,rules,copy); }
                catch(ArgumentException e) when(e.Message.Contains(reason)) { return; }
                throw new Exception($"Admitted a recorded deployment with invalid {reason}");
            }
            Reject(full,last,before,"footprints overlap");
            int lost=full.Homelands.ToArray().First(pad=>!reduced.AcceptsHome(pad));
            var withdrawn=full.Pad(lost);
            Reject(reduced,0,new RidgeStart(lost,withdrawn.X,withdrawn.Y),"district");
            Reject(full,last,new RidgeStart(site.Pad,RidgeLayout.OriginX+full.Margin,site.Y),"district");

            // Find an actual supported centre where only the rotated body
            // leaves its foundation. A moved district can move this witness.
            RidgeStart UnsupportedRotation()
            {
                var ground=admitted.Map.WithSites(Array.Empty<RidgeSite>(),admitted.Map.Supports);
                foreach(var origin in starts)
                for(int distance=0;distance<=RidgeHomestead.Radius;distance+=RidgeLayout.Clearance)
                foreach(var (dx,dy) in new[]{(distance,0),(-distance,0),(0,distance),(0,-distance)})
                {
                    int x=origin.X+dx,y=origin.Y+dy;
                    RidgeSite Footprint(int heading)=>new RidgeSite(RidgeHomestead.InitialHQ(last,false),last,
                        Hull.Base,x,y,heading,scale);
                    if(!ground.InHomeland(origin.Pad,x,y) ||
                        !ground.Fits(Footprint(0))) continue;
                    foreach(int heading in new[]{450,900,1350})
                        if(!ground.Fits(Footprint(heading))) return new RidgeStart(origin.Pad,x,y,heading);
                }
                throw new Exception("No supported HQ lost support when rotated.");
            }
            Reject(full,last,UnsupportedRotation(),"supported grade");

            bool OpeningFaces(RidgeHomestead home,RidgeMap field,int node)
            {
                var slots=Enumerable.Range(0,RidgeLayout.SlotCount);
                var site=home.Site;
                var face=home.Receiver;
                if(!home.Allowed || !slots.Any(i=>home.Pickup==field.PickupAt(node,i))) return false;
                // Independent of the deployment planner. A pair of clear
                // endpoints can still be separated by cliffs or walls.
                bool stand=slots.Any(i=>face==site.Delivery(i,true) || face==site.Delivery(i,false)) ||
                    Enumerable.Range(0,RidgeSite.Faces).Any(i=>face==site.Approach(i));
                if(!stand || !RidgeConvoy.Fits(field,Hull.Worker,home.Pickup.X,home.Pickup.Y) ||
                    !RidgeConvoy.Fits(field,Hull.Worker,face.X,face.Y) ||
                    !field.Visible(face.X,face.Y,site.X,site.Y)) return false;
                var point=home.Pickup;
                var turns=Duel.FieldRoute(point.X,point.Y,face.X,face.Y,field);
                if(turns==null) return false;
                foreach(var q in turns)
                {
                    if(!RidgeConvoy.Clear(field,Hull.Worker,point.X,point.Y,q.X,q.Y)) return false;
                    point=q;
                }
                return point==face;
            }

            // Select a legal rotated start through the host. Keep its precise
            // bearing and require the crew to move with the changed frontage.
            RidgeDeployment Rotated()
            {
                foreach(int heading in new[]{31,3599,1800})
                {
                    starts[last]=new RidgeStart(site.Pad,site.X,site.Y,heading);
                    try { return RidgeDeployment.Restore(roster,full,rules,starts); }
                    catch(ArgumentException) { }
                }
                throw new Exception("No legal rotation of the last HQ");
            }
            // Only this deliberately limited host must share an ore body.
            // Compare the private crews here, outside every player's view.
            Require(admitted.Map.SameSurvey(full) && !admitted.Map.AutomaticDistricts && admitted.Map.Capacity==count-1,
                "A deliberate shared-district limit expanded during assignment");
            var rehearsal=new Duel(admitted);
            int rivals=0;
            for(int i=0;i<count;i++)
            {
                var owner=rehearsal.View(i);
                for(int j=0;j<count;j++)
                {
                    if(!owner.Hostile(j) || admitted[i].Pad!=admitted[j].Pad) continue;
                    var pickup=admitted.Home(j).Pickup;
                    int speed=rules.Speed(Hull.Worker,roster[j].Faction);
                    foreach(var weapon in owner.Units.Where(c=>c.Seat==i && c.Damage>0))
                    {
                        int reach=rules.Range(weapon.Kind)+FrontierCampus.ReactionSeconds*speed;
                        Require(!RidgeTargeting.PointLine(weapon,pickup.X,pickup.Y,owner.Own).Within(admitted.Map,reach),
                            $"Founder {i} already denies the first load for {j} at {pickup}");
                    }
                    rivals++;
                }
            }
            Require(rivals>0,"Lost the shared hostile deposit control");
            var host=Rotated();
            var facing=host.Home(last);
            var rotated=host.Map.WithSites(Enumerable.Range(0,count).Select(i=>host.Home(i).Site).ToArray(),host.Map.Supports);
            int deposit=RidgeLayout.HomeNode(site.Pad);
            Require(facing.Site.Heading==starts[last].Heading && OpeningFaces(facing,rotated,deposit) &&
                !facing.Crew.SequenceEqual(admitted.Home(last).Crew),"Reused an unrotated HQ approach");

            // Deliberately obstruct the pickup lanes on a private copy.
            // An unoccupied rehearsal must not survive a blocked loading face.
            var seam=rotated.Site(deposit);
            var plug=new RidgeSite(0,last,Hull.Base,seam.X,seam.Y,scale:scale);
            var blocked=rotated.WithSites(rotated.Structures.Append(plug).ToArray(),rotated.Supports);
            Require(Enumerable.Range(0,RidgeLayout.SlotCount).Select(i=>blocked.PickupAt(deposit,i))
                    .All(p=>!RidgeConvoy.Fits(blocked,Hull.Worker,p.X,p.Y)) &&
                !OpeningFaces(facing,blocked,deposit) &&
                !RidgeHomestead.WorkingLane(blocked,facing.Site,deposit,rules,facing.Crew,out _,out _),
                "A blocked loading face still supported a delivery");

            // A rehearsal alone cannot establish a return. Use the last
            // participant's live orders from the rotated host through credit.
            var run=new Duel(host);
            const string predicate="rotated-host-loaded-return";
            int began=run.Tick;
            using(Scenario.TimedGameplay(run,predicate))
            {
                CommitRoster(run);
                var opening=run.View(last);
                Require(opening.HomeWorks.Phase==SitePhase.None,"A paired campus leaked into the roster");
                var hand=opening.Units.Single(c=>c.Seat==last && c.Kind==Hull.Worker &&
                    (c.X,c.Y)==facing.Crew[facing.Hauler]);
                Require(run.Apply(last,new Directive(Maneuver.Gather,hand.Id,deposit)),"Rotated opening refused freight");
                int Journey()
                {
                    var worker=Actor(run,last,hand.Id);
                    return OrderedTravelTicks(run,last,hand.Id,(worker.TargetX,worker.TargetY));
                }
                Until(run,Journey()+10*Duel.Rate,()=>run.HarvestSample(hand.Id).Cargo>0,"Rotated opening failed to load");
                var load=run.HarvestSample(hand.Id);
                Require(load.Source==deposit && load.Receiver==facing.Site.Id,"Wrong seam or receiving HQ");
                Until(run,Journey()+10*Duel.Rate,()=>run.HarvestSample(hand.Id).Cargo==0,"Rotated opening did not return");
                var credited=run.View(last);
                var paid=Actor(run,last,hand.Id);
                Require(credited.Delivered>opening.Delivered && credited.Remaining[deposit]==opening.Remaining[deposit]-load.Cargo &&
                    facing.Site.Distance(paid.X,paid.Y)<=RidgeSite.Access+1 &&
                    credited.Layout.Visible(paid.X,paid.Y,facing.Site.X,facing.Site.Y),"No physical return at the rotated HQ");
                Console.WriteLine($"PASS rotated HQ seat {last} heading {facing.Site.Heading} delivered {credited.Delivered} at tick {run.Tick}, blocked pickup refused");
                Scenario.ObserveOutcome(predicate,new { Seat=last,facing.Site.Heading,Worker=hand.Id,Deposit=deposit,
                    Receiver=facing.Site.Id,Delivered=credited.Delivered-opening.Delivered,Started=began,Ended=run.Tick });
            }
            var game=new Duel(admitted);
            for(int i=0;i<count;i++)
            {
                var view=game.View(i);
                game.CheckViewerRows(view);
                var hq=RidgeHomestead.FoundingHQ(view,i) ?? throw new Exception($"Missing HQ for {i}");
                var home=RidgeHomestead.Survey(view,hq.X,hq.Y,hq.Heading);
                int node=RidgeLayout.HomeNode(admitted[i].Pad);
                Require(RidgeLayout.HomeNode(view.HomePad)==node && view.Remaining[node]==Duel.InitialDeposit(admitted.Map,rules,node,view.SeatCount) &&
                    view.Stock==rules.StartAlloy && view.Rare==rules.StartRare &&
                    OpeningFaces(home,view.Layout,node),$"Wrong starting resources for {i}");
                Require(home.Allowed && home.Site.SameOccupancy(admitted.Home(i).Site) &&
                    view.Layout.Structures.Length==1 && home.Site.SameOccupancy(view.Layout.Structures[0]) &&
                    view.Units.Where(c=>RidgeStats.Mobile(c.Kind)).All(c=>RidgeHomestead.CanPlaceCrew(view,c.Id,c.X,c.Y)),
                    $"Wrong private start for {i}");
            }
            CommitRoster(game);
            var state=game.SaveState();
            var restored=Duel.RestoreState(state,scale);
            Require(state.SequenceEqual(restored.SaveState()),"Admitted deployment checkpoint drift");
            for(int i=0;i<count;i++)
            {
                var view=game.View(i);
                game.CheckViewerRows(view);
                var bytes=SeatPacket(view,out var copy);
                Require(copy.Layout.Structures.Any(s=>s.Seat==i) &&
                    copy.Layout.Structures.All(s=>s.SameOccupancy(admitted.Home(s.Seat).Site) &&
                        copy.Units.Any(c=>c.Seat==s.Seat && c.Id==s.Id)) &&
                    bytes.SequenceEqual(SeatPacket(restored.View(i))),$"Wrong disclosed sites for {i}");
            }
            Console.WriteLine($"PASS {count} legal starts, all viewers, repeated checkpoint and unavailable final start");
            Scenario.ObserveOutcome("constrained-roster-ready-and-restore",new { game.SeatCount,full.Capacity,
                game.Tick,RestoredTick=restored.Tick });
            timing.Report(true);
        }
    }
}
