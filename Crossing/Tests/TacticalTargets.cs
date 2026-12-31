#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal sealed record RawPreparationMarker2a871752ebe67ee8(int Other, int Gun, int Target, int Sx, int Y, int Edge, global::Crossing.Hull Kind, int Bank, int X);
        internal sealed record RawPreparationMarker291fbb0b9abb5d33(int Other, int Gun, int Target, int Sx, int Y, int Edge, global::Crossing.Hull Kind, int Bank, int X);
        internal sealed record RawPreparationMarker9ef089d31b5990c9(int Bank, int Gun, int Target, int Edge, bool Legal, global::Crossing.Hull Kind, int Margin);
        internal sealed record RawPreparationMarkerbbccef7635cdddcc(int Bank, int Carrier, int X, int Y, int Gun, int Edge);
        internal sealed record RawPreparationMarker1a4c27ea8ecd0b88();
        internal sealed record RawPreparationMarker0b7156a142032c3f(int Bank, int Gun, int Two, int One);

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
                    using (Scenario.TimedGameplay(d,$"near-{bank}-{kind}"))
                        NearFace(d,input);
                    Console.WriteLine($"PASS tactical target seat={bank} near {kind}");
                }
                foreach(var kind in TacticalBoundaryHulls)
                    foreach(int margin in new[]{0,1})
                    {
                        var (tower,towerCut)=Load<TacticalTargetBoundaryInputs>(TargetBoundaryId(bank,kind,"tower",margin));
                        using (Scenario.TimedGameplay(tower,$"tower-{bank}-{kind}-{margin}"))
                            StationaryGun(tower,towerCut);
                        Console.WriteLine($"PASS tactical target seat={bank} tower {kind} margin={margin}");
                        string sweep=TargetBoundaryId(bank,kind,"sweep",margin);
                        if(margin==0)
                        {
                            var (d,input)=Load<TacticalSweepInputs>(sweep);
                            using (Scenario.TimedGameplay(d,sweep+"-player"))
                                SweepFace(d,input,false);
                        }
                        else
                        {
                            var (d,input)=Load<TacticalTargetBoundaryInputs>(sweep);
                            using (Scenario.TimedGameplay(d,sweep+"-player"))
                                SweepFace(d,SweepInput(input),false);
                            Console.WriteLine($"PASS tactical target seat={bank} sweep {kind} margin={margin} player");
                            var (opponent,retry)=Load<TacticalTargetBoundaryInputs>(sweep);
                            using (Scenario.TimedGameplay(opponent,sweep+"-ai"))
                                SweepFace(opponent,SweepInput(retry),true);
                            Console.WriteLine($"PASS tactical target seat={bank} sweep {kind} margin={margin} AI");
                            continue;
                        }
                        Console.WriteLine($"PASS tactical target seat={bank} sweep {kind} margin={margin} player");
                    }
                var (turn,carrier)=Load<TacticalTargetBoundaryInputs>(TargetBoundaryId(bank,Hull.Cradle,"turn",0));
                using (Scenario.TimedGameplay(turn,$"turn-{bank}"))
                    TurnCarrier(turn,carrier);
                Console.WriteLine($"PASS tactical target seat={bank} turn {carrier.Kind}");
                var (cancel,cancelCut)=Load<TacticalTargetBoundaryInputs>(TargetBoundaryId(bank,Hull.Worker,"cancel",0));
                using (Scenario.TimedGameplay(cancel,$"cancel-{bank}"))
                    CancelSweep(cancel,cancelCut);
                Console.WriteLine($"PASS tactical target seat={bank} cancel {cancelCut.Kind}");
                Console.WriteLine($"PASS bank {bank} large contact, 1 mm boundary, turning, player and rejected AI sweep, cancellation.");
            }
        }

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

        private static void NearFace(Duel d,TacticalTargetBoundaryInputs input)
        {
            int bank=input.Bank;
            var kind=input.Kind;
            int other=1-bank,dir=2*bank-1;
            int x=input.X,y=input.Y,edge=input.Edge,sx=input.GunX,gun=input.Gun,target=input.Target;
            Order(d,other,Maneuver.Operate,gun,(int)FieldOp.Deploy);
            var before=ShelterPacket(d,other);
            var actor=before.Units.Single(c=>c.Id==gun);
            var enemy=before.Units.Single(c=>c.Id==target);
            Require(actor.Detail.Deployed && RidgeTargeting.Point(actor,enemy)==(edge,y) &&
                RidgeTargeting.CanAttack(before,actor,enemy),"Near face unreachable "+kind);
            if(RidgeDesigns.Building(kind))
            {
                Require(before.Layout.Structures.Any(s=>s.Id==target) &&
                    before.Layout.FireLine(sx,y,edge,y) && !before.Layout.Clear(sx,y,edge,y) &&
                    !before.Layout.FireLine(sx,y,2*x-edge,y) &&
                    !before.Layout.FireLine(sx,y,2*x-edge+dir*2000,y),"Sight through "+kind);
            }
            Require(!d.Apply(other,new Directive(Maneuver.Attack,gun,gun)) &&
                Actor(d,other,gun).Detail.Deployed,"Rejected attack uprooted a guard");
            if (Scenario.Situation.WantsPreparationMarker("raw-nearface-2a871752ebe67ee8"))
                Scenario.Situation.MarkPreparation("raw-nearface-2a871752ebe67ee8",d,new RawPreparationMarker2a871752ebe67ee8(other, gun, target, sx, y, edge, kind, bank, x));
            Order(d,other,Maneuver.Attack,gun,target);
            Require(!Actor(d,other,gun).Detail.Deployed,"Accepted attack retained cover");
            if (Scenario.Situation.WantsPreparationMarker("raw-nearface-291fbb0b9abb5d33"))
                Scenario.Situation.MarkPreparation("raw-nearface-291fbb0b9abb5d33",d,new RawPreparationMarker291fbb0b9abb5d33(other, gun, target, sx, y, edge, kind, bank, x));
            d.Step();
            var firing=ShelterPacket(d,other);
            var station=firing.Units.Single(c=>c.Id==gun);
            var shot=CompleteGuardStrike(d,other,gun,target);
            Require((station.X,station.Y)==(sx,y) && station.FiringAt==target &&
                shot.Damage>0 && shot.TX==edge && shot.TY==y &&
                ShelterPacket(d,other).Events.Contains(shot),"Aimed at the wrong surface "+kind);
            if(kind==Hull.Procession)
            {
                var victim=ShelterPacket(d,bank);
                var impact=victim.Events.Single(e=>e.Target==target);
                Require(victim.Units.All(c=>c.Id!=gun) && impact.Source==-1 && impact.LaunchSerial==0 &&
                    impact.Tick==shot.Tick && impact.Damage==shot.Damage && impact.X==x && impact.Y==y &&
                    impact.TX==x && impact.TY==y,"A hidden attacker disclosed the side of a long hull");
            }
        }

        private static void StationaryGun(Duel d,TacticalTargetBoundaryInputs input)
        {
            int bank=input.Bank,margin=input.Margin,y=input.Y,edge=input.Edge,gun=input.Gun,target=input.Target;
            var kind=input.Kind;
            Order(d,1-bank,Maneuver.Stance,gun,(int)FirePolicy.Hold);
            var report=ShelterPacket(d,1-bank);
            var tower=report.Units.Single(c=>c.Id==gun);
            var enemy=report.Units.Single(c=>c.Id==target);
            bool legal=margin==0;
            var line=RidgeTargeting.Shot(report,tower,enemy);
            Require((line.TX,line.TY)==(edge,y) && Math.Abs(line.X-edge)==d.Config.Range(Hull.Tower)+margin &&
                RidgeTargeting.CanAttack(report,tower,enemy)==legal &&
                d.Apply(1-bank,new Directive(Maneuver.Attack,gun,target))==legal,
                $"Tower preview mismatch {kind} at {margin} mm");
            if (Scenario.Situation.WantsPreparationMarker("raw-stationarygun-9ef089d31b5990c9"))
                Scenario.Situation.MarkPreparation("raw-stationarygun-9ef089d31b5990c9",d,new RawPreparationMarker9ef089d31b5990c9(bank, gun, target, edge, legal, kind, margin));
            d.Step();
            Require(ShelterPacket(d,1-bank).Events.Any(e=>e.Source==gun && e.Target==target && e.TX==edge)==legal,
                $"Tower shot mismatch {kind} at {margin} mm");
        }

        private static void TurnCarrier(Duel d,TacticalTargetBoundaryInputs input)
        {
            int bank=input.Bank,x=input.X,y=input.Y,edge=input.Edge,gun=input.Gun,carrier=input.Target;
            d.Step();
            Require(d.View(1-bank).Events.All(e=>e.Source!=gun && e.Target!=carrier),
                "Guard fired through the empty broadside");
            if (Scenario.Situation.WantsPreparationMarker("raw-turncarrier-bbccef7635cdddcc"))
                Scenario.Situation.MarkPreparation("raw-turncarrier-bbccef7635cdddcc",d,new RawPreparationMarkerbbccef7635cdddcc(bank, carrier, x, y, gun, edge));
            March(d,bank,carrier,(x,y-CarrierTurn));
            d.Step();
            var report=ShelterPacket(d,1-bank);
            var turned=report.Units.Single(c=>c.Id==carrier);
            var firing=report.Units.Single(c=>c.Id==gun);
            Require(turned.FaceX==0 && firing.FiringAt==carrier && RidgeTargeting.Point(firing,turned)==(edge,y),
                "Automatic aim did not follow the new broadside");
            var impact=CompleteGuardStrike(d,1-bank,gun,carrier);
            Require((impact.TX,impact.TY)==(edge,y),"Round missed the turned broadside");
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
            Require(tx*tx+ty*ty>(long)gap*gap,"Pursuit assigned a stand inside turning space");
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
                if(i%Duel.Rate==0 && Actor(d,bank,ship).Health<health)
                {
                    Console.WriteLine($"PASS bank {bank}: settled broadside, clear pursuit and actual Patrol hit");
                    return;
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
            SweepFace(d,input,true);
            Console.WriteLine($"PASS bank {bank}: AI approach and legal sweep at {kind} firing boundary");
        }

        private static void SweepFace(Duel d,TacticalSweepInputs input,bool automatic)
        {
            int other=1-input.Bank,gun=input.Gun,target=input.Target;
            int x=input.X,y=input.Y,edge=input.Edge,margin=input.Margin;
            var kind=input.Kind;
            var initial=ShelterPacket(d,other);
            var line=RidgeTargeting.Shot(initial,initial.Units.Single(c=>c.Id==gun),initial.Units.Single(c=>c.Id==target));
            Require((line.TX,line.TY)==(edge,y) && Math.Abs(line.X-edge)==d.Config.Range(Hull.Eccentric)+margin,
                $"Sweep did not straddle the firing boundary for {kind} at {margin} mm");
            bool legal=margin==0;
            if(automatic)
            {
                d.Step();
                Order(d,other,Maneuver.Attack,gun,target);
                Require(Actor(d,other,gun).State==Work.Attack,"Missing approach");
                d.Think(other);
                Require((Actor(d,other,gun).State==Work.Idle)==legal,
                    $"AI approach changed at {margin} mm from {kind}");
                if(legal)
                {
                    Advance(d,d.Config.ThinkTicks);
                    d.Think(other);
                }
            }
            else
            {
                var v=initial;
                var actor=v.Units.Single(c=>c.Id==gun);
                Require((RidgeActions.Need(v,actor,FieldOp.Sweep,target)=="")==legal &&
                    d.Apply(other,new Directive(Maneuver.Operate,gun,(int)FieldOp.Sweep,target))==legal,
                    $"Sweep preview or order at {margin} mm from {kind}");
                if (Scenario.Situation.WantsPreparationMarker("raw-sweepface-1a4c27ea8ecd0b88"))
                    Scenario.Situation.MarkPreparation("raw-sweepface-1a4c27ea8ecd0b88",d,new RawPreparationMarker1a4c27ea8ecd0b88());
                d.Step();
            }
            var report=ShelterPacket(d,other);
            var pass=report.Units.Single(c=>c.Id==gun).Detail;
            Require((pass.Mode==FieldOp.Sweep)==legal &&
                (!legal || pass.Target==target && pass.OriginX==x && pass.OriginY==y) &&
                report.Events.Any(e=>e.Target==target && e.Source==gun && e.TX==edge)==legal,
                $"Sweep target or pivot at {margin} mm from {kind}, AI={automatic}");
        }

        private static void CancelSweep(Duel d,TacticalTargetBoundaryInputs input)
        {
            int bank=input.Bank,gun=input.Gun,one=input.Target,two=input.Extra;
            Order(d,bank,Maneuver.Operate,gun,(int)FieldOp.Sweep,one);
            d.Step();
            Require(!d.Apply(bank,new Directive(Maneuver.Attack,gun,gun)) &&
                Actor(d,bank,gun).Detail.Mode==FieldOp.Sweep,"Rejected focus interrupted sweep");
            if (Scenario.Situation.WantsPreparationMarker("raw-cancelsweep-0b7156a142032c3f"))
                Scenario.Situation.MarkPreparation("raw-cancelsweep-0b7156a142032c3f",d,new RawPreparationMarker0b7156a142032c3f(bank, gun, two, one));
            Order(d,bank,Maneuver.Attack,gun,two);
            var shot=ShelterPacket(d,bank).Units.Single(c=>c.Id==gun);
            Require(shot.Detail.Mode==FieldOp.None && shot.Detail.Charge>0 && shot.AttackId==two &&
                !d.Apply(bank,new Directive(Maneuver.Operate,gun,(int)FieldOp.Sweep,one)),
                "Manual focus kept sweep, skipped cooling or lost target");
        }
    }
}
