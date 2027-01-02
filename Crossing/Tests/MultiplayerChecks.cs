#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Crossing
{
    // Private free-placement layouts use the same homestead, clearance and body
    // tests as the host. Only negative tests supply malformed saved positions.
    internal static class MatchFixtures
    {
        internal static RidgeParticipant[] People(int count,bool computers=false,int teamSize=1,
            bool sight=false,bool control=false,bool mixed=false)
        {
            var people=new RidgeParticipant[count];
            for(int i=0;i<count;i++)
            {
                int team=i/teamSize, grants=0;
                for(int j=0;j<count;j++) if(i!=j && j/teamSize==team) grants|=1<<j;
                people[i]=new RidgeParticipant(i,team,i%3==1 ? Side.FarShore : Side.Custodians,
                    computers || mixed && i%2!=0 ? RidgeController.Computer : RidgeController.Human,
                    sight:sight ? grants : 0,control:control ? grants : 0);
            }
            return people;
        }

        internal static RidgeConfig Rules(int count)
        {
            var rules=RidgeConfig.Standard;
            int limit=RidgeCapacity.MobilePerSeat(count,RidgeCapacity.Default,rules.SiteLimit);
            if(!rules.TrySet(RidgeConfig.IndexOf("capacity"),Math.Min(rules.Capacity,limit),out var configured))
                throw new Exception("Cannot configure participant capacity.");
            return configured;
        }

        internal static Duel Open(RidgeRoster roster) =>
            new Duel(new RidgeDeployment(roster,RidgeMap.Reference,Rules(roster.Count)));
        internal static Duel Create(int count,bool computers=false,int teamSize=1,bool sight=false,bool control=false) =>
            Open(new RidgeRoster(People(count,computers,teamSize,sight,control)));
    }

    public sealed partial class Duel
    {
        // Malformed save controls only. Stage out-of-survey references
        // on an isolated restore and put back the exact legal worker row.
        internal void CheckFounderReferences()
        {
            var worker=units.First(u=>u.Kind==Hull.Worker);
            int pad=worker.Pad,node=worker.LoadNode;
            void Reject()
            {
                try { SaveState(); }
                catch(InvalidDataException e) when(e.Message.Contains("outside the recorded survey")) { return; }
                throw new Exception("Saved a worker using an inactive survey slot.");
            }
            try
            {
                worker.Pad=layout.ActivePads;
                Reject();
                worker.Pad=pad;
                worker.LoadNode=layout.SiteTotal;
                Reject();
            }
            finally { worker.Pad=pad; worker.LoadNode=node; }
        }

        // The uncached observer walk is independent of the compact report
        // selection. Neighbours within sight are public once play starts.
        internal void CheckViewerRows(DuelView view)
        {
            int seat=view.Seat;
            var expected=units.Where(u=>AllActiveSeatsReady ? RidgeVisible(seat,u) : u.Seat==seat)
                .Select(u=>u.Id).ToArray();
            if(view.IsAllSeatsObserver || !view.Units.Select(u=>u.Id).SequenceEqual(expected))
                throw new Exception($"Wrong private projection for {seat} at tick {Tick}");
            foreach(var row in view.Units)
                if(row.Seat!=seat && (row.Orders.Length!=0 || row.Jobs.Length!=0 || row.HasRally ||
                    row.PaidAlloy!=0 || row.PaidRare!=0 || row.TargetX!=row.X || row.TargetY!=row.Y))
                    throw new Exception($"Private actor state from {row.Seat} reached {seat}");
        }
    }

    public static partial class DuelChecks
    {
        private static void CommitRoster(Duel game)
        {
            for(int i=0;i<game.SeatCount;i++) Require(game.Apply(i,Ready),$"Rejected participant {i}");
            Require(game.AllActiveSeatsReady,"Simultaneous deployment conflict");
            game.Step();
            Require(game.Tick==1 && game.Winner==RidgeOutcome.Playing,"Roster did not enter play");
        }

        internal static void PairedFinal() => Checks.RunFamilies("ROSTER_FINAL");

        internal static IEnumerable<Checks.Family> PairedFinalFamilies()
        {
            for(int loser=0;loser<RidgeCapacity.PairedSeats;loser++)
            {
                int seat=loser;
                yield return new Checks.Family($"loser-{seat}",()=>PairedFinal(seat));
            }
        }

        internal sealed record PairedFinalInputs(int Tick);

        internal static (Duel Game, PairedFinalInputs Inputs) AuthorPairedFinal()
        {
            var map=Scenario.Situation.Proposals(RidgeMap.Reference);
            var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,survey:map);
            CommitRoster(game);
            return (game,new PairedFinalInputs(game.Tick));
        }

        internal static bool AtPairedFinalCut(Duel game,PairedFinalInputs inputs) =>
            inputs.Tick==1 && game.Tick==inputs.Tick && game.Participants.Paired && !game.Solo &&
            game.AllActiveSeatsReady && game.ActiveMask==game.Participants.All &&
            game.Winner==RidgeOutcome.Playing && game.Config.Digest==RidgeConfig.Standard.Digest &&
            game.CheckpointSurvey.SameSurvey(RidgeMap.Reference) &&
            game.Participants[0].Faction==Side.Custodians && game.Participants[1].Faction==Side.FarShore &&
            Enumerable.Range(0,game.SeatCount).All(i=>game.View(i).Units.Any(c=>c.Seat==i && c.Kind==Hull.Base));

        private static void PairedFinal(int loser)
        {
            var (game,cut)=Scenario.Situation.Load<PairedFinalInputs>("paired-final",startGameplay:false);
            Require(AtPairedFinalCut(game,cut),"Wrong saved situation before paired concession");
            var before=Enumerable.Range(0,game.SeatCount).Select(i=>game.View(i)).ToArray();
            var order=new Directive(Maneuver.Concede);
            Require(game.Apply(loser,order) && game.Winner==1-loser,"Wrong paired result");
            var restored=Duel.RestoreState(game.SaveState());
            for(int i=0;i<game.SeatCount;i++)
            {
                var view=game.View(i);
                Require(!game.Apply(i,order) && !restored.Apply(i,order),"Accepted post-result command");
                Require(view.Units.Any(c=>c.Seat==i && c.Kind==Hull.Base) &&
                    view.Units.Select(c=>c.Id).SequenceEqual(before[i].Units.Select(c=>c.Id)) &&
                    before[i].SightMask==view.SightMask &&
                    SeatPacket(view).SequenceEqual(SeatPacket(restored.View(i))),"Lost paired terminal observations");
                Scenario.ObserveOutcome($"terminal-seat-{i}",new
                {
                    view.Seat,Loser=loser,Winner=game.Outcome.Seat,Finish=game.Outcome.Finish.ToString(),
                    RestoredWinner=restored.Outcome.Seat,OpeningSight=before[i].SightMask,TerminalSight=view.SightMask,
                    OpeningActors=before[i].Units.Length,TerminalActors=view.Units.Length
                });
            }
            Console.WriteLine($"PASS retained private terminal reports across restore for conceding seat {loser}");
        }

        private static void CheckDomains(RidgeMap map,RidgeRoster roster)
        {
            var regions=map.Coast.Regions.ToArray();
            var expected=map.Coast.Shores.ToArray().Select(s=>s.Region)
                .Union(map.Coast.Cuts.ToArray().Select(s=>s.Region)).OrderBy(i=>i);
            Require(regions.Select(r=>r.Index).SequenceEqual(expected),"Incomplete chart identity directory");
            var first=roster.Seat(0);
            Require(first.Index==0 && first.Bit==1 && regions[0].Index==first.Index &&
                PadId.TryHome(map,0,out var home) && home.Index==first.Index &&
                !PadId.TryHome(map,-1,out _) && !PadId.TryHome(map,map.ActivePads,out _) &&
                !SeatId.TryCreate(-1,roster.Count,out _) && !SeatId.TryCreate(roster.Count,roster.Count,out _),
                "Zero identity or first invalid home or seat");
            foreach(var missing in new Func<int>[] { ()=>default(SeatId).Index, ()=>default(PadId).Index,
                ()=>default(ActorId).Value, ()=>default(CoastRegionId).Index })
            {
                try { _=missing(); }
                catch(InvalidOperationException) { continue; }
                throw new Exception("Unset identity became a valid index.");
            }

            // Equal numbers cannot bind the two real consumers in reverse.
            const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
            var survey=typeof(RidgeCoast).GetMethod("SurveyRegion",flags)!;
            var proposal=typeof(RidgeHomestead).GetMethod(nameof(RidgeHomestead.Proposal),flags)!;
            Require(survey.GetParameters()[0].ParameterType==typeof(CoastRegionId) &&
                proposal.GetParameters()[1].ParameterType==typeof(SeatId),
                "Coast survey and deployment lost their distinct identity domains.");
            foreach(var type in new[]{typeof(CoastRegionId),typeof(SeatId),typeof(PadId),typeof(ActorId)})
                Require(!type.GetMethods().Any(m=>m.Name=="op_Implicit"),"Implicit identity conversion: "+type.Name);
        }

        internal static void ExtendedRoster()
        {
            const int count=RidgeCapacity.Participants;
            var rules=MatchFixtures.Rules(count);
            Require(RidgeMap.TryRollBoard(68231,false,rules.CoverCount,null,out var map) &&
                map.AutomaticDistricts && map.AcceptsRoster(count) &&
                map.Capacity>=count && map.Capacity<=RidgeMap.MaxHomelands && map.Coast!.Seams.Length==RidgeMap.MaxShoreSeams &&
                map.Coast.Shoals.Length==RidgeMap.MaxWaterShoals && map.PublicCount>0 &&
                map.FieldCount>0 && map.SpanCount<=RidgeMap.MaxPassages,
                "Missing coastal lobby survey, resource coverage or bridge slots");
            var roster=new RidgeRoster(MatchFixtures.People(count,computers:true));
            var deployment=new RidgeDeployment(roster,map,rules);
            var ground=deployment.Map.Survey;
            CheckDomains(ground,roster);
            // Joining a larger roster assigns real homelands without rewriting
            // the survey. Exercise reports spanning the second resource word.
            Require(ground.SameSurvey(map) && ground.SourceSeed==map.SourceSeed &&
                ground.SurveyStamp==map.SurveyStamp && ground.Homelands.SequenceEqual(map.Homelands) &&
                ground.Homelands.Length==ground.Capacity && ground.ActivePads<=RidgeLayout.PadCount &&
                ground.SiteTotal>SeamMask.WordBits && ground.SiteTotal==RidgeLayout.MaxSites-
                    (RidgeMap.MaxHomelands-ground.Capacity) &&
                Enumerable.Range(0,count).Select(i=>deployment[i].Pad).Distinct().Count()==count,
                "Eight independent starts changed the survey or lost resource coverage.");
            Require(RidgeMap.TryBlueprint(ground.Blueprint(),out var printed) &&
                printed.SameSurvey(ground) && printed.ActivePads==ground.ActivePads &&
                printed.SiteTotal==ground.SiteTotal && printed.PublicCount==ground.PublicCount &&
                printed.Spans.ToArray().SequenceEqual(ground.Spans.ToArray()),
                "Public homeland or crossing survey changed in its blueprint.");
            // This occupied survey exercises real geometry. The storage
            // checks exercise the last representable slot independently.
            int crossing=ground.SpanCount-1;
            var span=ground.Spans[crossing];
            var settings=rules.ToArray();
            int permit=GridField("outerLimit");
            settings[permit]=RidgeMap.MaxPassages;
            Require(RidgeConfig.TryCreate(settings,out var maximum) &&
                maximum.OuterLimit==RidgeMap.MaxPassages &&
                RidgeBridgePermit.Limit(ground,maximum)==ground.FieldCount,
                "The permit ceiling must admit the full survey without creating extra field sites.");
            settings[permit]++;
            Require(!RidgeConfig.TryCreate(settings,out _),"Accepted more permits than the survey can represent.");
            Require(ground.IsField(crossing) && ground.BridgeCoordinate(crossing,span.Y,span.TY) &&
                !ground.BridgeCoordinate(ground.SpanCount,span.Y,span.TY) &&
                !ground.BridgeCoordinate(crossing,int.MinValue,span.TY),
                $"Invalid last field crossing or missing refusal on {ground.Code} at {crossing}");
            var game=new Duel(deployment);
            using var record=game.Record(2,1,watch:true);
            game.WatchTick();
            game.WatchTick();
            Require(game.AllActiveSeatsReady && game.Tick==2 && game.Winner<0,"Coastal roster did not advance");
            var playback=RecordedMatch.Read(record.Capture().Encode());
            playback.Verify();
            var restored=playback.Fork(game.Tick);
            var state=game.SaveState();
            var cold=Duel.RestoreState(state);
            Require(playback.Fork(1).CheckpointSurvey.SameSurvey(ground) &&
                restored.CheckpointSurvey.SameSurvey(ground) && cold.CheckpointSurvey.SameSurvey(ground) &&
                restored.CheckpointSurvey.Spans[crossing].Equals(span) && cold.CheckpointSurvey.Spans[crossing].Equals(span) &&
                cold.SaveState().SequenceEqual(state) && restored.SaveState().SequenceEqual(state),
                "A cold checkpoint or replay seek lost the deployed survey.");
            cold.CheckFounderReferences();
            Require(cold.SaveState().SequenceEqual(state),"The invalid slot controls changed the cold restore.");
            for(int i=0;i<count;++i)
            {
                var view=game.View(i);
                game.CheckViewerRows(view);
                var bytes=SeatPacket(view,out var decoded);
                Require(view.Layout.SameSurvey(ground) && decoded.Layout.SameSurvey(ground) &&
                    view.HomePad==deployment[i].Pad && ground.AcceptsHome(view.HomePad) &&
                    decoded.HomePad==view.HomePad && decoded.Layout.SameDeposits(view.Layout) &&
                    decoded.Passages.Length==ground.SpanCount &&
                    decoded.Passages[crossing].Built==view.Passages[crossing].Built &&
                    decoded.Passages[crossing].Open==view.Passages[crossing].Open &&
                    decoded.Layout.BridgeAnchor(crossing,0)==(span.X,span.Y) &&
                    decoded.Layout.BridgeAnchor(crossing,1)==(span.TX,span.TY) &&
                    view.Units.Any(c=>c.Seat==i && c.Kind==Hull.Base) &&
                    bytes.SequenceEqual(SeatPacket(restored.View(i))),"Coastal deployment or replay drift");
                Scenario.ObserveOutcome($"coastal-seat-{i}",new
                {
                    view.Seat,DecodedSeat=decoded.Seat,view.HomePad,ExpectedHome=deployment[i].Pad,
                    Spans=decoded.Passages.Length,LastField=crossing,decoded.Tick,
                    RestoredTick=restored.Tick,ColdTick=cold.Tick
                });
                if(i!=0) continue;
                // Validate both physical membership and disclosure. A real
                // rival pad is still private on this fogged nonpaired report.
                var homes=decoded.HomePads.ToArray();
                int inactive=ground.Capacity<RidgeMap.MaxHomelands ?
                    RidgeLayout.HomelandPad(ground.Capacity) : RidgeLayout.HomePost(view.HomePad);
                Require(!ground.AcceptsHome(inactive) && homes[1]<0 && ground.AcceptsHome(deployment[1].Pad),
                    "Missing inactive or undisclosed home control");
                foreach(int invalid in new[]{inactive,deployment[1].Pad})
                {
                    homes[1]=invalid;
                    decoded.HomePads=homes;
                    try
                    {
                        SeatPacket(decoded,out _,view);
                        throw new Exception("Accepted an invalid or undisclosed home in a private report.");
                    }
                    catch(InvalidDataException e) when(e.Message=="Invalid disclosed homeland.") { }
                }
            }
            Console.WriteLine($"Coastal survey {ground.Code}, {ground.PublicCount} public and {ground.FieldCount} field crossings");
            Console.WriteLine("PASS coastal roster, every private report, cold restore, replay and inactive slot rejection");
        }

        internal static void ThreePlayer()
        {
            const int last=2;
            var game=MatchFixtures.Create(3);
            using var history=game.Record(2,1,watch:true);
            CommitRoster(game);
            var third=game.View(last);
            game.CheckViewerRows(third);
            Require(third.Seat==last && third.Hostile(0) && third.Hostile(1) &&
                third.FactionOf(0)==third.Own && third.SightMask==(1<<last) &&
                third.ControlMask==(1<<last) && third.HomeFor(0)<0 && third.HomeFor(1)<0,
                "FFA conflated faction, sight, homeland disclosure or command authority");
            var lead=third.Units.Single(c=>c.Seat==last && c.Kind==Hull.Lead);
            Require(!game.Apply(0,new Directive(Maneuver.March,lead.Id,lead.X,lead.Y)) &&
                game.Apply(last,new Directive(Maneuver.March,lead.Id,lead.X,lead.Y)),
                "Third participant order permissions");
            var concede=new Directive(Maneuver.Concede);
            Require(game.Apply(0,concede) && game.Winner<0 && !game.Apply(0,concede),"Early result after one surrender");
            game.Step();
            Require(game.Tick==2 && game.Apply(1,concede) && game.Winner==last &&
                game.Outcome.Finish==RidgeFinish.Victory && game.Outcome.Team==third.Participants[last].Team,
                "Third seat victory became a draw");
            var terminal=game.SaveState();
            Require(terminal.SequenceEqual(Duel.RestoreState(terminal).SaveState()),"Victory checkpoint drift");
            var replay=RecordedMatch.Read(history.Capture().Encode());
            replay.Verify();
            Require(replay.Fork(game.Tick).SaveState().SequenceEqual(terminal),"Third-seat replay diverged");
            SeatPacket(game.View(last),out var decoded);
            Require(decoded.Outcome.Seat==last && decoded.Outcome.Finish==RidgeFinish.Victory,"Seat 2 wire draw");
            Scenario.ObserveOutcome("third-seat-victory",new
            {
                third.Seat,third.SightMask,third.ControlMask,game.Tick,game.ActiveMask,Winner=game.Outcome.Seat,
                WireWinner=decoded.Outcome.Seat,Finish=decoded.Outcome.Finish.ToString(),ReplayTick=replay.EndTick
            });
            Console.WriteLine("PASS Three-player FFA, private orders, terminal seat 2, checkpoint, replay and wire");
        }

        // A viewer may hold a committed choice while another participant
        // still changes a private proposal. Compare both publication paths.
        private static void ProposalPrivacy()
        {
            const int viewer=0, other=1;
            static void Same(DuelView a,DuelView b,string label)
            {
                var x=a.Layout;
                var y=b.Layout;
                bool terrain=x.SameSurvey(y) && x.OpenMask==y.OpenMask && x.BuiltMask==y.BuiltMask &&
                    x.CableMask==y.CableMask && x.ClearedMask==y.ClearedMask &&
                    x.Structures.SequenceEqual(y.Structures) && x.Supports.SequenceEqual(y.Supports) &&
                    a.ObservedSeams==b.ObservedSeams && a.Remaining.SequenceEqual(b.Remaining) &&
                    a.SurveyTicks.SequenceEqual(b.SurveyTicks) &&
                    a.Features.SequenceEqual(b.Features) && a.Passages.SequenceEqual(b.Passages);
                bool packet=SeatPacket(a).SequenceEqual(SeatPacket(b));
                Require(terrain && packet,$"{label} changed private survey (terrain={terrain}, packet={packet})");
            }
            static DuelView Preview(Duel d)
            {
                var direct=d.View(viewer);
                d.CheckViewerRows(direct);
                var batch=d.WatchReports()[RidgeWatch.Index(viewer,d.SeatCount)];
                Same(direct,batch,"Batch publication");
                return direct;
            }

            // A rival may change an actual supported HQ while we are
            // committed. Neither the legal change nor a rejected proposal
            // into our district can alter our rehearsed map or knowledge.
            var pair=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,RidgeConfig.Standard);
            pair.OpenAudience();
            Require(pair.Apply(viewer,Ready),"Viewer could not hold a proposal");
            var clear=Preview(pair);
            var local=clear.Layout.Structures.Single();
            Require(!pair.Apply(other,new Directive(Maneuver.FoundHome,0,local.X,local.Y)),
                "Rival proposal escaped its district");
            Same(clear,Preview(pair),"Rejected rival proposal");
            var rival=pair.View(other);
            var hq=rival.Layout.Structures.Single();
            int[] rotations={31,3599,1800};
            int rotated=rotations.First(h=>h!=hq.Heading && RidgeHomestead.Survey(rival,hq.X,hq.Y,h).Allowed);
            Require(pair.Apply(other,new Directive(Maneuver.FoundHome,0,hq.X,hq.Y,rotated)) &&
                pair.View(other).Layout.Structures.Single().Heading==rotated,"Rival HQ proposal rejected");
            Same(clear,Preview(pair),"Rival proposal");
            Require(pair.Apply(other,Ready) && pair.AllActiveSeatsReady &&
                RidgeHomestead.FoundingHQ(pair.View(other),other)?.Heading==rotated &&
                RidgeHomestead.FoundingHQ(pair.View(viewer),other)==null,
                "Private rival choice leaked or failed to commit");
            Scenario.ObserveDirectOutcome("ROSTER_SITES","ProposalPrivacy/paired-rival",
                new { Viewer=viewer,Rival=other,pair.SeatCount,Heading=rotated });

            // In multiplayer compare two legal recorded arrangements
            // differing only in an ally's private HQ and accompanying crew.
            const int count=4;
            var roster=new RidgeRoster(MatchFixtures.People(count,teamSize:2,sight:true));
            var deployment=new RidgeDeployment(roster,RidgeMap.Reference,MatchFixtures.Rules(count));
            var distant=new Duel(deployment);
            distant.OpenAudience();
            var starts=Enumerable.Range(0,count).Select(i=>deployment[i]).ToArray();
            var prior=starts[other];
            RidgeDeployment Alternative()
            {
                foreach(int heading in rotations)
                {
                    starts[other]=new RidgeStart(prior.Pad,prior.X,prior.Y,heading);
                    try { return RidgeDeployment.Restore(roster,deployment.Map,deployment.Config,starts); }
                    catch(ArgumentException) { }
                }
                throw new Exception("Missing a second legal allied deployment");
            }
            var adjacent=new Duel(Alternative());
            adjacent.OpenAudience();
            Require(distant.View(other).Layout.Structures.Single().Heading==prior.Heading &&
                adjacent.View(other).Layout.Structures.Single().Heading!=prior.Heading &&
                distant.Apply(viewer,Ready) && adjacent.Apply(viewer,Ready),"Ally lacks independent assignment");
            var hidden=Preview(distant);
            Require(!hidden.Units.Any(c=>c.Seat==other),"Viewer could see an ally before commitment");
            Same(hidden,Preview(adjacent),"Shared-sight ally proposal");
            foreach(var game in new[]{distant,adjacent})
            {
                for(int i=1;i<count;i++) Require(game.Apply(i,Ready),"Rejected legal allied deployment");
                Require(game.AllActiveSeatsReady,"Allied deployment conflict");
            }
            Require(RidgeHomestead.FoundingHQ(distant.View(viewer),other)?.Heading==prior.Heading &&
                RidgeHomestead.FoundingHQ(adjacent.View(viewer),other)?.Heading==starts[other].Heading,
                "Shared sight did not activate on commitment");
            Scenario.ObserveDirectOutcome("ROSTER_SITES","ProposalPrivacy/shared-sight-ally",
                new { Viewer=viewer,Ally=other,adjacent.SeatCount,Heading=starts[other].Heading });
        }

        internal static void DeploymentLimits()
        {
            ProposalPrivacy();
            const int count=RidgeCapacity.Participants;
            var people=MatchFixtures.People(count);
            var roster=new RidgeRoster(people);
            var rules=MatchFixtures.Rules(count);
            var deployment=new RidgeDeployment(roster,RidgeMap.Reference,rules);
            var map=deployment.Map;
            var starts=Enumerable.Range(0,count).Select(i=>deployment[i]).ToArray();
            var restored=RidgeDeployment.Restore(roster,map,rules,starts);
            Require(starts.Distinct().Count()==count && starts.Select((s,i)=>s.Equals(restored[i])).All(x=>x),
                "Deployment did not assign distinct recoverable starts");
            static void Reject(Action action,string label)
            {
                try { action(); }
                catch(ArgumentException e) when(label!="rival district" || e.Message.Contains("district")) { return; }
                throw new Exception("Invalid admission accepted "+label);
            }
            Reject(()=>new RidgeRoster(MatchFixtures.People(count+1)),"participant bound");
            Reject(()=>RidgeDeployment.Restore(roster,map.Survey,rules,starts),"missing private deposit realization");
            var limited=map.Survey.WithCapacity(RidgeCapacity.PairedSeats).WithPrivateDeposits();
            Require(!limited.SameSurvey(map) && starts.Any(s=>!limited.AcceptsHome(s.Pad)),
                "Narrower survey must remove an occupied homeland");
            Reject(()=>RidgeDeployment.Restore(roster,limited,rules,starts),"obsolete homeland assignments");
            var last=map.PairedHomes(map.PairedDrawCount-1);
            Require(last.First!=last.Second && map.AcceptsHome(last.First) && map.AcceptsHome(last.Second),
                "Last ordered pair did not identify distinct public homelands");
            Reject(()=>new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,survey:map,
                deployments:map.PairedDrawCount),"first out-of-range paired draw");
            Reject(()=>RidgeDeployment.Restore(roster,map,rules,starts[..^1]),"missing usable site");
            var overlap=(RidgeStart[])starts.Clone();
            overlap[^1]=overlap[^3];
            Reject(()=>RidgeDeployment.Restore(roster,map,rules,overlap),"same footprint");
            var invalid=(RidgeStart[])starts.Clone();
            var away=starts.First(s=>s.Pad!=invalid[^1].Pad && !map.InHomeland(invalid[^1].Pad,s.X,s.Y));
            invalid[^1]=new RidgeStart(invalid[^1].Pad,away.X,away.Y);
            Reject(()=>RidgeDeployment.Restore(roster,map,rules,invalid),"rival district");
            var wrong=(RidgeParticipant[])people.Clone();
            wrong[^1]=wrong[0];
            Reject(()=>new RidgeRoster(wrong),"duplicate id");
            wrong[^1]=new RidgeParticipant(count-1,count,Side.Custodians,RidgeController.Human);
            Reject(()=>new RidgeRoster(wrong),"invalid team");
            wrong[^1]=new RidgeParticipant(count-1,count-1,Side.Custodians,RidgeController.Human,sight:1<<count);
            Reject(()=>new RidgeRoster(wrong),"out-of-range sight");
            wrong[^1]=new RidgeParticipant(count-1,count-1,Side.Custodians,RidgeController.Human,control:1);
            Reject(()=>new RidgeRoster(wrong),"control of hostile");
            int cap=RidgeCapacity.MobilePerSeat(count,map.Scale.Profile,rules.SiteLimit);
            int key=RidgeConfig.IndexOf("capacity");
            Require(rules.TrySet(key,cap,out var exact),"Legal aggregate bound");
            var game=new Duel(new RidgeDeployment(roster,map,exact));
            if(cap<RidgeCapacity.Mobile)
            {
                Require(rules.TrySet(key,cap+1,out var excess),"Legal individual rule");
                Reject(()=>new RidgeDeployment(roster,map,excess),"aggregate overflow");
            }
            Require(game.IsParticipantSeat(count-1) && !game.IsParticipantSeat(count) && !game.Apply(count,Ready) &&
                !game.Apply(-1,Ready),"Signed seat boundaries");
            for(int viewer=0;viewer<count;viewer++)
            {
                var rehearsal=game.View(viewer);
                game.CheckViewerRows(rehearsal);
                Require(rehearsal.Units.Length>0 && rehearsal.Units.All(u=>u.Seat==viewer),
                    $"Crossed private deployment at {viewer}");
            }
            CommitRoster(game);
            var watch=new RidgeWatch(game);
            Require(watch.Observe(RidgeWatch.All).IsAllSeatsObserver,"Missing local observer");
            for(int viewer=0;viewer<count;viewer++)
            {
                var report=watch.Observe(viewer);
                game.CheckViewerRows(report);
                Require(report.Seat==viewer && !report.IsAllSeatsObserver && report.SeatCount==count &&
                    report.SightMask==(1<<viewer) && report.ControlMask==(1<<viewer) &&
                    report.HomePad==game.Deployment![viewer].Pad &&
                    report.HomePads.Where((_,i)=>i!=viewer).All(x=>x<0),
                    $"Private deployment disclosed to {viewer}");
                SeatPacket(report,out var copy);
                Require(copy.Participants.SequenceEqual(report.Participants) &&
                    copy.HostileMask==report.HostileMask,"Wire lost participants");
            }
            Reject(()=>watch.Observe(count),"invalid viewer");
            var old=game.WatchReports();
            var before=SeatPacket(old[count]);
            Require(game.Apply(count-1,new Directive(Maneuver.Concede)) && game.Winner<0 &&
                !game.InPlay(count-1) && game.InPlay(count-2),"Premature FFA result");
            game.Step();
            Require(game.Tick==2 && game.Winner<0 && game.View(count-1).Units.Length==0 &&
                old[count].InPlay(count-1) && before.SequenceEqual(SeatPacket(old[count])),
                "Lost observer or mutated old generation");
            Duel.CheckOriginTransfer(MatchFixtures.Create(count));
            Duel.CheckOriginTransfer(MatchFixtures.Create(count,teamSize:count/2,sight:true));
            Console.WriteLine($"PASS {count} simultaneous deployment sites, all viewers, rejected invalid roster and 3->5 origin transfer");
            Scenario.ObserveDirectOutcome("ROSTER_SITES","DeploymentLimits/live-ffa-audiences",
                new { game.SeatCount,game.Tick,game.ActiveMask,Capacity=exact.Capacity });
        }

        internal sealed record DelegatedOrderInputs(int Source,int Target);

        internal static (Duel Game, DelegatedOrderInputs Inputs) AuthorDelegatedOrders()
        {
            const int owner=1,rival=2;
            var roster=new RidgeRoster(MatchFixtures.People(4,teamSize:2,sight:true,control:true));
            var map=Scenario.Situation.Proposals(RidgeMap.Reference);
            var game=new Duel(new RidgeDeployment(roster,map,MatchFixtures.Rules(roster.Count)));
            CommitRoster(game);
            int source=game.StageRosterGun(owner,0);
            int target=game.StageRosterGun(rival,game.Config.Reach(Hull.Patrol)/3);
            return (game,new DelegatedOrderInputs(source,target));
        }

        internal static bool AtDelegatedOrdersCut(Duel game,DelegatedOrderInputs inputs)
        {
            const int issuer=0,owner=1,rival=2;
            if(game.SeatCount!=4 || game.Tick!=1 || !game.StagedSource || !game.AllActiveSeatsReady ||
                game.ActiveMask!=game.Participants.All || game.Winner!=RidgeOutcome.Playing ||
                !game.Controls(issuer,owner) || !game.CanSeeThrough(issuer,owner) || game.Controls(issuer,rival))
                return false;
            var view=game.View(issuer);
            return view.ReportedContact(inputs.Source) is Contact source && source.Seat==owner && source.Kind==Hull.Patrol &&
                view.ReportedContact(inputs.Target) is Contact target && target.Seat==rival && target.Kind==Hull.Patrol;
        }

        private static void DelegatedOrders()
        {
            const int issuer=0,owner=1;
            var (game,cut)=Scenario.Situation.Load<DelegatedOrderInputs>("roster-team-delegated-orders",startGameplay:false);
            Require(AtDelegatedOrdersCut(game,cut),"Wrong saved situation before delegated orders");
            int source=cut.Source,target=cut.Target;
            var view=game.View(issuer);
            var gun=view.ReportedContact(source)!;
            var enemy=view.ReportedContact(target)!;
            var worker=view.Units.First(c=>c.Seat==owner && c.Kind==Hull.Worker);
            Require(!gun.HasOwnerFacts && gun.Damage==0 && gun.Reach==0 && gun.Speed==0 &&
                !RidgeTargeting.CanAttack(view,worker,enemy) && !RidgeTargeting.CanAttack(view,gun,worker) &&
                !game.Apply(issuer,new Directive(Maneuver.Stop,source)) &&
                !game.Apply(issuer,new Directive(Maneuver.Attack,source,worker.Id)),
                "Control exposed weapon facts or unlocked a protected command");
            bool preview=RidgeTargeting.CanAttack(view,gun,enemy);
            bool march=RidgeActions.MarchNeed(view,gun).Length==0;
            var attack=new Directive(Maneuver.Attack,source,target);
            Require(game.Apply(issuer,attack,out var started) && started.Stage==RidgeOrderStage.Accepted &&
                game.View(owner).ReportedContact(source)!.AttackId==target &&
                game.View(issuer).ReportedContact(source)!.AttackId<0,"Delegated attack did not stay private");

            var append=new Directive(Maneuver.Attack,source,target,flags:OrderFlags.Append);
            var before=SeatPacket(game.View(issuer));
            bool privateResult=true;
            for(int count=1;count<=DirectiveCodec.QueueLimit;count++)
            {
                int caller=count==1 ? owner : issuer;
                Require(game.Apply(caller,append,out var result) && result.Seat==caller && result.Unit==source &&
                    game.View(owner).ReportedContact(source)!.Orders.Length==count,
                    "Authorized append failed to reach the owner queue");
                if(caller==owner)
                    Require(result.Stage==RidgeOrderStage.Queued && result.Pending==count,"Owner lost queue receipt");
                else privateResult&=result.Stage==RidgeOrderStage.Accepted && result.Reason==RidgeReason.None &&
                    (result.Pending|result.Actor|result.Ticket|result.Alloy|result.Rare)==0;
            }
            Require(!game.Apply(issuer,append,out var denied) && denied.Stage==RidgeOrderStage.Refused &&
                !game.Apply(owner,append,out var full) && full.Reason==RidgeReason.QueueFull &&
                before.SequenceEqual(SeatPacket(game.View(issuer))),"Queue boundary or report privacy changed");
            privateResult&=denied.Reason==RidgeReason.Unavailable && denied.Pending==0;
            Require(preview && march && privateResult,
                $"Delegated controls failed: attack={preview} march={march} private receipt={privateResult}");
            Console.WriteLine("PASS delegated orders, queue boundary and private receipts");
        }

        // The HUD follows the first authorized row in report order. Neither
        // shared vision nor a control grant alone supplies a selectable ally.
        // Keep only the local player's rows for private command panels.
        private static void TeamSelection(DuelView view,int ally,bool delegated)
        {
            var facts=new RidgeSeatOverview(view);
            int ours=view.Units.First(c=>c.Seat==view.Seat && c.Kind==Hull.Lead).Id;
            var ids=new HashSet<int>();
            var rows=new List<int>();
            void Check()
            {
                var group=facts.SelectedRows(ids,rows);
                var visible=view.Units.Where(u=>ids.Contains(u.Id) &&
                    (u.Id==ours || u.Id==ally && delegated)).ToArray();
                var own=visible.Where(u=>u.Seat==view.Seat).ToArray();
                Require(group.Count==visible.Length && group.Owned==own.Length &&
                    group.Allied==visible.Length-own.Length && group.Follow==visible.FirstOrDefault() &&
                    group.CanMarch==(visible.Length>0) && rows.Select(i=>view.Units[i]).SequenceEqual(own),
                    $"HUD expected {visible.Length} selected, {own.Length} owned, follow {visible.FirstOrDefault()?.Id}. "+
                    $"move enabled={visible.Length>0}. Got {group.Count} selected, {group.Owned} owned, "+
                    $"follow {group.Follow?.Id}, move enabled={group.CanMarch}");
            }
            ids.Add(ally);
            Check();
            ids.Add(ours);
            Check();
            ids.Remove(ally);
            Check();
            ids.Clear();
            ids.Add(view.Units.First(u=>u.Seat==view.Seat && u.Kind==Hull.Base).Id);
            var structure=facts.SelectedRows(ids,rows);
            Require(structure.Owned==1 && !structure.CanMarch,"A stationary HQ enabled movement gestures");
        }

        // Exercise the shared storage envelope independently of current seat
        // grants. The first oversized request must leave no suffix on the wire.
        private static void SharedFormationLimits()
        {
            int limit=RidgeCapacity.Walkers;
            var group=Enumerable.Range(1,limit+1).Select(id=>new Directive(Maneuver.March,id,0,0)).ToList();
            var queue=new DuelOrders();
            Require(queue.EnqueueFormation(group,out var first)==0 && first==0 && queue.Submitted==0 && queue.Count==0,
                "Oversized shared march partially sent.");
            bool refused=false;
            try { _=new RidgeFormation.Preview(group.Count,group.Count,true,Array.Empty<int>(),Array.Empty<int>(),Array.Empty<int>()); }
            catch(ArgumentOutOfRangeException) { refused=true; }
            group.RemoveAt(limit);
            Require(refused && queue.EnqueueFormation(group,out first)==limit && first==1,
                "Shared preview or queue bound does not match the roster.");
            _=new RidgeFormation.Preview(limit,limit,true,Array.Empty<int>(),Array.Empty<int>(),Array.Empty<int>());
            Console.WriteLine("PASS shared formation accepts the last size and rejects overflow");
        }

        // Reproduce the 250+250 and 251+250 shared selections. Staging supplies
        // workers on legal lanes, never authority. Exercise the live pair codec,
        // host retry journal and ordinary replay, not the army gesture fixture.
        private const int SharedFormationSeats=3, SharedFormationHalf=250;

        internal sealed record SharedMarchPoint(int Unit,int X,int Y);
        internal sealed record SharedFormationInputs(SharedMarchPoint[] Group);

        internal static (Duel Game, SharedFormationInputs Inputs) AuthorSharedFormation()
        {
            const int seats=SharedFormationSeats,half=SharedFormationHalf;
            Require(MatchFixtures.Rules(seats).TrySet(RidgeConfig.IndexOf("capacity"),half+1,out var rules),
                "Shared formation roster does not fit.");
            var people=MatchFixtures.People(seats,teamSize:2,sight:true,control:true);
            var map=Scenario.Situation.Proposals(RidgeMap.Reference);
            var game=new Duel(new RidgeDeployment(new RidgeRoster(people),map,rules));
            CommitRoster(game);
            var crews=game.StageMovementRoster(seats*(half+1));
            var own=crews.Where(p=>p.Seat==0).Select(p=>p.Outward).ToArray();
            var grant=crews.Where(p=>p.Seat==1).Select(p=>p.Outward).ToArray();
            var group=own.Take(half).Zip(grant,(a,b)=>new[]{a,b}).SelectMany(pair=>pair).Append(own.Last())
                .Select(order=>new SharedMarchPoint(order.Unit,order.X,order.Y)).ToArray();
            _=Scenario.Record(game,watch:true);
            return (game,new SharedFormationInputs(group));
        }

        internal static bool AtSharedFormationCut(Duel game,SharedFormationInputs inputs)
        {
            if(game.SeatCount!=SharedFormationSeats || game.Tick!=1 || !game.StagedSource || !game.AllActiveSeatsReady ||
                game.ActiveMask!=game.Participants.All || game.Winner!=RidgeOutcome.Playing ||
                inputs.Group==null || inputs.Group.Length!=2*SharedFormationHalf+1 ||
                inputs.Group.Any(point=>point==null) || inputs.Group.Select(point=>point.Unit).Distinct().Count()!=inputs.Group.Length)
                return false;
            var view=game.View(0);
            return view.Controls(1) && !view.Controls(2) && inputs.Group.Select((point,index)=>
                view.ReportedContact(point.Unit) is Contact actor && actor.Seat==index%2 && actor.Kind==Hull.Worker &&
                actor.Y==point.Y && actor.X!=point.X).All(valid=>valid);
        }

        private static void SharedFormation()
        {
            const int half=SharedFormationHalf;
            var (game,cut)=Scenario.Situation.Load<SharedFormationInputs>("roster-team-shared-formation",startGameplay:false);
            Require(AtSharedFormationCut(game,cut),"Wrong saved situation before shared formation");
            using var gameplay=Scenario.TimedGameplay(game,"shared-formation-dispatch");
            var group=cut.Group.Select(point=>new Directive(Maneuver.March,point.Unit,point.X,point.Y,
                flags:OrderFlags.Direct)).ToArray();
            var view=game.View(0);
            Require(view.Controls(1) && !view.Controls(2) && group.Length==2*half+1 &&
                group.All(d=>view.ReportedContact(d.Unit) is Contact c && RidgeActions.MarchNeed(view,c).Length==0),
                "Combined grant did not expose every ready member.");
            var log=game.Recording!;
            var queue=new DuelOrders();
            var host=new DuelHost.Commands();
            int inputs=0;
            void Dispatch(Directive[] request,bool revoke=false)
            {
                int sent=queue.EnqueueFormation(request,out var first);
                Require(sent==request.Length && first==host.Received+1,"Combined march truncated or reordered.");
                var preview=new RidgeFormation.Preview(request.Length,sent,true,Array.Empty<int>(),Array.Empty<int>(),Array.Empty<int>());
                Require(preview.Sent==preview.Eligible,"Shared preview dropped a member.");
                long retry=first+1; // second slot of the first pair belongs to the ally
                Require(queue.Retry(retry),"Pending shared order not retriable.");
                using var frames=new MemoryStream();
                using var output=new BinaryWriter(frames);
                while(queue.Count>0) queue.WriteNext(output,ArmyEpoch);
                frames.Position=0;
                using var reader=new BinaryReader(frames);
                if(revoke)
                {
                    Require(game.Apply(1,new Directive(Maneuver.Concede)) && !game.Controls(0,1),
                        "No revocation before host receipt.");
                    inputs++;
                }
                var outcomes=new List<(long,RidgeOrderResult)>();
                void Decide(long sequence,Directive order)
                {
                    int index=(int)(sequence-first);
                    bool repeat=outcomes.Count==sent;
                    Require(sequence==(repeat ? retry : first+outcomes.Count) && request[index].Equals(order),
                        "Shared pair changed logical membership.");
                    Require(host.Decide(game,0,sequence,order,out bool applied,out var result),
                        "Valid shared command rejected by transport.");
                    if(repeat)
                        Require(!applied && result.Equals(outcomes[1].Item2),"Retry executed or changed a decision.");
                    else if(revoke && index%2==1)
                        Require(!applied && result.Stage==RidgeOrderStage.Refused && result.Reason==RidgeReason.Unavailable &&
                            result.Actor==0,"Revoked member acted or leaked private state.");
                    else Require(applied,"Authorized member missed its order.");
                    outcomes.Add((sequence,result));
                }
                while(frames.Position<frames.Length)
                {
                    var frame=DuelTransport.ReadCommand(reader);
                    Decide(frame.Sequence,frame.Order);
                    if(frame.Next is Directive tail) Decide(frame.Sequence+1,tail);
                }
                inputs+=sent;
                Require(outcomes.Count==sent+1 && log.InputCount==inputs &&
                    !host.Decide(game,0,retry,new Directive(Maneuver.Stop,request[1].Unit),out _,out _),
                    "Duplicate or altered retry reached the simulation.");
                queue.Publish(outcomes.ToArray(),game.View(0));
                for(int i=0;i<sent;i++)
                    Require(queue.TryRead(out var row) && row.Sequence==first+i && row.Order.Equals(request[i]) &&
                        row.Result.Equals(outcomes[i].Item2),"Missing shared member outcome.");
                Require(!queue.TryRead(out _) && !queue.Retry(retry),"Duplicate shared decision.");
                game.Step();
            }
            Dispatch(group.Take(2*half).ToArray());
            Dispatch(group);
            Dispatch(group,revoke:true);
            using(Scenario.TimingVerification())
            {
                var archive=RecordedMatch.Read(log.Capture().Encode());
                archive.Verify();
                var restored=archive.Fork(game.Tick);
                Require(!restored.Controls(0,1) && restored.SaveState().SequenceEqual(game.SaveState()),
                    "Shared replay changed command membership or restored authority.");
            }
            Console.WriteLine("PASS shared march 500/501, paired retries, mixed revocation outcomes and replay.");
        }

        internal static void RosterTeams() => Checks.RunFamilies("ROSTER_TEAMS");

        internal static IEnumerable<Checks.Family> RosterTeamFamilies()
        {
            yield return new Checks.Family(nameof(SharedFormationLimits),SharedFormationLimits);
            yield return new Checks.Family(nameof(SharedFormation),SharedFormation);
            yield return new Checks.Family(nameof(DelegatedOrders),DelegatedOrders);
            yield return new Checks.Family(nameof(FrontierThreats),FrontierThreats);
            foreach(int count in new[] {4,RidgeCapacity.Participants})
            foreach(bool sight in new[] {false,true})
            foreach(bool control in new[] {false,true})
                yield return new Checks.Family(TeamCase(count,sight,control),()=>RosterTeams(count,sight,control));
        }

        private static string TeamCase(int count,bool sight,bool control) =>
            $"{count}-seats.sight-{(sight ? "true" : "false")}.control-{(control ? "true" : "false")}";

        private static void RosterTeams(int count,bool sight,bool control)
        {
            int teamSize=count/2;
            var game=MatchFixtures.Create(count,teamSize:teamSize,sight:sight,control:control);
            var watch=new RidgeWatch(game);
            var first=watch.Observe(0);
            Require(first.Units.All(c=>c.Seat==0),"Shared pre-commit proposal");
            CommitRoster(game);
            var ally=game.View(1).Units.Single(c=>c.Seat==1 && c.Kind==Hull.Lead);
            var v=game.View(0);
            game.CheckViewerRows(v);
            Require(v.Friendly(1) && !v.Hostile(1) && v.Hostile(teamSize) &&
                v.Controls(1)==control && (v.ReportedContact(ally.Id)!=null)==sight,
                $"Independent sight and control {count} {sight} {control}");
            TeamSelection(v,ally.Id,control && sight);
            var march=new Directive(Maneuver.March,ally.Id,ally.X,ally.Y);
            Require(game.Apply(0,march)==(control && sight) && !game.Apply(teamSize,march),
                "Delegated order without control and sight");
            var publicBefore=SeatPacket(game.View(0));
            int reserve=RidgeStanding.ReserveStep;
            Require(game.Apply(1,new Directive(Maneuver.Reserve,0,reserve,reserve)) &&
                game.View(1).KeepAlloy==reserve && publicBefore.SequenceEqual(SeatPacket(game.View(0))),
                "Ally treasury changed the private packet");
            var held=game.WatchReports();
            var frozen=SeatPacket(held[1]);
            for(int viewer=0;viewer<count;viewer++)
            {
                var report=held[viewer+1];
                game.CheckViewerRows(report);
                Require(report.Seat==viewer && !ReferenceEquals(report.Units,held[0].Units) &&
                    SeatPacket(report).SequenceEqual(SeatPacket(game.WatchReport(viewer))),
                    "Shared publication differs from single viewer");
            }
            var concede=new Directive(Maneuver.Concede);
            Require(game.Apply(1,concede) && game.Winner<0 && !game.Apply(0,march) &&
                !game.CanSeeThrough(0,1) && !game.Controls(0,1) && game.View(0).ReportedContact(ally.Id)==null &&
                !game.Apply(1,Ready) && frozen.SequenceEqual(SeatPacket(held[1])),"Revoked observer survived");
            TeamSelection(game.View(0),ally.Id,false);
            game.Step();
            var state=game.SaveState();
            var restored=Duel.RestoreState(state);
            Require(state.SequenceEqual(restored.SaveState()) && !restored.InPlay(1) &&
                !restored.CanSeeThrough(0,1),"Revoked grants returned on recovery");
            for(int enemy=count-1;enemy>=teamSize;enemy--)
                Require(restored.Winner<0 && restored.Apply(enemy,concede),"Team eliminated early");
            Require(restored.Winner==0 && restored.Outcome.Team==0 && restored.Outcome.Finish==RidgeFinish.Victory,
                "Winning team or surviving representative lost");
            Scenario.ObserveOutcome("team-grants-and-survival",new
            {
                game.SeatCount,Viewer=v.Seat,Ally=ally.Seat,Enemy=teamSize,Sight=v.ReportedContact(ally.Id)!=null,
                Control=v.Controls(1),Retired=restored.InPlay(1),RestoredSight=restored.CanSeeThrough(0,1),
                WinningSeat=restored.Outcome.Seat,WinningTeam=restored.Outcome.Team,Finish=restored.Outcome.Finish.ToString()
            });
            Console.WriteLine($"PASS {TeamCase(count,sight,control)} private reports, team survival and recovery");
        }

        private static void FrontierThreats()
        {
            // Co-locate each gun with the route to isolate permission checks.
            const int viewer=2, ally=3, neutral=0, enemy=1;
            var rows=MatchFixtures.People(4,teamSize:2);
            foreach(int i in new[]{neutral,viewer})
            {
                var p=rows[i];
                rows[i]=new RidgeParticipant(i,p.Team,p.Faction,p.Controller,
                    neutral:1<<(i==neutral ? viewer : neutral));
            }
            var game=MatchFixtures.Open(new RidgeRoster(rows));
            CommitRoster(game);
            var v=game.View(viewer);
            var origin=v.Units.First(a=>a.Seat==viewer && a.Kind==Hull.Lead);
            var path=new System.Collections.Generic.Stack<(int,int)>();
            path.Push((origin.X,origin.Y));
            foreach(int who in new[]{ally,neutral,enemy})
            {
                v.Units=new[]{new Contact{Seat=who,Kind=Hull.Patrol,X=origin.X,Y=origin.Y,Health=1}};
                var survey=new FrontierCampus.Survey(v);
                Require(v.Hostile(who)==(who==enemy) &&
                    survey.Safe(0,origin.X,origin.Y,path)==(who!=enemy) &&
                    new RidgeHarvestFacts(v).Safe(0,origin.X,origin.Y,path)==(who!=enemy),
                    "Route classified an armed contact independently of actual hostility");
            }
            Console.WriteLine("PASS frontier and harvest routes distinguish hostile, allied and neutral contacts");
        }

        internal static void RosterControllers() => Checks.RunFamilies("ROSTER_AI");

        internal static IEnumerable<Checks.Family> RosterControllerFamilies()
        {
            yield return new Checks.Family("eight-ai",()=>RosterControllers(mixed:false));
            yield return new Checks.Family("mixed-eight",()=>RosterControllers(mixed:true));
        }

        internal sealed record RosterControllersInputs(bool Mixed,int? Seed,ulong Survey);

        private static RidgeRoster ControllerRoster(bool mixed) =>
            new RidgeRoster(MatchFixtures.People(RidgeCapacity.Participants,computers:!mixed,mixed:mixed));

        private static string RosterControllersId(bool mixed) =>
            $"roster-controllers-{(mixed ? "mixed-eight" : "eight-ai")}";

        internal static (Duel Game,RosterControllersInputs Inputs) AuthorRosterControllers(bool mixed)
        {
            var roster=ControllerRoster(mixed);
            var survey=Scenario.Situation.Proposals(RidgeMap.Reference.ForRoster(roster));
            var game=new Duel(new RidgeDeployment(roster,survey,MatchFixtures.Rules(roster.Count)));
            Scenario.Record(game,snapshotEvery:2,fingerprintEvery:1,watch:true);
            return (game,new RosterControllersInputs(mixed,game.SourceSeed,game.CheckpointSurvey.SurveyStamp));
        }

        internal static bool AtRosterControllersCut(Duel game,RosterControllersInputs inputs,bool mixed)
        {
            var roster=ControllerRoster(mixed);
            return inputs.Mixed==mixed && inputs.Seed==RidgeMap.Reference.SourceSeed && game.SourceSeed==inputs.Seed &&
                game.CheckpointSurvey.SurveyStamp==inputs.Survey && game.Map==Arena.Ridge &&
                game.Participants.SameAs(roster) && game.Config.Equals(MatchFixtures.Rules(roster.Count)) &&
                game.Tick==0 && game.CanWatch && !game.Solo && !game.StagedSource && !game.AllActiveSeatsReady &&
                game.ActiveMask==game.Participants.All && game.Winner==RidgeOutcome.Playing &&
                Enumerable.Range(0,roster.Count).All(seat=>
                    game.View(seat) is { Plan:0, DeploymentConflict:false });
        }

        internal static void VerifyRosterControllersHistory(Duel game,RecordedMatch opening)
        {
            Require(opening.StartTick==0 && opening.EndTick==0 && opening.InputCount==0 && game.CanWatch &&
                !opening.Staged && opening.Seed==game.SourceSeed && opening.SnapshotEvery==2 && opening.FingerprintEvery==1,
                "The roster opening must retain the original Watch recording cadence before any submitted readiness or decision");
        }

        private static void RosterControllers(bool mixed)
        {
            const int count=RidgeCapacity.Participants;
            var roster=ControllerRoster(mixed);
            var (game,cut)=Scenario.Situation.Load<RosterControllersInputs>(RosterControllersId(mixed),startGameplay:false);
            Require(AtRosterControllersCut(game,cut,mixed),"Wrong saved situation before roster readiness");
            var watch=new RidgeWatch(game);
            using var record=game.Recording!;
            int before;
            using(Scenario.TimedGameplay(game,"roster-controller-start"))
            {
                for(int seat=0;seat<count;seat++)
                    if(roster[seat].Controller==RidgeController.Human)
                        Require(game.Apply(seat,Ready),"Human readiness");
                game.WatchTick();
                Require(game.Tick==1 && game.AllActiveSeatsReady,"Controller readiness");
                before=record.InputCount;
                game.WatchTick();
            }
            var expected=game.SaveState();
            var ground=game.CheckpointTerrain.DepositGround();
            // Decode the complete archive and verify from its first command.
            // The replay and later fork only share immutable deposit ground.
            var (match,_)=Scenario.ReplayExport(game,record,ground);
            for(int seat=0;seat<count;seat++)
            {
                var mine=match.Inputs.Where(i=>i.Seat==seat).ToArray();
                bool bot=roster[seat].Controller==RidgeController.Computer;
                Require(mine.Any(i=>i.Accepted && i.Order.Action==Maneuver.Commit &&
                    i.Origin==(bot ? InputOrigin.Controller : InputOrigin.Player)) &&
                    mine.Any(i=>i.Origin==InputOrigin.Decision)==bot,"Missing decision for seat "+seat);
                var report=watch.Observe(seat);
                game.CheckViewerRows(report);
                Scenario.ObserveOutcome($"controller-seat-{seat}",new
                {
                    report.Seat,Controller=roster[seat].Controller.ToString(),
                    Commit=mine.First(i=>i.Accepted && i.Order.Action==Maneuver.Commit).Origin.ToString(),
                    HasDecision=mine.Any(i=>i.Origin==InputOrigin.Decision)
                });
            }
            Duel fork;
            using(Scenario.TimingVerification())
            {
                var cursor=match.Timeline.Open(match.Timeline.At(1,before),ground);
                Require(cursor.Tick==1 && cursor.Applied==before,"Restored controller cursor crossed its decision boundary");
                Scenario.ObserveOutcome("controller-cursor",new { cursor.Tick,cursor.Applied,Before=before });
                fork=cursor.VerifiedGame;
            }
            using(Scenario.TimedGameplay(fork,"restored-roster-controllers")) fork.WatchTick();
            Require(expected.SequenceEqual(fork.SaveState()),"Restored controller plan drift");
            var playback=new RidgeWatch(match);
            playback.Seek(game.Tick,record.InputCount);
            CheckWatchAudiences(playback,count,true);
            RidgeMap? publicSurvey=null;
            for(int i=0;i<count;i++)
            {
                var live=watch.Observe(i);
                var replayed=playback.Observe(i);
                var packet=SeatPacket(live,out var liveSeat,preparedSurvey:publicSurvey);
                if(publicSurvey==null)
                {
                    publicSurvey=liveSeat.Layout.Survey;
                    Require(!ReferenceEquals(publicSurvey,live.Layout.Survey) &&
                        publicSurvey.DepositProposal && !publicSurvey.HasPrivateDeposits,
                        "The first roster packet did not independently decode public geography");
                }
                var replayPacket=SeatPacket(replayed,out var replaySeat,preparedSurvey:publicSurvey);
                Require(liveSeat.Seat==i && replaySeat.Seat==i &&
                    ReferenceEquals(liveSeat.Layout.Survey,publicSurvey) &&
                    ReferenceEquals(replaySeat.Layout.Survey,publicSurvey) &&
                    !ReferenceEquals(liveSeat.Layout,replaySeat.Layout) &&
                    !liveSeat.Layout.HasPrivateDeposits && !replaySeat.Layout.HasPrivateDeposits &&
                    liveSeat.Layout.SameDeposits(live.Layout) && replaySeat.Layout.SameDeposits(replayed.Layout) &&
                    packet.SequenceEqual(replayPacket),"Replay selected another private audience");
                game.CheckViewerRows(liveSeat);
                game.CheckViewerRows(replaySeat);
            }
            playback.Seek(0,0);
            CheckWatchAudiences(playback,count,true);
            Require(playback.Observe(count-1).Units.All(c=>c.Seat==count-1),"Seek leaked a future observation");
            Scenario.ObserveOutcome("controller-rewind",new
            {
                game.SeatCount,game.Tick,RestoredTick=fork.Tick,RewindTick=playback.Tick,
                RewindApplied=playback.Position.Applied,LastSeat=playback.Observe(count-1).Seat
            });
            string name=mixed ? "mixed-eight" : "eight-ai";
            Console.WriteLine($"PASS {name} commitments, private decisions, applied cursor, replay and rewind");
        }
    }
}
