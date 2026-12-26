#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class RidgeHomestead
    {
        [ThreadStatic] private static SearchSample? sample;

        internal sealed class SearchSample : IDisposable
        {
            internal bool Direct;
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

        static partial void CrewProbe()
        {
            if(sample!=null) sample.Points++;
        }
    }

    public static partial class DuelChecks
    {
        internal static void DeploymentAvailability()
        {
            // Same authored land, crews, factions and shared HQ footprint in both cases.
            // Only the last bank's second basin is withdrawn from the smaller survey.
            const int seed=7, basins=2*RidgeMap.Banks, widthMm=36000, depthMm=20000;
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
            var land=RidgeMap.Generate(seed,compact:true,extended:false);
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
            bool exhausted=false;
            try { _=new RidgeDeployment(roster,reduced,rules); }
            catch(InvalidOperationException e) when(e.Message.Contains($"participant {last} in basin {pad}"))
            {
                exhausted=true;
            }
            Require(exhausted,"Admitted a roster without a free final start");

            // A repeated basin forces several HQ trials. Compare exact order
            // and work with a fresh survey and berth scan for every trial.
            // Revisit if the opening crew or the assignment order changes.
            RidgeDeployment Search(bool direct,out (int Grounds,int Points) work)
            {
                using var sample=new RidgeHomestead.SearchSample { Direct=direct };
                var result=new RidgeDeployment(roster,full,rules);
                work=(sample.Grounds,sample.Points);
                return result;
            }
            var reference=Search(true,out var original);
            var admitted=Search(false,out var cold);
            var repeated=Search(false,out var warm);
            Require(cold==warm && cold.Grounds==count && cold.Grounds<original.Grounds &&
                cold.Points>0 && cold.Points<original.Points,$"Deployment work {original} -> {cold} -> {warm}");
            for(int i=0;i<count;i++)
            {
                var expected=reference.Home(i);
                foreach(var trial in new[]{admitted,repeated})
                {
                    var home=trial.Home(i);
                    Require(trial[i].Equals(reference[i]) && home.Pickup==expected.Pickup &&
                        home.Receiver==expected.Receiver && home.Crew.SequenceEqual(expected.Crew),
                        $"Deployment order changed for {i}");
                }
            }
            Console.WriteLine($"Deployment ground builds and crew probes {original} -> {cold} -> {warm}");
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
            RejectFootprint(new RidgeStart(bank,site.Basin,site.X,site.Y,137));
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
