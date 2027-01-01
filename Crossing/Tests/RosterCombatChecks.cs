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
            => StageRosterGun(seat,(RidgeLayout.OriginX+offset,layout.MainY+lateral),automatic);

        internal int StageRosterGun(int seat,(int X,int Y) point,bool automatic=false)
        {
            using var edit=new Scenario.Edit(this);
            var gun=RidgeAdd(seat,Hull.Patrol,point);
            gun.Fire=automatic ? FirePolicy.Free : FirePolicy.Hold;
            InvalidateDerived();
            return gun.Id;
        }

        internal (int X,int Y) RosterGuardLane(int shooter,int victim,(int X,int Y) goal,
            params (int X,int Y)[] remainder)
        {
            var map=CurrentPassages;
            var side=sides[victim];
            var shape=Scale.For(side,Hull.Patrol);
            var plate=Scale.FlightPlate(side,Hull.Patrol,false,false)!;
            if(!RidgeMountGeometry.TryPatrol(Scale,sides[shooter],out var mount))
                throw new InvalidOperationException("Missing roster Guard mount.");
            int bearing=FlightBearing(1000,0);
            // Use surveyed deck centres and nearby dry ground. A point visible
            // in plan view can still send a round past the fitted hull.
            foreach(int span in Enumerable.Range(0,map.PublicCount).Where(map.Open))
            {
                foreach(int shift in new[]{0,-6000,6000,-12000,12000})
                foreach(int lateral in new[]{0,-1200,1200,-4800,4800})
                {
                    int x=map.SpanX(span)+shift,y=map.SpanY(span)+lateral;
                    var target=(X:x+goal.X,Y:y+goal.Y);
                    if(!OpenProjectStand(Hull.Patrol,x,y) ||
                        !OpenProjectStand(Hull.Patrol,target.X,target.Y) ||
                        remainder.Any(p=>!OpenProjectStand(Hull.Patrol,x+p.X,y+p.Y))) continue;
                    if(!map.Visible(x,y,target.X,target.Y) ||
                        remainder.Any(p=>!map.Visible(x,y,x+p.X,y+p.Y) &&
                            !map.Visible(x+p.X,y+p.Y,target.X,target.Y))) continue;
                    int floor=map.SupportGrade(target.X,target.Y);
                    var aim=new RidgeFlightSweep.Segment(x,y,map.SupportGrade(x,y),target.X,target.Y,floor+shape.Height/2);
                    if(!mount.TryAim(aim,1000,0,out var bore) ||
                        !RidgeFlightPath.TryGuard(map,x,y,Config.Reach(Hull.Patrol),GuardSpeedMmPerSecond,bore,out var flight))
                        continue;
                    var body=new RidgeBody(new RidgeSite(0,victim,Hull.Patrol,target.X,target.Y,
                        shape.HalfX,shape.HalfY,bearing,Scale));
                    var pose=plate.Measure(map,target.X,target.Y,bearing);
                    if(!RidgeFlightSweep.Actor(flight.Ray,body,0,0,floor,floor,shape.Height,out var contact,
                            plate:plate,grade:pose)) continue;
                    if(RidgeFlightSweep.Terrain(flight.Ray,map,out var ground)==RidgeFlightSweep.TerrainResult.Unsupported ||
                        ground.Found && ground.Time<=contact.Time) continue;
                    return (x,y);
                }
            }
            throw new InvalidOperationException("No surveyed roster Guard lane reaches the intended fitted hull.");
        }

        internal (int X,int Y) RosterRelationsFriend(int shooter,int ally,(int X,int Y) origin,int step,int side)
        {
            const Hull kind=Hull.Patrol;
            int target=origin.X+2*step,neutral=origin.X-step;
            long targetDistance=RidgeSpan(origin.X,origin.Y,target,origin.Y);
            // The closer ally must be independently visible and stay outside
            // the downrange projectile corridor. A terrain ray alone cannot
            // establish the actual disclosure of its fitted hull.
            foreach(int dx in new[]{step,step/2,4*step/3})
            foreach(int dy in new[]{side,-side,2*side,-2*side})
            {
                int x=origin.X+dx,y=origin.Y+dy;
                if(RidgeSpan(origin.X,origin.Y,x,y)>=targetDistance || !OpenProjectStand(kind,x,y) ||
                    TargetOverlap(kind,x,y,kind,target,origin.Y,Scale) ||
                    TargetOverlap(kind,x,y,kind,neutral,origin.Y,Scale)) continue;
                var probe=new Unit(0,ally,kind,x,y,sides[ally]) { FaceX=1000 };
                if(Detect(shooter,probe,remember:false)) return (x,y);
            }
            throw new InvalidOperationException("No visible protected ally stand beside the roster Guard lane.");
        }

        // Adverse control only. Current matches set treaties at deployment.
        // On a disposable fork make an already accepted target neutral, while
        // preserving its live ID, visibility, position and physical obstruction.
        internal void StageFieldTruce(int a,int b)
        {
            using var edit=new Scenario.Edit(this);
            var people=Enumerable.Range(0,SeatCount).Select(i=>Participants[i]).ToArray();
            foreach(int i in new[]{a,b})
            {
                var p=people[i];
                people[i]=new RidgeParticipant(i,p.Team,p.Faction,p.Controller,
                    p.Neutral | (1<<(i==a ? b : a)),p.Sight,p.Control);
            }
            Participants=new RidgeRoster(people);
            InvalidateDerived();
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
        private const string DislodgePaired="roster-combat-dislodge-paired";
        private const string DislodgeRoster="roster-combat-dislodge-roster";
        private const string SweepPaired="roster-combat-sweep-paired";
        private const string SweepRoster="roster-combat-sweep-roster";
        private const string Escort="roster-combat-escort-relations";
        private const string Focus="roster-combat-focus";
        private const string RelationsScan="roster-combat-relations-scan";
        private const string RelationsIndexed="roster-combat-relations-indexed";
        private const string Crossfire="roster-combat-crossfire";
        private const string HqLoss="roster-combat-hq-loss";
        private const string PendingShot="roster-combat-pending-shot";
        private const string WithdrawalControl="roster-combat-withdrawal-control";
        private const string WithdrawalTruce="roster-combat-withdrawal-truce";
        private const string Elimination="roster-combat-elimination";
        private const string MutualDestruction="roster-combat-mutual-destruction";

        internal static readonly string[] RosterCombatSituations=
            {DislodgePaired,DislodgeRoster,SweepPaired,SweepRoster,Escort,Focus,RelationsScan,RelationsIndexed,Crossfire,
                WithdrawalControl,WithdrawalTruce,HqLoss,PendingShot,Elimination,MutualDestruction};

        internal sealed record RosterCombatInputs(string Id,int Actors,int Operator,int Target,int Alternative=0,int Other=0,
            int DoorX=0,int DoorY=0);

        internal static void RosterCombat() => Checks.RunFamilies("ROSTER_COMBAT");

        internal static System.Collections.Generic.IEnumerable<Checks.Family> RosterCombatFamilies()
        {
            yield return Checks.Family.Probe(() => FieldRelations(FieldOp.Dislodge),"FieldRelations.Dislodge");
            yield return Checks.Family.Probe(() => FieldRelations(FieldOp.Sweep),"FieldRelations.Sweep");
            yield return Checks.Family.Probe(EscortRelations);
            yield return Checks.Family.Probe(RosterFocus);
            yield return Checks.Family.Probe(() => { RosterRelations(false); RosterRelations(true); },"RosterRelations");
            yield return Checks.Family.Probe(RosterCrossfire);
            yield return Checks.Family.Probe(RosterTruceWithdrawal,"RosterTruce.Withdrawal");
            yield return Checks.Family.Probe(RosterTruceHqLoss,"RosterTruce.HqLoss");
            yield return Checks.Family.Probe(RosterTrucePendingShot,"RosterTruce.PendingShot");
            yield return Checks.Family.Probe(RosterElimination);
            yield return Checks.Family.Probe(RosterMutualDestruction);
        }

        internal static (Duel Game,RosterCombatInputs Inputs) AuthorRosterCombat(string id) => id switch
        {
            DislodgePaired => PrepareFieldCombat(Side.Custodians,mixed:false,id:DislodgePaired),
            DislodgeRoster => PrepareFieldCombat(Side.Custodians,mixed:true,id:DislodgeRoster),
            SweepPaired => PrepareFieldCombat(Side.FarShore,mixed:false,id:SweepPaired),
            SweepRoster => PrepareFieldCombat(Side.FarShore,mixed:true,id:SweepRoster),
            Escort => PrepareEscortRelations(),
            Focus => PrepareRosterFocus(),
            RelationsScan => PrepareRosterRelations(indexed:false),
            RelationsIndexed => PrepareRosterRelations(indexed:true),
            Crossfire => PrepareRosterCrossfire(),
            HqLoss => PrepareRosterTruce(HqLoss),
            PendingShot => PrepareRosterTruce(PendingShot),
            WithdrawalControl or WithdrawalTruce => PrepareRosterWithdrawal(id),
            Elimination => PrepareRosterElimination(),
            MutualDestruction => PrepareRosterMutualDestruction(),
            _ => throw new ArgumentException("Unknown roster combat situation.",nameof(id)),
        };

        private static Duel OpenRosterCombat(RidgeRoster roster,bool watch=false)
        {
            var survey=Scenario.Situation.Proposals(RidgeMap.Reference.ForRoster(roster));
            var game=new Duel(new RidgeDeployment(roster,survey,MatchFixtures.Rules(roster.Count)));
            Scenario.Record(game,watch:watch);
            CommitRoster(game);
            return game;
        }

        private static (Duel Game,RosterCombatInputs Inputs) CombatCut(Duel game,string id,int actor,int target,
            int alternative=0,int other=0,(int X,int Y) door=default) =>
            (game,new RosterCombatInputs(id,game.ActorMembership.Field,actor,target,alternative,other,door.X,door.Y));

        internal static bool AtRosterCombatCut(Duel game,RosterCombatInputs inputs,string id)
        {
            if(id is WithdrawalControl or WithdrawalTruce)
                return inputs.Id==id && game.Tick==0 && !game.Solo && !game.StagedSource &&
                    !game.AllActiveSeatsReady && game.Winner==RidgeOutcome.Playing && game.ActiveMask==game.Participants.All &&
                    game.ActorMembership.Field==inputs.Actors && game.Config.Equals(MatchFixtures.Rules(4)) &&
                    game.Participants.SameAs(new RidgeRoster(id==WithdrawalTruce ? TrucePeople() : MatchFixtures.People(4))) &&
                    game.CanWatch==(id==WithdrawalTruce);
            if(inputs.Id!=id || game.Tick!=1 || game.Solo || !game.StagedSource || !game.AllActiveSeatsReady ||
                game.Winner!=RidgeOutcome.Playing || game.ActiveMask!=game.Participants.All ||
                game.SourceSeed!=0 || game.ActorMembership.Field!=inputs.Actors || game.GuardRoundsForCheck()!=0 ||
                inputs.Operator==inputs.Target) return false;
            bool Has(int seat,int actor,Hull kind) =>
                game.View(seat).ReportedContact(actor) is Contact c && c.Seat==seat && c.Kind==kind;
            bool Roster(RidgeRoster expected) => game.Participants.SameAs(expected) &&
                game.Config.Equals(MatchFixtures.Rules(expected.Count));
            bool RelationsContacts()
            {
                var view=game.View(0);
                return view.ReportedContact(inputs.Operator)?.Fire==FirePolicy.Free &&
                    view.ReportedContact(inputs.Alternative)?.Seat==1 &&
                    view.ReportedContact(inputs.Other)?.Seat==2 &&
                    view.ReportedContact(inputs.Target)?.Seat==3;
            }
            bool FieldDoor(Hull actor) => Has(0,inputs.Operator,actor) &&
                game.View(0).ReportedContact(inputs.Target) is Contact depot && depot.Seat==0 && depot.Kind==Hull.Depot &&
                new RidgeSite(depot).Exit(0)==(inputs.DoorX,inputs.DoorY);
            bool WeakenedBase(int seat,int actor) =>
                game.View(seat).ReportedContact(actor) is Contact hq && hq.Seat==seat && hq.Kind==Hull.Base && hq.Health==1;
            return id switch
            {
                DislodgePaired => Roster(RidgeRoster.Pair(Side.Custodians,Side.FarShore,false)) && FieldDoor(Hull.Bailiff),
                DislodgeRoster => Roster(FieldRoster(Side.Custodians)) && game.CanWatch && FieldDoor(Hull.Bailiff),
                SweepPaired => Roster(RidgeRoster.Pair(Side.FarShore,Side.Custodians,false)) && FieldDoor(Hull.Eccentric),
                SweepRoster => Roster(FieldRoster(Side.FarShore)) && game.CanWatch && FieldDoor(Hull.Eccentric),
                Escort => Roster(FieldRoster(Side.Custodians)) && AtEscortRelationsCut(game,inputs),
                Focus => Roster(new RidgeRoster(MatchFixtures.People(4))) && game.CanWatch &&
                    Has(3,inputs.Operator,Hull.Patrol) && Has(0,inputs.Target,Hull.Patrol) && Has(2,inputs.Alternative,Hull.Patrol),
                RelationsScan or RelationsIndexed => Roster(CombatRelationsRoster()) &&
                    (inputs.Actors>=Duel.IndexedRoster)==(id==RelationsIndexed) &&
                    Has(0,inputs.Operator,Hull.Patrol) && Has(3,inputs.Target,Hull.Patrol) &&
                    Has(1,inputs.Alternative,Hull.Patrol) && Has(2,inputs.Other,Hull.Patrol) &&
                    RelationsContacts(),
                Crossfire => Roster(CrossfireRoster()) && Has(0,inputs.Operator,Hull.Patrol) &&
                    Has(2,inputs.Target,Hull.Patrol) && Has(1,inputs.Alternative,Hull.Worker),
                HqLoss => Roster(new RidgeRoster(TrucePeople()[..3])) && Has(1,inputs.Operator,Hull.Heavy) &&
                    game.View(2).ReportedContact(inputs.Target) is Contact hq && hq.Seat==2 &&
                    hq.Kind==Hull.Base && hq.Health==1,
                PendingShot => Roster(new RidgeRoster(TrucePeople()[..3])) &&
                    Has(2,inputs.Operator,Hull.Patrol) && Has(1,inputs.Target,Hull.Patrol),
                Elimination => Roster(new RidgeRoster(MatchFixtures.People(4))) &&
                    Has(3,inputs.Operator,Hull.Heavy) && WeakenedBase(2,inputs.Target),
                MutualDestruction => Roster(new RidgeRoster(MatchFixtures.People(4))) && game.CanWatch &&
                    Has(0,inputs.Operator,Hull.Heavy) && WeakenedBase(1,inputs.Target),
                _ => false,
            };
        }

        private static RidgeRoster FieldRoster(Side faction)
        {
            const int owner=0,neutral=2;
            var rows=MatchFixtures.People(4,teamSize:2,sight:true,control:true);
            foreach(int i in new[]{owner,neutral})
            {
                var p=rows[i];
                rows[i]=new RidgeParticipant(i,p.Team,i==owner ? faction : p.Faction,
                    p.Controller,1<<(i==owner ? neutral : owner),p.Sight,p.Control);
            }
            return new RidgeRoster(rows);
        }

        // Stage a door, a specialist and a blocker after real deployment.
        // Reuse the exact exit for every seat so geometry or a missing contact
        // cannot disguise a relation bug. Keep the ordinary 1v1 as a control.
        private static (Duel Game,RosterCombatInputs Inputs) PrepareFieldCombat(Side faction,bool mixed,string id)
        {
            const int owner=0;
            var roster=FieldRoster(faction);
            Duel game;
            if(mixed)
                game=OpenRosterCombat(roster,watch:true);
            else
            {
                var survey=Scenario.Situation.Proposals(RidgeMap.Reference);
                game=new Duel(Arena.Ridge,faction,RidgeSeats.OtherFaction(faction),survey:survey);
                Scenario.Record(game);
                CommitRoster(game);
            }
            var point=CivicGround(game.View(owner),22000,18000,(Hull.Depot,0,0));
            int post=game.StageLandmarkActor(owner,Hull.Depot,point.X,point.Y);
            var exit=new RidgeSite(Actor(game,owner,post)).Exit(0);
            int actor=game.CivicFixture(owner,faction==Side.Custodians ? Hull.Bailiff : Hull.Eccentric,
                exit.X+Math.Sign(exit.X-point.X)*1800,exit.Y+4000);
            return CombatCut(game,id,actor,post,door:exit);
        }

        private static void FieldRelations(FieldOp operation)
        {
            const int owner=0,ally=1,neutral=2,rival=3;
            bool civic=operation==FieldOp.Dislodge;
            var (pair,control)=Scenario.Situation.Load<RosterCombatInputs>(civic ? DislodgePaired : SweepPaired,startGameplay:false);
            int blocker=pair.CivicFixture(1,Hull.Worker,control.DoorX,control.DoorY);
            int pairedTargetSeat=Actor(pair,1,blocker).Seat;
            using(Scenario.TimedGameplay(pair,"paired-hostile"))
            {
                CivicAction(pair,owner,control.Operator,operation,blocker);
                Advance(pair,civic ? pair.Config.CaptureTicks : 1);
                Require(civic ? Actor(pair,1,blocker).State==Work.Move :
                    pair.View(owner).Events.Any(e=>e.Source==control.Operator && e.Target==blocker && e.Damage>0),
                    $"Ordinary hostile {operation} failed");
                Scenario.ObserveOutcome("paired-hostile",new
                {
                    Operation=operation.ToString(),TargetSeat=pairedTargetSeat,
                    Dislodged=civic && Actor(pair,1,blocker).State==Work.Move,
                    SweepHits=civic ? 0 : pair.View(owner).Events.Count(e=>e.Source==control.Operator && e.Target==blocker && e.Damage>0)
                });
            }

            // The paired and roster controls have the same deposit survey.
            // Each restore must validate that survey and rebuild its own occupied world.
            var ground=pair.CheckpointTerrain.DepositGround();
            var (game,field)=Scenario.Situation.Load<RosterCombatInputs>(civic ? DislodgeRoster : SweepRoster,
                startGameplay:false,openingTerrain:ground);
            int operatorId=field.Operator;
            // Replay the live issued order and its unauthorized counterpart.
            // Isolated refusal controls share the same pre-target snapshot.
            var opening=game.SaveState();
            foreach(int seat in new[]{owner,ally,neutral,rival})
            {
                bool legal=seat==rival;
                var d=legal ? game : Duel.RestoreState(opening,game.Scale,ground);
                int id=d.CivicFixture(seat,Hull.Worker,field.DoorX,field.DoorY,1);
                var view=legal ? ShelterPacket(d,owner) : d.View(owner);
                var actor=view.ReportedContact(operatorId)!;
                var order=new Directive(Maneuver.Operate,operatorId,(int)operation,id);
                var live=new RuleQuery(d,owner);
                string why=RidgeActions.Need(view,actor,order);
                string authority=RidgeActions.Need(live,live.Contact(operatorId)!,order);
                bool offered=RidgeActions.Targets(view,actor,operation).Any(c=>c.Id==id);
                var shared=d.View(ally);
                Require(view.ReportedContact(id)?.Seat==seat && d.Controls(ally,owner) &&
                    shared.ReportedContact(operatorId) is Contact loan &&
                    RidgeActions.Need(shared,loan,order)!="","A control grant offered a field operation");
                using var trace=legal ? d.Recording??Scenario.Record(d,watch:true) : null;
                byte[] before=d.SaveState();
                if(legal)
                {
                    var spectator=new RidgeWatch(d).Observe(RidgeWatch.All);
                    Require(RidgeActions.Need(spectator,spectator.ReportedContact(operatorId)!,order)!="",
                        "The all-seat observer could order an operation");
                }
                string branch=$"field-admission-seat-{seat}";
                (byte[] Evidence,int Commands) Admit()
                {
                    using var timing=Scenario.TimedGameplay(d,branch);
                    Require(!d.Apply(ally,order,out var denied) && denied.Stage==RidgeOrderStage.Refused &&
                        denied.Reason==RidgeReason.Unavailable && denied.Actor==0 && before.SequenceEqual(d.SaveState()),
                        "A tactical grant permitted a field operation or disclosed private state");
                    bool accepted=d.Apply(owner,order,out var result);
                    Require((why=="")==legal && authority==why && offered==legal && accepted==legal &&
                        (result.Stage==RidgeOrderStage.Accepted)==legal &&
                        (legal || result.Stage==RidgeOrderStage.Refused && before.SequenceEqual(d.SaveState())),
                        $"{operation} vs seat {seat}, preview '{why}', live '{authority}', listed {offered}, host {result.Stage}");
                    Scenario.ObserveOutcome(branch,new
                    {
                        Operation=operation.ToString(),Owner=view.Seat,TargetSeat=view.ReportedContact(id)!.Seat,
                        Controller=shared.Seat,Offered=offered,Accepted=accepted,
                        Stage=result.Stage.ToString(),ControllerStage=denied.Stage.ToString()
                    });
                    return (System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
                    {
                        why,authority,offered,accepted,Denied=FieldReceipt(denied),Result=FieldReceipt(result)
                    }),2);
                }
                if(trace==null)
                    Scenario.Situation.CompareDirect(field.Id,field,d,branch,Admit,validEndReport:true);
                else
                {
                    Admit();
                    CheckFieldCompletion(d,trace,view,order,before,ally,field);
                }
            }
            Console.WriteLine($"PASS {operation} relations, controller authority, changed target and replay");
        }

        private static object FieldReceipt(RidgeOrderResult result) => new
        {
            result.Tick,result.Seat,result.Unit,result.Stage,result.Reason,result.Ticket,
            result.Alloy,result.Rare,result.Actor,result.Pending
        };

        private static void CheckFieldCompletion(Duel d,MatchRecording trace,DuelView view,
            Directive order,byte[] before,int ally,RosterCombatInputs field)
        {
            int owner=view.Seat,operatorId=order.Unit,id=order.Y;
            var actor=view.ReportedContact(operatorId)!;
            var target=view.ReportedContact(id)!;
            int rival=target.Seat;
            var operation=(FieldOp)order.X;
            bool civic=operation==FieldOp.Dislodge;
            Require(RidgeActions.Need(d.View(owner),actor,order)!="",
                "A stale pre-order actor could start a second operation");
            var ground=d.CheckpointTerrain.DepositGround();
            var cut=Duel.RestoreState(before,d.Scale,ground);
            int hidden=Own(cut,rival,Hull.Base).Id;
            var absent=new Directive(Maneuver.Operate,operatorId,(int)operation,hidden);
            var missing=new Directive(Maneuver.Operate,operatorId,(int)operation,int.MaxValue);
            Scenario.Situation.CompareDirect(field.Id,field,cut,"hidden-and-stale-target",() =>
            {
                using var timed=Scenario.TimedGameplay(cut,"hidden-and-stale-target");
                string hiddenNeed=RidgeActions.Need(view,actor,absent), missingNeed=RidgeActions.Need(view,actor,missing);
                RidgeOrderResult left=default,right=default,surrender=default,oldOwner=default,oldRival=default;
                Require(view.ReportedContact(hidden)==null && hiddenNeed==missingNeed &&
                    !cut.Apply(owner,absent,out left) && !cut.Apply(owner,missing,out right) && left.Equals(right),
                    "A hidden and nonexistent target returned different information");
                Require(cut.Apply(rival,new Directive(Maneuver.Concede),out surrender) && !cut.InPlay(rival) &&
                    !cut.Apply(owner,order,out oldOwner) && !cut.Apply(rival,order,out oldRival),
                    "Stale target accepted after withdrawal");
                return (System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
                {
                    hiddenNeed,missingNeed,Hidden=FieldReceipt(left),Missing=FieldReceipt(right),
                    Surrender=FieldReceipt(surrender),OldOwner=FieldReceipt(oldOwner),OldRival=FieldReceipt(oldRival)
                }),5);
            },validEndReport:true);
            var withdrawn=Duel.RestoreState(before,d.Scale,ground);
            var march=new Directive(Maneuver.March,operatorId,actor.X,actor.Y);
            Scenario.Situation.CompareDirect(field.Id,field,withdrawn,"controller-withdrawal",() =>
            {
                using var timed=Scenario.TimedGameplay(withdrawn,"controller-withdrawal");
                RidgeOrderResult first=default,surrender=default,staleMarch=default,staleOperation=default;
                Require(withdrawn.Apply(ally,march,out first) &&
                    withdrawn.Apply(ally,new Directive(Maneuver.Concede),out surrender) &&
                    !withdrawn.Controls(ally,owner) && !withdrawn.Apply(ally,march,out staleMarch) &&
                    !withdrawn.Apply(ally,order,out staleOperation),"A revoked controller retained authority");
                return (System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
                {
                    March=FieldReceipt(first),Surrender=FieldReceipt(surrender),
                    StaleMarch=FieldReceipt(staleMarch),StaleOperation=FieldReceipt(staleOperation)
                }),4);
            },validEndReport:true);

            if(civic)
                using(Scenario.TimedGameplay(d,"field-pending"))
                    Advance(d,d.Config.CaptureTicks-1);
            var pending=trace.Capture().Timeline;
            var changed=pending.Open(pending.At(d.Tick),ground).VerifiedGame;
            Scenario.Situation.CompareDirect(field.Id,field,changed,"newly-neutral",() =>
            {
                changed.StageFieldTruce(owner,rival);
                using var timed=Scenario.TimedGameplay(changed,"newly-neutral");
                int tick=changed.Tick;
                changed.Step();
                var truce=changed.View(owner);
                Require(!truce.Hostile(rival) && truce.ReportedContact(id) is Contact intact &&
                    intact.Seat==rival && intact.Health==target.Health && (intact.X,intact.Y)==(target.X,target.Y) &&
                    truce.Stock==view.Stock && truce.Events.All(e=>e.Source!=operatorId) &&
                    (!civic || truce.ReportedContact(operatorId)!.Detail.Mode==FieldOp.None),
                    $"{operation} completed against a newly neutral target");
                Scenario.ObserveOutcome("newly-neutral",new
                {
                    Operation=operation.ToString(),Owner=truce.Seat,Rival=truce.ReportedContact(id)!.Seat,
                    Hostile=truce.Hostile(rival),HullLoss=target.Health-truce.ReportedContact(id)!.Health,
                    Effects=truce.Events.Count(e=>e.Source==operatorId)
                });
                return (BitConverter.GetBytes(changed.Tick-tick),0);
            },validEndReport:true);
            using(Scenario.TimedGameplay(d,"field-completion"))
            {
                d.Step();
                var after=d.View(owner);
                Require(civic ? after.ReportedContact(id)==null &&
                    after.Units.Any(c=>c.Seat==owner && c.Crew.Lineage==id && c.Id!=id) &&
                    after.Stock==view.Stock-RidgeGrid.CaptureCost(view.Config.Price(Hull.Worker),view.Config)
                    : after.Events.Any(e=>e.Source==operatorId && e.Target==id && e.Damage>0),
                    $"{operation} did not affect a legal enemy");
            }
            using var verification=Scenario.TimingVerification();
            var replay=RecordedMatch.Read(trace.Capture().Encode(),d.Scale,out var verified,openingTerrain:ground);
            Scenario.VerifyHistory(replay,null,verified);
            var atEnd=replay.Timeline.Open(replay.Timeline.At(d.Tick),verified);
            Require(d.SaveState().SequenceEqual(atEnd.VerifiedGame.SaveState()),
                $"{operation} vs seat {rival} changed on replay");
            Scenario.ObserveOutcome("field-replay",new
            {
                Operation=operation.ToString(),Owner=owner,Rival=rival,LiveTick=d.Tick,ReplayTick=atEnd.VerifiedGame.Tick
            });
        }

        private static ((int X,int Y) Guard,(int X,int Y) Worker,(int X,int Y) Ally,
            (int X,int Y) Neutral,(int X,int Y) Enemy) EscortPositions(int x,int y) =>
            ((x-4000,y),(x-1400,y),(x+2300,y),(x+4800,y),(x,y-2600));

        private static bool AtEscortRelationsCut(Duel game,RosterCombatInputs inputs)
        {
            var view=game.View(0);
            var poses=EscortPositions(inputs.DoorX,inputs.DoorY);
            return view.ReportedContact(inputs.Operator) is Contact guard && guard.Seat==0 &&
                guard.Kind==Hull.Patrol && guard.EscortId<=0 && (guard.X,guard.Y)==poses.Guard &&
                view.ReportedContact(inputs.Target) is Contact worker && worker.Seat==0 &&
                worker.Kind==Hull.Worker && (worker.X,worker.Y)==poses.Worker &&
                view.Layout.FireLine(guard.X,guard.Y,worker.X,worker.Y);
        }

        private static (Duel Game,RosterCombatInputs Inputs) PrepareEscortRelations()
        {
            var game=OpenRosterCombat(FieldRoster(Side.Custodians));
            var map=game.View(0).Layout;
            foreach(int span in Enumerable.Range(0,map.PublicCount).Where(map.Open))
            foreach(int dx in new[]{0,-12000,12000,-24000,24000,-36000,36000})
            foreach(int dy in new[]{0,4800,-4800,9600,-9600})
            {
                int x=map.SpanX(span)+dx,y=map.SpanY(span)+dy;
                var poses=EscortPositions(x,y);
                var patrols=new[]{poses.Guard,poses.Ally,poses.Neutral,poses.Enemy};
                bool Clear((int X,int Y) a,(int X,int Y) b) => map.FireLine(a.X,a.Y,b.X,b.Y);
                if(!game.OpenProjectStand(Hull.Worker,poses.Worker.X,poses.Worker.Y) ||
                    !Clear(poses.Guard,poses.Worker) || !Clear(poses.Guard,poses.Ally) ||
                    !Clear(poses.Guard,poses.Neutral) || !Clear(poses.Guard,poses.Enemy) ||
                    !Clear(poses.Enemy,poses.Worker) ||
                    patrols.Any(p=>!game.OpenProjectStand(Hull.Patrol,p.X,p.Y) ||
                        Duel.TargetOverlap(Hull.Patrol,p.X,p.Y,Hull.Worker,poses.Worker.X,poses.Worker.Y,game.Scale)) ||
                    patrols.Where((p,i)=>patrols.Take(i).Any(q=>
                        Duel.TargetOverlap(Hull.Patrol,p.X,p.Y,Hull.Patrol,q.X,q.Y,game.Scale))).Any()) continue;
                int guard=game.StageRosterGun(0,poses.Guard);
                int worker=game.StageCrossingActor(0,Hull.Worker,poses.Worker.X,poses.Worker.Y);
                return CombatCut(game,Escort,guard,worker,door:(x,y));
            }
            throw new InvalidOperationException("No surveyed stand supports the full escort encounter.");
        }

        // A stale Unsafe explanation must not call a visible ally or neutral
        // an enemy, even when it is the only armed contact in range.
        private static void EscortRelations()
        {
            var (game,input)=Scenario.Situation.Load<RosterCombatInputs>(Escort);
            int guard=input.Operator,worker=input.Target;
            var poses=EscortPositions(input.DoorX,input.DoorY);
            Order(game,0,Maneuver.Escort,guard,worker);
            int close=game.StageRosterGun(1,poses.Ally);
            int neutral=game.StageRosterGun(2,poses.Neutral);
            var view=ShelterPacket(game,0);
            var patrol=view.ReportedContact(guard)!;
            patrol.Standby=Standby.Unsafe;
            Require(view.ReportedContact(close)!=null && view.ReportedContact(neutral)!=null,
                "The escort packet omitted a protected armed contact");
            string status=RidgeStanding.Support(view,patrol).Status;
            Require(status==$"Escort #{worker} · route unverified",
                $"Friendly or neutral troops changed the escort cue to '{status}'");
            int enemy=game.StageRosterGun(3,poses.Enemy);
            game.Step();
            CheckSupport(game,0,guard,$"Escort #{worker} · armed enemy nearby");
            Order(game,3,Maneuver.Attack,enemy,worker);
            game.Step();
            CheckSupport(game,0,guard,$"Escort #{worker} · enemy aiming");
            Scenario.ObserveOutcome("escort-threats",new
            {
                Viewer=view.Seat,Ally=view.ReportedContact(close)!.Seat,Neutral=view.ReportedContact(neutral)!.Seat,
                AllyHostile=view.Hostile(1),NeutralHostile=view.Hostile(2),Enemy=Actor(game,3,enemy).Seat,
                EnemyHostile=game.View(0).Hostile(3),Guard=guard,Worker=worker,
                AimingAt=ShelterPacket(game,0).ReportedContact(enemy)!.FiringAt
            });
            Console.WriteLine("PASS escort cues distinguish hostile, neutral and allied weapons");
        }

        private static RidgeParticipant[] TrucePeople()
        {
            var rows=MatchFixtures.People(4);
            for(int i=0;i<3;i++)
            {
                var p=rows[i];
                rows[i]=new RidgeParticipant(i,p.Team,p.Faction,p.Controller,
                    neutral:i==0 ? (1<<1)|(1<<2) : 1<<0);
            }
            return rows;
        }

        private static (Duel Game,RosterCombatInputs Inputs) PrepareRosterWithdrawal(string id)
        {
            var roster=new RidgeRoster(MatchFixtures.People(4));
            var survey=Scenario.Situation.Proposals(RidgeMap.Reference.ForRoster(roster));
            var deployment=new RidgeDeployment(roster,survey,MatchFixtures.Rules(roster.Count));
            if(id==WithdrawalControl) return CombatCut(new Duel(deployment),id,0,0);

            // Reuse the unchanged host-authorized sites for the alternative
            // relationship graph. Both saved openings stop before Ready.
            var sites=Enumerable.Range(0,roster.Count).Select(i=>deployment[i]).ToArray();
            var game=new Duel(RidgeDeployment.Restore(new RidgeRoster(TrucePeople()),deployment.Map,deployment.Config,sites));
            Scenario.Record(game,1,1,watch:true);
            return CombatCut(game,id,0,0);
        }

        // Teams and grantees are not interchangeable with opponents. The
        // full relation graph belongs only to the authority and its save.
        private static void RosterTruceWithdrawal()
        {
            var rows=TrucePeople();
            var neutral=rows[..2];
            var first=neutral[0];
            neutral[0]=new RidgeParticipant(0,first.Team,first.Faction,first.Controller,neutral:1<<1);
            bool refused=false;
            try { _=new RidgeRoster(neutral); }
            catch(ArgumentException e) when(e.Message.Contains("hostile pair")) { refused=true; }
            Require(refused,"Two neutral teams entered a competitive match");

            var (controls,_)=Scenario.Situation.Load<RosterCombatInputs>(WithdrawalControl,startGameplay:false);
            var (game,_)=Scenario.Situation.Load<RosterCombatInputs>(WithdrawalTruce,startGameplay:false);
            Require(SeatPacket(game.View(3)).SequenceEqual(SeatPacket(controls.View(3))),
                "A private truce altered another seat's opening packet");
            using var history=game.Recording!;
            Scenario.StartTimedGameplay(game);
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
            Scenario.ObserveOutcome("last-hostile-withdrawal",new
            {
                game.ActiveMask,Finish=game.Outcome.Finish.ToString(),game.View(0).DeadPosition,
                SeekBefore=before,ReplayInputs=replay.InputCount
            });
            Console.WriteLine("PASS private truce, last hostile withdrawal, neutral draw and replay seek");
        }

        private static (Duel Game,RosterCombatInputs Inputs) PrepareRosterTruce(string id)
        {
            var game=OpenRosterCombat(new RidgeRoster(TrucePeople()[..3]));
            if(id==HqLoss)
            {
                var shot=game.StageRosterSiege(1,2,Hull.Heavy);
                return CombatCut(game,id,shot.Gun,shot.Base);
            }
            int distance=game.Config.Reach(Hull.Patrol)/2;
            var lane=game.RosterGuardLane(2,1,(distance,0));
            int gun=game.StageRosterGun(2,lane);
            int victim=game.StageRosterGun(1,(lane.X+distance,lane.Y));
            return CombatCut(game,id,gun,victim);
        }

        private static void RosterTruceHqLoss()
        {
            // Destroy the last hostile HQ. Its defenders can launch on
            // the casualty tick. Those rounds must resolve before a draw.
            var (fallen,input)=Scenario.Situation.Load<RosterCombatInputs>(HqLoss);
            var siege=(Gun:input.Operator,Base:input.Target);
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
            Scenario.ObserveOutcome("last-hostile-hq",new
            {
                fallen.ActiveMask,Finish=fallen.Outcome.Finish.ToString(),fallen.View(0).DeadPosition,
                DefendingShots=returning,PendingShots=fallen.GuardRoundsForCheck()
            });
            Console.WriteLine($"PASS last hostile HQ, {returning} defending shots and neutral draw");
        }

        private static void RosterTrucePendingShot()
        {
            // Deliberately stage a Guard in range. The last enemy withdraws
            // while its round is still live. The hit must precede settlement.
            var (pending,input)=Scenario.Situation.Load<RosterCombatInputs>(PendingShot,startGameplay:false);
            var concede=new Directive(Maneuver.Concede);
            int gun=input.Operator,victim=input.Target;
            int hp=Actor(pending,1,victim).Health;
            using(Scenario.TimedGameplay(pending,"launch-and-withdrawal"))
            {
                Order(pending,2,Maneuver.Attack,gun,victim);
                pending.Step();
                Require(pending.Apply(2,concede) && pending.Winner==RidgeOutcome.Playing &&
                    pending.GuardRoundsForCheck()==1,"A withdrawal cancelled an outstanding shot");
                Scenario.ObserveOutcome("withdrawal-with-live-shot",new
                {
                    pending.ActiveMask,Finish=pending.Outcome.Finish.ToString(),PendingShots=pending.GuardRoundsForCheck()
                });
            }
            using(Scenario.TimingVerification())
            {
                CheckResult(pending);
                RejectRecording(()=>Duel.RestoreState(pending.CorruptResult(RidgeOutcome.Draw,dead:true)),
                    "impasse before final impact");
            }
            var restored=Duel.RestoreState(pending.SaveState());
            using(Scenario.TimedGameplay(pending,"original-impact"))
                FinishGuard(pending,1);
            Scenario.Situation.CompareDirect(PendingShot,input,restored,"restored-impact",() =>
            {
                using var timed=Scenario.TimedGameplay(restored,"restored-impact");
                int tick=restored.Tick;
                FinishGuard(restored,1);
                return (BitConverter.GetBytes(restored.Tick-tick),0);
            },validEndReport:true);
            Require(pending.Winner==RidgeOutcome.Draw && pending.View(1).DeadPosition,
                "The survivors did not draw after the retired Guard's round finished");
            Require(Actor(pending,1,victim).Health<hp,"The retired Guard's last round missed its intended hull");
            Require(pending.SaveState().SequenceEqual(restored.SaveState()),
                "The final shot or the subsequent draw changed across restore");
            using(Scenario.TimingVerification()) CheckResult(pending);
            Scenario.ObserveOutcome("restored-final-shot",new
            {
                pending.ActiveMask,Finish=pending.Outcome.Finish.ToString(),pending.View(1).DeadPosition,
                HullLoss=hp-Actor(pending,1,victim).Health,PendingShots=pending.GuardRoundsForCheck(),
                LiveTick=pending.Tick,RestoredTick=restored.Tick
            });
            Console.WriteLine("PASS final live shot, neutral draw and private packets across restore");
        }

        private static RidgeRoster CrossfireRoster()
        {
            var rows=MatchFixtures.People(3,teamSize:2);
            var p=rows[0];
            rows[0]=new RidgeParticipant(p.Id,p.Team,Side.FarShore,p.Controller);
            return new RidgeRoster(rows);
        }

        private static (Duel Game,RosterCombatInputs Inputs) PrepareRosterCrossfire()
        {
            // Preserve the GuardLane friendly obstruction geometry. This
            // time the intervening worker belongs to another participant.
            var game=OpenRosterCombat(CrossfireRoster());
            const int half=3500;
            int gun=game.SpanFixture(0,Hull.Patrol,0,-half);
            int ally=game.SpanFixture(1,Hull.Worker,0,0);
            int target=game.SpanFixture(2,Hull.Patrol,0,half);
            return CombatCut(game,Crossfire,gun,target,ally);
        }

        private static void RosterCrossfire()
        {
            var (game,input)=Scenario.Situation.Load<RosterCombatInputs>(Crossfire);
            int gun=input.Operator,ally=input.Alternative,target=input.Target;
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
            Scenario.ObserveOutcome("friendly-interception",new
            {
                Ally=Actor(game,1,ally).Seat,Target=Actor(game,2,target).Seat,hit.Damage,
                AllyLoss=before-Actor(game,1,ally).Health,TargetLoss=behind-Actor(game,2,target).Health,
                Actor(game,0,gun).Crew.Credits
            });
            Console.WriteLine("PASS allied attack refused and live crossfire intercepted by the ally");
        }

        private static (Duel Game,RosterCombatInputs Inputs) PrepareRosterFocus()
        {
            const int shooter=3, victim=0, witness=1, nearer=2;
            var game=OpenRosterCombat(new RidgeRoster(MatchFixtures.People(4)),watch:true);
            int step=game.Config.Reach(Hull.Patrol)/3;
            int behind=game.Config.Sight(Hull.Patrol)+step;
            var lane=game.RosterGuardLane(shooter,victim,(-2*step,0),(step,0),(-behind,0));
            int gun=game.StageRosterGun(shooter,lane);
            int close=game.StageRosterGun(nearer,(lane.X+step,lane.Y));
            int target=game.StageRosterGun(victim,(lane.X-2*step,lane.Y));
            // The witness sees the victim, while the firer is one step beyond sight.
            game.StageRosterGun(witness,(lane.X-behind,lane.Y));
            return CombatCut(game,Focus,gun,target,close);
        }

        private static void RosterFocus()
        {
            const int shooter=3, victim=0, witness=1, nearer=2;
            var (game,input)=Scenario.Situation.Load<RosterCombatInputs>(Focus);
            var watch=new RidgeWatch(game);
            int gun=input.Operator,target=input.Target,close=input.Alternative;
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
            foreach(var (channel,report) in new[]{("private-impact",game.View(witness)),("watch-impact",watch.Observe(witness))})
            {
                var hidden=report.Events.Single(e=>e.Tick==game.Tick && e.Target==target);
                Require(hidden.Source==-1 && hidden.LaunchSerial==0 && report.Events.All(e=>e.Source!=gun) &&
                    hidden.X==point.X && hidden.Y==point.Y &&
                    hidden.TX==point.X && hidden.TY==point.Y && hidden.Damage==hit.Damage &&
                    report.Units.All(c=>c.Id!=gun),"A redacted impact exposed its firer");
                Scenario.ObserveOutcome(channel,new
                {
                    report.Seat,hidden.Source,hidden.LaunchSerial,hidden.Target,hidden.Damage
                });
            }
            Scenario.ObserveOutcome("hostile-focused-impact",new
            {
                Shooter=view.Seat,Victim=victimView.Seat,Nearer=Actor(game,nearer,close).Seat,Target=point.Id,
                hit.Damage,HullLoss=hp-point.Health,NearerLoss=untouched-Actor(game,nearer,close).Health
            });
            Console.WriteLine("PASS explicit hostile target, actual impact and private source redaction");
        }

        private static RidgeRoster CombatRelationsRoster()
        {
            const int shooter=0, ally=1, neutral=2;
            var people=MatchFixtures.People(4);
            foreach(int seat in new[]{shooter,ally,neutral})
            {
                var p=people[seat];
                int truce=seat==shooter ? 1<<neutral : seat==neutral ? 1<<shooter : 0;
                people[seat]=new RidgeParticipant(seat,seat==ally ? shooter : p.Team,p.Faction,p.Controller,truce);
            }
            return new RidgeRoster(people);
        }

        private static (Duel Game,RosterCombatInputs Inputs) PrepareRosterRelations(bool indexed)
        {
            const int shooter=0, ally=1, neutral=2, enemy=3;
            var game=OpenRosterCombat(CombatRelationsRoster());
            int step=game.Config.Reach(Hull.Patrol)/3;
            int side=game.Scale.Gap(Hull.Patrol,Hull.Patrol);
            var lane=game.RosterGuardLane(shooter,enemy,(2*step,0),(step,side),(-step,0));
            int gun=game.StageRosterGun(shooter,lane,automatic:true);
            int friend=game.StageRosterGun(ally,game.RosterRelationsFriend(shooter,ally,lane,step,side));
            int bystander=game.StageRosterGun(neutral,(lane.X-step,lane.Y));
            int target=game.StageRosterGun(enemy,(lane.X+2*step,lane.Y));
            if(indexed) game.IndexRosterCombat();
            return CombatCut(game,indexed ? RelationsIndexed : RelationsScan,gun,target,friend,bystander);
        }

        private static void RosterRelations(bool indexed)
        {
            const int shooter=0, ally=1, neutral=2, enemy=3;
            string recipe=indexed ? RelationsIndexed : RelationsScan;
            var (game,input)=Scenario.Situation.Load<RosterCombatInputs>(recipe,startGameplay:false);
            using var timed=Scenario.TimedGameplay(game,recipe);
            int gun=input.Operator,target=input.Target,friend=input.Alternative,bystander=input.Other;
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
            BattleEvent Launch(int seat) => game.View(seat).Events.Single(e=>e.Tick==game.Tick &&
                e.Source==gun && e.Phase==RidgeEventPhase.Launch);
            var ownLaunch=Launch(shooter);
            var witnessLaunch=Launch(enemy);
            Require(ownLaunch.ValidPayload() && ownLaunch.Damage==0 && ownLaunch.Target==-1 &&
                (ownLaunch.X,ownLaunch.Y,ownLaunch.Z,ownLaunch.BoreX,ownLaunch.BoreY,ownLaunch.BoreZ)==
                (witnessLaunch.X,witnessLaunch.Y,witnessLaunch.Z,witnessLaunch.BoreX,witnessLaunch.BoreY,witnessLaunch.BoreZ),
                "Shooter and victim did not see the same automatic launch");

            // A sight line to the target does not guarantee sight along the
            // whole flight. Trace it from the victim's authorized view and
            // also check the shooter's full or redacted impact report.
            var hit=CompleteGuardStrike(game,enemy,gun,target);
            var after=game.View(shooter);
            var seen=after.Events.Single(e=>e.Tick==hit.Tick && e.Phase==RidgeEventPhase.Impact && e.Target==target);
            var victim=Actor(game,enemy,target);
            bool consistent=seen.LaunchSerial==0
                ? seen.Source==-1 && (seen.X,seen.Y)==(victim.X,victim.Y) &&
                    (seen.X,seen.Y,seen.Z)==(seen.TX,seen.TY,seen.TZ)
                : seen.LaunchSerial==ownLaunch.Serial && GuardTrace(after,gun,target,ownLaunch.Serial).Damage==hit.Damage;
            Require(consistent && seen.ValidPayload() && seen.Damage==hit.Damage && seen.Outcome==hit.Outcome,
                "Shooter's impact report disagreed with the witnessed strike");
            Require(Actor(game,shooter,gun).FiringAt==target && hit.Damage>0 &&
                victim.Health==view.Units.Single(c=>c.Id==target).Health-hit.Damage &&
                Actor(game,ally,friend).Health==view.Units.Single(c=>c.Id==friend).Health &&
                Actor(game,neutral,bystander).Health==view.Units.Single(c=>c.Id==bystander).Health,
                $"Automatic fire bypassed a protected actor incorrectly (indexed={indexed})");
            Scenario.ObserveOutcome(recipe,new
            {
                Indexed=indexed,GridRoster=input.Actors>=Duel.IndexedRoster,Shooter=view.Seat,Ally=Actor(game,ally,friend).Seat,
                Neutral=Actor(game,neutral,bystander).Seat,Victim=victim.Seat,hit.Damage,
                VictimLoss=view.Units.Single(c=>c.Id==target).Health-victim.Health,
                AllyLoss=view.Units.Single(c=>c.Id==friend).Health-Actor(game,ally,friend).Health,
                NeutralLoss=view.Units.Single(c=>c.Id==bystander).Health-Actor(game,neutral,bystander).Health,
                LaunchSerial=ownLaunch.Serial,ImpactSerial=seen.LaunchSerial,ImpactSource=seen.Source,Gun=gun
            });
            Console.WriteLine($"PASS allies and neutral protected from target selection, indexed={indexed}");
        }

        private static (Duel Game,RosterCombatInputs Inputs) PrepareRosterElimination()
        {
            const int shooter=3,victim=2;
            var game=OpenRosterCombat(new RidgeRoster(MatchFixtures.People(4)));
            var shot=game.StageRosterSiege(shooter,victim,Hull.Heavy);
            return CombatCut(game,Elimination,shot.Gun,shot.Base);
        }

        private static void RosterElimination()
        {
            const int shooter=3,victim=2;
            var (game,input)=Scenario.Situation.Load<RosterCombatInputs>(Elimination);
            var shot=(Gun:input.Operator,Base:input.Target);
            Order(game,shooter,Maneuver.Attack,shot.Gun,shot.Base);
            game.Step();
            var report=game.View(shooter);
            Require(game.ActiveMask==(game.Participants.All & ~(1<<victim)) &&
                game.Outcome.Finish==RidgeFinish.Ongoing && !report.Hostile(victim) &&
                report.Events.Any(e=>e.Source==shot.Gun && e.Target==shot.Base && e.Lethal) &&
                !game.Apply(shooter,new Directive(Maneuver.Attack,shot.Gun,shot.Base)) &&
                !game.Apply(victim,new Directive(Maneuver.Concede)),
                "A lethal third-party strike ended the match or retained an eliminated seat");
            int distance=game.Config.Reach(Hull.Patrol)/2;
            var lane=game.RosterGuardLane(0,1,(distance,0));
            int gun=game.StageRosterGun(0,lane);
            int target=game.StageRosterGun(1,(lane.X+distance,lane.Y));
            int hp=Actor(game,1,target).Health;
            Order(game,0,Maneuver.Attack,gun,target);
            game.Step();
            var hit=CompleteGuardStrike(game,0,gun,target);
            Require(game.Winner==RidgeOutcome.Playing && hit.Damage>0 && Actor(game,1,target).Health==hp-hit.Damage,
                "The two other survivors could not exchange fire after elimination");
            Scenario.ObserveOutcome("surviving-exchange",new
            {
                game.ActiveMask,Finish=game.Outcome.Finish.ToString(),EliminatedHostile=report.Hostile(victim),
                hit.Damage,HullLoss=hp-Actor(game,1,target).Health
            });
            Console.WriteLine("PASS elimination revokes commands while surviving opponents exchange fire");
        }

        private static (Duel Game,RosterCombatInputs Inputs) PrepareRosterMutualDestruction()
        {
            var game=OpenRosterCombat(new RidgeRoster(MatchFixtures.People(4)),watch:true);
            var first=game.StageRosterSiege(0,1,Hull.Heavy);
            return CombatCut(game,MutualDestruction,first.Gun,first.Base);
        }

        private static void RosterMutualDestruction()
        {
            var (game,input)=Scenario.Situation.Load<RosterCombatInputs>(MutualDestruction);
            var watch=new RidgeWatch(game);
            var pairs=new (int Gun,int Base)[game.SeatCount];
            for(int seat=0;seat<game.SeatCount;seat++)
            {
                var shot=pairs[seat]=seat==0 ? (input.Operator,input.Target) :
                    game.StageRosterSiege(seat,(seat+1)%game.SeatCount,Hull.Heavy);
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
            Scenario.ObserveOutcome("mutual-destruction",new
            {
                game.ActiveMask,Finish=full.Outcome.Finish.ToString(),full.DeadPosition,
                Actors=full.Units.Length,Lethal=lethal.Length,game.SeatCount
            });
            Console.WriteLine("PASS simultaneous lethal impacts settle as a draw");
        }
    }
}
