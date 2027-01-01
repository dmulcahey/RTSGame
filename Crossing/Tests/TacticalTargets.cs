#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        public static void TacticalTargets()
        {
            RidgeMap? ground=null;
            (Duel Game,T Inputs) Load<T>(string id) where T : class
            {
                var saved=Scenario.Situation.Load<T>(id,startGameplay:false,openingTerrain:ground);
                ground??=saved.Game.CheckpointTerrain;
                return saved;
            }

            for(int bank=0;bank<2;bank++)
            {
                foreach(var kind in TacticalNearHulls)
                {
                    var (d,input)=Load<TacticalTargetBoundaryInputs>(TargetBoundaryId(bank,kind,"near",0));
                    object facts;
                    using (Scenario.TimedGameplay(d,$"near-{bank}-{kind}"))
                        facts=NearFace(d,input);
                    ObserveTacticalTarget($"NearFace/seat-{bank}/{kind}",facts);
                    Console.WriteLine($"PASS tactical target seat={bank} near {kind}");
                }
                foreach(var kind in TacticalBoundaryHulls)
                    foreach(int margin in new[]{0,1})
                    {
                        var (tower,towerCut)=Load<TacticalTargetBoundaryInputs>(TargetBoundaryId(bank,kind,"tower",margin));
                        string boundary=$"seat-{bank}/{kind}/margin-{margin}";
                        object facts;
                        using (Scenario.TimedGameplay(tower,$"tower-{bank}-{kind}-{margin}"))
                            facts=StationaryGun(tower,towerCut);
                        ObserveTacticalTarget($"StationaryGun/{boundary}",facts);
                        Console.WriteLine($"PASS tactical target seat={bank} tower {kind} margin={margin}");
                        string sweep=TargetBoundaryId(bank,kind,"sweep",margin);
                        if(margin==0)
                        {
                            var (d,input)=Load<TacticalSweepInputs>(sweep);
                            using (Scenario.TimedGameplay(d,sweep+"-player"))
                                facts=SweepFace(d,input,false);
                            ObserveTacticalTarget($"SweepFace/{boundary}/player",facts);
                        }
                        else
                        {
                            var (d,input)=Load<TacticalTargetBoundaryInputs>(sweep);
                            using (Scenario.TimedGameplay(d,sweep+"-player"))
                                facts=SweepFace(d,SweepInput(input),false);
                            ObserveTacticalTarget($"SweepFace/{boundary}/player",facts);
                            Console.WriteLine($"PASS tactical target seat={bank} sweep {kind} margin={margin} player");
                            var (opponent,retry)=Load<TacticalTargetBoundaryInputs>(sweep);
                            using (Scenario.TimedGameplay(opponent,sweep+"-ai"))
                                facts=SweepFace(opponent,SweepInput(retry),true);
                            ObserveTacticalTarget($"SweepFace/{boundary}/AI",facts);
                            Console.WriteLine($"PASS tactical target seat={bank} sweep {kind} margin={margin} AI");
                            continue;
                        }
                        Console.WriteLine($"PASS tactical target seat={bank} sweep {kind} margin={margin} player");
                    }
                var (turn,carrier)=Load<TacticalTargetBoundaryInputs>(TargetBoundaryId(bank,Hull.Cradle,"turn",0));
                object turnFacts;
                using (Scenario.TimedGameplay(turn,$"turn-{bank}"))
                    turnFacts=TurnCarrier(turn,carrier);
                ObserveTacticalTarget($"TurnCarrier/seat-{bank}",turnFacts);
                Console.WriteLine($"PASS tactical target seat={bank} turn {carrier.Kind}");
                var (cancel,cancelCut)=Load<TacticalTargetBoundaryInputs>(TargetBoundaryId(bank,Hull.Worker,"cancel",0));
                object cancelFacts;
                using (Scenario.TimedGameplay(cancel,$"cancel-{bank}"))
                    cancelFacts=CancelSweep(cancel,cancelCut);
                ObserveTacticalTarget($"CancelSweep/seat-{bank}",cancelFacts);
                Console.WriteLine($"PASS tactical target seat={bank} cancel {cancelCut.Kind}");
                Console.WriteLine($"PASS bank {bank} large contact, 1 mm boundary, turning, player and rejected AI sweep, cancellation.");
            }
        }

        private static void ObserveTacticalTarget(string predicate,object facts) =>
            Scenario.ObserveOutcome($"TacticalTargets/{predicate}",facts,casePrefix:"RIDGE_ROLES.DuelChecks.TacticalTargets");

        private static readonly Hull[] TacticalNearHulls={Hull.Procession,Hull.Mover,Hull.Cradle,Hull.Hall,Hull.Clinic,
            Hull.Substation,Hull.Crane,Hull.Radiator,Hull.Workshop};
        private static readonly Hull[] TacticalBoundaryHulls={Hull.Procession,Hull.Hall};

        private static string TargetBoundaryId(int bank,Hull kind,string mode,int margin)
        {
            string hull=kind.ToString().ToLowerInvariant();
            return "tactical-target-" + (mode switch
            {
                "near" => $"near-{bank}-{hull}",
                "tower" => $"tower-{bank}-{hull}-{margin}",
                "sweep" => $"sweep-{bank}-{hull}" + (margin==0 ? "" : "-1"),
                "turn" => $"turn-{bank}",
                "cancel" => $"cancel-{bank}",
                _ => throw new ArgumentOutOfRangeException(nameof(mode))
            });
        }

        internal static IEnumerable<(string Id,int Bank,Hull Kind,string Mode,int Margin,int HistoryInputs)> TacticalTargetBoundaryRecipes()
        {
            for(int bank=0;bank<2;bank++)
            {
                foreach(var kind in TacticalNearHulls) yield return Entry(bank,kind,"near",0);
                foreach(var kind in TacticalBoundaryHulls)
                {
                    yield return Entry(bank,kind,"tower",0);
                    yield return Entry(bank,kind,"tower",1);
                    yield return Entry(bank,kind,"sweep",1);
                }
                yield return Entry(bank,Hull.Cradle,"turn",0);
                yield return Entry(bank,Hull.Worker,"cancel",0);
            }
            static (string,int,Hull,string,int,int) Entry(int bank,Hull kind,string mode,int margin) =>
                (TargetBoundaryId(bank,kind,mode,margin),bank,kind,mode,margin,mode=="cancel" ? 5 : 4);
        }

        internal static IEnumerable<Checks.Family> TacticalTargetFamilies()
        {
            const string prefix="DuelChecks.TacticalTargets.";
            foreach(int bank in new[]{0,1})
            {
                yield return Checks.Family.Probe(()=>RunTacticalBroadside(bank),prefix+$"Broadside.{bank}");
                foreach(var kind in new[]{Hull.Procession,Hull.Hall})
                    yield return Checks.Family.Probe(()=>RunTacticalSweep(bank,kind),prefix+$"Sweep.{bank}.{kind}");
            }
        }

        // All branches use this immutable surveyed authority and deposit draw.
        // Playback still verifies each bundle against it before reuse.
        private static readonly Lazy<RidgeMap> targetSurvey=new(() => Scenario.Situation.Proposals(RidgeMap.Generate(68231)));
        private static RidgeMap TacticalTargetSurvey() => targetSurvey.Value;

        private static Duel TargetBoard(RidgeMap board,int seat,Side side)
        {
            var cfg=Preset((GridField("weatherTicks"),0));
            var other=side==Side.FarShore?Side.Custodians:Side.FarShore;
            var d=Scenario.Open(Arena.Ridge,seat==0?side:other,seat==1?side:other,cfg,false,board,freePlacement:true);
            Require(d.Tick==0 && board.HasPrivateDeposits && board.SameSurvey(d.TestPhysicalDeposits) &&
                board.SameDeposits(d.TestPhysicalDeposits),"Tactical branch changed the opening survey or deposits");
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Target board readiness");
            return d;
        }

        // Stage the geometry on the occupied survey before issuing any order.
        // Both sides of each one-mm boundary need the same unobstructed lane.
        // Patrol fires from its station. Tower and Eccentric fire from the rim.
        private static (int X,int Y,int Edge,int GunX) TargetLane(Duel d,int seat,
            Hull kind,Hull gun,int direction,int margin=0,int turn=0)
        {
            var map=d.TestPhysicalDeposits;
            var size=d.Scale.Site(kind);
            int half=RidgeDesigns.Building(kind) || turn!=0 ? size.HalfX : size.HalfY;
            var weapon=d.Scale.Site(gun);
            int rim=gun==Hull.Patrol ? 0 : Math.Min(weapon.HalfX,weapon.HalfY);
            int range=d.Config.Range(gun);
            bool Open(int owner,Hull role,int x,int y)
            {
                if(RidgeStats.Mobile(role)) return d.OpenProjectStand(role,x,y);
                var lot=new RidgeSite(0,owner,role,x,y,scale:d.Scale);
                return map.Fits(lot) && d.IndustrialFootprintClear(lot);
            }
            foreach(var (x,y) in SurveyStands(map))
            {
                if(!Open(seat,kind,x,y) || map.Overhead(x,y)!=RidgeMap.Canopy.Open ||
                    turn!=0 && !map.TurnClear(kind,x,y,x,y-turn)) continue;
                int edge=x-direction*half;
                int station=edge-direction*(range+rim);
                bool Clear(int sx)
                {
                    if(!Open(1-seat,gun,sx,y) || !map.FireLine(sx,y,edge,y) ||
                        !map.FireLine(sx+direction*rim,y,edge,y)) return false;
                    if(gun!=Hull.Eccentric) return true;
                    int arc=d.Config.Speed(gun,Side.FarShore)*d.Config.Period(gun)/Duel.Rate;
                    return map.TurnClear(gun,sx,y-arc,sx,y+arc);
                }
                if(Clear(station) && (gun==Hull.Patrol || Clear(station-direction)))
                    return (x,y,edge,station-direction*margin);
            }
            throw new InvalidOperationException($"No clear {gun} lane to {kind} on {map.Code} seat {seat}");
        }

        internal sealed record TacticalTargetBoundaryInputs(int Bank,Hull Kind,string Mode,int Margin,
            int Gun,int Target,int Extra,int X,int Y,int Edge,int GunX,int GunY);
        private const int CarrierTurn=3000, CancelOffset=2300, CancelDepth=6000;

        internal static (Duel Game,TacticalTargetBoundaryInputs Inputs) AuthorTacticalTargetBoundary(
            int bank,Hull kind,string mode,int margin)
        {
            var d=TargetBoard(TacticalTargetSurvey(),bank,TacticalTargetSide(kind,mode));
            if(mode=="cancel")
            {
                var map=d.TestPhysicalDeposits;
                var p=OpenStrip(map,CancelDepth,CancelOffset,accept:(x,y)=>
                    d.OpenProjectStand(Hull.Eccentric,x,y) && d.OpenProjectStand(Hull.Worker,x,y+CancelDepth) &&
                    d.OpenProjectStand(Hull.Worker,x+CancelOffset,y+CancelDepth) && map.FireLine(x,y,x,y+CancelDepth) &&
                    map.FireLine(x,y,x+CancelOffset,y+CancelDepth) &&
                    map.TurnClear(Hull.Eccentric,x-CancelOffset,y,x+CancelOffset,y));
                int gun=d.StageLandmarkActor(bank,Hull.Eccentric,p.X,p.Y);
                int one=d.StageLandmarkActor(1-bank,Hull.Worker,p.X,p.Y+CancelDepth);
                int two=d.StageLandmarkActor(1-bank,Hull.Worker,p.X+CancelOffset,p.Y+CancelDepth);
                return (d,new TacticalTargetBoundaryInputs(bank,kind,mode,margin,gun,one,two,
                    p.X,p.Y+CancelDepth,0,p.X,p.Y));
            }
            else
            {
                Hull weapon=TacticalTargetWeapon(mode);
                int direction=mode=="sweep" ? 1-2*bank : 2*bank-1;
                var (x,y,edge,sx)=TargetLane(d,bank,kind,weapon,direction,margin,mode=="turn" ? CarrierTurn : 0);
                int gun=d.StageLandmarkActor(1-bank,weapon,sx,y);
                int target=d.StageLandmarkActor(bank,kind,x,y);
                return (d,new TacticalTargetBoundaryInputs(bank,kind,mode,margin,gun,target,0,x,y,edge,sx,y));
            }
        }

        private static Side TacticalTargetSide(Hull kind,string mode) => mode switch
        {
            "near" => RidgeDesigns.Get(kind).Side,
            "cancel" => Side.FarShore,
            _ => Side.Custodians
        };

        private static Hull TacticalTargetWeapon(string mode) => mode switch
        {
            "near" or "turn" => Hull.Patrol,
            "tower" => Hull.Tower,
            "sweep" or "cancel" => Hull.Eccentric,
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };

        internal static bool AtTacticalTargetBoundaryCut(Duel d,TacticalTargetBoundaryInputs input,
            int bank,Hull kind,string mode,int margin)
        {
            if(input.Bank!=bank || input.Kind!=kind || input.Mode!=mode || input.Margin!=margin ||
                d.Tick!=0 || !d.AllActiveSeatsReady || d.Solo || !d.StagedSource ||
                d.SourceSeed!=68231 || d.Config.WeatherTicks!=0 ||
                d.View(bank).Own!=TacticalTargetSide(kind,mode) || d.View(bank).Own==d.View(1-bank).Own) return false;

            bool cancel=mode=="cancel";
            int gunOwner=cancel ? bank : 1-bank, targetOwner=1-gunOwner;
            var gun=d.View(gunOwner).ReportedContact(input.Gun);
            var target=d.View(targetOwner).ReportedContact(input.Target);
            if(gun==null || gun.Seat!=gunOwner || gun.Kind!=TacticalTargetWeapon(mode) ||
                (gun.X,gun.Y)!=(input.GunX,input.GunY) || target==null || target.Seat!=targetOwner ||
                target.Kind!=kind || (target.X,target.Y)!=(input.X,input.Y)) return false;
            if(cancel)
                return (target.X,target.Y)==(gun.X,gun.Y+CancelDepth) && target.Id!=input.Extra &&
                    d.View(targetOwner).ReportedContact(input.Extra) is { Kind:Hull.Worker } extra &&
                    extra.Seat==targetOwner && (extra.X,extra.Y)==(gun.X+CancelOffset,gun.Y+CancelDepth);
            if(input.Extra!=0 || gun.Y!=target.Y) return false;
            var size=d.Scale.Site(kind);
            int half=RidgeDesigns.Building(kind) || mode=="turn" ? size.HalfX : size.HalfY;
            int direction=mode=="sweep" ? 1-2*bank : 2*bank-1;
            var weapon=d.Scale.Site(gun.Kind);
            int rim=gun.Kind==Hull.Patrol ? 0 : Math.Min(weapon.HalfX,weapon.HalfY);
            return input.Edge==target.X-direction*half &&
                gun.X==input.Edge-direction*(d.Config.Range(gun.Kind)+rim+margin);
        }

        private static TacticalSweepInputs SweepInput(TacticalTargetBoundaryInputs input) =>
            new(input.Bank,input.Kind,input.Margin,input.Gun,input.Target,input.X,input.Y,input.Edge);

        private static object NearFace(Duel d,TacticalTargetBoundaryInputs input)
        {
            int bank=input.Bank;
            var kind=input.Kind;
            int other=1-bank,dir=2*bank-1;
            int x=input.X,y=input.Y,edge=input.Edge,sx=input.GunX,gun=input.Gun,target=input.Target;
            Order(d,other,Maneuver.Operate,gun,(int)FieldOp.Deploy);
            var before=ShelterPacket(d,other);
            var actor=before.Units.Single(c=>c.Id==gun);
            var enemy=before.Units.Single(c=>c.Id==target);
            bool aimMatchesFace=RidgeTargeting.Point(actor,enemy)==(edge,y);
            bool canAttack=RidgeTargeting.CanAttack(before,actor,enemy);
            Require(actor.Detail.Deployed && aimMatchesFace && canAttack,"Near face unreachable "+kind);
            if(RidgeDesigns.Building(kind))
            {
                Require(before.Layout.Structures.Any(s=>s.Id==target) &&
                    before.Layout.FireLine(sx,y,edge,y) && !before.Layout.Clear(sx,y,edge,y) &&
                    !before.Layout.FireLine(sx,y,2*x-edge,y) &&
                    !before.Layout.FireLine(sx,y,2*x-edge+dir*2000,y),"Sight through "+kind);
            }
            bool selfAttackAccepted=d.Apply(other,new Directive(Maneuver.Attack,gun,gun));
            bool deployedAfterRejection=Actor(d,other,gun).Detail.Deployed;
            Require(!selfAttackAccepted && deployedAfterRejection,"Rejected attack uprooted a guard");
            Order(d,other,Maneuver.Attack,gun,target);
            bool deployedAfterOrder=Actor(d,other,gun).Detail.Deployed;
            Require(!deployedAfterOrder,"Accepted attack retained cover");
            d.Step();
            var firing=ShelterPacket(d,other);
            var station=firing.Units.Single(c=>c.Id==gun);
            var shot=CompleteGuardStrike(d,other,gun,target);
            bool impactMatchesFace=(shot.TX,shot.TY)==(edge,y);
            Require((station.X,station.Y)==(sx,y) && station.FiringAt==target &&
                shot.Damage>0 && impactMatchesFace,"Aimed at the wrong surface "+kind);
            bool impactVisible=ShelterPacket(d,other).Events.Contains(shot);
            Require(impactVisible,"Aimed at the wrong surface "+kind);
            bool? hiddenImpactSanitized=null;
            if(kind==Hull.Procession)
            {
                var victim=ShelterPacket(d,bank);
                var impact=victim.Events.Single(e=>e.Target==target);
                hiddenImpactSanitized=victim.Units.All(c=>c.Id!=gun) && impact.Source==-1 && impact.LaunchSerial==0 &&
                    impact.Tick==shot.Tick && impact.Damage==shot.Damage && impact.X==x && impact.Y==y &&
                    impact.TX==x && impact.TY==y;
                Require(hiddenImpactSanitized==true,"A hidden attacker disclosed the side of a long hull");
            }
            return new { GunId=actor.Id, GunSeat=actor.Seat, GunKind=actor.Kind.ToString(),
                TargetId=enemy.Id, TargetSeat=enemy.Seat, TargetKind=enemy.Kind.ToString(),
                CanAttack=canAttack, SelfAttackAccepted=selfAttackAccepted,
                DeployedAfterRejection=deployedAfterRejection, DeployedAfterOrder=deployedAfterOrder,
                shot.Damage, AimMatchesFace=aimMatchesFace, ImpactMatchesFace=impactMatchesFace,
                ImpactVisible=impactVisible, HiddenImpactSanitized=hiddenImpactSanitized };
        }

        private static object StationaryGun(Duel d,TacticalTargetBoundaryInputs input)
        {
            int bank=input.Bank,margin=input.Margin,y=input.Y,edge=input.Edge,gun=input.Gun,target=input.Target;
            var kind=input.Kind;
            Order(d,1-bank,Maneuver.Stance,gun,(int)FirePolicy.Hold);
            var report=ShelterPacket(d,1-bank);
            var tower=report.Units.Single(c=>c.Id==gun);
            var enemy=report.Units.Single(c=>c.Id==target);
            bool legal=margin==0;
            var line=RidgeTargeting.Shot(report,tower,enemy);
            int distance=Math.Abs(line.X-edge), range=d.Config.Range(Hull.Tower);
            bool aimMatchesFace=(line.TX,line.TY)==(edge,y);
            string previewError=$"Tower preview mismatch {kind} at {margin} mm";
            Require(aimMatchesFace && distance==range+margin,previewError);
            bool canAttack=RidgeTargeting.CanAttack(report,tower,enemy);
            Require(canAttack==legal,previewError);
            bool accepted=d.Apply(1-bank,new Directive(Maneuver.Attack,gun,target));
            Require(accepted==legal,previewError);
            d.Step();
            bool fired=ShelterPacket(d,1-bank).Events.Any(e=>e.Source==gun && e.Target==target && e.TX==edge);
            Require(fired==legal,$"Tower shot mismatch {kind} at {margin} mm");
            return new { GunId=tower.Id, GunSeat=tower.Seat, GunKind=tower.Kind.ToString(),
                TargetId=enemy.Id, TargetSeat=enemy.Seat, TargetKind=enemy.Kind.ToString(),
                Margin=Math.Abs(line.X-line.TX)-d.Config.Range(tower.Kind),
                Distance=distance, Range=range, AimMatchesFace=aimMatchesFace,
                CanAttack=canAttack, Accepted=accepted, Fired=fired };
        }

        private static object TurnCarrier(Duel d,TacticalTargetBoundaryInputs input)
        {
            int bank=input.Bank,x=input.X,y=input.Y,edge=input.Edge,gun=input.Gun,carrier=input.Target;
            d.Step();
            bool initiallyQuiet=d.View(1-bank).Events.All(e=>e.Source!=gun && e.Target!=carrier);
            Require(initiallyQuiet,"Guard fired through the empty broadside");
            March(d,bank,carrier,(x,y-CarrierTurn));
            d.Step();
            var report=ShelterPacket(d,1-bank);
            var turned=report.Units.Single(c=>c.Id==carrier);
            var firing=report.Units.Single(c=>c.Id==gun);
            bool tracksCarrier=firing.FiringAt==carrier;
            bool aimMatchesFace=RidgeTargeting.Point(firing,turned)==(edge,y);
            Require(turned.FaceX==0 && tracksCarrier && aimMatchesFace,
                "Automatic aim did not follow the new broadside");
            var impact=CompleteGuardStrike(d,1-bank,gun,carrier);
            bool impactMatchesFace=(impact.TX,impact.TY)==(edge,y);
            Require(impactMatchesFace,"Round missed the turned broadside");
            return new { GunId=firing.Id, GunSeat=firing.Seat, GunKind=firing.Kind.ToString(),
                TargetId=turned.Id, TargetSeat=turned.Seat, TargetKind=turned.Kind.ToString(),
                InitiallyQuiet=initiallyQuiet, turned.FaceX, TracksCarrier=tracksCarrier,
                AimMatchesFace=aimMatchesFace, ImpactMatchesFace=impactMatchesFace };
        }

        internal sealed record TacticalBroadsideInputs(int Bank,int Ship,int Gun,int X,int Y);

        internal static (Duel Game,TacticalBroadsideInputs Inputs) AuthorTacticalBroadside(int bank)
        {
            var d=TargetBoard(TacticalTargetSurvey(),bank,Side.Custodians);
            var map=d.TestPhysicalDeposits;
            int gap=d.Scale.Gap(Hull.Patrol,Hull.Procession);
            int run=gap+200;
            var (x,y)=OpenStrip(map,run,run,accept:(a,b)=>
                d.OpenProjectStand(Hull.Procession,a,b) && d.OpenProjectStand(Hull.Patrol,a,b+run) &&
                map.FireLine(a,b+run,a,b) && map.Overhead(a,b)==RidgeMap.Canopy.Open);
            int ship=d.StageLandmarkActor(bank,Hull.Procession,x,y);
            int gun=d.StageLandmarkActor(1-bank,Hull.Patrol,x,y+run);
            return (d,new TacticalBroadsideInputs(bank,ship,gun,x,y));
        }

        internal static bool AtTacticalBroadsideCut(Duel d,TacticalBroadsideInputs input,int bank)
        {
            if(input.Bank!=bank || !IsTacticalTargetStart(d,bank)) return false;
            return d.View(bank).ReportedContact(input.Ship) is { Kind:Hull.Procession } ship &&
                ship.Seat==bank && (ship.X,ship.Y)==(input.X,input.Y) &&
                d.View(1-bank).ReportedContact(input.Gun) is { Kind:Hull.Patrol } guard &&
                guard.Seat==1-bank && (guard.X,guard.Y)==(input.X,input.Y+d.Scale.Gap(Hull.Patrol,Hull.Procession)+200);
        }

        private static void RunTacticalBroadside(int bank)
        {
            var (d,input)=Scenario.Situation.Load<TacticalBroadsideInputs>($"tactical-target-broadside-{bank}");
            int ship=input.Ship,gun=input.Gun,x=input.X,y=input.Y;
            int gap=d.Scale.Gap(Hull.Patrol,Hull.Procession),run=gap+200;
            var hull=new RidgeSite(Actor(d,bank,ship));
            int wall=d.Scale.Wall(Hull.Patrol);
            var previous=(X:x,Y:y+run);
            bool Clear((int X,int Y) a,(int X,int Y) b) =>
                !hull.Blocks(b.X,b.Y,wall) && !hull.IntersectsPath(a.X,a.Y,b.X,b.Y,wall,wall,false);
            // A stationary broadside leaves a legal strip inside the turn
            // radius. A path through the body is illegal even with clear ends.
            var side=(X:x,Y:y+hull.HalfY+wall+RidgeLayout.Clearance);
            Require(side.Y-y<gap-1 && Clear(previous,side) && !Clear(previous,(x,y-run)),
                "Broadside needs clear lateral space and an obstructed centre line");
            Order(d,1-bank,Maneuver.Operate,gun,(int)FieldOp.Deploy);
            Order(d,1-bank,Maneuver.Attack,gun,ship);
            d.Step();
            var guard=Actor(d,1-bank,gun);
            Require(d.View(1-bank).Events.All(e=>e.Source!=gun && e.Target!=ship) && !guard.Detail.Deployed,
                "Guard fired at empty turning space");
            long tx=guard.TargetX-x,ty=guard.TargetY-y;
            bool goalOutsideTurningSpace=tx*tx+ty*ty>(long)gap*gap;
            Require(goalOutsideTurningSpace,"Pursuit assigned a stand inside turning space");
            int health=Actor(d,bank,ship).Health;
            bool inside=false;
            void CheckPass()
            {
                var p=d.PassageLocation(gun);
                var vehicle=Actor(d,bank,ship);
                long dx=p.X-x,dy=p.Y-y;
                bool room=dx*dx+dy*dy>=(long)(gap-1)*(gap-1);
                Require((vehicle.X,vehicle.Y)==(x,y) && vehicle.Heading==hull.Heading &&
                    Clear(previous,p),$"Guard crossed the parked broadside at tick {d.Tick}, {previous} to {p}");
                if(!room && !inside)
                {
                    Console.WriteLine($"Broadside {bank} tick={d.Tick} centre=({x},{y}) guard={p} turn={gap} wall={wall} edge={hull.Distance(p.X,p.Y):F1}");
                    inside=true;
                }
                previous=p;
            }
            CheckPass();
            for(int i=0;i<Duel.Rate*60;i++)
            {
                d.Step();
                CheckPass();
                if(i%Duel.Rate==0)
                {
                    var struck=Actor(d,bank,ship);
                    int damage=health-struck.Health;
                    if(damage>0)
                    {
                        var firing=Actor(d,1-bank,gun);
                        using (Scenario.TimingVerification())
                            ObserveTacticalTarget($"Broadside/seat-{bank}",new {
                                GunId=firing.Id, GunSeat=firing.Seat, GunKind=firing.Kind.ToString(),
                                TargetId=struck.Id, TargetSeat=struck.Seat, TargetKind=struck.Kind.ToString(),
                                Damage=damage, DamageObservedTick=d.Tick,
                                GoalOutsideTurningSpace=goalOutsideTurningSpace, EnteredTurningSpace=inside });
                        Console.WriteLine($"PASS bank {bank}: settled broadside, clear pursuit and actual Patrol hit");
                        return;
                    }
                }
            }
            throw new InvalidOperationException($"No legal approach from the side {d.PassageLocation(gun)}");
        }

        // The Eccentric orbits the pivot but fires at the near face. The AI
        // must stop a legal approach and reacquire on its next decision.
        internal sealed record TacticalSweepInputs(int Bank,Hull Kind,int Margin,int Gun,int Target,int X,int Y,int Edge);

        private static TacticalSweepInputs PlaceTacticalSweep(Duel d,int bank,Hull kind,int margin)
        {
            int other=1-bank,dir=2*other-1;
            var (x,y,edge,sx)=TargetLane(d,bank,kind,Hull.Eccentric,dir,margin);
            int gun=d.StageLandmarkActor(other,Hull.Eccentric,sx,y);
            int target=d.StageLandmarkActor(bank,kind,x,y);
            return new TacticalSweepInputs(bank,kind,margin,gun,target,x,y,edge);
        }

        internal static (Duel Game,TacticalSweepInputs Inputs) AuthorTacticalSweep(int bank,Hull kind)
        {
            var d=TargetBoard(TacticalTargetSurvey(),bank,Side.Custodians);
            return (d,PlaceTacticalSweep(d,bank,kind,0));
        }

        internal static bool AtTacticalSweepCut(Duel d,TacticalSweepInputs input,int bank,Hull kind)
        {
            if(input.Bank!=bank || input.Kind!=kind || input.Margin!=0 || !IsTacticalTargetStart(d,bank)) return false;
            var view=ShelterPacket(d,1-bank);
            if(view.ReportedContact(input.Gun) is not { Kind:Hull.Eccentric } gun || gun.Seat!=1-bank ||
                view.ReportedContact(input.Target) is not {} target || target.Kind!=kind || target.Seat!=bank ||
                (target.X,target.Y)!=(input.X,input.Y)) return false;
            var line=RidgeTargeting.Shot(view,gun,target);
            return (line.TX,line.TY)==(input.Edge,input.Y) &&
                Math.Abs(line.X-line.TX)==d.Config.Range(Hull.Eccentric);
        }

        private static bool IsTacticalTargetStart(Duel d,int bank) =>
            d.Tick==0 && d.AllActiveSeatsReady && !d.Solo && d.StagedSource && d.Config.WeatherTicks==0 &&
            d.View(bank).Own==Side.Custodians && d.View(1-bank).Own==Side.FarShore;

        internal static void VerifyTacticalTargetHistory(Duel d,RecordedMatch cut) =>
            VerifyTacticalTargetPrefix(d,cut,4);

        internal static void VerifyTacticalTargetBoundaryHistory(Duel d,RecordedMatch cut)
        {
            Require(cut.InputCount is 4 or 5,"Wrong tactical target boundary prefix length");
            VerifyTacticalTargetPrefix(d,cut,cut.InputCount);
        }

        private static void VerifyTacticalTargetPrefix(Duel d,RecordedMatch cut,int inputs)
        {
            Require(cut.StartTick==0 && cut.EndTick==0 && d.Tick==0 && cut.InputCount==inputs &&
                cut.Staged && !cut.StagedAtStart,"Tactical target lost the recorded deployment and placement prefix");
            for(int seat=0;seat<2;seat++)
            {
                var ready=cut.Input(seat);
                Require(ready.Origin==InputOrigin.Player && ready.Seat==seat && ready.Tick==0 &&
                    ready.Accepted && ready.Order.Same(Ready),"Missing original tactical target readiness");
            }
            for(int i=2;i<inputs;i++)
            {
                var placement=cut.Input(i);
                Require(placement.Origin==InputOrigin.Fixture && placement.Seat==-1 && placement.Tick==0 &&
                    placement.Accepted && placement.Data!=null,"Missing original tactical target placement");
            }
        }

        private static void RunTacticalSweep(int bank,Hull kind)
        {
            var (d,input)=Scenario.Situation.Load<TacticalSweepInputs>($"tactical-target-sweep-{bank}-{kind.ToString().ToLowerInvariant()}");
            object facts=SweepFace(d,input,true);
            using (Scenario.TimingVerification())
                ObserveTacticalTarget($"SweepFace/seat-{bank}/{kind}/margin-0/AI",facts);
            Console.WriteLine($"PASS bank {bank}: AI approach and legal sweep at {kind} firing boundary");
        }

        private static object SweepFace(Duel d,TacticalSweepInputs input,bool automatic)
        {
            int other=1-input.Bank,gun=input.Gun,target=input.Target;
            int x=input.X,y=input.Y,edge=input.Edge,margin=input.Margin;
            var kind=input.Kind;
            var initial=ShelterPacket(d,other);
            var actor=initial.Units.Single(c=>c.Id==gun);
            var enemy=initial.Units.Single(c=>c.Id==target);
            var line=RidgeTargeting.Shot(initial,actor,enemy);
            int distance=Math.Abs(line.X-edge), range=d.Config.Range(Hull.Eccentric);
            bool aimMatchesFace=(line.TX,line.TY)==(edge,y);
            Require(aimMatchesFace && distance==range+margin,
                $"Sweep did not straddle the firing boundary for {kind} at {margin} mm");
            bool legal=margin==0;
            bool? previewAllowed=null, accepted=null, approachStopped=null;
            if(automatic)
            {
                d.Step();
                Order(d,other,Maneuver.Attack,gun,target);
                Require(Actor(d,other,gun).State==Work.Attack,"Missing approach");
                d.Think(other);
                approachStopped=Actor(d,other,gun).State==Work.Idle;
                Require(approachStopped==legal,
                    $"AI approach changed at {margin} mm from {kind}");
                if(legal)
                {
                    Advance(d,d.Config.ThinkTicks);
                    d.Think(other);
                }
            }
            else
            {
                string error=$"Sweep preview or order at {margin} mm from {kind}";
                previewAllowed=RidgeActions.Need(initial,actor,FieldOp.Sweep,target)=="";
                Require(previewAllowed==legal,error);
                accepted=d.Apply(other,new Directive(Maneuver.Operate,gun,(int)FieldOp.Sweep,target));
                Require(accepted==legal,error);
                d.Step();
            }
            var report=ShelterPacket(d,other);
            var pass=report.Units.Single(c=>c.Id==gun).Detail;
            bool sweeping=pass.Mode==FieldOp.Sweep;
            bool? pivotMatchesTarget=legal ? pass.Target==target && pass.OriginX==x && pass.OriginY==y : null;
            string sweepError=$"Sweep target or pivot at {margin} mm from {kind}, AI={automatic}";
            Require(sweeping==legal && (!legal || pivotMatchesTarget==true),sweepError);
            bool fired=report.Events.Any(e=>e.Target==target && e.Source==gun && e.TX==edge);
            Require(fired==legal,sweepError);
            return new { GunId=actor.Id, GunSeat=actor.Seat, GunKind=actor.Kind.ToString(),
                TargetId=enemy.Id, TargetSeat=enemy.Seat, TargetKind=enemy.Kind.ToString(),
                Margin=Math.Abs(line.X-line.TX)-d.Config.Range(actor.Kind),
                Distance=distance, Range=range, AimMatchesFace=aimMatchesFace,
                PreviewAllowed=previewAllowed, Accepted=accepted, ApproachStopped=approachStopped,
                Sweeping=sweeping, PivotMatchesTarget=pivotMatchesTarget, Fired=fired };
        }

        private static object CancelSweep(Duel d,TacticalTargetBoundaryInputs input)
        {
            int bank=input.Bank,gun=input.Gun,one=input.Target,two=input.Extra;
            Order(d,bank,Maneuver.Operate,gun,(int)FieldOp.Sweep,one);
            d.Step();
            bool selfAttackAccepted=d.Apply(bank,new Directive(Maneuver.Attack,gun,gun));
            var afterRejection=Actor(d,bank,gun);
            bool sweepAfterRejection=afterRejection.Detail.Mode==FieldOp.Sweep;
            Require(!selfAttackAccepted && sweepAfterRejection,"Rejected focus interrupted sweep");
            var originalTarget=Actor(d,1-bank,afterRejection.Detail.Target);
            Order(d,bank,Maneuver.Attack,gun,two);
            var shot=ShelterPacket(d,bank).Units.Single(c=>c.Id==gun);
            bool sweepEnded=shot.Detail.Mode==FieldOp.None;
            bool focusedNewTarget=shot.AttackId==two;
            const string error="Manual focus kept sweep, skipped cooling or lost target";
            Require(sweepEnded && shot.Detail.Charge>0 && focusedNewTarget,error);
            bool restartAccepted=d.Apply(bank,new Directive(Maneuver.Operate,gun,(int)FieldOp.Sweep,one));
            Require(!restartAccepted,error);
            var nextTarget=Actor(d,1-bank,shot.AttackId);
            return new { GunId=shot.Id, GunSeat=shot.Seat, GunKind=shot.Kind.ToString(),
                TargetId=originalTarget.Id, TargetSeat=originalTarget.Seat, TargetKind=originalTarget.Kind.ToString(),
                NextTargetId=nextTarget.Id, NextTargetSeat=nextTarget.Seat, NextTargetKind=nextTarget.Kind.ToString(),
                SelfAttackAccepted=selfAttackAccepted, SweepAfterRejection=sweepAfterRejection,
                SweepEnded=sweepEnded, shot.Detail.Charge, FocusedNewTarget=focusedNewTarget,
                RestartAccepted=restartAccepted };
        }
    }
}
