#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Test-only observation. The immutable host rule is never overridden.
        [ThreadStatic] private static ImpactProbe? observingImpact;
        internal sealed class ImpactProbe
        {
            internal readonly Duel Owner;
            internal readonly Dictionary<int,(RidgeImpactResult Result,bool Reused)> Hits=new();
            internal ImpactProbe(Duel owner) { Owner=owner; }
        }
        internal ImpactProbe ImpactStep()
        {
            var prior=observingImpact;
            var sample=new ImpactProbe(this);
            observingImpact=sample;
            try { Step(); }
            finally { observingImpact=prior; }
            return sample;
        }
        partial void ReviewingImpact(int shooter,RidgeImpactResult result,bool reused)
        {
            if(observingImpact is { } p && p.Owner==this) p.Hits.Add(shooter,(result,reused));
        }
        internal (CrewInfo Target,int Credit,bool Repair,int Wrecks) ImpactState(int gun,int tank)
        {
            var target=Find(tank)!;
            var worker=units.First(u=>u.Seat==target.Seat && u.Kind==Hull.Worker);
            return (CrewStatus(target),CrewStatus(Find(gun)!).Credits,Repairable(worker,target),wrecks.Count);
        }

        internal void LaunchLossPilot(int gun,int victim,int expected)
        {
            using var edit=new Scenario.Edit(this);
            var actor=Find(gun)!;
            var target=Find(victim)!;
            var shot=FiringLine(actor,target);
            int edge=Fringe(actor);
            var payload=Config.CaptureLaunch(actor.Kind,VeteranBonus(actor,actor.Damage),RidgeCombatRules.District);
            if(!Config.TrySet(RidgeConfig.IndexOf("guardVsBuilding"),100,out var changed) ||
                changed.CaptureLaunch(actor.Kind,actor.Damage,RidgeCombatRules.District).Counter(Hull.Dock)!=1 ||
                payload.Counter(Hull.Dock)!=expected)
                throw new Exception("Launch inherited later counter terms");
            var stale=Config.CaptureLaunch(actor.Kind,actor.Damage,RidgeCombatRules.Original);
            bool rejected=false;
            try { ResolveImpact(stale,target,shot,edge); }
            catch(InvalidOperationException) { rejected=true; }
            if(!rejected) throw new Exception("A payload crossed incompatible combat rules");
            units.Remove(actor);
            InvalidateDerived();
            if(Find(gun)!=null || ResolveImpact(payload,target,shot,edge).HullDamage!=expected)
                throw new Exception("Launch required the disappeared shooter or changed terms");
        }

        internal void CheckImpactSite(int gun,int damage)
        {
            var actor=Find(gun)!;
            if(actor.Cooldown!=actor.Period || damageToSpan[0]!=damage || spanVolley[0]!=0 ||
                fallAt[0]!=0 || !CurrentPassages.Open(0))
                throw new Exception($"Breach case {CombatRules} fired={actor.Cooldown}/{actor.Period} damage={damageToSpan[0]}/{damage}");
        }

        internal void WreckPilot(int id)
        {
            using var edit=new Scenario.Edit(this);
            var victim=Find(id)!;
            int x=victim.MapX,y=victim.MapY,first=0;
            if(!RidgeVisible(2,x,y) || RidgeVisible(0,x,y) || RidgeVisible(1,x,y) || RidgeVisible(3,x,y))
                throw new Exception("Need a third-seat-only witness.");
            if(victim.Seat!=2 || !Hostile(1,victim.Seat))
                throw new Exception("The salvaging seat must be hostile to the sole witness.");
            bool original=CombatRules==RidgeCombatRules.Original;
            // Historical salvage only excluded the attacker's own seat.
            foreach(int protectedSeat in original ? new[]{2} : new[]{0,2,3})
            {
                GridSalvage(protectedSeat,victim,default,ref first);
                if(wrecks.Count!=0) throw new Exception("Same, neutral or allied salvage awarded.");
            }
            for(int i=0;i<RidgeEconomy.Capacity;++i)
                wrecks.Add(new Wreck { Id=id+1+i,Kind=Hull.Patrol,X=x,Y=y,Amount=1,Reusable=true });
            GridSalvage(1,victim,default,ref first);
            if(original)
            {
                // The original two-viewer scan missed seat 2. Preserve its
                // exact oldest-first retirement and append order on replay.
                if(first!=0 || wrecks.Count!=RidgeEconomy.Capacity || wrecks.Last().Id!=id ||
                    !wrecks.Take(wrecks.Count-1).Select(w=>w.Id).SequenceEqual(
                        Enumerable.Range(id+2,wrecks.Count-1)))
                    throw new Exception("Original full pool did not retire exactly the oldest visible site.");
                return;
            }
            if(first!=RidgeEconomy.Capacity || wrecks.Count!=RidgeEconomy.Capacity ||
                !wrecks.Select(w=>w.Id).SequenceEqual(Enumerable.Range(id+1,RidgeEconomy.Capacity)))
                throw new Exception("A later observer lost a visible worksite.");
            var point=layout.Cover(0,0);
            if(Enumerable.Range(0,SeatCount).Any(q=>RidgeVisible(q,point.X,point.Y)))
                throw new Exception("Unseen control location was visible.");
            var vacant=wrecks[1];
            vacant.X=point.X; vacant.Y=point.Y;
            wrecks[1]=vacant;
            first=0;
            GridSalvage(1,victim,default,ref first);
            if(first!=1 || wrecks.Count!=RidgeEconomy.Capacity || wrecks[0].Id!=id+1 ||
                wrecks.Any(w=>w.Id==id+2) || wrecks.Last().Id!=id)
                throw new Exception("Wrong hidden site retired.");
        }
    }

    public static partial class DuelChecks
    {
        // Replay the complete legal command stream through the actual
        // constructor and recorded dispatcher. A changed survey, staging,
        // refusal or dropped command invalidates the paired comparison.
        internal static RecordedMatch RerecordImpact(RecordedMatch source,RidgeCombatRules rules,int? guardProjectileSpeed=null)
        {
            var start=source.Fork(0,0);
            Require(start.CombatRules==RidgeCombatRules.Original && start.Participants.Paired &&
                source.WorldScale && !source.Staged && source.StartTick==0 &&
                source.Inputs.All(i=>i.Origin==InputOrigin.Player),"Expected paid original");
            var board=start.View(0).Layout.Survey.WithScale(source.Scale);
            var game=new Duel(start.Map,start.West,start.East,start.Config,start.Solo,board,
                start.StartDraw,start.FreeSites,source.WorldScale,combatRules:rules,guardProjectileSpeed:guardProjectileSpeed);
            using var recording=Scenario.Record(game,source.SnapshotEvery,source.FingerprintEvery,
                start.CanWatch,source.Seed);
            var replay=recording.ReplayPlayerPrefix(source,source.EndTick,source.InputCount);
            var result=RecordedMatch.Read(replay.Encode());
            result.Verify();
            var opening=result.Fork(0,0);
            var end=result.Fork(result.EndTick);
            Require(opening.BoardVersion==board.BoardVersion && end.BoardVersion==board.BoardVersion &&
                opening.BoardCode==board.Code && end.BoardCode==board.Code &&
                opening.View(0).Layout.SameSurvey(board) && end.View(0).Layout.SameSurvey(board),
                "Combat replay changed its survey");
            Require(!result.Staged && result.InputCount==source.InputCount &&
                result.EndTick==source.EndTick && opening.CombatRules==rules &&
                end.CombatRules==rules && result.GuardSpeedMmPerSecond==game.GuardSpeedMmPerSecond,
                "Paid replay or rule binding changed");
            for(int i=0;i<source.InputCount;i++)
            {
                var a=source.Input(i);
                var b=result.Input(i);
                Require((a.Tick,a.Seat,a.Origin,a.Accepted)==(b.Tick,b.Seat,b.Origin,b.Accepted) &&
                    a.Order.Equals(b.Order) && a.Data.AsSpan().SequenceEqual(b.Data),"Paid command changed at "+i);
            }
            return result;
        }

        // Recreate the approved paid opening through the same production
        // game used by scenario record. No external fixture, staged state or
        // fresh controller decisions. The two poses are fixed to this survey.
        private static RecordedMatch CaptureImpact(int seat,bool tie)
        {
            const int seed=ScenarioRules.DefaultSeed;
            var config=CapacityRules(("startRare",RidgeConfig.Standard.RareCost(Hull.Heavy)),
                ("weatherTicks",40*Rate),("progression",0),("heavyYard",0),
                ("Patrol.damage",1),("guardVsHeavy",50),("frontalGuard",tie ? 50 : 60),
                ("guardVsBuilding",tie ? 50 : 20));
            var game=ScenarioRules.Start(config,seed,0);
            using var history=Scenario.Record(game,watch:true,seed:seed);
            int other=1-seat,gun=Own(game,other,Hull.Patrol).Id;
            int x=seat==0 ? -180365 : 207093;
            const int standY=-13816,separation=6300,faceOffset=2000;
            PlaceBridgeCrew(game,other,gun,x,standY+separation);
            Scenario.Order(game,0,Ready);
            Scenario.Order(game,1,Ready);
            // Hold all friendly shooters in roster order. The hostile patrol
            // approaches the Heavy's training exit before the first tick.
            foreach(int id in new[]{1,3,15,17,19})
                Order(game,seat,Maneuver.Stance,id+seat,(int)FirePolicy.Hold);
            Order(game,other,Maneuver.Stance,gun,(int)FirePolicy.Hold);
            Order(game,seat,Maneuver.Train,Own(game,seat,Hull.Base).Id,(int)Hull.Heavy);
            Advance(game,config.Duration(Hull.Heavy));
            int tank=Own(game,seat,Hull.Heavy).Id;
            Order(game,seat,Maneuver.Stance,tank,(int)FirePolicy.Hold);
            game.Step();
            Order(game,seat,Maneuver.Stop,tank);
            var target=Actor(game,seat,tank);
            var guard=Actor(game,other,gun);
            Require((target.X,target.Y,guard.X,guard.Y)==(x,standY,x,standY+separation) &&
                target.FiringAt==-1 && guard.FiringAt==-1 && target.Health==180 && guard.Health==120,
                "Paid approach, held-fire or placement changed");
            Order(game,seat,Maneuver.Face,tank,x,standY+faceOffset);
            Order(game,seat,Maneuver.Attack,tank,gun);
            Order(game,other,Maneuver.Attack,gun,tank);
            Advance(game,1+config.Period(Hull.Patrol));
            var tape=history.Capture();
            Require(tape.InputCount==15 && tape.EndTick==392 && !tape.Staged,"Paid input sequence changed");
            return tape;
        }

        private static void ImpactSites(RidgeConfig settings,RidgeCombatRules rules,int damage)
        {
            // Old unscaled surveys cannot carry expanded limits. Retain the
            // original rejection before using a real current deployment.
            if(rules==RidgeCombatRules.Original)
            {
                try
                {
                    _=new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,settings,freePlacement:false);
                    throw new Exception("An unscaled historical survey accepted expanded limits");
                }
                catch(ArgumentException ex) when(ex.ParamName=="config") {}
            }
            // Staged span position, accepted order and authoritative damage.
            // Zero aggregate alone cannot prove the gun fired.
            var game=new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,settings,
                survey:RidgeMap.Reference.AtScale(),freePlacement:true,combatRules:rules);
            Require(game.Apply(0,Ready) && game.Apply(1,Ready) && game.BothReady,"Span readiness");
            int gun=game.SpanFixture(0,Hull.Patrol,0,-6000);
            Order(game,0,Maneuver.Breach,gun,0);
            game.Step();
            game.CheckImpactSite(gun,damage);
            Console.WriteLine($"PASS {rules} reference span staged firing and ordered damage={damage}");
        }

        // The paid capture turns off progression to isolate facing. This
        // staged mixed volley must instead prove that credit is enabled and
        // belongs only to the shooter crossing the lethal threshold.
        private static void ImpactCredit(bool zeroFirst)
        {
            var config=CapacityRules(("progression",1),("Patrol.damage",1),
                ("guardVsHeavy",50),("frontalGuard",60));
            var game=new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,config,
                survey:RidgeMap.Reference.AtScale(),combatRules:RidgeCombatRules.District);
            Require(game.Config.Progression && game.Apply(0,Ready) && game.Apply(1,Ready) && game.BothReady,
                "Progression-enabled impact opening");
            int tank=game.SpanFixture(0,Hull.Heavy,0,0);
            int gap=config.Reach(Hull.Patrol)*2/3;
            int first=game.SpanFixture(1,Hull.Patrol,0,zeroFirst ? gap : -gap);
            int last=game.SpanFixture(1,Hull.Patrol,0,zeroFirst ? -gap : gap);
            int harmless=zeroFirst ? first : last, lethal=zeroFirst ? last : first;
            game.DamagePost(tank,1);
            var target=Actor(game,0,tank);
            Require(target.Health==1 && Actor(game,1,first).Crew.Credits==0 &&
                Actor(game,1,last).Crew.Credits==0,"Expected uncredited shooters and one remaining hull point");
            Order(game,0,Maneuver.Face,tank,target.X+gap,target.Y);
            Order(game,1,Maneuver.Attack,first,tank);
            Order(game,1,Maneuver.Attack,last,tank);
            var sample=game.ImpactStep();
            var hits=game.View(1).Events.Where(e=>e.Tick==game.Tick && e.Target==tank).ToArray();
            Require(hits.Length==2 && hits[0].Source==first && hits[1].Source==last &&
                hits.Single(e=>e.Source==harmless) is { Damage:0, Lethal:false, Outcome:RidgeImpactOutcome.ZeroHull } &&
                hits.Single(e=>e.Source==lethal) is { Damage:1, Lethal:true, Outcome:RidgeImpactOutcome.Hull } &&
                sample.Hits[harmless].Result.HullDamage==0 && sample.Hits[lethal].Result.HullDamage==1,
                $"Changed zero and lethal contact order, zeroFirst={zeroFirst}");
            int zeroCredit=Actor(game,1,harmless).Crew.Credits;
            int killCredit=Actor(game,1,lethal).Crew.Credits;
            Require(zeroCredit==0 && killCredit==1 && !game.View(0).Units.Any(u=>u.Id==tank),
                $"Expected exclusive kill credit 0/1, got {zeroCredit}/{killCredit}, zeroFirst={zeroFirst}");
            Console.WriteLine($"PASS staged progression on, zeroFirst={zeroFirst}, credits={zeroCredit}/{killCredit}");
        }

        // Deliberately staged protocol controls. A lamp, deck or hull
        // identifier cannot be passed off as a broken hold or a paid patch.
        private static void BraceProtocol(RidgeCombatRules profile)
        {
            var hit=new BattleEvent { Phase=RidgeEventPhase.Impact, Source=-1, Target=19, Serial=3,
                Outcome=RidgeImpactOutcome.BraceHit, Brace=GuardBrace.Port };
            var mend=new BattleEvent { Source=13, Target=19, Serial=4,
                Outcome=RidgeImpactOutcome.BraceRepair, Brace=GuardBrace.Port };
            Require(hit.ValidPayload(profile) && !hit.IsRepair && mend.ValidPayload(profile) && mend.IsRepair,
                "Refused an exposed contact or real structural repair");
            foreach(var old in new[]{RidgeCombatRules.Original,RidgeCombatRules.District,RidgeCombatRules.Transit})
                Require(!hit.ValidPayload(old) && !mend.ValidPayload(old) &&
                    !old.ValidBraces(Hull.Patrol,GuardBrace.Port),"Component evidence in historical profile");
            var wrong=hit; wrong.Brace=GuardBrace.Both;
            Require(!wrong.ValidPayload(profile),"One shot broke both supports");
            wrong=hit; wrong.Outcome=RidgeImpactOutcome.ZeroHull;
            Require(!wrong.ValidPayload(profile),"Stopped impact disabled a support");
            wrong=mend; wrong.Brace=GuardBrace.Both;
            Require(!wrong.ValidPayload(profile),"One paid cycle repaired both supports");
            wrong=mend; wrong.Repaired=1;
            Require(!wrong.ValidPayload(profile),"A refit also restored health");
            wrong=mend; wrong.Brace=(GuardBrace)4;
            Require(!wrong.ValidPayload(profile) && !profile.ValidBraces(Hull.Heavy,GuardBrace.Port),
                "Invalid support or wrong frame");
            foreach(var side in new[]{GuardBrace.Port,GuardBrace.Starboard,GuardBrace.Both})
            {
                var d=new FieldDetail { Deployed=true, DamagedBraces=side };
                Require(!RidgeActions.HoldingCover(Hull.Patrol,d) &&
                    RidgeActions.CrewNeed(true,Hull.Patrol,d,Work.Idle,FieldOp.Pack,0)=="",
                    "Disabled paired hold still effective or trapped a Guard");
                d.Deployed=false;
                Require(RidgeActions.CrewNeed(true,Hull.Patrol,d,Work.Idle,FieldOp.Deploy,0)!="",
                    "Packed support redeployed without service");
            }
            Require(RidgeActions.HoldingCover(Hull.Patrol,new FieldDetail { Deployed=true }) &&
                RidgeActions.HoldingCover(Hull.Heavy,new FieldDetail { Deployed=true }),
                "Independent intact hold lost");
        }

        internal static void ImpactPilot()
        {
            BraceProtocol(RidgeCombatRules.Braced);
            BraceProtocol(RidgeCombatRules.Grounded);
            const RidgeCombatRules district=RidgeCombatRules.District, prior=RidgeCombatRules.Original;
            Require(!RuntimeHelpers.IsReferenceOrContainsReferences<RidgeLaunchContext>(),"Payload retained a reference");
            var c=RidgeConfig.Standard;
            foreach(var gun in new[]{Hull.Patrol,Hull.Heavy,Hull.Cutter,Hull.Base,Hull.Eccentric})
            {
                int n=c.Damage(gun);
                var payload=c.CaptureLaunch(gun,n,prior);
                foreach(Hull target in Enum.GetValues<Hull>())
                    Require(payload.Counter(target)==c.Shot(gun,target,n),"Copied counter mismatch "+gun+"/"+target);
            }
            foreach(var rule in new[]{prior,district,RidgeCombatRules.Transit,RidgeCombatRules.Braced,RidgeCombatRules.Grounded})
                Require(RidgeConfig.PositiveHitFloor(rule)==(rule==prior ? 1 : 0) &&
                    RidgeImpactResult.Resolve(9,0,0,rule).HullDamage==RidgeConfig.PositiveHitFloor(rule),
                    $"Tactical floor differs from protected hit under {rule}");
            Require(RidgeImpactResult.Resolve(9,0,0,district).Outcome==RidgeImpactOutcome.ZeroHull &&
                RidgeImpactResult.Resolve(9,0,0,prior).HullDamage==1 &&
                RidgeImpactResult.Resolve(1,50,50,district).HullDamage==1 &&
                RidgeImpactResult.Resolve(3,100,50,district).HullDamage==2 &&
                RidgeImpactResult.Resolve(0,115,50,district).HullDamage==0,"Floor, half or amplification");
            foreach(var amount in new[]{-1,0})
            {
                try { c.CaptureLaunch(Hull.Patrol,amount,district); throw new Exception("Nonpositive launch accepted"); }
                catch(ArgumentOutOfRangeException) {}
            }
            foreach(var invalid in new[]{(RidgeCombatRules)0,(RidgeCombatRules)6})
            {
                try { c.Shot(Hull.Cutter,Hull.Base,1,invalid); throw new Exception("Invalid direct rule accepted"); }
                catch(ArgumentOutOfRangeException) {}
                try { c.Shot(Hull.Patrol,Hull.Base,1,invalid); throw new Exception("Invalid counter rule accepted"); }
                catch(ArgumentOutOfRangeException) {}
            }
            Require(default(RidgeImpactResult).Outcome==RidgeImpactOutcome.None &&
                RidgeImpactResult.Resolve(0,100,50,district).Outcome==RidgeImpactOutcome.ZeroHull &&
                RidgeImpactResult.Resolve(1,49,50,district).HullDamage==0 &&
                RidgeImpactResult.Resolve(1,50,50,district).HullDamage==1 &&
                RidgeImpactResult.Resolve(1,51,50,district).HullDamage==1,"Contact, zero or half-up classification");
            Console.WriteLine("PASS copied terms, unknown rules, zero, half-up, protection and shelter");
            RecordedMatch? first=null;
            for(int s=0;s<RidgeCapacity.PairedSeats;s++)
            foreach(bool tie in new[]{false,true})
            {
                var bytes=CaptureImpact(s,tie).Encode();
                var tape=RecordedMatch.Read(bytes);
                tape.Verify();
                Require(!tape.Staged && tape.Fork(361).CanWatch,"Expected legal paid opening");
                int gun=16-s,tank=21+s,expected=tie ? 1 : 0;
                Console.WriteLine($"Paid original seat={s} tie={tie} SHA256={Convert.ToHexString(SHA256.HashData(bytes))}");
                var before=tape.Fork(361);
                Require(Actor(before,s,tank).Health==180 && Actor(before,s,tank).Rounds==16,"Launch control");
                var original=RerecordImpact(tape,prior);
                Require(original.Encode().AsSpan().SequenceEqual(bytes),"Original recording changed");
                var revised=RerecordImpact(tape,district);
                first??=revised;
                revised.Fork(361).LaunchLossPilot(gun,tank,expected);
                before.Step();
                Require(Actor(before,s,tank).Health==179 && Actor(before,1-s,gun).Health==114,"Changed historical floor");
                var historic=ShelterPacket(before,s);
                Require(historic.CombatRules==prior && historic.Events.Single(e=>e.Tick==362 &&
                    e.Source==gun).Outcome==RidgeImpactOutcome.None,"Historical event changed");
                Require(Actor(revised.Fork(392),s,tank).Health==180-2*expected,
                    "Second fire lost after replay or recharge");
                foreach(bool indexed in new[]{false,true})
                {
                    var game=revised.Fork(361);
                    if(indexed) game.StageSensorReserve();
                    var state=game.ImpactState(gun,tank);
                    var launch=game.Config.CaptureLaunch(Hull.Patrol,1,district);
                    Require(launch.Counter(Hull.Dock)==expected,"Structural rounding");
                    var sample=game.ImpactStep();
                    var hit=sample.Hits[gun];
                    var tankHit=sample.Hits[tank];
                    Require(hit.Reused==indexed,"Prepared activation did not match the fixture");
                    Require(hit.Result.HullDamage==expected && hit.Result.Outcome==(expected==0?
                        RidgeImpactOutcome.ZeroHull:RidgeImpactOutcome.Hull) &&
                        tankHit.Result.HullDamage==6 && Actor(game,s,tank).Health==180-expected &&
                        Actor(game,1-s,gun).Health==114 && Actor(game,s,tank).Rounds==15,"Ordered damage or round");
                    if(expected==0)
                        Require(!state.Repair && state.Equals(game.ImpactState(gun,tank)),
                            "Zero hit changed crew, repair demand, wrecks or credit");
                    for(int viewer=0;viewer<2;viewer++)
                    {
                        var view=game.View(viewer);
                        var q=view.Events.Single(e=>e.Tick==362 && e.Source==gun);
                        Require(view.CombatRules==district && q.Target==tank && q.Damage==expected &&
                            !q.Lethal && q.Repaired==0 && q.Outcome==hit.Result.Outcome,"Observation mismatch");
                        var packet=ShelterPacket(game,viewer);
                        var restored=revised.Fork(362).View(viewer);
                        Require(packet.CombatRules==district && packet.Events.Single(e=>e.Serial==q.Serial).Equals(q) &&
                            restored.CombatRules==district && restored.Events.Single(e=>e.Source==gun && e.Tick==362).Equals(q),
                            "Packet or replay lost authoritative outcome");
                    }
                    Console.WriteLine($"PASS paid seat={s} indexedFixture={indexed} prepared={hit.Reused} historical=1 District={expected} return=6");
                }
            }
            Console.WriteLine("PASS staged payload after shooter removal and later quote, both banks");
            var building=first!.Fork(361);
            ImpactSites(building.Config,prior,1);
            ImpactSites(building.Config,district,0);
            building.StageSensorReserve();
            var pair=building.StageRosterSiege(1,0);
            Order(building,1,Maneuver.Attack,pair.Gun,pair.Base);
            var prepared=building.ImpactStep();
            var stopped=prepared.Hits[pair.Gun];
            Require(stopped.Reused && stopped.Result.Outcome==RidgeImpactOutcome.ZeroHull &&
                Actor(building,0,pair.Base).Health==1,"A prepared zero was lost or became lethal");
            Console.WriteLine("PASS staged prepared zero reused, 1 HP building survives");
            ImpactCredit(true);
            ImpactCredit(false);
            var people=MatchFixtures.People(4);
            foreach(int s in new[]{0,2,3})
            {
                var v=people[s];
                int truce=s==0 ? 1<<2 : s==2 ? 1<<0 : 0;
                people[s]=new RidgeParticipant(s,s==3 ? 2 : v.Team,v.Faction,v.Controller,v.Bank,truce);
            }
            var roster=new RidgeRoster(people);
            foreach(var rules in new[]{prior,district})
            {
                var multi=new Duel(new RidgeDeployment(roster,RidgeMap.Reference,MatchFixtures.Rules(roster.Count)),
                    combatRules:rules);
                CommitRoster(multi);
                int observer=multi.StageRosterGun(2,0);
                multi.WreckPilot(observer);
            }
            Console.WriteLine("PASS staged full wreck pool, Original retires oldest, District preserves third-seat sites and retires hidden only");
        }
    }
}
