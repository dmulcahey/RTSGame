#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;
using System.IO;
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

        // Read the actual release point before issuing paid orders. The
        // production training path must still deploy the Heavy here.
        internal bool TryImpactExit(int seat,out (int X,int Y) exit)
        {
            var baseUnit=units.Single(u=>u.Seat==seat && u.Kind==Hull.Base);
            return ReleaseDoor(baseUnit,baseUnit,Hull.Heavy,false,out exit);
        }

        // Failure evidence only. Read the actual route writer's state at
        // the failed cursor without changing either owner report or path.
        internal string ImpactMarchStatus(int id)
        {
            var actor=Find(id);
            if(actor==null)return $"Guard {id} missing";
            return $"Guard {id} at ({actor.X:R},{actor.Y:R}), target ({actor.TargetX},{actor.TargetY}), "+
                $"state {actor.State}, health {actor.Health}, route {actor.Path?.Count ?? 0}, "+
                $"stalled {actor.Stalled}, avoid {actor.AvoidId}, retry {actor.Retry}, standby {actor.Standby}";
        }

        internal void LaunchLossPilot(int gun,int victim,int expected)
        {
            using var edit=new Scenario.Edit(this);
            var actor=Find(gun)!;
            var target=Find(victim)!;
            var shot=FiringLine(actor,target);
            int edge=Fringe(actor);
            var payload=Config.CaptureLaunch(actor.Kind,VeteranBonus(actor,actor.Damage));
            if(!Config.TrySet(RidgeConfig.IndexOf("guardVsBuilding"),100,out var changed) ||
                changed.CaptureLaunch(actor.Kind,actor.Damage).Counter(Hull.Dock)!=1 ||
                payload.Counter(Hull.Dock)!=expected)
                throw new Exception("Launch inherited later counter terms");
            units.Remove(actor);
            InvalidateDerived();
            if(Find(gun)!=null || ResolveImpact(payload,target,shot,edge).HullDamage!=expected)
                throw new Exception("Launch required the disappeared shooter or changed terms");
        }

        internal void CheckImpactBreachStart(int gun,int span)
        {
            var actor=Find(gun)!;
            int y=TravelFor(actor.Seat).SpanY(span);
            if(!RidgeBridgePermit.Gun(actor.Kind,actor.Speed,actor.Damage) ||
                !BreachPresent(actor.Seat,span,y) || !BreachInRange(actor,span,y,LiveFireRange(actor)))
                throw new InvalidOperationException($"Expected an eligible in-range breach on span {span} of {BoardCode}.");
        }

        internal void CheckImpactSite(int gun,int span,int damage)
        {
            var actor=Find(gun)!;
            if(actor.Cooldown!=actor.Period || damageToSpan[span]!=damage || spanVolley[span]!=0 ||
                fallAt[span]!=0 || !CurrentPassages.Open(span))
                throw new Exception($"Breach case span={span} fired={actor.Cooldown}/{actor.Period} damage={damageToSpan[span]}/{damage}");
        }

        internal int StageImpactWitness()
        {
            var map=CurrentPassages;
            for(int span=0;span<map.PublicCount;span++)
            {
                if(!map.Open(span)) continue;
                foreach(int offset in new[]{0,-6000,6000,-12000,12000})
                {
                    var point=DuelChecks.ImpactDeckPoint(map,span,offset);
                    if(OpenProjectStand(Hull.Patrol,point.X,point.Y) &&
                        Enumerable.Range(0,SeatCount).All(seat=>!RidgeVisible(seat,point.X,point.Y)))
                        return StageRosterGun(2,point);
                }
            }
            throw new InvalidOperationException($"No lawful unobserved witness stand on {BoardCode}.");
        }

        internal Duel WreckPilot(int id)
        {
            using var edit = new Scenario.Edit(this);
            var witness = Find(id)!;
            int x = witness.MapX, y = witness.MapY;
            if (!RidgeVisible(2, x, y) || RidgeVisible(0, x, y) || RidgeVisible(1, x, y) || RidgeVisible(3, x, y))
                throw new Exception("Need a third-seat-only witness.");
            if (witness.Seat != 2 || !Hostile(1, witness.Seat))
                throw new Exception("The salvaging seat must be hostile to the sole witness.");

            var unseen = RestoreState(SaveState(), Scale);
            unseen.units.Remove(unseen.Find(id)!);
            unseen.InvalidateDerived();
            if (Enumerable.Range(0, SeatCount).Any(seat => unseen.RidgeVisible(seat, x, y)))
                throw new Exception("An observer could still see the hidden control location.");

            int[] Drop(Duel game, bool observed)
            {
                // Older casualties remain in their creation order, including
                // the boundary case where every earlier wreck was visible.
                const int formerLimit = 50;
                var ids = new int[formerLimit + 1];
                for (int i = 0; i < formerLimit; i++)
                {
                    var earlier = game.RidgeAdd(2, Hull.Patrol, (x, y));
                    if(i==0)
                        foreach(int protectedSeat in new[]{0,2,3})
                        {
                            game.GridSalvage(protectedSeat, earlier);
                            if(game.wrecks.Count!=0) throw new Exception("Same, neutral or allied salvage awarded.");
                        }
                    game.GridSalvage(1, earlier);
                    ids[i] = earlier.Id;
                    game.units.Remove(earlier);
                }
                game.BindWrecks();
                for(int seat=0;seat<game.SeatCount;seat++)
                    if(game.View(seat).Wrecks.Length!=(observed && seat==2 ? formerLimit : 0))
                        throw new Exception("The first 50 casualties were lost or disclosed to another seat.");
                var victim=game.RidgeAdd(2,Hull.Patrol,(x,y));
                game.GridSalvage(1, victim);
                ids[formerLimit] = victim.Id;
                game.units.Remove(victim);
                if (!game.wrecks.Select(w => w.Id).SequenceEqual(ids))
                    throw new Exception("An earlier wreck or the 51st casualty was lost.");
                game.BindWrecks();
                return ids;
            }

            int[] expected = Drop(this, observed: true);
            if (!Drop(unseen, observed: false).SequenceEqual(expected) || !unseen.wrecks.SequenceEqual(wrecks) ||
                !View(2).Wrecks.Select(w => w.Id).SequenceEqual(expected) ||
                new[] { 0, 1, 3 }.Any(seat => View(seat).Wrecks.Length != 0) ||
                Enumerable.Range(0, SeatCount).Any(seat => unseen.View(seat).Wrecks.Length != 0))
                throw new Exception("Changing a witness altered physical salvage or exposed a hidden wreck.");
            return unseen;
        }
    }

    public static partial class DuelChecks
    {
        private static string PaidImpactCase(int seat,bool tie) => $"paid-impact/seat-{seat}/{(tie ? "tie" : "zero")}";

        // Replay the complete legal command stream through the actual
        // constructor and recorded dispatcher. A changed survey, staging,
        // refusal or dropped command invalidates the paired comparison.
        private static RecordedMatch RerecordImpact(RecordedMatch source)
        {
            var start=source.Fork(0,0);
            Require(start.Participants.Paired && !source.Staged && source.StartTick==0 &&
                source.Seed==ScenarioRules.DefaultSeed && source.Inputs.All(i=>i.Origin==InputOrigin.Player && i.Accepted),
                "Expected a paid paired opening");
            // The public survey can be identical for two different ore draws.
            // Re-found the independent match on the exact recorded deposits.
            var board=start.CheckpointTerrain.DepositGround();
            Require(board.HasPrivateDeposits && !board.DepositProposal &&
                board.SameSurvey(start.CheckpointSurvey) && board.SameDeposits(start.CheckpointTerrain),
                "Paid impact opening lost its authoritative deposits");
            var game=new Duel(Arena.Ridge,start.West,start.East,start.Config,survey:board,
                deployments:start.StartDraw,guardProjectileSpeed:source.GuardSpeedMmPerSecond);
            using var recording=Scenario.Record(game,source.SnapshotEvery,source.FingerprintEvery,
                start.CanWatch,source.Seed);
            Require(game.StartDraw==start.StartDraw && game.CheckpointTerrain.SameDeposits(board) &&
                game.SaveState().AsSpan().SequenceEqual(start.SaveState()),
                "Paid replay changed its initial development, private deposits or rules");
            var replay=recording.ReplayPlayerPrefix(source,source.EndTick,source.InputCount);
            var result=RecordedMatch.Read(replay.Encode());
            result.Verify();
            var opening=result.Fork(0,0);
            var end=result.Fork(result.EndTick);
            Require(opening.BoardCode==board.Code && end.BoardCode==board.Code &&
                opening.CheckpointSurvey.SameSurvey(board) && end.CheckpointSurvey.SameSurvey(board) &&
                opening.CheckpointTerrain.SameDeposits(board) && end.CheckpointTerrain.SameDeposits(board),
                "Combat replay changed its survey or private deposits");
            Require(!result.Staged && result.InputCount==source.InputCount &&
                result.EndTick==source.EndTick && opening.GuardSpeedMmPerSecond==source.GuardSpeedMmPerSecond &&
                end.GuardSpeedMmPerSecond==source.GuardSpeedMmPerSecond &&
                result.GuardSpeedMmPerSecond==source.GuardSpeedMmPerSecond,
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

        // The target is the actual exit of a Heavy recruited from the
        // ordinary HQ. A foreign Guard must march there after deployment.
        // Select among normal paired draws on one realized authority survey.
        private static (Duel Game,int Gun,(int X,int Y) Exit,(int X,int Y) Guard,
            (int X,int Y) Facing,int ArrivalTicks) ImpactOpening(RidgeMap survey,RidgeConfig config,int seat)
        {
            const int separation=6300;
            var map=survey.WithPrivateDeposits();
            double Distance((int X,int Y) a,(int X,int Y) b)
            {
                double x=(long)a.X-b.X,y=(long)a.Y-b.Y;
                return Math.Sqrt(x*x+y*y);
            }
            double Nearness(int draw)
            {
                var p=map.PairedHomes(draw);
                return Distance(map.Pad(p.First),map.Pad(p.Second));
            }
            foreach(int draw in Enumerable.Range(0,map.PairedDrawCount).OrderBy(Nearness))
            {
                Duel game;
                try { game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,config,survey:map,deployments:draw); }
                catch(ArgumentException error) when(RidgeMap.IsUnavailable(error)) { continue; }

                // Use the exact paired draw again when rerecording. The
                // ordinary constructor may substitute an unavailable draw.
                if(game.StartDraw!=draw || !game.TryImpactExit(seat,out var exit))continue;
                int other=1-seat;
                var deployment=game.View(other);
                var receiving=game.View(seat);
                var guard=Own(game,other,Hull.Patrol);
                var from=(X:guard.X,Y:guard.Y);
                // The fixture director may compare two owner reports. Neither
                // player nor the game planner receives the opponent's list.
                var occupancy=deployment.Units.Where(c=>c.Seat==other && c.Id!=guard.Id)
                    .Concat(receiving.Units.Where(c=>c.Seat==seat))
                    .Where(c=>c.Health>0 && c.Speed>0)
                    .ToArray();
                var choices=new List<((int X,int Y) Point,(int X,int Y) Facing)>();
                foreach(var face in new[]{(X:0,Y:1),(X:0,Y:-1),(X:1,Y:0),(X:-1,Y:0)})
                {
                    var point=(X:exit.X+face.X*separation,Y:exit.Y+face.Y*separation);
                    if(point==from || deployment.Layout.InHomeland(deployment.HomePad,point.X,point.Y) ||
                        !RidgeConvoy.Fits(deployment.Layout,Hull.Patrol,point.X,point.Y) ||
                        !RidgeConvoy.Fits(receiving.Layout,Hull.Patrol,point.X,point.Y) ||
                        !deployment.Layout.FireLine(point.X,point.Y,exit.X,exit.Y) ||
                        !receiving.Layout.FireLine(exit.X,exit.Y,point.X,point.Y))
                        continue;
                    var blocker=occupancy.FirstOrDefault(c=>
                        Duel.TargetOverlap(Hull.Patrol,point.X,point.Y,c.Kind,c.X,c.Y,map.Scale));
                    if(blocker!=null)
                    {
                        Console.WriteLine($"PAID_IMPACT occupied draw={draw} seat={seat} goal={point} "+
                            $"blocker={blocker.Id}/{blocker.Kind} at=({blocker.X},{blocker.Y})");
                        continue;
                    }
                    choices.Add((point,face));
                }
                if(choices.Count==0)continue;
                // Prefer an exact direct sweep. If it fails, try the first
                // bounded ordinary terrain strips once for this draw.
                var selected=choices.OrderBy(c=>Distance(from,c.Point)).First();
                foreach(var candidate in choices)
                {
                    var p=candidate.Point;
                    if(!RidgeConvoy.Clear(deployment.Layout,Hull.Patrol,from.X,from.Y,p.X,p.Y))continue;
                    selected=candidate;
                    break;
                }
                var goal=selected.Point;
                var route=Battlefield.GuardOpeningStrip(deployment.Layout,guard.X,guard.Y,goal.X,goal.Y);
                if(route==null)continue;
                Require(!RidgeHomestead.CanPlaceCrew(deployment,guard.Id,goal.X,goal.Y),
                    "The foreign training-exit control allowed precommit placement.");
                int travel=checked((int)Math.Ceiling(RidgeStanding.RouteLength(from.X,from.Y,route)*Duel.Rate/guard.Speed));
                Console.WriteLine($"PAID_IMPACT selected draw={draw} seat={seat} guard={guard.Id} from={from} "+
                    $"goal={goal} heavyExit={exit} turns={route.Count} estimatedTicks={travel}");
                return (game,guard.Id,exit,goal,selected.Facing,checked(2*travel+100*Duel.Rate));
            }
            throw new InvalidOperationException("No verified paid Heavy-exit approach on "+survey.Code+
                ". The bounded fixture search does not establish that the survey is disconnected.");
        }

        // Drive and record the real approach, production and firing.
        private static RidgeConfig ImpactRules(bool tie) =>
            CapacityRules(("startRare",RidgeConfig.Standard.RareCost(Hull.Heavy)),
                ("weatherTicks",40*Rate),("progression",0),("heavyYard",0),
                ("Patrol.damage",1),("guardVsHeavy",50),("frontalGuard",tie ? 50 : 60),
                ("guardVsBuilding",tie ? 50 : 20));

        private static RecordedMatch CaptureImpact(int seat,bool tie)
        {
            const int seed=ScenarioRules.DefaultSeed;
            var config=ImpactRules(tie);
            var (game,gun,stand,destination,approach,arrivalTicks)=ImpactOpening(RidgeMap.Generate(seed),config,seat);
            using var history=Scenario.Record(game,watch:true,seed:seed);
            int other=1-seat;
            const int faceOffset=2000;
            var (gx,gy)=destination;
            using var gameplay=Scenario.TimedGameplay(game,PaidImpactCase(seat,tie));
            Scenario.Order(game,0,Ready);
            Scenario.Order(game,1,Ready);
            // Hold all friendly shooters before giving the hostile Guard
            // its real march. Train only after it occupies the chosen stand.
            foreach(int id in new[]{1,3,15,17,19})
                Order(game,seat,Maneuver.Stance,id+seat,(int)FirePolicy.Hold);
            Order(game,other,Maneuver.Stance,gun,(int)FirePolicy.Hold);
            March(game,other,gun,destination);
            try
            {
                Until(game,arrivalTicks,()=>
                {
                    var patrol=Actor(game,other,gun);
                    return (patrol.X,patrol.Y)==destination;
                },"Guard arrived at the paid Heavy's training exit");
            }
            catch(InvalidOperationException)
            {
                Console.WriteLine($"PAID_IMPACT failed approach tick={game.Tick} "+
                    $"goal={destination} heavyExit={stand} {game.ImpactMarchStatus(gun)}");
                throw;
            }
            Require(game.TryImpactExit(seat,out var open) && open==stand,
                "Actual Guard approach blocked or changed the Heavy training exit");
            Order(game,seat,Maneuver.Train,Own(game,seat,Hull.Base).Id,(int)Hull.Heavy);
            Advance(game,config.Duration(Hull.Heavy));
            var released=Own(game,seat,Hull.Heavy);
            int tank=released.Id;
            Require((released.X,released.Y)==stand && released.Health==180 && released.FiringAt==-1,
                $"Paid Heavy release tick {game.Tick}: expected {stand}, got ({released.X},{released.Y}) "+
                $"HP {released.Health}, fire target {released.FiringAt}");
            // Production runs after movement. The new Heavy has a real
            // automatic muster order. Stop it before its first travel tick.
            Order(game,seat,Maneuver.Stance,tank,(int)FirePolicy.Hold);
            Order(game,seat,Maneuver.Stop,tank);
            game.Step();
            var target=Actor(game,seat,tank);
            var guard=Actor(game,other,gun);
            Require((target.X,target.Y,guard.X,guard.Y)==(stand.X,stand.Y,gx,gy) &&
                target.FiringAt==-1 && guard.FiringAt==-1 && target.Health==180 && guard.Health==120 &&
                target.Fire==FirePolicy.Hold && guard.Fire==FirePolicy.Hold &&
                target.State==Work.Idle && guard.State==Work.Idle && game.AudienceView().EventSerial==0,
                $"Paid impact readiness tick {game.Tick}: Heavy ({target.X},{target.Y}) from {stand}, "+
                $"HP {target.Health}, {target.State}/{target.Fire}, fire target {target.FiringAt}; "+
                $"Guard ({guard.X},{guard.Y}) from {destination}, HP {guard.Health}, "+
                $"{guard.State}/{guard.Fire}, fire target {guard.FiringAt}");
            Order(game,seat,Maneuver.Face,tank,stand.X+approach.X*faceOffset,stand.Y+approach.Y*faceOffset);
            var heavyView=game.View(seat);
            var guardView=game.View(other);
            var seenGuard=heavyView.ReportedContact(gun);
            var seenHeavy=guardView.ReportedContact(tank);
            Require(seenGuard?.Seat==other && seenHeavy?.Seat==seat &&
                RidgeTargeting.Shot(heavyView,Actor(game,seat,tank),seenGuard!).InReach &&
                RidgeTargeting.Shot(guardView,Actor(game,other,gun),seenHeavy!).InReach,
                "Actual Heavy and Guard need mutually authorized shots from their stands");
            Order(game,seat,Maneuver.Attack,tank,gun);
            Order(game,other,Maneuver.Attack,gun,tank);
            int launch=game.Tick+1,second=launch+config.Period(Hull.Patrol);
            Advance(game,second-game.Tick);
            var repeat=game.View(other).Events.Single(e=>e.Tick==second && e.Phase==RidgeEventPhase.Launch && e.Source==gun);
            FinishGuard(game,1);
            var impact=game.View(other).Events.Single(e=>e.Phase==RidgeEventPhase.Impact && e.LaunchSerial==repeat.Serial);
            Require(impact.Tick>second && impact.Target==tank && impact.Damage==(tie ? 1 : 0) &&
                impact.Outcome==(tie ? RidgeImpactOutcome.Hull : RidgeImpactOutcome.ZeroHull),
                "The second launch did not reach the intended hull");
            using var verification=Scenario.TimingVerification();
            var tape=history.Capture();
            Require(tape.StartTick==0 && tape.InputCount==15 && tape.EndTick==impact.Tick+1 && !tape.Staged &&
                tape.Inputs.All(i=>i.Accepted && i.Origin==InputOrigin.Player) &&
                tape.Inputs.Count(i=>i.Seat==other && i.Order.Action==Maneuver.March &&
                    i.Order.Unit==gun && (i.Order.X,i.Order.Y)==destination)==1,
                "Paid input sequence or recorded Guard approach changed");
            return tape;
        }

        private const int ImpactBreachOffset=3500, ImpactFirstContactOffset=6500, ImpactSecondContactOffset=7500;

        internal static (int X,int Y) ImpactDeckPoint(RidgeMap map,int span,int offset)
        {
            int x=map.SpanX(span)+offset;
            return (x,(int)Math.Round(map.SpanYAt(span,x)));
        }

        private static bool ImpactDeckGeometry(RidgeMap map,int span)
        {
            if(!map.PublicSpan(span) || !map.Open(span) || map.SpanNearY(span)!=map.SpanFarY(span))
                return false;
            var target=ImpactDeckPoint(map,span,0);
            if(!RidgeConvoy.Fits(map,Hull.Heavy,target.X,target.Y)) return false;
            foreach(int offset in new[]{-ImpactSecondContactOffset,-ImpactFirstContactOffset,-ImpactBreachOffset,
                ImpactBreachOffset,ImpactFirstContactOffset,ImpactSecondContactOffset})
            {
                var stand=ImpactDeckPoint(map,span,offset);
                if(!RidgeConvoy.Fits(map,Hull.Patrol,stand.X,stand.Y) ||
                    !map.FireLine(stand.X,stand.Y,target.X,target.Y)) return false;
            }
            var west=ImpactDeckPoint(map,span,-ImpactBreachOffset);
            var east=ImpactDeckPoint(map,span,ImpactBreachOffset);
            return RidgeConvoy.Fits(map,Hull.Heavy,west.X,west.Y) && map.FireLine(west.X,west.Y,east.X,east.Y);
        }

        private static RidgeMap ImpactSurvey() =>
            PassageBoard(map=>Enumerable.Range(0,map.PublicCount).Any(span=>ImpactDeckGeometry(map,span)),
                "open level impact deck");

        private static (Duel Game,RidgeMap Map,int Span) ImpactDeck(RidgeConfig settings)
        {
            var game=CrossingMatch(ImpactSurvey(),settings);
            game.StageScaleDuel();
            var map=game.View(0).Layout;
            int span=Enumerable.Range(0,map.PublicCount).First(slot=>ImpactDeckGeometry(map,slot));
            return (game,map,span);
        }

        private static int ImpactStation(Duel game,RidgeMap map,int span,int offset,int seat,Hull kind)
        {
            var point=ImpactDeckPoint(map,span,offset);
            return TerrainStand(game,map,seat,kind,point.X,point.Y);
        }

        private static void ImpactSites(RidgeConfig settings,int damage)
        {
            var (game,map,span)=ImpactDeck(settings);
            int gun=ImpactStation(game,map,span,-ImpactBreachOffset,0,Hull.Patrol);
            game.CheckImpactBreachStart(gun,span);
            Order(game,0,Maneuver.Breach,gun,span);
            game.Step();
            game.CheckImpactSite(gun,span,damage);
            Console.WriteLine($"PASS {map.Code} open span={span}, staged firing and ordered damage={damage}");
        }

        // The paid capture turns off progression to isolate facing. This
        // staged mixed volley must instead prove that credit is enabled and
        // belongs only to the shooter crossing the lethal threshold.
        private static void ImpactCredit(bool zeroFirst)
        {
            var config=CapacityRules(("fog",0),("progression",1),("Patrol.damage",1),
                ("guardVsHeavy",50),("frontalGuard",60));
            var (game,map,span)=ImpactDeck(config);
            Require(game.Config.Progression && game.AllActiveSeatsReady,"Progression-enabled impact opening");
            int tank=ImpactStation(game,map,span,0,0,Hull.Heavy);
            // Opposite hull faces can be reached at different fractional
            // times even from equal centre distances. Put the intended first
            // impact closer while keeping both contacts in the same tick.
            int first=ImpactStation(game,map,span,zeroFirst ? ImpactFirstContactOffset : -ImpactFirstContactOffset,1,Hull.Patrol);
            int last=ImpactStation(game,map,span,zeroFirst ? -ImpactSecondContactOffset : ImpactSecondContactOffset,1,Hull.Patrol);
            int harmless=zeroFirst ? first : last, lethal=zeroFirst ? last : first;
            game.DamagePost(tank,1);
            var target=Actor(game,0,tank);
            Require(target.Health==1 && Actor(game,1,first).Crew.Credits==0 &&
                Actor(game,1,last).Crew.Credits==0,"Expected uncredited shooters and one remaining hull point");
            Order(game,0,Maneuver.Face,tank,target.X+ImpactFirstContactOffset,target.Y);
            Order(game,1,Maneuver.Attack,first,tank);
            Order(game,1,Maneuver.Attack,last,tank);
            game.Step();
            Require(Actor(game,0,tank).Health==1,"Flight killed the target on its launch tick");
            FinishGuard(game,2);
            var report=game.View(1);
            var a=GuardTrace(report,first,tank);
            var b=GuardTrace(report,last,tank);
            var zero=zeroFirst ? a : b;
            var kill=zeroFirst ? b : a;
            Require(a.Tick==b.Tick && a.LaunchSerial<b.LaunchSerial && a.Serial<b.Serial &&
                zero is { Damage:0, Lethal:false, Outcome:RidgeImpactOutcome.ZeroHull } &&
                kill is { Damage:1, Lethal:true, Outcome:RidgeImpactOutcome.Hull },
                $"Changed zero and lethal contact order, zeroFirst={zeroFirst}, first " +
                $"{a.Tick}/{a.Serial}/{a.LaunchSerial}/{a.Damage}/{a.Lethal}/{a.Outcome} at ({a.X},{a.Y}), second " +
                $"{b.Tick}/{b.Serial}/{b.LaunchSerial}/{b.Damage}/{b.Lethal}/{b.Outcome} at ({b.X},{b.Y})");
            int zeroCredit=Actor(game,1,harmless).Crew.Credits;
            int killCredit=Actor(game,1,lethal).Crew.Credits;
            Require(zeroCredit==0 && killCredit==1 && !game.View(0).Units.Any(u=>u.Id==tank),
                $"Expected exclusive kill credit 0/1, got {zeroCredit}/{killCredit}, zeroFirst={zeroFirst}");
            Scenario.ObserveOutcome(zeroFirst ? "credit/zero-first" : "credit/hit-first",
                new { ZeroFirst = zeroFirst, FirstActor = first, SecondActor = last });
            Console.WriteLine($"PASS staged progression on, zeroFirst={zeroFirst}, credits={zeroCredit}/{killCredit}");
        }

        // Deliberately staged protocol controls. A lamp, deck or hull
        // identifier cannot be passed off as a broken hold or a paid patch.
        private static void BraceProtocol()
        {
            var hit=new BattleEvent { Phase=RidgeEventPhase.Impact, Source=-1, Target=19, Serial=3,
                Outcome=RidgeImpactOutcome.BraceHit, Brace=GuardBrace.Port };
            var mend=new BattleEvent { Source=13, Target=19, Serial=4,
                Outcome=RidgeImpactOutcome.BraceRepair, Brace=GuardBrace.Port };
            Require(hit.ValidPayload() && !hit.IsRepair && mend.ValidPayload() && mend.IsRepair,
                "Refused an exposed contact or real structural repair");
            var wrong=hit; wrong.Brace=GuardBrace.Both;
            Require(!wrong.ValidPayload(),"One shot broke both supports");
            wrong=hit; wrong.Outcome=RidgeImpactOutcome.ZeroHull;
            Require(!wrong.ValidPayload(),"Stopped impact disabled a support");
            wrong=mend; wrong.Brace=GuardBrace.Both;
            Require(!wrong.ValidPayload(),"One paid cycle repaired both supports");
            wrong=mend; wrong.Repaired=1;
            Require(!wrong.ValidPayload(),"A refit also restored health");
            wrong=mend; wrong.Brace=(GuardBrace)4;
            Require(!wrong.ValidPayload() && !RidgeCombatProfile.ValidBraces(Hull.Heavy,GuardBrace.Port),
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
            using var timing = Scenario.MeasureTiming("IMPACT_PILOT");
            BraceProtocol();
            Require(!RuntimeHelpers.IsReferenceOrContainsReferences<RidgeLaunchContext>(),"Payload retained a reference");
            var c=RidgeConfig.Standard;
            foreach(var gun in new[]{Hull.Patrol,Hull.Heavy,Hull.Cutter,Hull.Base,Hull.Eccentric})
            {
                int n=c.Damage(gun);
                var payload=c.CaptureLaunch(gun,n);
                foreach(Hull victim in Enum.GetValues<Hull>())
                    Require(payload.Counter(victim)==c.Shot(gun,victim,n),"Copied counter mismatch "+gun+"/"+victim);
            }
            Require(RidgeConfig.PositiveHitFloor()==0 &&
                RidgeImpactResult.Resolve(9,0,0).HullDamage==0 &&
                RidgeImpactResult.Resolve(9,0,0).Outcome==RidgeImpactOutcome.ZeroHull &&
                RidgeImpactResult.Resolve(1,50,50).HullDamage==1 &&
                RidgeImpactResult.Resolve(3,100,50).HullDamage==2 &&
                RidgeImpactResult.Resolve(0,115,50).HullDamage==0,"Floor, half or amplification");
            foreach(var amount in new[]{-1,0})
            {
                try { c.CaptureLaunch(Hull.Patrol,amount); throw new Exception("Nonpositive launch accepted"); }
                catch(ArgumentOutOfRangeException) {}
            }
            foreach(var gun in new[]{Hull.Cutter,Hull.Patrol})
            {
                try { c.Shot(gun,Hull.Base,-1); throw new Exception("Negative shot accepted"); }
                catch(ArgumentOutOfRangeException) {}
            }
            foreach(var shelter in new[]{-1,101})
            {
                try { RidgeImpactResult.Resolve(1,100,shelter); throw new Exception("Invalid shelter accepted"); }
                catch(ArgumentOutOfRangeException) {}
            }
            Require(default(RidgeImpactResult).Outcome==RidgeImpactOutcome.None &&
                RidgeImpactResult.Resolve(0,100,50).Outcome==RidgeImpactOutcome.ZeroHull &&
                RidgeImpactResult.Resolve(1,49,50).HullDamage==0 &&
                RidgeImpactResult.Resolve(1,50,50).HullDamage==1 &&
                RidgeImpactResult.Resolve(1,51,50).HullDamage==1,"Contact, zero or half-up classification");
            Console.WriteLine("PASS copied terms, invalid damage, zero, half-up, protection and shelter");
            // Resolve independent staged controls before paying for the
            // four complete marches. The siege still forks the paid cut.
            var settings=ImpactRules(false);
            ImpactSites(settings,0);
            StagedImpacts();
            RecordedMatch? first=null;
            for(int s=0;s<RidgeCapacity.PairedSeats;s++)
            foreach(bool tie in new[]{false,true})
            {
                var bytes=CaptureImpact(s,tie).Encode();
                var tape=RecordedMatch.Read(bytes);
                tape.Verify();
                int ready=tape.Input(tape.InputCount-1).Tick;
                var before=tape.Fork(ready);
                var train=tape.Inputs.Single(i=>i.Seat==s && i.Order.Action==Maneuver.Train &&
                    i.Order.X==(int)Hull.Heavy);
                Require(!tape.Staged && before.CanWatch && ready==train.Tick+before.Config.Duration(Hull.Heavy)+1,
                    "Expected same paid training and first-fire interval after the Guard arrived");
                int gun=16-s,tank=21+s,expected=tie ? 1 : 0;
                Console.WriteLine($"Paid seat={s} tie={tie} SHA256={Convert.ToHexString(SHA256.HashData(bytes))}");
                Require(Actor(before,s,tank).Health==180 && Actor(before,s,tank).Rounds==16,"Launch control");
                var replay=RerecordImpact(tape);
                Require(replay.Encode().AsSpan().SequenceEqual(bytes),"Paid recording changed");
                first??=replay;
                before.LaunchLossPilot(gun,tank,expected);
                string derived=$"paid-derived/{s}/{(tie ? "tie" : "zero")}";
                Scenario.ObserveOutcome(derived+"/launch-loss",new { Seat = s, Tie = tie, Gun = gun, Tank = tank, Tick = ready });
                Require(Actor(replay.Fork(replay.EndTick),s,tank).Health==180-2*expected,
                    "Second fire lost after replay or recharge");
                Scenario.ObserveOutcome(PaidImpactCase(s,tie),
                    new { Seat = s, Tie = tie, StartTick = tape.StartTick, EndTick = tape.EndTick, tape.InputCount });
                foreach(bool indexed in new[]{false,true})
                {
                    var game=replay.Fork(ready);
                    if(indexed) game.StageSensorReserve();
                    var state=game.ImpactState(gun,tank);
                    Require(game.Config.CaptureLaunch(Hull.Patrol,1).Counter(Hull.Dock)==expected,"Structural rounding");
                    var sample=game.ImpactStep();
                    var tankHit=sample.Hits[tank];
                    Require(tankHit.Reused==indexed && !sample.Hits.ContainsKey(gun) &&
                        tankHit.Result.HullDamage==6 && Actor(game,s,tank).Health==180 &&
                        Actor(game,1-s,gun).Health==114 && Actor(game,s,tank).Rounds==15,
                        "Expected immediate Heavy return and a Guard launch without instant damage");
                    FinishGuard(game,1);
                    Require(Actor(game,s,tank).Health==180-expected,"Ordered travel damage");
                    if(expected==0)
                        Require(!state.Repair && state.Equals(game.ImpactState(gun,tank)),
                            "Zero hit changed crew, repair demand, wrecks or credit");
                    var restored=replay.Fork(game.Tick);
                    for(int viewer=0;viewer<2;viewer++)
                    {
                        var q=GuardTrace(game.View(viewer),gun,tank);
                        Require(q.Tick>ready+1 && q.Damage==expected && !q.Lethal && q.Repaired==0 &&
                            q.Outcome==(expected==0 ? RidgeImpactOutcome.ZeroHull : RidgeImpactOutcome.Hull),
                            "Observation mismatch");
                        Require(GuardTrace(ShelterPacket(game,viewer),gun,tank).Equals(q) &&
                            GuardTrace(restored.View(viewer),gun,tank).Equals(q),
                            "Packet or replay lost authoritative outcome");
                    }
                    Scenario.ObserveOutcome(derived+(indexed ? "/indexed" : "/scalar"),
                        new { Seat = s, Tie = tie, Indexed = tankHit.Reused, Gun = gun, Tank = tank, Tick = game.Tick });
                    Console.WriteLine($"PASS paid seat={s} indexedFixture={indexed} prepared={tankHit.Reused} impact={expected} return=6");
                }
            }
            Console.WriteLine("PASS staged payload after shooter removal and later quote, both banks");
            // Branch before the two paid attack orders to isolate this siege.
            var building=first!.Fork(first.Input(first.InputCount-1).Tick,first.InputCount-2);
            Require(building.Config.Equals(settings),"Staged span damage must use the paid opening rules");
            building.StageSensorReserve();
            var pair=building.StageRosterSiege(1,0);
            Order(building,1,Maneuver.Attack,pair.Gun,pair.Base);
            building.Step();
            Require(Actor(building,0,pair.Base).Health==1,"Launched round damaged the building early");
            FinishGuard(building,1);
            Require(GuardTrace(building.View(1),pair.Gun,pair.Base).Outcome==RidgeImpactOutcome.ZeroHull &&
                Actor(building,0,pair.Base).Health==1,"A swept zero was lost or became lethal");
            Scenario.ObserveOutcome("one-hull-base-zero",new { Actor = pair.Base, building.Tick });

            Console.WriteLine("PASS staged swept zero, 1 HP building survives");
            timing.Report(true);
        }

        private static void StagedImpacts()
        {
            // Guard hits travel. Exercise the separate prepared, instant
            // branch with a Heavy counter that rounds down against a Guard.
            var (staged,duelMap,duelSpan)=ImpactDeck(CapacityRules(("fog",0),("Heavy.damage",1),("heavyVsGuard",20)));
            int shooter=ImpactStation(staged,duelMap,duelSpan,-ImpactBreachOffset,0,Hull.Heavy);
            int target=ImpactStation(staged,duelMap,duelSpan,ImpactBreachOffset,1,Hull.Patrol);
            staged.DamagePost(target,1);
            staged.StageSensorReserve();
            Order(staged,0,Maneuver.Attack,shooter,target);
            var stopped=staged.ImpactStep().Hits[shooter];
            Require(stopped.Reused && stopped.Result.Outcome==RidgeImpactOutcome.ZeroHull &&
                Actor(staged,1,target).Health==1,"A prepared zero was lost or became lethal");
            Scenario.ObserveOutcome("indexed-zero-versus-guard",new { Actor = target, stopped.Reused, staged.Tick });
            Console.WriteLine("PASS staged prepared zero, 1 HP Guard survives");
            ImpactCredit(true);
            ImpactCredit(false);
            var people=MatchFixtures.People(4);
            foreach(int s in new[]{0,2,3})
            {
                var v=people[s];
                int truce=s==0 ? 1<<2 : s==2 ? 1<<0 : 0;
                people[s]=new RidgeParticipant(s,s==3 ? 2 : v.Team,v.Faction,v.Controller,truce);
            }
            var roster=new RidgeRoster(people);
            var multi=new Duel(new RidgeDeployment(roster,ImpactSurvey(),MatchFixtures.Rules(roster.Count)));
            CommitRoster(multi);
            int observer=multi.StageImpactWitness();
            var unseen = multi.WreckPilot(observer);
            for (int seat = 0; seat < multi.SeatCount; seat++)
            {
                var seenPacket = ShelterPacket(multi, seat);
                var hiddenPacket = ShelterPacket(unseen, seat);
                Require(seenPacket.Wrecks.SequenceEqual(multi.View(seat).Wrecks) &&
                    seenPacket.Wrecks.Length == (seat == 2 ? 51 : 0) && hiddenPacket.Wrecks.Length == 0 &&
                    !hiddenPacket.Layout.HasWrecks, "Salvage transport disclosed a hidden wreck or lost a witness row");
            }
            var witnessReport = ShelterPacket(multi, 2);
            var authentic = witnessReport.Wrecks;
            var forged = authentic.ToArray();
            Require(witnessReport.ReportedContact(observer) is { Health: > 0 } && forged.All(item=>item.Id!=observer),
                "Expected a living observer absent from the wreck identities");
            using var output=new MemoryStream();
            using var writer=new BinaryWriter(output);
            void RejectWreck(Wreck item,string reason)
            {
                forged[0]=item;
                witnessReport.Wrecks=forged;
                RejectRecording(()=>DuelWire.WriteView(writer,witnessReport),reason);
                Require(output.Length==0,"Invalid wreck published a partial report: "+reason);
            }
            var row=authentic[0];
            row.Id=observer;
            RejectWreck(row,"wreck ID also belongs to a live actor");
            row.Id=authentic[1].Id;
            RejectWreck(row,"duplicate wreck ID");
            row=authentic[0];
            row.Amount=-1;
            RejectWreck(row,"negative wreck material");
            row.Amount=0;
            row.Reusable=false;
            RejectWreck(row,"empty unusable wreck");
            row=authentic[0];
            row.Kind=Hull.Base;
            RejectWreck(row,"unsupported wreck hull");
            row=authentic[0];
            row.X=int.MinValue;
            RejectWreck(row,"wreck outside the survey");
            witnessReport.Wrecks=authentic;
            DuelWire.WriteView(writer,witnessReport);
            Require(output.Length>0,"Corrected wreck rows could not be sent");
            Scenario.ObserveOutcome("disclosure-to-real-observer",new { Observer = observer, witnessReport.Seat, multi.SeatCount });
            Console.WriteLine("PASS staged 50/51 identical casualties with and without a witness, private packet disclosure and malformed row refusal");
        }
    }
}
