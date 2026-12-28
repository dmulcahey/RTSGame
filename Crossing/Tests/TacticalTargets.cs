#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        public static void TacticalTargets()
        {
            for(int bank=0;bank<2;bank++)
            {
                foreach(Hull kind in new[]{Hull.Procession,Hull.Mover,Hull.Cradle,Hull.Hall,Hull.Clinic,
                    Hull.Substation,Hull.Crane,Hull.Radiator,Hull.Workshop})
                    NearFace(bank,kind);
                foreach(Hull kind in new[]{Hull.Procession,Hull.Hall})
                    foreach(int margin in new[]{0,1})
                    {
                        StationaryGun(bank,kind,margin);
                        SweepFace(bank,kind,margin,false);
                        SweepFace(bank,kind,margin,true);
                    }
                TurnCarrier(bank);
                Broadside(bank);
                CancelSweep(bank);
                Console.WriteLine($"PASS bank {bank} large contact, 1 mm boundary, turning and broadside pursuit, player and AI sweep, cancellation.");
            }
        }

        private static Duel TargetBoard(int seat,Side side)
        {
            var board=RidgeMap.Generate(68231);
            var cfg=Preset((GridField("weatherTicks"),0));
            var other=side==Side.FarShore?Side.Custodians:Side.FarShore;
            var d=Scenario.Open(Arena.Ridge,seat==0?side:other,seat==1?side:other,cfg,false,board,freePlacement:true);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Target board readiness");
            return d;
        }

        private static void NearFace(int bank,Hull kind)
        {
            var body=RidgeDesigns.Get(kind);
            var d=TargetBoard(bank,body.Side);
            int other=1-bank,dir=2*bank-1;
            int x=OriginX+dir*150000,y=SouthY-150000;
            bool fixedSite=RidgeDesigns.Building(kind);
            int edge=x-dir*(fixedSite?body.Width:body.Depth)/2;
            int sx=edge-dir*d.Config.Range(Hull.Patrol);
            int gun=d.StageLandmarkActor(other,Hull.Patrol,sx,y);
            int target=d.StageLandmarkActor(bank,kind,x,y);
            Order(d,other,Maneuver.Operate,gun,(int)FieldOp.Deploy);
            var before=ShelterPacket(d,other);
            var actor=before.Units.Single(c=>c.Id==gun);
            var enemy=before.Units.Single(c=>c.Id==target);
            Require(actor.Detail.Deployed && RidgeTargeting.Point(actor,enemy)==(edge,y) &&
                RidgeTargeting.CanAttack(before,actor,enemy),"Near face unreachable "+kind);
            if(fixedSite)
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

        private static void StationaryGun(int bank,Hull kind,int margin)
        {
            var d=TargetBoard(bank,Side.Custodians);
            int dir=2*bank-1,x=OriginX+dir*150000,y=SouthY-150000;
            var body=RidgeDesigns.Get(kind);
            int edge=x-dir*(body.Speed==0?body.Width:body.Depth)/2;
            int gun=d.StageLandmarkActor(1-bank,Hull.Tower,edge-dir*(d.Config.Range(Hull.Tower)+margin),y);
            int target=d.StageLandmarkActor(bank,kind,x,y);
            Order(d,1-bank,Maneuver.Stance,gun,(int)FirePolicy.Hold);
            var report=ShelterPacket(d,1-bank);
            var tower=report.Units.Single(c=>c.Id==gun);
            var enemy=report.Units.Single(c=>c.Id==target);
            bool legal=margin==0;
            Require(RidgeTargeting.CanAttack(report,tower,enemy)==legal &&
                d.Apply(1-bank,new Directive(Maneuver.Attack,gun,target))==legal,
                $"Tower preview mismatch {kind} at {margin} mm");
            d.Step();
            Require(ShelterPacket(d,1-bank).Events.Any(e=>e.Source==gun && e.Target==target && e.TX==edge)==legal,
                $"Tower shot mismatch {kind} at {margin} mm");
        }

        private static void TurnCarrier(int bank)
        {
            var d=TargetBoard(bank,Side.Custodians);
            int dir=2*bank-1,x=OriginX+dir*150000,y=SouthY-150000;
            int edge=x-dir*RidgeDesigns.Get(Hull.Cradle).Width/2;
            int gun=d.StageLandmarkActor(1-bank,Hull.Patrol,edge-dir*d.Config.Range(Hull.Patrol),y);
            int carrier=d.StageLandmarkActor(bank,Hull.Cradle,x,y);
            d.Step();
            Require(d.View(1-bank).Events.All(e=>e.Source!=gun && e.Target!=carrier),
                "Guard fired through the empty broadside");
            March(d,bank,carrier,(x,y-3000));
            d.Step();
            var report=ShelterPacket(d,1-bank);
            var turned=report.Units.Single(c=>c.Id==carrier);
            var firing=report.Units.Single(c=>c.Id==gun);
            Require(turned.FaceX==0 && firing.FiringAt==carrier && RidgeTargeting.Point(firing,turned)==(edge,y),
                "Automatic aim did not follow the new broadside");
            var impact=CompleteGuardStrike(d,1-bank,gun,carrier);
            Require((impact.TX,impact.TY)==(edge,y),"Round missed the turned broadside");
        }

        private static void Broadside(int bank)
        {
            var d=TargetBoard(bank,Side.Custodians);
            int x=OriginX+(2*bank-1)*150000,y=SouthY-150000;
            int gap=Duel.Gap(Hull.Patrol,Hull.Procession);
            int ship=d.StageLandmarkActor(bank,Hull.Procession,x,y);
            int gun=d.StageLandmarkActor(1-bank,Hull.Patrol,x,y+gap+200);
            Order(d,1-bank,Maneuver.Operate,gun,(int)FieldOp.Deploy);
            Order(d,1-bank,Maneuver.Attack,gun,ship);
            d.Step();
            Require(d.View(1-bank).Events.All(e=>e.Source!=gun && e.Target!=ship) && !Actor(d,1-bank,gun).Detail.Deployed,
                "Guard fired at empty turning space");
            int health=Actor(d,bank,ship).Health;
            for(int i=0;i<Duel.Rate*60;i++)
            {
                d.Step();
                var p=d.PassageLocation(gun);
                long dx=p.X-x,dy=p.Y-y;
                Require(dx*dx+dy*dy>=(long)(gap-1)*(gap-1),"Guard entered turning space");
                if(i%Duel.Rate==0 && Actor(d,bank,ship).Health<health) return;
            }
            throw new InvalidOperationException($"No legal approach from the side {d.PassageLocation(gun)}");
        }

        // The Eccentric orbits the pivot but fires at the near face. The AI
        // must stop a legal approach and reacquire on its next decision.
        private static void SweepFace(int bank,Hull kind,int margin,bool automatic)
        {
            int other=1-bank,dir=2*other-1;
            var d=TargetBoard(bank,Side.Custodians);
            var body=RidgeDesigns.Get(kind);
            int x=OriginX+dir*150000,y=SouthY-150000;
            int edge=x-dir*(RidgeDesigns.Building(kind)?body.Width:body.Depth)/2;
            int sx=edge-dir*(d.Config.Range(Hull.Eccentric)+margin);
            int gun=d.StageLandmarkActor(other,Hull.Eccentric,sx,y);
            int target=d.StageLandmarkActor(bank,kind,x,y);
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
                var v=ShelterPacket(d,other);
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

        private static void CancelSweep(int bank)
        {
            var d=TargetBoard(bank,Side.FarShore);
            var p=d.View(bank).Layout.SurveyPoint(bank,100000,198743);
            int gun=d.StageLandmarkActor(bank,Hull.Eccentric,p.X,p.Y);
            int one=d.StageLandmarkActor(1-bank,Hull.Worker,p.X,p.Y+6000);
            int two=d.StageLandmarkActor(1-bank,Hull.Worker,p.X+2300,p.Y+6000);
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
