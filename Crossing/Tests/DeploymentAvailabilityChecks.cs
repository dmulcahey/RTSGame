#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class RidgeDeployment
    {
        static partial void DeferOverlap(ref bool early)
        {
            if(RidgeHomestead.LateOverlap) early=false;
        }
    }

    public sealed partial class RidgeHomestead
    {
        [ThreadStatic] private static SearchSample? sample;

        internal static bool LateOverlap => sample is { Late:true };

        internal sealed class SearchSample : IDisposable
        {
            internal bool Direct,Late;
            internal int Fields,OverlapTrials;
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

        static partial void OverlapProbe()
        {
            if(sample!=null) sample.OverlapTrials++;
        }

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
            int largest=seats.GroupBy(i=>roster[i].Bank).Max(g=>g.Count());
            int districts=Math.Max(RidgeMap.StartsPerBank,largest);
            Require(map.SurveyBasins==districts &&
                Enumerable.Range(0,RidgeMap.Banks).All(bank=>map.Slots(bank)==districts),
                $"Expected {districts} public options on each bank, found {map.SurveyBasins}");
            var nodes=seats.Select(i=>RidgeLayout.HomeNode(RidgeLayout.Candidate(roster[i].Bank,deployment[i].Basin))).ToArray();
            Require(nodes.Distinct().Count()==roster.Count && nodes.Select(id=>map.Site(id)).Select(s=>(s.X,s.Y))
                .Distinct().Count()==roster.Count,$"Automatic founders share starting ore in {string.Join(",",nodes)}");
            foreach(int i in seats)
            {
                int node=nodes[i];
                var site=map.Site(node);
                Require(deployment[i].Bank==roster[i].Bank && site.Seat==roster[i].Bank && site.Type==0 &&
                    map.Deposit(deployment.Config,node,roster.Count)>0 && Enumerable.Range(0,RidgeLayout.SlotCount)
                        .Any(slot=>map.PickupAt(node,slot)==deployment.Home(i).Pickup),
                    $"Seat {i} lacks a working pickup at its starting deposit {node}");
            }
        }

        // A crowded deployment once trapped six crew members despite valid
        // single-HQ rehearsals. Keep the occupied shared-district control
        // separate from the ordinary independent starts on this draw.
        private static void OpeningTravelClearance()
        {
            const int count=RidgeCapacity.Participants;
            var opening=RosterOpening(count*RidgeCapacity.MobilePerSeat(count,RidgeCapacity.Default),count,
                computers:false,bankTeams:false);
            var independent=opening.Deployment!;
            CheckIndependentDistricts(independent);
            var deployment=new RidgeDeployment(independent.Roster,
                independent.Map.Survey.WithCapacity(RidgeMap.MaxStarts),independent.Config);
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

            // Find a real pair of supported sites at the worker's clearance
            // boundary. A new survey can move either side of this witness.
            (int Seat,RidgeStart Blocked) Neighbor()
            {
                foreach(int first in seats)
                {
                    var anchor=starts[first];
                    int next=Array.FindLastIndex(starts,s=>s.Bank==anchor.Bank && s.Basin==anchor.Basin);
                    if(first==next) continue;
                    int pad=RidgeLayout.Candidate(anchor.Bank,anchor.Basin);
                    var prior=deployment.Home(first).Site;
                    int gap=Math.Abs(prior.Muster(0).X-anchor.X)+prior.HalfX+map.Scale.Wall(Hull.Worker);
                    foreach(int sign in new[]{1,-1})
                    for(int dy=0;dy<=prior.HalfY*2;dy+=RidgeLayout.Clearance)
                    foreach(int side in new[]{1,-1})
                    {
                        int x=anchor.X+sign*gap,y=anchor.Y+side*dy;
                        var alone=RidgeHomestead.Survey(map,next,pad,deployment.Config,x,y,0,
                            RidgeHomestead.InitialHQ(next,false),anchor.Bank);
                        if(!alone.Allowed || prior.Overlaps(alone.Site)) continue;
                        var pair=map.WithSites(new[]{prior,alone.Site},map.Supports);
                        if(Enumerable.Range(0,alone.Crew.Length).Any(i=>
                            RidgeHomestead.Included(deployment.Config,i) && RidgeHomestead.Role(i)==Hull.Worker &&
                            !Duel.IndustryOverlap(prior,roster[next].Faction,Hull.Worker,alone.Crew[i].X,alone.Crew[i].Y,0) &&
                            !RidgeConvoy.Fits(pair,Hull.Worker,alone.Crew[i].X,alone.Crew[i].Y)))
                            return (next,new RidgeStart(anchor.Bank,anchor.Basin,x,y));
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
                "Automatic eight-seat starts exchanged fire before the first player order.");
            int accepted=0;
            foreach(int seat in seats)
            {
                var home=deployment[seat];
                int node=RidgeLayout.HomeNode(RidgeLayout.Candidate(home.Bank,home.Basin));
                foreach(var worker in game.View(seat).Units.Where(u=>u.Seat==seat && u.Kind==Hull.Worker))
                {
                    Require(game.Apply(seat,new Directive(Maneuver.Gather,worker.Id,node,flags:OrderFlags.Direct)),
                        $"Rejected opening harvest for seat {seat}, worker {worker.Id}");
                    ++accepted;
                }
            }
            Require(accepted==count*deployment.Config.StartingWorkers,"Missing initial workers");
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
                game.Apply(1,Ready) && !game.BothReady && game.View(0).DeploymentConflict && game.View(1).DeploymentConflict,
                "A joint clearance conflict leaked early or accepted trapped crew");
            Require(game.Apply(0,Place(worker.X,worker.Y)) && game.Apply(1,Ready) && game.Apply(0,Ready) && game.BothReady,
                "Restored crew position failed to commit");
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
            var map=RidgeMap.Reference;
            var rules=MatchFixtures.Rules(3);
            var people=MatchFixtures.People(3);
            for(int i=0;i<people.Length;++i)
            {
                var p=people[i];
                people[i]=new RidgeParticipant(i,p.Team,p.Faction,p.Controller,i<2 ? 0 : 1);
            }
            foreach(int count in new[]{2,3})
            {
                var host=new RidgeDeployment(new RidgeRoster(people[..count]),map,rules);
                CheckHostileStarts(host);
                var exact=Enumerable.Range(0,count).Select(i=>host[i]).ToArray();
                var restored=RidgeDeployment.Restore(host.Roster,map,rules,exact);
                Require(exact.Select((p,i)=>p.Equals(restored[i])).All(s=>s),"A valid restore relocated an HQ");
            }

            var allied=(RidgeParticipant[])people.Clone();
            var neutral=(RidgeParticipant[])people.Clone();
            for(int i=0;i<2;i++)
            {
                var p=people[i];
                allied[i]=new RidgeParticipant(i,0,p.Faction,p.Controller,p.Bank);
                neutral[i]=new RidgeParticipant(i,i,p.Faction,p.Controller,p.Bank,neutral:1<<(1-i));
            }
            var friends=new RidgeRoster(allied);
            var close=new RidgeDeployment(friends,map,rules);
            var sites=Enumerable.Range(0,3).Select(i=>close[i]).ToArray();
            var anchor=sites[0];
            int pad=RidgeLayout.Candidate(anchor.Bank,anchor.Basin);
            bool Witness(RidgeHomestead home)
            {
                long dx=(long)home.Site.X-anchor.X,dy=(long)home.Site.Y-anchor.Y;
                long diameter=2*rules.Sight(Hull.Base);
                if(dx*dx+dy*dy>diameter*diameter) return false;
                sites[1]=new RidgeStart(anchor.Bank,anchor.Basin,home.Site.X,home.Site.Y,home.Site.Heading);
                try { _=RidgeDeployment.Restore(friends,map,rules,sites); }
                catch(ArgumentException) { return false; }
                return true;
            }
            Require(RidgeHomestead.TryAssign(close.Map,1,pad,rules,Witness,close.Home(0).Site.Overlaps)!=null,
                "Missing two legal nearby allied sites");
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
        }

        internal static void DeploymentAvailability()
        {
            OpeningFireSeparation();
            OpeningTravelClearance();
            CrewCommitClearance();
            // Exercise current authored capacity against recorded choices,
            // independent of which districts this survey can pack tightly.
            int[] banks={0,1,1,0,0,1,0,1};
            int count=banks.Length, last=count-1, bank=banks[last];
            var people=MatchFixtures.People(count);
            for(int i=0;i<count;i++)
            {
                var p=people[i];
                people[i]=new RidgeParticipant(i,p.Team,p.Faction,p.Controller,banks[i]);
            }
            var roster=new RidgeRoster(people);
            var rules=MatchFixtures.Rules(count);
            var land=RidgeMap.Reference;
            var scale=land.Scale;
            RidgeMap Authored(int capacity)
            {
                var board=land.WithCapacity(capacity);
                Require(RidgeMap.TryBlueprint(board.Blueprint(),out var loaded) && board.SameSurvey(loaded),
                    $"Rejected authored survey with {capacity} basins");
                return loaded.WithScale(scale);
            }
            var full=Authored(RidgeMap.MaxStarts);
            var reduced=Authored(full.Capacity-1);
            Require(reduced.WithCapacity(full.Capacity).SameSurvey(full) &&
                reduced.Slots(bank)==full.Slots(bank)-1 && RidgeCapacity.Admits(count,rules,scale.Profile),
                "Survey or roster capacity changed unexpectedly");

            // One bank is busier than the other. Round up from its actual
            // headcount, never the average or the size of the first bank.
            // The same paired draw with a deliberate limit must retain it
            // across blueprint loading, deployment and exact restoration.
            var uneven=(RidgeParticipant[])people.Clone();
            var first=uneven[0];
            uneven[0]=new RidgeParticipant(first.Id,first.Team,first.Faction,first.Controller,bank);
            var asymmetric=new RidgeRoster(uneven);
            var automatic=new RidgeDeployment(asymmetric,land,rules);
            CheckIndependentDistricts(automatic);
            CheckHostileStarts(automatic);
            Require(land.ForRoster(asymmetric).SameSurvey(automatic.Map) &&
                full.ForRoster(asymmetric).SameSurvey(full) && !automatic.Map.SameSurvey(full) &&
                land.SurveyBasins==RidgeMap.StartsPerBank,
                "Automatic and explicitly limited surveys lost their distinction");

            RidgeDeployment Search(bool direct,bool late,out RidgeHomestead.SearchSample trace)
            {
                using var sample=new RidgeHomestead.SearchSample { Direct=direct,Late=late };
                trace=sample;
                return new RidgeDeployment(roster,full,rules);
            }
            // Reset the ground and berth scans separately from deferring HQ
            // overlap, so a saving in one cannot hide a loss in the other.
            var reference=Search(true,true,out var original)!;
            var deferred=Search(false,true,out var priorWork)!;
            var admitted=Search(false,false,out var cold)!;
            var repeated=Search(false,false,out var warm)!;
            Require(Enumerable.Range(0,count).All(i=>cold.Trials.Any(t=>t.Seat==i && t.Accepted &&
                    t.X==admitted[i].X && t.Y==admitted[i].Y)) && cold.Trials.Any(t=>!t.Accepted),
                "Missing an assigned HQ proposal or the rejected candidate control");
            Require(original.Trials.SequenceEqual(priorWork.Trials) && priorWork.Trials.SequenceEqual(cold.Trials) &&
                cold.Trials.SequenceEqual(warm.Trials),"Deployment proposal or rejection order changed");
            Require(cold.OverlapTrials==priorWork.Fields && warm.OverlapTrials==priorWork.Fields,
                $"Checked prior HQs for {cold.OverlapTrials} and {warm.OverlapTrials} proposals on {priorWork.Fields} viable lots");
            Require(cold.Work==warm.Work && cold.Grounds>=count && cold.Grounds==priorWork.Grounds &&
                priorWork.Grounds<original.Grounds && priorWork.Fields==original.Fields &&
                cold.Fields>=count && cold.Fields<priorWork.Fields && cold.Points>0 &&
                cold.Points<priorWork.Points && priorWork.Points<original.Points,
                $"Deployment work {original.Work} -> {priorWork.Work} -> {cold.Work} -> {warm.Work}");
            for(int i=0;i<count;i++)
            {
                var expected=reference.Home(i);
                foreach(var trial in new[]{deferred,admitted,repeated})
                {
                    var home=trial.Home(i);
                    Require(trial[i].Equals(reference[i]) && home.Pickup==expected.Pickup &&
                        home.Receiver==expected.Receiver && home.Crew.SequenceEqual(expected.Crew),
                        $"Deployment order changed for {i}");
                }
            }
            Console.WriteLine($"Deployment ground builds, fields and crew probes {original.Work} -> {priorWork.Work} -> {cold.Work} -> {warm.Work}");
            var starts=Enumerable.Range(0,count).Select(i=>admitted[i]).ToArray();
            var site=starts[last];
            // A valid prefix does not entitle the last founder to a site
            // which works in isolation but is already occupied. Likewise a
            // withdrawn district cannot silently reassign a recorded HQ.
            var prefix=RidgeDeployment.Restore(new RidgeRoster(people[..last]),full,rules,starts[..last]);
            int prior=Array.FindIndex(starts,s=>s.Bank==bank);
            var before=prefix[prior];
            var alone=RidgeHomestead.Survey(prefix.Map,last,RidgeLayout.Candidate(bank,before.Basin),rules,
                before.X,before.Y,before.Heading,RidgeHomestead.InitialHQ(last,false),bank);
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
            int lost=Array.FindIndex(starts,s=>s.Bank==bank && s.Basin>=reduced.Slots(bank));
            Require(lost>=0,"Missing a recorded choice in the withdrawn district");
            Reject(reduced,lost,starts[lost],"district");
            Reject(full,last,new RidgeStart(bank,site.Basin,RidgeLayout.OriginX+full.Margin,site.Y),"district");

            // Find an actual supported centre where only the rotated body
            // leaves its foundation. A moved district can move this witness.
            RidgeStart UnsupportedRotation()
            {
                var ground=admitted.Map.WithSites(Array.Empty<RidgeSite>(),admitted.Map.Supports);
                foreach(var origin in starts.Where(s=>s.Bank==bank))
                for(int distance=0;distance<=RidgeHomestead.Radius;distance+=RidgeLayout.Clearance)
                foreach(var (dx,dy) in new[]{(distance,0),(-distance,0),(0,distance),(0,-distance)})
                {
                    int x=origin.X+dx,y=origin.Y+dy;
                    RidgeSite Footprint(int heading)=>new RidgeSite(RidgeHomestead.InitialHQ(last,false),last,
                        Hull.Base,x,y,heading,scale,bank:bank);
                    if(!ground.InHomeland(bank,RidgeLayout.Candidate(bank,origin.Basin),x,y) ||
                        !ground.Fits(Footprint(0))) continue;
                    foreach(int heading in new[]{450,900,1350})
                        if(!ground.Fits(Footprint(heading))) return new RidgeStart(bank,origin.Basin,x,y,heading);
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
                    starts[last]=new RidgeStart(bank,site.Basin,site.X,site.Y,heading);
                    try { return RidgeDeployment.Restore(roster,full,rules,starts); }
                    catch(ArgumentException) { }
                }
                throw new Exception("No legal rotation of the last HQ");
            }
            // Only this deliberately limited host must share an ore body.
            // Compare the private crews here, outside every player's view.
            Require(admitted.Map.SameSurvey(full) && admitted.Map.SurveyBasins==RidgeMap.StartsPerBank,
                "A deliberate shared-district limit expanded during assignment");
            var rehearsal=new Duel(admitted);
            int rivals=0;
            for(int i=0;i<count;i++)
            {
                var owner=rehearsal.View(i);
                for(int j=0;j<count;j++)
                {
                    if(!owner.Hostile(j) || admitted[i].Bank!=admitted[j].Bank ||
                        admitted[i].Basin!=admitted[j].Basin) continue;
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
            int deposit=RidgeLayout.HomeNode(RidgeLayout.Candidate(bank,site.Basin));
            Require(facing.Site.Heading==starts[last].Heading && OpeningFaces(facing,rotated,deposit) &&
                !facing.Crew.SequenceEqual(admitted.Home(last).Crew),"Reused an unrotated HQ approach");

            // Deliberately obstruct the pickup lanes on a private copy.
            // An unoccupied rehearsal must not survive a blocked loading face.
            var seam=rotated.Site(deposit);
            var plug=new RidgeSite(0,last,Hull.Base,seam.X,seam.Y,scale:scale,bank:bank);
            var blocked=rotated.WithSites(rotated.Structures.Append(plug).ToArray(),rotated.Supports);
            Require(Enumerable.Range(0,RidgeLayout.SlotCount).Select(i=>blocked.PickupAt(deposit,i))
                    .All(p=>!RidgeConvoy.Fits(blocked,Hull.Worker,p.X,p.Y)) &&
                !OpeningFaces(facing,blocked,deposit) &&
                !RidgeHomestead.WorkingLane(blocked,facing.Site,deposit,rules,facing.Crew,out _,out _),
                "A blocked loading face still supported a delivery");

            // A rehearsal alone cannot establish a return. Use the last
            // participant's live orders from the rotated host through credit.
            var run=new Duel(host);
            CommitRoster(run);
            var opening=run.View(last);
            Require(opening.HomeWorks.Phase==SitePhase.None,"A paired campus leaked into the roster");
            var hand=opening.Units.First(c=>c.Seat==last && c.Kind==Hull.Worker);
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
            var game=new Duel(admitted);
            for(int i=0;i<count;i++)
            {
                var view=game.View(i);
                game.CheckViewerRows(view);
                var hq=RidgeHomestead.FoundingHQ(view,i) ?? throw new Exception($"Missing HQ for {i}");
                var home=RidgeHomestead.Survey(view,hq.X,hq.Y,hq.Heading);
                int node=RidgeLayout.HomeNode(RidgeLayout.Candidate(banks[i],admitted[i].Basin));
                Require(RidgeLayout.HomeNode(view.HomePad)==node && view.Remaining[node]==admitted.Map.Deposit(rules,node,view.SeatCount) &&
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
        }
    }
}
