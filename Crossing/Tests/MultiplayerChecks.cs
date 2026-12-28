#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Crossing
{
    // Private free-placement layouts use the same homestead, bank and body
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
                    (i+1)%RidgeMap.Banks,sight:sight ? grants : 0,control:control ? grants : 0);
            }
            return people;
        }

        internal static RidgeConfig Rules(int count)
        {
            var rules=RidgeConfig.Standard;
            int limit=RidgeCapacity.MobilePerSeat(count,RidgeCapacity.Default);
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
        // The uncached observer walk is independent of the compact report
        // selection. Neighbours within sight are public once play starts.
        internal void CheckViewerRows(DuelView view)
        {
            int seat=view.Seat;
            var expected=units.Where(u=>BothReady ? RidgeVisible(seat,u) : u.Seat==seat)
                .Select(u=>u.Id).ToArray();
            if(view.PublicAudience || !view.Units.Select(u=>u.Id).SequenceEqual(expected))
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
            Require(game.BothReady,"Simultaneous deployment conflict");
            game.Step();
            Require(game.Tick==1 && game.Winner==RidgeOutcome.Playing,"Roster did not enter play");
        }

        internal static void PairedFinal()
        {
            for(int loser=0;loser<RidgeCapacity.PairedSeats;loser++)
            {
                var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore);
                CommitRoster(game);
                var before=Enumerable.Range(0,game.SeatCount).Select(i=>game.View(i)).ToArray();
                var order=new Directive(Maneuver.Concede);
                Require(game.Apply(loser,order) && game.Player(game.Winner) && game.Winner!=loser,"Wrong paired result");
                var restored=Duel.RestoreState(game.SaveState());
                for(int i=0;i<game.SeatCount;i++)
                {
                    var view=game.View(i);
                    Require(!game.Apply(i,order) && !restored.Apply(i,order),"Accepted post-result command");
                    Require(view.Units.Any(c=>c.Seat==i && c.Kind==Hull.Base) &&
                        view.Units.Select(c=>c.Id).SequenceEqual(before[i].Units.Select(c=>c.Id)) &&
                        before[i].SightMask==view.SightMask &&
                        SeatPacket(view).SequenceEqual(SeatPacket(restored.View(i))),"Lost paired terminal observations");
                }
            }
            Console.WriteLine("PASS retained private terminal reports and replay for both conceding seats");
        }

        internal static void ExtendedRoster()
        {
            const int count=RidgeCapacity.Participants;
            var rules=MatchFixtures.Rules(count);
            Require(RidgeMap.TryRollBoard(68231,false,rules.CoverCount,null,out var map) &&
                map.Capacity==RidgeMap.MaxStarts && map.Coast!.Seams.Length==RidgeMap.MaxShoreSeams &&
                map.Coast.Shoals.Length==RidgeMap.MaxWaterShoals && map.SpanCount==RidgeMap.MaxPassages,
                "Missing coastal lobby survey, resource coverage or bridge slots");
            var roster=new RidgeRoster(MatchFixtures.People(count,computers:true));
            var game=new Duel(new RidgeDeployment(roster,map,rules));
            using var record=game.Record(2,1,watch:true);
            game.WatchTick();
            game.WatchTick();
            Require(game.BothReady && game.Tick==2 && game.Winner<0,"Coastal roster did not advance");
            var playback=RecordedMatch.Read(record.Capture().Encode());
            playback.Verify();
            var restored=playback.Fork(game.Tick);
            for(int i=0;i<count;++i)
            {
                var view=game.View(i);
                game.CheckViewerRows(view);
                Require(view.Layout.SameSurvey(map) && view.Units.Any(c=>c.Seat==i && c.Kind==Hull.Base) &&
                    SeatPacket(view).SequenceEqual(SeatPacket(restored.View(i))),"Coastal deployment or replay drift");
            }
            Console.WriteLine("PASS coastal multiplayer deployment, all controller reports and replay");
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
                third.FactionOf(0)==third.Own && third.BankOf(0)!=0 && third.Units.All(c=>c.Seat!=1),
                "FFA conflated faction, sight or bank");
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

            // Find a dry seam whose only observer is the lead. Its full
            // sight ray must cross an independently legal rival HQ.
            var pair=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,RidgeConfig.Standard);
            pair.OpenAudience();
            var start=pair.View(viewer);
            var lead=start.Units.Single(c=>c.Kind==Hull.Lead);
            int range=RidgeAdvance.Sight(start,lead);
            (int Node,int X,int Y,RidgeHomestead HQ) Obstruction()
            {
                var rival=pair.View(other);
                for(int node=0;node<RidgeLayout.SiteCount;node++)
                {
                    if(start.Observed(node)) continue;
                    var s=start.Layout.Site(node);
                    foreach(var (dx,dy) in new[]{(0,-range),(0,range),(-range,0),(range,0)})
                    {
                        int px=s.X+dx,py=s.Y+dy;
                        if(!RidgeHomestead.CanPlaceCrew(start,lead.Id,px,py) || !start.Layout.FireLine(px,py,s.X,s.Y))
                            continue;
                        var h=RidgeHomestead.Survey(rival,s.X+dx/2,s.Y+dy/2);
                        if(h.Allowed && !start.Layout.WithSites(new[]{start.Layout.Structures.Single(),h.Site})
                            .FireLine(px,py,s.X,s.Y)) return (node,px,py,h);
                    }
                }
                throw new Exception("No supported rival HQ obstructed a legal lead's ray");
            }
            var (reserve,x,y,proposal)=Obstruction();
            Require(pair.Apply(viewer,new Directive(Maneuver.FoundHome,lead.Id,x,y,flags:OrderFlags.Exact)) &&
                pair.Apply(viewer,Ready),"Missing sole sight line across the proposed HQ");
            var clear=Preview(pair);
            Require(clear.Observed(reserve) &&
                pair.Apply(other,new Directive(Maneuver.FoundHome,0,proposal.Site.X,proposal.Site.Y)),
                "Rival HQ proposal rejected");
            Same(clear,Preview(pair),"Rival proposal");
            Require(pair.Apply(other,Ready) && pair.BothReady && !pair.View(viewer).Observed(reserve),
                "Committed rival HQ did not obstruct the reserve");

            // A multiplayer deployment is fixed before rehearsal. Validate
            // both simultaneous assignments, moving just the ally near cover.
            const int count=4, offsetMm=14000;
            var roster=new RidgeRoster(MatchFixtures.People(count,teamSize:2,sight:true));
            var deployment=new RidgeDeployment(roster,RidgeMap.Reference,MatchFixtures.Rules(count));
            var distant=new Duel(deployment);
            distant.OpenAudience();
            var starts=Enumerable.Range(0,count).Select(i=>deployment[i]).ToArray();
            var prior=starts[other];
            // The third stand has supported ground 14 m from its centre.
            int cover=prior.Bank*RidgeFeature.PerBank+2;
            var grove=RidgeFeature.Bounds(deployment.Map,cover);
            var near=RidgeHomestead.Survey(distant.View(other),grove.X-3*offsetMm/5,grove.Y+4*offsetMm/5);
            Require(near.Allowed,"Missing legal allied observation post");
            starts[other]=new RidgeStart(prior.Bank,prior.Basin,near.Site.X,near.Site.Y,near.Site.Heading);
            var adjacent=new Duel(RidgeDeployment.Restore(roster,deployment.Map,deployment.Config,starts));
            adjacent.OpenAudience();
            Require(!distant.View(other).Features[cover].Seen && adjacent.View(other).Features[cover].Seen &&
                distant.Apply(viewer,Ready) && adjacent.Apply(viewer,Ready),"Ally lacks independent sight");
            var hidden=Preview(distant);
            Require(!hidden.Features[cover].Seen,"Viewer can see distant cover without an ally");
            Same(hidden,Preview(adjacent),"Shared-sight ally proposal");
            foreach(var game in new[]{distant,adjacent})
            {
                for(int i=1;i<count;i++) Require(game.Apply(i,Ready),"Rejected legal allied deployment");
                Require(game.BothReady,"Allied deployment conflict");
            }
            Require(!distant.View(viewer).Features[cover].Seen && adjacent.View(viewer).Features[cover].Seen,
                "Shared sight did not activate on commitment");
        }

        internal static void DeploymentLimits()
        {
            ProposalPrivacy();
            const int count=RidgeCapacity.Participants;
            var people=MatchFixtures.People(count);
            var roster=new RidgeRoster(people);
            var rules=MatchFixtures.Rules(count);
            var map=RidgeMap.Reference;
            var deployment=new RidgeDeployment(roster,map,rules);
            var starts=Enumerable.Range(0,count).Select(i=>deployment[i]).ToArray();
            var restored=RidgeDeployment.Restore(roster,map,rules,starts);
            Require(starts.Distinct().Count()==count && starts.Select((s,i)=>s.Equals(restored[i])).All(x=>x),
                "Deployment did not assign distinct recoverable starts");
            static void Reject(Action action,string label)
            {
                try { action(); }
                catch(ArgumentException e) when(label!="unsupported HQ footprint" || e.Message.Contains("supported grade")) { return; }
                throw new Exception("Invalid admission accepted "+label);
            }
            Reject(()=>new RidgeRoster(MatchFixtures.People(count+1)),"participant bound");
            Reject(()=>RidgeDeployment.Restore(roster,map,rules,starts[..^1]),"missing usable site");
            var overlap=(RidgeStart[])starts.Clone();
            overlap[^1]=overlap[^3];
            Reject(()=>RidgeDeployment.Restore(roster,map,rules,overlap),"same footprint");
            // Preserve the formerly invalid inner slope as a refusal.
            var invalid=(RidgeStart[])starts.Clone();
            invalid[^1]=new RidgeStart(0,0,RidgeLayout.OriginX-56000,RidgeLayout.SouthY+25000);
            Reject(()=>RidgeDeployment.Restore(roster,map,rules,invalid),"unsupported HQ footprint");
            var wrong=(RidgeParticipant[])people.Clone();
            wrong[^1]=wrong[0];
            Reject(()=>new RidgeRoster(wrong),"duplicate id");
            wrong[^1]=new RidgeParticipant(count-1,count,Side.Custodians,RidgeController.Human,0);
            Reject(()=>new RidgeRoster(wrong),"invalid team");
            wrong[^1]=new RidgeParticipant(count-1,count-1,Side.Custodians,RidgeController.Human,0,sight:1<<count);
            Reject(()=>new RidgeRoster(wrong),"out-of-range sight");
            wrong[^1]=new RidgeParticipant(count-1,count-1,Side.Custodians,RidgeController.Human,0,control:1);
            Reject(()=>new RidgeRoster(wrong),"control of hostile");
            int cap=RidgeCapacity.MobilePerSeat(count,map.Scale.Profile);
            int key=RidgeConfig.IndexOf("capacity");
            Require(rules.TrySet(key,cap,out var exact),"Legal aggregate bound");
            var game=new Duel(new RidgeDeployment(roster,map,exact));
            if(cap<RidgeCapacity.Mobile)
            {
                Require(rules.TrySet(key,cap+1,out var excess),"Legal individual rule");
                Reject(()=>new RidgeDeployment(roster,map,excess),"aggregate overflow");
            }
            Require(game.Player(count-1) && !game.Player(count) && !game.Apply(count,Ready) &&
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
            Require(watch.Observe(RidgeWatch.All).PublicAudience,"Missing local observer");
            for(int viewer=0;viewer<count;viewer++)
            {
                var report=watch.Observe(viewer);
                game.CheckViewerRows(report);
                Require(report.Seat==viewer && !report.PublicAudience && report.SeatCount==count &&
                    report.Units.All(u=>report.BankOf(u.Seat)==report.BankOf(viewer)) && report.HomePads.Where((_,i)=>i!=viewer).All(x=>x<0),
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
        }

        private static void DelegatedOrders()
        {
            const int issuer=0,owner=1,rival=2;
            var game=MatchFixtures.Create(4,teamSize:2,sight:true,control:true);
            CommitRoster(game);
            int source=game.StageRosterGun(owner,0);
            int target=game.StageRosterGun(rival,game.Config.Reach(Hull.Patrol)/3);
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

        internal static void RosterTeams()
        {
            DelegatedOrders();
            FrontierThreats();
            foreach(int count in new[] {4,RidgeCapacity.Participants})
            foreach(bool sight in new[] {false,true})
            foreach(bool control in new[] {false,true})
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
            }
            Console.WriteLine("PASS 2v2 and 4v4 sight and control combinations, private reports, team survival and recovery");
        }

        private static void FrontierThreats()
        {
            // A participant in the third slot starts on the east bank.
            // Co-locate each gun with the route to isolate permission checks.
            const int viewer=2, ally=3, neutral=0, enemy=1;
            var rows=MatchFixtures.People(4,teamSize:2);
            foreach(int i in new[]{neutral,viewer})
            {
                var p=rows[i];
                rows[i]=new RidgeParticipant(i,p.Team,p.Faction,p.Controller,p.Bank,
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
                Require(survey.Bank==rows[viewer].Bank && survey.Bank!=viewer &&
                    survey.Safe(0,origin.X,origin.Y,path)==(who!=enemy) &&
                    new RidgeHarvestFacts(v).Safe(0,origin.X,origin.Y,path)==(who!=enemy),
                    "Northern route treated identity as geography or an ally as a threat");
            }
        }

        internal static void RosterControllers()
        {
            const int count=RidgeCapacity.Participants;
            foreach(bool mixed in new[] {false,true})
            {
                var roster=new RidgeRoster(MatchFixtures.People(count,computers:!mixed,mixed:mixed));
                var game=MatchFixtures.Open(roster);
                var watch=new RidgeWatch(game);
                using var record=game.Record(2,1,watch:true);
                for(int seat=0;seat<count;seat++)
                    if(roster[seat].Controller==RidgeController.Human)
                        Require(game.Apply(seat,Ready),"Human readiness");
                game.WatchTick();
                Require(game.Tick==1 && game.BothReady,"Controller readiness");
                int before=record.InputCount;
                game.WatchTick();
                var expected=game.SaveState();
                var match=RecordedMatch.Read(record.Capture().Encode());
                match.Verify();
                for(int seat=0;seat<count;seat++)
                {
                    var mine=match.Inputs.Where(i=>i.Seat==seat).ToArray();
                    bool bot=roster[seat].Controller==RidgeController.Computer;
                    Require(mine.Any(i=>i.Accepted && i.Order.Action==Maneuver.Commit &&
                        i.Origin==(bot ? InputOrigin.Controller : InputOrigin.Player)) &&
                        mine.Any(i=>i.Origin==InputOrigin.Decision)==bot,"Missing decision for seat "+seat);
                    game.CheckViewerRows(watch.Observe(seat));
                }
                var fork=match.Fork(1,before);
                fork.WatchTick();
                Require(expected.SequenceEqual(fork.SaveState()),"Restored controller plan drift");
                var playback=new RidgeWatch(match);
                playback.Seek(game.Tick,record.InputCount);
                CheckWatchAudiences(playback,count,true);
                for(int i=0;i<count;i++)
                    Require(SeatPacket(watch.Observe(i)).SequenceEqual(SeatPacket(playback.Observe(i))),
                        "Replay selected another private audience");
                playback.Seek(0,0);
                CheckWatchAudiences(playback,count,true);
                Require(playback.Observe(count-1).Units.All(c=>c.Seat==count-1),"Seek leaked a future observation");
            }
            Console.WriteLine("PASS eight controllers and mixed humans, private decisions, applied cursor, replay and rewind");
        }
    }
}
