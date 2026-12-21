#nullable enable
using System;
using System.Linq;

namespace Crossing
{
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

            var admitted=new RidgeDeployment(roster,full,rules);
            Require(admitted[last].Basin==full.Slots(bank)-1,"Final participant did not use restored basin");
            var game=new Duel(admitted);
            for(int i=0;i<count;i++)
            {
                var view=game.View(i);
                game.CheckViewerRows(view);
                var hq=RidgeHomestead.FoundingHQ(view,i) ?? throw new Exception($"Missing HQ for {i}");
                var home=RidgeHomestead.Survey(view,hq.X,hq.Y,hq.Heading);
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
