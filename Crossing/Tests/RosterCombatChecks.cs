#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // The deployment and opening tick are real. Stage stationary units on
        // the central span, with only the selected automatic weapon on Free.
        internal int StageRosterGun(int seat,int offset,bool automatic=false,int lateral=0)
        {
            using var edit=new Scenario.Edit(this);
            var point=(X:RidgeLayout.OriginX+offset,Y:layout.MainY+lateral);
            var gun=RidgeAdd(seat,Hull.Patrol,point);
            gun.Fire=automatic ? FirePolicy.Free : FirePolicy.Hold;
            InvalidateDerived();
            return gun.Id;
        }

        internal void IndexRosterCombat()
        {
            using var edit=new Scenario.Edit(this);
            // Idle, distant crews take the same fixture over the grid threshold.
            int gap=Scale.Gap(Hull.Worker,Hull.Worker);
            for(int x=RidgeLayout.OriginX-RidgeLayout.InnerToe;units.Count<CandidateGrid.MinRoster;x-=gap)
            {
                if(!layout.Contains(x,layout.MainY)) throw new InvalidOperationException("No room for indexed combat");
                for(int y=layout.MainY;y<=layout.Bottom && units.Count<CandidateGrid.MinRoster;y+=gap)
                    if(!CurrentPassages.Blocked(x,y)) RidgeAdd(units.Count%SeatCount,Hull.Worker,(x,y));
            }
            InvalidateDerived();
        }

        internal (int Gun,int Base) StageRosterSiege(int shooter,int victim,Hull weapon=Hull.Patrol)
        {
            using var edit=new Scenario.Edit(this);
            var hq=units.Single(u=>u.Seat==victim && u.Kind==Hull.Base);
            var site=SiteOf(hq);
            int reach=Config.Reach(weapon);
            for(int face=0;face<RidgeSite.Faces;face++)
            {
                var p=site.ExitAt(face,reach/2);
                if(CurrentPassages.Blocked(p.X,p.Y) ||
                    !RidgeBody.Point(p.X,p.Y).To(CombatBody(hq)).Within(CurrentPassages,reach)) continue;
                var gun=RidgeAdd(shooter,weapon,p);
                gun.Fire=FirePolicy.Hold;
                hq.Health=1;
                InvalidateDerived();
                return (gun.Id,hq.Id);
            }
            throw new InvalidOperationException($"No clear firing stand at HQ {hq.Id}");
        }
    }

    public static partial class DuelChecks
    {
        internal static void RosterCombat()
        {
            RosterFocus();
            RosterRelations(false);
            RosterRelations(true);
            RosterCrossfire();
            RosterTruce();
            RosterElimination();
            RosterMutualDestruction();
            Console.WriteLine("PASS Four-seat combat, private impacts, allied and neutral protection, elimination and simultaneous draw");
        }

        // Teams and grantees are not interchangeable with opponents. The
        // full relation graph belongs only to the authority and its save.
        private static void RosterTruce()
        {
            var rows=MatchFixtures.People(4);
            var controls=MatchFixtures.Open(new RidgeRoster(rows));
            for(int i=0;i<3;i++)
            {
                var p=rows[i];
                rows[i]=new RidgeParticipant(i,p.Team,p.Faction,p.Controller,p.Bank,
                    neutral:i==0 ? (1<<1)|(1<<2) : 1<<0);
            }
            var neutral=rows[..2];
            var first=neutral[0];
            neutral[0]=new RidgeParticipant(0,first.Team,first.Faction,first.Controller,first.Bank,neutral:1<<1);
            bool refused=false;
            try { _=new RidgeRoster(neutral); }
            catch(ArgumentException e) when(e.Message.Contains("hostile pair")) { refused=true; }
            Require(refused,"Two neutral teams entered a competitive match");

            // Reuse host-authorized sites. Only the relationships among the
            // first three seats change. The fourth seat's packet must not.
            var sites=Enumerable.Range(0,rows.Length).Select(i=>controls.Deployment![i]).ToArray();
            var game=new Duel(RidgeDeployment.Restore(new RidgeRoster(rows),RidgeMap.Reference,controls.Config,sites));
            Require(SeatPacket(game.View(3)).SequenceEqual(SeatPacket(controls.View(3))),
                "A private truce altered another seat's opening packet");
            using var history=Scenario.Record(game,1,1,watch:true);
            CommitRoster(game);
            var concede=new Directive(Maneuver.Concede);
            Require(game.Apply(3,concede),"Fourth participant could not surrender");
            game.Step();
            Require(game.Winner==RidgeOutcome.Playing && game.HostileMask(0)==0 && game.Hostile(1,2),
                "A seat with no enemies ended another pair's contest");
            int before=history.InputCount;
            var prior=game.SaveState();
            Require(game.Apply(2,concede) && game.ActiveMask==3 && game.Winner==RidgeOutcome.Draw &&
                game.View(0).DeadPosition && game.View(1).Units.Any(u=>u.Seat==1 && RidgeStats.Mobile(u.Kind)) &&
                !game.Apply(0,concede),"Surviving neutral forces did not settle exactly once");
            CheckResult(game);
            RejectRecording(()=>Duel.RestoreState(game.CorruptResult(RidgeOutcome.Playing,dead:false)),
                "unopposed match continuing without a pending impact");
            var replay=RecordedMatch.Read(history.Capture().Encode());
            replay.Verify();
            Require(prior.SequenceEqual(replay.Fork(game.Tick,before).SaveState()) &&
                game.SaveState().SequenceEqual(replay.Fork(game.Tick).SaveState()),
                "Seeking across the last hostile withdrawal changed the result");

            // Destroy the last hostile HQ. Its defenders can launch on
            // the casualty tick. Those rounds must resolve before a draw.
            var fallen=MatchFixtures.Open(new RidgeRoster(rows[..3]));
            CommitRoster(fallen);
            var siege=fallen.StageRosterSiege(1,2,Hull.Heavy);
            Order(fallen,1,Maneuver.Attack,siege.Gun,siege.Base);
            fallen.Step();
            int returning=fallen.GuardRoundsForCheck();
            Require(fallen.ActiveMask==3 && fallen.View(1).Events.Any(e=>e.Target==siege.Base && e.Lethal),
                $"Last hostile HQ survived the staged siege, active mask {fallen.ActiveMask}");
            if(returning>0)
            {
                Require(fallen.Winner==RidgeOutcome.Playing,"The HQ fell before its defenders' shots resolved");
                FinishGuard(fallen,returning);
            }
            Require(fallen.ActiveMask==3 && fallen.Winner==RidgeOutcome.Draw && fallen.View(0).DeadPosition,
                "Destroying the last hostile HQ left the neutral survivors playing");
            CheckResult(fallen);

            // Deliberately stage a Guard in range. The last enemy withdraws
            // while its round is still live. The hit must precede settlement.
            var pending=MatchFixtures.Open(new RidgeRoster(rows[..3]));
            CommitRoster(pending);
            int gun=pending.StageRosterGun(2,0);
            int victim=pending.StageRosterGun(1,pending.Config.Reach(Hull.Patrol)/2);
            int hp=Actor(pending,1,victim).Health;
            Order(pending,2,Maneuver.Attack,gun,victim);
            pending.Step();
            Require(pending.Apply(2,concede) && pending.Winner==RidgeOutcome.Playing &&
                pending.GuardRoundsForCheck()==1,"A withdrawal cancelled an outstanding shot");
            CheckResult(pending);
            RejectRecording(()=>Duel.RestoreState(pending.CorruptResult(RidgeOutcome.Draw,dead:true)),
                "impasse before final impact");
            var restored=Duel.RestoreState(pending.SaveState());
            FinishGuard(pending,1);
            FinishGuard(restored,1);
            Require(pending.Winner==RidgeOutcome.Draw && pending.View(1).DeadPosition &&
                Actor(pending,1,victim).Health<hp && pending.SaveState().SequenceEqual(restored.SaveState()),
                "The final shot or the subsequent draw changed across restore");
            CheckResult(pending);
            Console.WriteLine($"PASS private truce, last hostile pair, {returning} defending shots, draw, packets and replay seek");
        }

        private static void RosterCrossfire()
        {
            // Preserve the GuardLane friendly obstruction geometry. This
            // time the intervening worker belongs to another participant.
            var rows=MatchFixtures.People(3,teamSize:2);
            var p=rows[0];
            rows[0]=new RidgeParticipant(p.Id,p.Team,Side.FarShore,p.Controller,p.Bank);
            var game=MatchFixtures.Open(new RidgeRoster(rows));
            CommitRoster(game);
            const int half=3500;
            int gun=game.SpanFixture(0,Hull.Patrol,0,-half);
            int ally=game.SpanFixture(1,Hull.Worker,0,0);
            int target=game.SpanFixture(2,Hull.Patrol,0,half);
            int before=Actor(game,1,ally).Health,behind=Actor(game,2,target).Health;
            Require(game.View(0).ReportedContact(ally)!=null && !game.Apply(0,new Directive(Maneuver.Attack,gun,ally)),
                "A visible ally became a legal target");
            Order(game,0,Maneuver.Attack,gun,target);
            game.Step();
            FinishGuard(game,1);
            var hit=GuardTrace(game.View(0),gun,ally);
            Require(hit.Damage>0 && Actor(game,1,ally).Health==before-hit.Damage &&
                Actor(game,2,target).Health==behind && Actor(game,0,gun).Crew.Credits==0,
                "A friendly interception changed the wrong hull or earned a kill");
        }

        private static void RosterFocus()
        {
            const int shooter=3, victim=0, witness=1, nearer=2;
            var game=MatchFixtures.Create(4);
            var watch=new RidgeWatch(game);
            CommitRoster(game);
            int step=game.Config.Reach(Hull.Patrol)/3;
            int gun=game.StageRosterGun(shooter,0);
            int close=game.StageRosterGun(nearer,step);
            int target=game.StageRosterGun(victim,-2*step);
            // The witness sees the victim, while the firer is one step beyond sight.
            game.StageRosterGun(witness,-game.Config.Sight(Hull.Patrol)-step);
            var view=game.View(shooter);
            var observer=game.View(witness);
            Require(view.Own==view.FactionOf(victim) && view.Hostile(victim) && view.Hostile(nearer) &&
                view.Units.Any(c=>c.Id==close) && view.Units.Any(c=>c.Id==target) &&
                observer.Units.Any(c=>c.Id==target) && observer.Units.All(c=>c.Id!=gun),
                "Combat staging did not separate hostile contacts and observer sight");
            int hp=Actor(game,victim,target).Health, untouched=Actor(game,nearer,close).Health;
            Order(game,shooter,Maneuver.Attack,gun,target);
            game.Step();
            var hit=CompleteGuardStrike(game,shooter,gun,target);
            Require(hit.Damage>0 && Actor(game,victim,target).Health==hp-hit.Damage &&
                Actor(game,nearer,close).Health==untouched && Actor(game,shooter,gun).FiringAt==target,
                "Explicit same-faction attack lost to a nearer hostile or failed to damage");
            var victimView=game.View(victim);
            var point=victimView.Units.Single(c=>c.Id==target);
            Require(GuardTrace(victimView,gun,target).Damage==hit.Damage &&
                GuardTrace(watch.Observe(RidgeWatch.All),gun,target).Damage==hit.Damage,
                "Visible impact lost its source");
            foreach(var report in new[]{game.View(witness),watch.Observe(witness)})
            {
                var hidden=report.Events.Single(e=>e.Tick==game.Tick && e.Target==target);
                Require(hidden.Source==-1 && hidden.LaunchSerial==0 && report.Events.All(e=>e.Source!=gun) &&
                    hidden.X==point.X && hidden.Y==point.Y &&
                    hidden.TX==point.X && hidden.TY==point.Y && hidden.Damage==hit.Damage &&
                    report.Units.All(c=>c.Id!=gun),"A redacted impact exposed its firer");
            }
        }

        private static void RosterRelations(bool indexed)
        {
            const int shooter=0, ally=1, neutral=2, enemy=3;
            var people=MatchFixtures.People(4);
            foreach(int seat in new[]{shooter,ally,neutral})
            {
                var p=people[seat];
                int truce=seat==shooter ? 1<<neutral : seat==neutral ? 1<<shooter : 0;
                people[seat]=new RidgeParticipant(seat,seat==ally ? shooter : p.Team,p.Faction,p.Controller,p.Bank,truce);
            }
            var game=MatchFixtures.Open(new RidgeRoster(people));
            CommitRoster(game);
            int step=game.Config.Reach(Hull.Patrol)/3;
            int gun=game.StageRosterGun(shooter,0,automatic:true);
            // The ally remains closer, clear of the projectile's physical path.
            int friend=game.StageRosterGun(ally,step,lateral:game.Scale.Gap(Hull.Patrol,Hull.Patrol));
            int bystander=game.StageRosterGun(neutral,-step);
            int target=game.StageRosterGun(enemy,2*step);
            if(indexed) game.IndexRosterCombat();
            var view=game.View(shooter);
            var source=view.Units.Single(c=>c.Id==gun);
            Require(view.Friendly(ally) && !view.Friendly(neutral) && !view.Hostile(neutral) &&
                RidgeTargeting.CanAttack(view,source,view.Units.Single(c=>c.Id==target)),
                "The hostile control was not targetable");
            foreach(int id in new[]{friend,bystander})
            {
                Require(!RidgeTargeting.CanAttack(view,source,view.Units.Single(c=>c.Id==id)) &&
                    !game.Apply(shooter,new Directive(Maneuver.Attack,gun,id)) &&
                    !game.Apply(shooter,new Directive(Maneuver.Attack,gun,id,flags:OrderFlags.Append)),
                    $"Combat accepted protected actor {id}");
            }
            game.Step();
            var hit=CompleteGuardStrike(game,shooter,gun,target);
            Require(Actor(game,shooter,gun).FiringAt==target && hit.Damage>0 &&
                Actor(game,enemy,target).Health<view.Units.Single(c=>c.Id==target).Health &&
                Actor(game,ally,friend).Health==view.Units.Single(c=>c.Id==friend).Health &&
                Actor(game,neutral,bystander).Health==view.Units.Single(c=>c.Id==bystander).Health,
                $"Automatic fire bypassed a protected actor incorrectly (indexed={indexed})");
        }

        private static void RosterElimination()
        {
            const int shooter=3,victim=2;
            var game=MatchFixtures.Create(4);
            CommitRoster(game);
            var shot=game.StageRosterSiege(shooter,victim,Hull.Heavy);
            Order(game,shooter,Maneuver.Attack,shot.Gun,shot.Base);
            game.Step();
            var report=game.View(shooter);
            Require(game.ActiveMask==(game.Participants.All & ~(1<<victim)) &&
                game.Outcome.Finish==RidgeFinish.Ongoing && !report.Hostile(victim) &&
                report.Events.Any(e=>e.Source==shot.Gun && e.Target==shot.Base && e.Lethal) &&
                !game.Apply(shooter,new Directive(Maneuver.Attack,shot.Gun,shot.Base)) &&
                !game.Apply(victim,new Directive(Maneuver.Concede)),
                "A lethal third-party strike ended the match or retained an eliminated seat");
            int gun=game.StageRosterGun(0,0), target=game.StageRosterGun(1,game.Config.Reach(Hull.Patrol)/2);
            int hp=Actor(game,1,target).Health;
            Order(game,0,Maneuver.Attack,gun,target);
            game.Step();
            var hit=CompleteGuardStrike(game,0,gun,target);
            Require(game.Winner==RidgeOutcome.Playing && hit.Damage>0 && Actor(game,1,target).Health==hp-hit.Damage,
                "The two other survivors could not exchange fire after elimination");
        }

        private static void RosterMutualDestruction()
        {
            var game=MatchFixtures.Create(4);
            var watch=new RidgeWatch(game);
            CommitRoster(game);
            var pairs=new (int Gun,int Base)[game.SeatCount];
            for(int seat=0;seat<game.SeatCount;seat++)
            {
                var shot=pairs[seat]=game.StageRosterSiege(seat,(seat+1)%game.SeatCount,Hull.Heavy);
                Order(game,seat,Maneuver.Attack,shot.Gun,shot.Base);
            }
            game.Step();
            var full=watch.Observe(RidgeWatch.All);
            var lethal=full.Events.Where(e=>e.Tick==game.Tick && e.Lethal).ToArray();
            Require(game.ActiveMask==0 && game.Winner==RidgeOutcome.Draw && full.Outcome.Finish==RidgeFinish.Draw &&
                full.Units.Length==0 && lethal.Length==pairs.Length &&
                pairs.All(p=>lethal.Count(e=>e.Source==p.Gun && e.Target==p.Base)==1),
                "Simultaneous destruction lost a final shot or awarded a seat the draw");
            CheckResult(game);
            RejectRecording(()=>Duel.RestoreState(game.CorruptResult(dead:true)),
                "simultaneous defeat marked as a dead position");
        }
    }
}
