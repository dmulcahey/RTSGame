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

    public static partial class DuelChecks
    {
        // One generated deployment. A previous joint assignment admitted
        // six trapped crew members despite valid single-HQ rehearsals.
        // Keep an independent full-map check and the first real orders.
        private static void OpeningTravelClearance()
        {
            const int count=RidgeCapacity.Participants;
            var game=RosterOpening(count*RidgeCapacity.MobilePerSeat(count,RidgeCapacity.Default),count,
                computers:false,bankTeams:false);
            var deployment=game.Deployment!;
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
            Require(game.Apply(0,Place(x,y)) && game.Apply(0,Ready) && !game.View(0).DeploymentConflict &&
                game.Apply(1,Ready) && !game.BothReady && game.View(0).DeploymentConflict && game.View(1).DeploymentConflict,
                "A joint clearance conflict leaked early or accepted trapped crew");
            Require(game.Apply(0,Place(worker.X,worker.Y)) && game.Apply(1,Ready) && game.Apply(0,Ready) && game.BothReady,
                "Restored crew position failed to commit");
        }

        // Same human seats and terrain. Allied neighbours can explicitly
        // become opponents at these close positions. Their real first volley
        // proves that the automatic separation did not suppress combat.
        private static void OpeningFireSeparation()
        {
            const int count=4;
            var map=RidgeMap.Reference;
            var rules=RidgeConfig.Standard;
            var people=MatchFixtures.People(count,teamSize:2,sight:true);
            var roster=new RidgeRoster(people);
            bool Fires(RidgeDeployment deployment)
            {
                var game=new Duel(deployment);
                CommitRoster(game);
                return game.GuardRoundsForCheck()!=0 || Enumerable.Range(0,count).Any(i=>game.View(i).Events.Any(e=>
                    e.Tick==game.Tick && e.Phase is RidgeEventPhase.Launch or RidgeEventPhase.Instant));
            }
            Require(!Fires(new RidgeDeployment(roster,map,rules)),"Automatic hostile neighbours opened in firing range");
            var friends=new RidgeRoster(people.Select(p=>new RidgeParticipant(p.Id,p.Bank,p.Faction,p.Controller,p.Bank)).ToArray());
            var close=new RidgeDeployment(friends,map,rules);
            var sites=Enumerable.Range(0,count).Select(i=>close[i]).ToArray();
            var exact=RidgeDeployment.Restore(roster,map,rules,sites);
            Require(Enumerable.Range(0,count).All(i=>exact[i].Equals(sites[i])) && Fires(exact),
                "Explicit hostile neighbours were moved or their opening volley was suppressed");
        }

        internal static void DeploymentAvailability()
        {
            OpeningFireSeparation();
            OpeningTravelClearance();
            CrewCommitClearance();
            // Same authored land, crews, factions and shared HQ footprint in both cases.
            // Only the last bank's second basin is withdrawn from the smaller survey.
            // The standard compact survey fills the first eastern basin at
            // three headquarters. The fourth needs the final basin.
            const int seed=ScenarioRules.DefaultSeed, basins=2*RidgeMap.Banks, widthMm=36000, depthMm=20000;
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
            var land=RidgeMap.Generate(seed,compact:true);
            var scale=land.Scale.With(new RidgeScaleEdit("CU-Base",widthMm,depthMm));
            RidgeMap Authored(int capacity)
            {
                var board=land.WithCapacity(capacity);
                Require(RidgeMap.TryBlueprint(board.Blueprint(),out var loaded) && board.SameSurvey(loaded),
                    $"Rejected authored survey with {capacity} basins");
                return loaded.WithScale(scale);
            }
            var full=Authored(basins);
            var reduced=Authored(basins-1);
            Require(reduced.WithCapacity(basins).SameSurvey(full) && full.Slots(bank)==2 && reduced.Slots(bank)==1 &&
                RidgeCapacity.Admits(count,rules,scale.Profile),"Survey or roster capacity changed unexpectedly");

            // A legal seven-seat prefix fills the only remaining basin on the last bank.
            // Its first site can support the eighth crew in isolation, but is already occupied.
            var prefix=new RidgeDeployment(new RidgeRoster(people[..last]),reduced,rules);
            int pad=RidgeLayout.Candidate(bank,0);
            var prior=prefix.Home(Array.IndexOf(banks,bank)).Site;
            var alone=RidgeHomestead.Survey(prefix.Map,last,pad,rules,prior.X,prior.Y,prior.Heading,
                RidgeHomestead.InitialHQ(last,false),bank);
            Require(alone.Allowed && alone.Site.Overlaps(prior),"Expected viable but occupied final basin");
            // Compare the full proposal order, including rejections. Revisit
            // this control if the opening crew or assignment order changes.
            RidgeDeployment? Search(RidgeMap map,bool direct,bool late,out RidgeHomestead.SearchSample trace)
            {
                using var sample=new RidgeHomestead.SearchSample { Direct=direct,Late=late };
                trace=sample;
                try { return new RidgeDeployment(roster,map,rules); }
                catch(InvalidOperationException e) when(map==reduced &&
                    e.Message.Contains($"participant {last} in basin {pad}")) { return null; }
            }
            bool Ordered(RidgeHomestead.SearchSample trace,int admittedSeats)
            {
                int next=0;
                foreach(var trial in trace.Trials)
                {
                    if(trial.Seat!=next) return false;
                    if(trial.Accepted) next++;
                }
                return next==admittedSeats && trace.Trials.Count>next && trace.Trials.Count>=trace.Grounds &&
                    (next==count || trace.Trials[^1].Seat==next);
            }
            var exhausted=Search(reduced,false,true,out var slow);
            var retried=Search(reduced,false,false,out var fast);
            Require(exhausted==null && retried==null,"Admitted a roster without a free final start");
            Require(Ordered(slow,last) && Ordered(fast,last),"Missing or unordered exhausted-basin proposals");
            Require(slow.Trials.SequenceEqual(fast.Trials) && fast.Fields<slow.Fields && fast.Points<slow.Points,
                "Changed exhausted-basin search order or repeated crew work");

            // Reset the ground and berth scans separately from deferring HQ
            // overlap, so a saving in one cannot hide a loss in the other.
            var reference=Search(full,true,true,out var original)!;
            var deferred=Search(full,false,true,out var priorWork)!;
            var admitted=Search(full,false,false,out var cold)!;
            var repeated=Search(full,false,false,out var warm)!;
            Require(Ordered(original,count) && Ordered(priorWork,count) && Ordered(cold,count) && Ordered(warm,count),
                "Missing or unordered deployment proposals");
            Require(original.Trials.SequenceEqual(priorWork.Trials) && priorWork.Trials.SequenceEqual(cold.Trials) &&
                cold.Trials.SequenceEqual(warm.Trials),"Deployment proposal or rejection order changed");
            Require(cold.OverlapTrials==priorWork.Fields && warm.OverlapTrials==priorWork.Fields,
                $"Checked prior HQs for {cold.OverlapTrials} and {warm.OverlapTrials} proposals on {priorWork.Fields} viable lots");
            Require(cold.Work==warm.Work && cold.Grounds==count && cold.Grounds==priorWork.Grounds &&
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
            // Both invalid centres are in bounds. The first body crosses
            // the boundary and the second loses support when rotated.
            void RejectFootprint(RidgeStart invalid)
            {
                starts[last]=invalid;
                try { _=RidgeDeployment.Restore(roster,full,rules,starts); }
                catch(ArgumentException e) when(e.Message.Contains("supported grade")) { return; }
                throw new Exception("Accepted a recorded HQ without room for its full footprint");
            }
            RejectFootprint(new RidgeStart(bank,site.Basin,RidgeLayout.OriginX+full.Margin,site.Y));
            RidgeStart UnsupportedRotation()
            {
                var land=admitted.Map.WithSites(Array.Empty<RidgeSite>(),admitted.Map.Supports);
                foreach(int i in Enumerable.Range(0,count).Where(i=>banks[i]==bank))
                {
                    var origin=admitted[i];
                    foreach(int heading in new[]{450,900,1350})
                    {
                        var rotated=new RidgeSite(RidgeHomestead.InitialHQ(last,false),last,Hull.Base,
                            origin.X,origin.Y,heading,scale,bank:bank);
                        if(!land.Fits(rotated)) return new RidgeStart(bank,origin.Basin,origin.X,origin.Y,heading);
                    }
                }
                throw new Exception("No supported HQ lost support when rotated.");
            }
            RejectFootprint(UnsupportedRotation());
            starts[last]=site;

            // Select a legal rotated start through the host. Keep its precise
            // bearing and require the crew to move with the changed frontage.
            RidgeHomestead Rotated()
            {
                foreach(int heading in new[]{31,3599,1800})
                {
                    starts[last]=new RidgeStart(bank,site.Basin,site.X,site.Y,heading);
                    try { return RidgeDeployment.Restore(roster,full,rules,starts).Home(last); }
                    catch(ArgumentException e) when(e.Message.Contains("supported grade") ||
                        e.Message.Contains("footprints overlap")) { }
                }
                throw new Exception("No legal rotation of the last scaled HQ");
            }
            var facing=Rotated();
            Require(facing.Site.Heading==starts[last].Heading && facing.Receiver==facing.Site.Delivery(RidgeLayout.SlotCount/2,false) &&
                !facing.Crew.SequenceEqual(admitted.Home(last).Crew),"Reused an unrotated HQ approach");
            Require(admitted[last].Basin==full.Slots(bank)-1,"Final participant did not use restored basin");
            var game=new Duel(admitted);
            for(int i=0;i<count;i++)
            {
                var view=game.View(i);
                game.CheckViewerRows(view);
                var hq=RidgeHomestead.FoundingHQ(view,i) ?? throw new Exception($"Missing HQ for {i}");
                var home=RidgeHomestead.Survey(view,hq.X,hq.Y,hq.Heading);
                int node=RidgeLayout.HomeNode(RidgeLayout.Candidate(banks[i],admitted[i].Basin));
                Require(RidgeLayout.HomeNode(view.HomePad)==node && view.Remaining[node]==admitted.Map.Deposit(rules,node) &&
                    view.Stock==rules.StartAlloy && view.Rare==rules.StartRare &&
                    home.Pickup==admitted.Map.PickupAt(node,RidgeLayout.SlotCount/2),$"Wrong starting resources for {i}");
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
            Console.WriteLine($"PASS {count} legal starts, all viewers, repeated checkpoint and final basin exhaustion");
        }
    }
}
