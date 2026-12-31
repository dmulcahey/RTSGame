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
            // A seed fixes terrain only. Hold the authority's deposit draw
            // fixed across both sides of each firing boundary as well.
            var board=TacticalTargetSurvey();
            for(int bank=0;bank<2;bank++)
            {
                Duel Start(Side side)=>TargetBoard(board,bank,side);
                foreach(Hull kind in new[]{Hull.Procession,Hull.Mover,Hull.Cradle,Hull.Hall,Hull.Clinic,
                    Hull.Substation,Hull.Crane,Hull.Radiator,Hull.Workshop})
                    NearFace(Start(RidgeDesigns.Get(kind).Side),bank,kind);
                foreach(Hull kind in new[]{Hull.Procession,Hull.Hall})
                    foreach(int margin in new[]{0,1})
                    {
                        StationaryGun(Start(Side.Custodians),bank,kind,margin);
                        SweepFace(Start(Side.Custodians),bank,kind,margin,false);
                        if(margin!=0) SweepFace(Start(Side.Custodians),bank,kind,margin,true);
                    }
                TurnCarrier(Start(Side.Custodians),bank);
                CancelSweep(Start(Side.FarShore),bank);
                Console.WriteLine($"PASS bank {bank} large contact, 1 mm boundary, turning, player and rejected AI sweep, cancellation.");
            }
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

        private static RidgeMap TacticalTargetSurvey() =>
            Scenario.Situation.Proposals(RidgeMap.Generate(68231));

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

        private static void NearFace(Duel d,int bank,Hull kind)
        {
            int other=1-bank,dir=2*bank-1;
            var (x,y,edge,sx)=TargetLane(d,bank,kind,Hull.Patrol,dir);
            int gun=d.StageLandmarkActor(other,Hull.Patrol,sx,y);
            int target=d.StageLandmarkActor(bank,kind,x,y);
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
            Order(d,other,Maneuver.Attack,gun,target);
            Require(!Actor(d,other,gun).Detail.Deployed,"Accepted attack retained cover");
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

        private static void StationaryGun(Duel d,int bank,Hull kind,int margin)
        {
            var (x,y,edge,sx)=TargetLane(d,bank,kind,Hull.Tower,2*bank-1,margin);
            int gun=d.StageLandmarkActor(1-bank,Hull.Tower,sx,y);
            int target=d.StageLandmarkActor(bank,kind,x,y);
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
            d.Step();
            Require(ShelterPacket(d,1-bank).Events.Any(e=>e.Source==gun && e.Target==target && e.TX==edge)==legal,
                $"Tower shot mismatch {kind} at {margin} mm");
        }

        private static void TurnCarrier(Duel d,int bank)
        {
            const int turn=3000;
            var (x,y,edge,sx)=TargetLane(d,bank,Hull.Cradle,Hull.Patrol,2*bank-1,turn:turn);
            int gun=d.StageLandmarkActor(1-bank,Hull.Patrol,sx,y);
            int carrier=d.StageLandmarkActor(bank,Hull.Cradle,x,y);
            d.Step();
            Require(d.View(1-bank).Events.All(e=>e.Source!=gun && e.Target!=carrier),
                "Guard fired through the empty broadside");
            March(d,bank,carrier,(x,y-turn));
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

        internal static void VerifyTacticalTargetHistory(Duel d,RecordedMatch cut)
        {
            Require(cut.StartTick==0 && cut.EndTick==0 && d.Tick==0 && cut.InputCount==4 &&
                cut.Staged && !cut.StagedAtStart,"Tactical target lost the recorded deployment and placement prefix");
            for(int seat=0;seat<2;seat++)
            {
                var ready=cut.Input(seat);
                Require(ready.Origin==InputOrigin.Player && ready.Seat==seat && ready.Tick==0 &&
                    ready.Accepted && ready.Order.Same(Ready),"Missing original tactical target readiness");
                var placement=cut.Input(seat+2);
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

        private static void SweepFace(Duel d,int bank,Hull kind,int margin,bool automatic) =>
            SweepFace(d,PlaceTacticalSweep(d,bank,kind,margin),automatic);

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
                d.Step();
            }
            var report=ShelterPacket(d,other);
            var pass=report.Units.Single(c=>c.Id==gun).Detail;
            Require((pass.Mode==FieldOp.Sweep)==legal &&
                (!legal || pass.Target==target && pass.OriginX==x && pass.OriginY==y) &&
                report.Events.Any(e=>e.Target==target && e.Source==gun && e.TX==edge)==legal,
                $"Sweep target or pivot at {margin} mm from {kind}, AI={automatic}");
        }

        private static void CancelSweep(Duel d,int bank)
        {
            var map=d.TestPhysicalDeposits;
            const int offset=2300,depth=6000;
            var p=OpenStrip(map,depth,offset,accept:(x,y)=>
                d.OpenProjectStand(Hull.Eccentric,x,y) && d.OpenProjectStand(Hull.Worker,x,y+depth) &&
                d.OpenProjectStand(Hull.Worker,x+offset,y+depth) && map.FireLine(x,y,x,y+depth) &&
                map.FireLine(x,y,x+offset,y+depth) && map.TurnClear(Hull.Eccentric,x-offset,y,x+offset,y));
            int gun=d.StageLandmarkActor(bank,Hull.Eccentric,p.X,p.Y);
            int one=d.StageLandmarkActor(1-bank,Hull.Worker,p.X,p.Y+depth);
            int two=d.StageLandmarkActor(1-bank,Hull.Worker,p.X+offset,p.Y+depth);
            Order(d,bank,Maneuver.Operate,gun,(int)FieldOp.Sweep,one);
            d.Step();
            Require(!d.Apply(bank,new Directive(Maneuver.Attack,gun,gun)) &&
                Actor(d,bank,gun).Detail.Mode==FieldOp.Sweep,"Rejected focus interrupted sweep");
            Order(d,bank,Maneuver.Attack,gun,two);
            var shot=ShelterPacket(d,bank).Units.Single(c=>c.Id==gun);
            Require(shot.Detail.Mode==FieldOp.None && shot.Detail.Charge>0 && shot.AttackId==two &&
                !d.Apply(bank,new Directive(Maneuver.Operate,gun,(int)FieldOp.Sweep,one)),
                "Manual focus kept sweep, skipped cooling or lost target");
        }
    }
}
