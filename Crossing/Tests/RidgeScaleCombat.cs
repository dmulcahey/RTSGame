#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Only positions, ammunition, initial stance and the empty economy
        // are staged. Movement, visibility, orders and damage run normally.
        internal int StageScaleActor(int seat,Hull kind,(int X,int Y) position,int heading=0,bool hold=false)
        {
            var __semanticPoint = Scenario.SemanticSetup.Before(this);
            var __semanticResult = StageScaleActorSemanticCore(seat, kind, position, heading, hold);
            if (__semanticPoint != null)
                Scenario.SemanticSetup.RecordGenerated(__semanticPoint, this, (tick, cursor, sha) =>
                    new Scenario.StageScaleActorPreparation(tick, cursor, sha, seat, kind, position.X, position.Y, heading, hold, __semanticResult));
            return __semanticResult;
        }

        private int StageScaleActorSemanticCore(int seat,Hull kind,(int X,int Y) position,int heading=0,bool hold=false)
        {
            // Owner packets and Stance reject a fire policy on unarmed hulls.
            // Fail before opening a fixture edit or allocating an actor ID.
            if(hold && !RidgeStanding.Armed(kind))
                throw new ArgumentException($"{kind} cannot hold fire.",nameof(hold));
            using var edit=new Scenario.Edit(this);
            var actor=RidgeAdd(seat,kind,position,heading:heading);
            if(hold) actor.Fire=FirePolicy.Hold;
            RefreshBuildings();
            GridAllocate();
            return actor.Id;
        }

        // Exercise the real pursuit decision on either side of the volley
        // observation boundary. Only the intervening casualty is staged.
        internal void CheckPursuitWreck(int gunId,int targetId)
        {
            using var edit=new Scenario.Edit(this);
            var gun=Find(gunId)!;
            var target=Find(targetId)!;
            var goal=(X:gun.TargetX,Y:gun.TargetY);
            var turns=gun.Path?.ToArray();
            int reach=LiveFireRange(gun).Flat;
            bool CanShootFrom(int x,int y) =>
                CoversFrom(gun,target,CombatBody(target),x,y,reach,TravelFor(gun.Seat));
            void Retain(string context)
            {
                ApproachSurface(gun,target,reach,null);
                if((gun.TargetX,gun.TargetY)!=goal || turns==null || gun.Path==null || !gun.Path.SequenceEqual(turns))
                    throw new InvalidOperationException($"Changed {context} pursuit route");
            }
            if(!Config.Fog || gun.AttackId!=targetId || turns is not {Length:>0} ||
                !RidgeConvoy.Fits(CurrentPassages,gun.Kind,goal.X,goal.Y) || !CanShootFrom(goal.X,goal.Y))
                throw new InvalidOperationException("Expected a clear, ordered firing approach");
            Retain("clear");

            // Clip the footprint from behind without intersecting the
            // prospective shot. No live actor competes for this location.
            var casualty=RidgeAdd(target.Seat,Hull.Patrol,
                (goal.X-CurrentPassages.WreckRadius-Scale.Wall(gun.Kind)/2,goal.Y));
            GridSalvage(gun.Seat,casualty);
            units.Remove(casualty);
            BindWrecks(observationFollows:true);
            if(RidgeConvoy.Fits(CurrentPassages,gun.Kind,goal.X,goal.Y) ||
                !RidgeConvoy.Fits(TravelFor(gun.Seat),gun.Kind,goal.X,goal.Y))
                throw new InvalidOperationException("Post-order wreck did not isolate physical and observed clearance");
            Retain("unobserved");

            ObservePassages();
            var known=TravelFor(gun.Seat);
            if(RidgeConvoy.Fits(known,gun.Kind,goal.X,goal.Y) || !CanShootFrom(goal.X,goal.Y) ||
                FiringPlaceTaken(gun,goal.X,goal.Y,null,default))
                throw new InvalidOperationException("Expected a witnessed obstruction with a clear firing ray");
            ApproachSurface(gun,target,reach,null);
            if(gun.AttackId!=targetId || gun.Path is not {Count:>0} || (gun.TargetX,gun.TargetY)==goal ||
                !RidgeConvoy.Fits(known,gun.Kind,gun.TargetX,gun.TargetY) || !CanShootFrom(gun.TargetX,gun.TargetY))
                throw new InvalidOperationException("Pursuit failed to replace the obstructed firing position");
        }

        internal void StageScaleDuel()
        {
            var __semanticPoint = Scenario.SemanticSetup.Before(this);
            StageScaleDuelSemanticCore();
            if (__semanticPoint != null)
                Scenario.SemanticSetup.RecordGenerated(__semanticPoint, this, (tick, cursor, sha) =>
                    new Scenario.StageScaleDuelPreparation(tick, cursor, sha));
        }

        private void StageScaleDuelSemanticCore()
        {
            using var edit=new Scenario.Edit(this);
            units.RemoveAll(u=>u.Kind!=Hull.Base);
            stock[0]=stock[1]=rare[0]=rare[1]=0;
            RefreshBuildings();
            GridAllocate();
        }
    }

    public static partial class DuelChecks
    {
        private static Contact ScalePiece(Hull kind,int x,int y,int heading=0,int seat=0) =>
            new Contact{Kind=kind,X=x,Y=y,Heading=heading,Seat=seat,Health=RidgeStats.Hits(kind),
                Damage=RidgeStats.Damage(kind),Speed=RidgeStats.Speed(kind),Reach=RidgeStats.Range(kind),FaceX=1000};

        private static Duel ScaleBattle(RidgeConfig cfg,bool solo=false,RidgeMap? map=null)
        {
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,solo,map);
            Require(d.Apply(0,Ready) && (d.AllActiveSeatsReady || d.Apply(1,Ready)) && d.AllActiveSeatsReady,"Scale combat admission");
            d.StageScaleDuel();
            return d;
        }

        // Stop at this gun's terminal event. Other actors can still have
        // rounds in flight and a Watch fixture must continue thinking live.
        private static BattleEvent CompleteGuardStrike(Duel game,int seat,int gun,int target,bool watch=false)
        {
            var launch=game.View(seat).Events.Single(e=>e.Source==gun &&
                e.Phase==RidgeEventPhase.Launch && e.Tick==game.Tick);
            bool Arrived()=>game.View(seat).Events.Any(e=>e.LaunchSerial==launch.Serial &&
                e.Phase is RidgeEventPhase.Impact or RidgeEventPhase.Expire);
            Require(!Arrived() && launch.Damage==0 && launch.Target==-1,"Guard settled on launch");
            for(int i=0;i<RidgeFlightPath.LongestLife && !Arrived();i++)
                if(watch) game.WatchTick(); else game.Step();
            Require(Arrived(),$"Guard {gun} lost the terminal event for launch {launch.Serial}");
            return GuardTrace(game.View(seat),gun,target,launch.Serial);
        }

        // The survey owns terrain and cover. Search the current map for
        // a legal test lot and an open approach along the negative local X axis.
        private static RidgeSite ScaleLot(Duel d,Hull kind,int gap,int heading=0,int seat=1)
        {
            var m=d.View(seat).Layout;
            // Keep the operating strip and search outwards on the same
            // bank. Relief can leave every lot near the channel unsupported.
            for(int x=OriginX+30000;x<=OriginX+m.LandMargin;x+=2000)
            for(int y=MinY+12000;y<=MaxY-12000;y+=2000)
            {
                var lot=new RidgeSite(0,seat,kind,x,y,heading);
                if(!m.Fits(lot)) continue;
                var p=lot.ToWorld(-lot.LocalHalfX-gap,0);
                var edge=lot.ToWorld(-lot.LocalHalfX,0);
                var lane=lot.ToWorld(-lot.LocalHalfX-2000,0);
                if(!RidgeConvoy.Fits(m,Hull.Heavy,p.X,p.Y) || !m.Clear(p.X,p.Y,lane.X,lane.Y) ||
                    !m.FireLine(p.X,p.Y,edge.X,edge.Y)) continue;
                return lot;
            }
            throw new InvalidOperationException($"No clear scale combat lot {kind} {gap} {heading}");
        }

        private static void ScaleShotGeometry()
        {
            // Every point shortcut must agree with the full surface solver,
            // including rotated sites, water, specialists and an open slip.
            foreach(Hull kind in Enum.GetValues(typeof(Hull)))
            {
                var a=ScalePiece(kind,0,0);
                var body=RidgeBody.From(a);
                foreach(Hull other in Enum.GetValues(typeof(Hull)))
                {
                    var b=ScalePiece(other,2*RidgeStats.Range(Hull.Cutter),RidgeStats.Range(Hull.Patrol),437,1);
                    var expected=body.To(RidgeBody.From(b));
                    long limit=RidgeBody.Bound(b.Kind,b.Scale);
                    long dx=expected.TX-b.X,dy=expected.TY-b.Y;
                    Require(dx*dx+dy*dy<=limit*limit,$"Shot escaped {other} search radius");
                    var point=body.To(RidgeBody.Point(b.X,b.Y));
                    var direct=RidgeTargeting.PointLine(a,b.X,b.Y);
                    Require(RidgeTargeting.Line(a,b).Equals(expected) &&
                        (direct.X,direct.Y,direct.TX,direct.TY)==(point.X,point.Y,point.TX,point.TY),
                        $"Firing surface drift for {kind} against {other}");
                }
            }
            var gun=ScalePiece(Hull.Heavy,0,0);
            var tower=ScalePiece(Hull.Tower,17500,0,0,1);
            Require(RidgeTargeting.Line(tower,gun).Equals(new RidgeShotLine(11500,0,0,0)) &&
                RidgeTargeting.Line(gun,tower).Equals(new RidgeShotLine(0,0,11500,0)),"Tower and Heavy used different faces");
            var depot=ScalePiece(Hull.Depot,0,0,450,1);
            var site=new RidgeSite(depot);
            gun.X=site.HalfX; gun.Y=site.HalfY;
            Require(!site.Contains(gun.X,gun.Y) && RidgeTargeting.Line(gun,depot).Square>3000L*3000,
                "Empty corner of the broad phase accepted as depot");
            gun.X=tower.X+6000; gun.Y=tower.Y+6000;
            Require(RidgeTargeting.Line(gun,tower).Square>2400L*2400,"Empty square corner counted as tower");
            var dock=ScalePiece(Hull.Dock,0,0,900,1);
            var pier=RidgePier.For();
            gun.X=pier.WetLength+3000; gun.Y=0;
            var hit=RidgeTargeting.Line(gun,dock);
            Require(hit.TX==pier.WetLength && Math.Abs(hit.TY)==pier.SlipHalf,
                "A shot down the channel hit open water");
            var ship=ScalePiece(Hull.Cutter,0,0);
            gun.X=12000;
            Require(RidgeTargeting.Line(ship,gun).X==RidgeScale.Site(Hull.Cutter).HalfY,"Cutter bow");
            ship.FaceX=0; ship.FaceY=1000;
            Require(RidgeTargeting.Line(ship,gun).X==RidgeScale.Site(Hull.Cutter).HalfX,"Cutter beam");
            var berthed=ScalePiece(Hull.Cutter,pier.BerthDistance,0);
            int room=pier.SlipHalf-RidgeScale.Site(Hull.Cutter).HalfX;
            Require(room>0 && RidgeTargeting.Line(berthed,dock).Square==(long)room*room,
                "Pier shoulder reached across open water");
            berthed.Y=room;
            Require(RidgeTargeting.Line(berthed,dock).Square==0 &&
                RidgeTargeting.Line(dock,berthed).Square==0,"Pier shoulder missed the hull at contact");
            foreach(Side side in new[]{Side.FarShore,Side.Custodians})
            {
                var ferry=ScalePiece(Hull.Ferry,0,0);
                ferry.Faction=side;
                Require(RidgeTargeting.Line(ferry,gun).X==RidgeScale.For(side,Hull.Ferry).HalfY,
                    $"Wrong {side} hull length");
                var shop=new CampusReport{X=30000,Y=4000,Heading=1110,Independent=true,
                    Phase=SitePhase.Active,Health=100};
                var lot=shop.Footprint(1,side);
                var p=lot.ToWorld(-lot.LocalHalfX-6000,0);
                var hitShop=RidgeTargeting.WorksLine(RidgeMap.Reference,
                    RidgeBody.Point(p.X,p.Y),shop,1,side);
                Require(lot.Contains(hitShop.TX,hitShop.TY) && Math.Abs(Math.Sqrt(hitShop.Square)-6000)<=1,
                    $"Rotated {side} work face was replaced by a broad phase or a radius");
            }
            var hall=ScalePiece(Hull.Hall,31000,3000,0,1);
            var armed=ScalePiece(Hull.Base,0,0);
            for(int i=0;i<3600;i+=73)
            {
                armed.Heading=i; hall.Heading=(3*i)%3600;
                var a=RidgeTargeting.Line(armed,hall);
                var b=RidgeTargeting.Line(hall,armed);
                Require(a.Equals(new RidgeShotLine(b.TX,b.TY,b.X,b.Y)) && new RidgeSite(armed).Contains(a.X,a.Y) &&
                    new RidgeSite(hall).Contains(a.TX,a.TY),$"Reciprocal rotated shot {i}");
            }
        }

        private static void ScaleAttackBoundary()
        {
            foreach(int delta in new[]{0,1,1000,1001})
            {
                var d=ScaleBattle(Preset((GridField("fog"),0)));
                int gap=11500+delta;
                var lot=ScaleLot(d,Hull.Tower,gap);
                int tower=d.StageScaleActor(1,Hull.Tower,(lot.X,lot.Y));
                int gun=d.StageScaleActor(0,Hull.Heavy,lot.ToWorld(-lot.LocalHalfX-gap,0));
                var view=d.View(1);
                bool preview=RidgeTargeting.CanAttack(view,view.Units.Single(c=>c.Id==tower),view.Units.Single(c=>c.Id==gun));
                bool accepted=d.Apply(1,new Directive(Maneuver.Attack,tower,gun));
                Require(accepted==(delta==0) && accepted==preview,$"Tower preview and order at {gap}");
                d.Step();
                var report=d.View(0);
                Require(report.Events.Any(e=>e.Source==gun && e.Target==tower &&
                        e.TX==lot.X-lot.LocalHalfX && e.TY==lot.Y)==(delta<=1000) &&
                    report.Events.Any(e=>e.Source==tower && e.Target==gun)==(delta==0),
                    $"Unshared range boundary at {gap}");
            }
            foreach(int gap in new[]{25000,25001})
            {
                var d=ScaleBattle(Preset((GridField("fog"),0),(GridField("rangePercent"),200),
                    (GridField("Heavy.rangeMm"),12500)));
                var lot=ScaleLot(d,Hull.Depot,gap);
                int target=d.StageScaleActor(1,Hull.Depot,(lot.X,lot.Y));
                int gun=d.StageScaleActor(0,Hull.Heavy,lot.ToWorld(-lot.LocalHalfX-gap,0));
                d.Step();
                Require(d.View(0).Events.Any(e=>e.Source==gun && e.Target==target)==(gap==25000),
                    $"Maximum personal base range and 200% modifier at {gap}");
            }
            // At 50% the stock Guard has exactly 4.5 m. A 3-4-5 diagonal
            // touches a real corner, while a further millimetre must miss.
            foreach(int delta in new[]{0,1})
            {
                var d=ScaleBattle(Preset((GridField("fog"),0),(GridField("rangePercent"),50)));
                var lot=ScaleLot(d,Hull.Depot,4500,900);
                var edge=lot.ToWorld(-lot.LocalHalfX,-lot.LocalHalfY);
                var p=lot.ToWorld(-lot.LocalHalfX-2700,-lot.LocalHalfY-3600-delta);
                var map=d.View(0).Layout;
                Require(RidgeConvoy.Fits(map,Hull.Patrol,p.X,p.Y) && map.FireLine(p.X,p.Y,edge.X,edge.Y),
                    "Diagonal Guard control position");
                int target=d.StageScaleActor(1,Hull.Depot,(lot.X,lot.Y),lot.Heading);
                int gun=d.StageScaleActor(0,Hull.Patrol,p);
                var view=d.View(0);
                var guard=view.Units.Single(c=>c.Id==gun);
                var depot=view.Units.Single(c=>c.Id==target);
                Require(guard.Reach==4500 && RidgeTargeting.Point(guard,depot)==edge &&
                    RidgeTargeting.Within(view.Layout,guard,depot,guard.Reach)==(delta==0),
                    $"Diagonal Guard preview at {delta}");
                d.Step();
                if(delta==0)
                {
                    var hit=CompleteGuardStrike(d,0,gun,target);
                    Require((hit.TX,hit.TY)==edge,"Diagonal Guard missed the corner");
                }
                else Require(!d.View(0).Events.Any(e=>e.Source==gun || e.Target==target),
                    "Diagonal Guard fired beyond reach");
            }
        }

        private static void ScalePursuitWreck()
        {
            var d=ScaleBattle(Preset((GridField("Patrol.rangeMm"),8000),(GridField("rangePercent"),50)));
            const int gap=10500;
            var lot=ScaleLot(d,Hull.Tower,gap);
            int target=d.StageScaleActor(1,Hull.Tower,(lot.X,lot.Y),hold:true);
            int gun=d.StageScaleActor(0,Hull.Patrol,lot.ToWorld(-lot.LocalHalfX-gap,0));
            Require(d.Apply(0,new Directive(Maneuver.Attack,gun,target,flags:OrderFlags.Direct)),
                "Direct pursuit before casualty");
            d.Step();
            d.CheckPursuitWreck(gun,target);
        }

        private static void ScaleApproaches()
        {
            // A rotated plate has one projected half-mm margin for integer
            // aim. The published impact rounds the continuous sweep contact
            // once more. Its half-mm cell must touch the plate on both local
            // axes, within the same world envelope. Aim still uses Contains.
            static bool Impact(RidgeSite site,int x,int y)
            {
                if(site.Heading%RidgeHeading.QuarterTurn==0) return site.Contains(x,y);
                var p=site.ToLocal(x,y);
                return Math.Abs(x-site.X)<=site.HalfX && Math.Abs(y-site.Y)<=site.HalfY &&
                    Math.Abs(p.X)<=site.LocalHalfX+2*site.Rounding &&
                    Math.Abs(p.Y)<=site.LocalHalfY+2*site.Rounding;
            }

            var cfg=Preset((GridField("fog"),0),(GridField("Patrol.rangeMm"),8000),(GridField("rangePercent"),50));
            foreach(Hull kind in new[]{Hull.Base,Hull.Depot,Hull.Tower,Hull.Hall})
            {
                var d=ScaleBattle(cfg);
                const int gap=10500;
                int heading=kind==Hull.Tower ? 0 : 370;
                var lot=ScaleLot(d,kind,gap,heading);
                int target=d.StageScaleActor(1,kind,(lot.X,lot.Y),heading,hold:RidgeStanding.Armed(kind));
                int gun=d.StageScaleActor(0,Hull.Patrol,lot.ToWorld(-lot.LocalHalfX-gap,0));
                Require(d.Apply(0,new Directive(Maneuver.Attack,gun,target,flags:OrderFlags.Direct)),
                    $"Approach order on {kind}");
                Until(d,450,()=>d.View(0).Events.Any(e=>e.Source==gun && e.Phase==RidgeEventPhase.Launch),
                    $"4 m Guard could not fire at rotated {kind}");
                var station=Actor(d,0,gun);
                var aim=RidgeTargeting.Point(station,Actor(d,1,target));
                long dx=station.X-aim.X,dy=station.Y-aim.Y;
                Duel? resumed=null;
                if(kind==Hull.Tower)
                {
                    // The Custodian drum is tall enough that a legal centre
                    // bearing expires before reaching the wall. Keep this
                    // negative control separate from the actual impact.
                    var board=d.View(0).Layout;
                    int centre=board.SupportGrade(lot.X,lot.Y)+d.Scale.For(Side.Custodians,kind).Height/2;
                    var oldAim=new RidgeFlightSweep.Segment(station.X,station.Y,board.SupportGrade(station.X,station.Y),
                        aim.X,aim.Y,centre);
                    Require(RidgeMountGeometry.TryPatrol(d.Scale,Side.FarShore,out var mount) &&
                        mount.TryAim(oldAim,station.FaceX,station.FaceY,out var bore) &&
                        RidgeFlightPath.TryGuard(board,station.X,station.Y,station.Reach,d.GuardSpeedMmPerSecond,bore,out var miss) &&
                        miss.Ray.TX<lot.X-lot.LocalHalfX,"Expected the centre-height bore to expire short of the tower");
                    resumed=Duel.RestoreState(d.SaveState(),d.Scale);
                }
                var hit=CompleteGuardStrike(d,0,gun,target);
                if(resumed!=null)
                {
                    var restored=CompleteGuardStrike(resumed,0,gun,target);
                    Require(restored.Tick==hit.Tick && d.SaveState().SequenceEqual(resumed.SaveState()),
                        "Restoring the tower shot changed its impact");
                }
                Require(dx*dx+dy*dy<=4000L*4000 && lot.Contains(aim.X,aim.Y) &&
                    !lot.Blocks(station.X,station.Y),$"Guard fired from an invalid approach to {kind}");
                var outside=lot.ToWorld(-lot.LocalHalfX-3,0);
                Require(Impact(lot,hit.TX,hit.TY) && !Impact(lot,outside.X,outside.Y),
                    $"Guard impact at {hit.TX},{hit.TY} missed the {kind} plate at {lot.X},{lot.Y}");
            }
        }

        private static void ScaleFocus()
        {
            foreach(var mode in new[]{OrderFlags.Direct,OrderFlags.Cautious,OrderFlags.None})
            {
                var d=ScaleBattle(Preset((GridField("magazine"),1),(GridField("fog"),0)));
                var lot=ScaleLot(d,Hull.Depot,15500);
                int target=d.StageScaleActor(1,Hull.Depot,(lot.X,lot.Y));
                var origin=lot.ToWorld(-lot.LocalHalfX-15500,0);
                int gun=d.StageScaleActor(0,Hull.Heavy,origin);
                // The approach segment is clear by construction. Stop the
                // decoy beyond the first firing position on that segment.
                int decoy=d.StageScaleActor(1,Hull.Worker,(origin.X+7300,origin.Y));
                if(mode!=OrderFlags.None) Require(d.Apply(0,new Directive(Maneuver.Attack,gun,target,flags:mode)),
                    "Explicit Heavy focus");
                d.Step();
                if(mode!=OrderFlags.Direct)
                {
                    Require(Actor(d,0,gun).Rounds==0 && d.View(0).Events.Any(e=>e.Source==gun && e.Target==decoy),
                        "Free fire ignored an available target");
                    continue;
                }
                Require(Actor(d,0,gun).Rounds==1 && Actor(d,0,gun).FiringAt<0,"Heavy wasted the final round");
                Until(d,240,()=>Actor(d,0,gun).Rounds==0,"Heavy never spent the reserved round");
                Require(d.View(0).Events.Any(e=>e.Source==gun && e.Target==target) &&
                    Actor(d,1,decoy).Health==RidgeStats.Hits(Hull.Worker),"Strict focus hit the wrong target");
            }
        }

        private static void ScaleVisibility()
        {
            // Isolate exact radial ties from the generated slope bonus.
            // SightingGapChecks exercises downhill limits on both widths.
            var cfg=Preset((GridField("sightPercent"),50),(GridField("highSight"),0));
            int reach=cfg.Sight(Hull.Heavy);
            foreach(int gap in new[]{reach,reach+1})
            {
                var d=ScaleBattle(cfg);
                var lot=ScaleLot(d,Hull.Base,gap);
                int hq=d.StageScaleActor(1,Hull.Base,(lot.X,lot.Y),hold:true);
                int gun=d.StageScaleActor(0,Hull.Heavy,lot.ToWorld(-lot.LocalHalfX-gap,0));
                d.Step();
                bool seen=gap==reach;
                var view=d.View(0);
                Require(view.Units.Any(c=>c.Id==hq)==seen && view.Events.Any(e=>e.Target==hq)==seen &&
                    d.Apply(0,new Directive(Maneuver.Attack,gun,hq))==seen,$"Low sight and attack disagree, gap {gap}");
                // Reaching a wall does not put the attacker inside the
                // HQ's own centre-based sight, even if its gun can reach.
                var defender=d.View(1);
                Require(!defender.Units.Any(c=>c.Id==gun) && !d.Apply(1,new Directive(Maneuver.Attack,hq,gun)),
                    "A wall gave an observer unearned vision");
                if(seen)
                    Require(defender.Events.Any(e=>e.Target==hq && e.Source==-1 &&
                        (e.X,e.Y,e.TX,e.TY)==(lot.X,lot.Y,lot.X,lot.Y)),"Hidden impact disclosed the firing bearing");
            }
            var moving=ScaleBattle(RidgeConfig.Standard,true);
            var destination=ScaleLot(moving,Hull.Depot,15000);
            int depot=moving.StageScaleActor(1,Hull.Depot,(destination.X,destination.Y));
            int heavy=moving.StageScaleActor(0,Hull.Heavy,destination.ToWorld(-destination.LocalHalfX-15000,0));
            Require(moving.Apply(0,new Directive(Maneuver.Attack,heavy,depot,flags:OrderFlags.Direct)),
                "Visible target not admitted for pursuit");
            moving.Step();
            var before=Actor(moving,0,heavy);
            Require(before.AttackId==depot && before.State==Work.Attack,"Direct pursuit dropped before sight loss");
            Order(moving,0,Maneuver.Tune,GridField("sightPercent"),50,moving.ConfigRevision);
            moving.Step();
            var after=Actor(moving,0,heavy);
            Require(after.AttackId<0 && after.State==Work.Idle && At(after,(before.X,before.Y)) &&
                moving.View(0).Units.All(c=>c.Id!=depot),"Pursuit tracked a target after losing disclosure");
        }

        // A CU tower's round gun is inset from its rotated foundation.
        // This off-axis shot was visible from the sensor but hit its own lot.
        private static void ScaleTowerSight()
        {
            var map=RidgeMap.Generate(68231,false);
            var cfg=Preset((GridField("weatherTicks"),300));
            var d=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,cfg,false,map);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Tower sight deployment");
            d.StageScaleDuel();
            d.Step();
            var position=(-27000,-45000);
            var before=MatchRecording.Fingerprint(d);
            int? inputs=d.Recording?.InputCount;
            try
            {
                d.StageScaleActor(0,Hull.Scout,position,hold:true);
                throw new InvalidOperationException("Staged hold fire on an unarmed scout");
            }
            catch(ArgumentException error) when(error.ParamName=="hold") { }
            Require(inputs==d.Recording?.InputCount && before.SequenceEqual(MatchRecording.Fingerprint(d)),
                "Rejected stance changed the fixture or its recording");
            int tower=d.StageScaleActor(0,Hull.Tower,position,320,true);
            int heavy=d.StageScaleActor(1,Hull.Heavy,(-13240,-35695),320,true);
            var v=d.View(0);
            SeatPacket(v,out var owner);
            Require(owner.ReportedContact(tower)!.Fire==FirePolicy.Hold,"Tower lost hold fire on the owner wire");
            var gun=v.Units.Single(c=>c.Id==tower);
            var target=v.Units.Single(c=>c.Id==heavy);
            var line=RidgeTargeting.Shot(v,gun,target);
            Require(v.Layout.FireLine(gun.X,gun.Y,target.X,target.Y),"Tower sensor lost the control sighting");
            Require(v.Layout.FireLine(line.X,line.Y,line.TX,line.TY) &&
                RidgeTargeting.CanAttack(v,gun,target),$"Tower blocked its own shot {line} reach {gun.Reach}");
            Require(d.View(1).Units.Any(c=>c.Id==tower) && v.Layout.FireLine(line.TX,line.TY,line.X,line.Y) &&
                d.Apply(0,new Directive(Maneuver.Attack,tower,heavy,flags:OrderFlags.Direct)) &&
                d.Apply(1,new Directive(Maneuver.Attack,heavy,tower,flags:OrderFlags.Direct)),
                "Off-axis reciprocal tower attack refused");
            d.Step();
            var hits=d.View(0).Events;
            Require(hits.Any(e=>e.Source==tower && e.Target==heavy) &&
                hits.Any(e=>e.Source==heavy && e.Target==tower && (e.TX,e.TY)==(line.X,line.Y)),
                "Both actors must hit the same segment");

            // A third site is not an endpoint, even if both participating
            // actors are already visible. Test the same ray in both directions.
            var blocker=new RidgeSite(900,1,Hull.Depot,(line.X+line.TX)/2,(line.Y+line.TY)/2,3040);
            var screened=v.Layout.WithSites(v.Layout.Structures.Append(blocker).ToArray());
            Require(!RidgeTargeting.Within(screened,gun,target,gun.Reach) &&
                !RidgeTargeting.Within(screened,target,gun,target.Reach),"Tower shot crossed an intervening site");

            // Every tenth of a degree, including both sides of each local
            // axis. A near face is legal. A segment through the drum is not.
            var lot=new RidgeSite(gun);
            for(int i=0;i<3600;i++)
            {
                double angle=i*(Math.PI/1800);
                int dx=(int)Math.Round(17000*Math.Cos(angle)),dy=(int)Math.Round(17000*Math.Sin(angle));
                var actor=ScalePiece(Hull.Heavy,gun.X+dx,gun.Y+dy,seat:1);
                var shot=RidgeTargeting.Line(gun,actor);
                Require(!lot.IntersectsPath(shot.X,shot.Y,shot.TX,shot.TY,0,0,true) &&
                    !lot.IntersectsPath(shot.TX,shot.TY,shot.X,shot.Y,0,0,true) &&
                    lot.IntersectsPath(shot.X,shot.Y,gun.X-dx,gun.Y-dy,0,0,true) &&
                    lot.IntersectsPath(shot.X,shot.Y,shot.TX,shot.TY,0,0,false),
                    $"Wrong tower sight or movement exemption at bearing {i}");
            }

            // A 3-4-5 bearing gives an exact 11.5 m gap from a 6 m drum.
            var limit=ScalePiece(Hull.Heavy,gun.X+14000,gun.Y+10500,seat:1);
            var clean=v.Layout.WithSites(Array.Empty<RidgeSite>());
            var ray=RidgeTargeting.Line(gun,limit);
            Require(ray.Square==(long)gun.Reach*gun.Reach && ray.Within(clean,gun.Reach),
                $"Off-axis terrain control d²={ray.Square}, reach={gun.Reach}");
            Require(RidgeTargeting.CanAttack(v,gun,limit),"Off-axis tower lost its last millimetre");
            limit.X++;
            Require(!RidgeTargeting.CanAttack(v,gun,limit) &&
                RidgeTargeting.Within(v.Layout,limit,gun,limit.Reach),"Off-axis tower gained reach");
            var terrain=ScalePiece(Hull.Heavy,gun.X+10500,gun.Y+14000,seat:1);
            var blocked=RidgeTargeting.Line(gun,terrain);
            Require(blocked.Square==ray.Square && !clean.FireLine(blocked.X,blocked.Y,blocked.TX,blocked.TY) &&
                !RidgeTargeting.CanAttack(v,gun,terrain),"An equal range shot bypassed the survey");

            ScaleTowerGrove(map);

            // At reduced sight only the Heavy can see its target. The gun
            // surface is nine metres away, but its sensor remains at 15 m.
            var low=ScaleBattle(Preset((GridField("sightPercent"),50)),map:map);
            int blind=low.StageScaleActor(1,Hull.Tower,(gun.X,gun.Y),320);
            int hidden=low.StageScaleActor(0,Hull.Heavy,(gun.X+12000,gun.Y+9000));
            Require(low.View(0).Units.Any(c=>c.Id==blind) && low.View(1).Units.All(c=>c.Id!=hidden) &&
                !low.Apply(1,new Directive(Maneuver.Attack,blind,hidden)),"Round surface leaked through fog");
            low.Step();
            var incoming=low.View(1).Events;
            Require(incoming.Any(e=>e.Source==-1 && e.Target==blind) && incoming.All(e=>e.Source!=blind),
                "Off-axis shot leaked a concealed source or gave the tower a free response");
        }

        // A compound stand can be wider than either gun and hollow at its
        // centre. Cross a real corner diagonally, one relief cell inside the
        // two faces. Select by physical fit and bare ground before seating
        // the tower. Neither a blocked nor a successful shot selects the case.
        private static void ScaleTowerGrove(RidgeMap map)
        {
            const int heading=100,cut=RidgeMap.ReliefPitch;
            int rim=new RidgeSite(0,0,Hull.Tower,0,0,heading,scale:map.Scale).HalfX+1;
            int gap=map.Scale.Wall(Hull.Heavy)+1;
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            for(int i=0;i<map.GroveCount;i++)
            {
                int id=RidgeFeature.Grove(bank,i);
                RidgeMap? open=null;
                foreach(var body in map.StandingWood(id))
                for(int sx=-1;sx<=1;sx+=2)
                for(int sy=-1;sy<=1;sy+=2)
                {
                    int x=sx>0 ? body.L : body.R,y=sy>0 ? body.T : body.B;
                    var watch=ScalePiece(Hull.Tower,x-sx*rim,y+sy*(rim+cut),heading);
                    var guard=ScalePiece(Hull.Heavy,x+sx*(gap+cut),y-sy*gap,seat:1);
                    var lot=new RidgeSite(watch);
                    if(!map.Fits(lot) || !RidgeConvoy.Fits(map,guard.Kind,guard.X,guard.Y)) continue;
                    open??=map.WithClearings(1UL<<id);
                    var shot=RidgeTargeting.Line(watch,guard);
                    if(!open.FireLine(watch.X,watch.Y,guard.X,guard.Y) ||
                        !open.FireLine(shot.X,shot.Y,shot.TX,shot.TY)) continue;
                    int reach=Math.Min(watch.Reach,guard.Reach);
                    Require(shot.Square<=(long)reach*reach &&
                        RidgeFeature.WoodlotContains(map,id,x+sx*cut/2,y+sy*cut/2),
                        $"Tower control missed the stand or exceeded reach at wood {id}");
                    var woods=map.WithSites(new[]{lot});
                    var cleared=woods.WithClearings(1UL<<id);
                    foreach(var (ground,visible) in new[]{(woods,false),(cleared,true)})
                    {
                        Require(ground.FireLine(watch.X,watch.Y,guard.X,guard.Y)==visible &&
                            ground.FireLine(guard.X,guard.Y,shot.X,shot.Y)==visible,
                            $"Tower sensor to Heavy and return to drum at wood {id}, cleared={visible}");
                        Require(RidgeTargeting.Within(ground,watch,guard,watch.Reach)==visible &&
                            RidgeTargeting.Within(ground,guard,watch,guard.Reach)==visible,
                            $"Off-axis reciprocal fire at wood {id}, cleared={visible}");
                    }
                    return;
                }
            }
            throw new InvalidOperationException($"No supported tower and Heavy across standing wood on {map.Code}");
        }

        private static void ScaleTowerPlan()
        {
            var d=ScaleBattle(Preset((GridField("fog"),0),(GridField("rangePercent"),50)));
            var v=d.View(0);
            var lot=ScaleLot(d,Hull.Base,23000,0,0);
            var owner=ScalePiece(lot.Kind,lot.X,lot.Y);
            var policy=new RidgeDefence(v,owner);
            var watch=ScalePiece(Hull.Tower,lot.X-19000,lot.Y);
            watch.Reach=v.Config.Reach(Hull.Tower);
            Require(!RidgeTargeting.Within(v.Layout,watch,owner.X,owner.Y,watch.Reach) &&
                policy.Coverage(watch)>0,"Short-range tower failed to guard an exposed approach");
            var installed=d.View(0);
            watch.Heading=320;
            installed.Layout=installed.Layout.WithSites(installed.Layout.Structures.Append(new RidgeSite(watch)).ToArray());
            Require(new RidgeDefence(installed,owner).Coverage(watch)>0,
                "AI lost the protected approach when the tower occupied its own foundation");
            watch.X-=20000;
            Require(policy.Coverage(watch)==0,"Distant tower counted as a defence");

            // A legal HQ does not guarantee buildable neighbouring ground.
            // Choose by physical frontage before asking the controller once.
            // Never select a basin by observing what the AI ordered there.
            bool WatchFront(DuelView v,Contact home)
            {
                var hq=new RidgeSite(home);
                var extent=v.Layout.Scale.Site(Hull.Tower);
                var crew=v.Units.First(c=>c.Seat==v.Seat && c.Kind==Hull.Worker);
                var frontage=hq.WorkFrontage(v.Layout).ToArray();
                // A breach between tracts can be off-centre. Cover the
                // whole production face, including both open corners.
                int span=Math.Max(hq.HalfX,hq.HalfY)+RidgeSite.Access;
                for(int distance=4*Clearance;distance<=6*Clearance;distance+=2*Clearance)
                for(int i=0;i<4;i++)
                for(int shift=0;shift<=span;shift+=2*Clearance)
                for(int sign=-1;sign<=1;sign+=2)
                {
                    var p=hq.ExitAt(i,Math.Max(extent.HalfX,extent.HalfY)+distance);
                    if(p.X==hq.X) p.X+=sign*shift; else p.Y+=sign*shift;
                    var lot=new RidgeSite(0,v.Seat,Hull.Tower,p.X,p.Y,scale:v.Layout.Scale);
                    if(!v.Layout.Fits(lot) || v.Units.Any(c=>RidgeStats.Mobile(c.Kind) &&
                        RidgeConvoy.Blocks(lot,c.Kind,c.X,c.Y))) continue;
                    var post=ScalePiece(Hull.Tower,p.X,p.Y,seat:v.Seat);
                    int reach=v.Config.Reach(Hull.Tower);
                    if(RidgeTargeting.Within(v.Layout,post,home.X,home.Y,reach) ||
                        !frontage.Any(f=>!lot.Blocks(f.X,f.Y) && RidgeTargeting.Within(v.Layout,post,f.X,f.Y,reach))) continue;
                    if(RidgeSiting.Probe(v,crew.Id,Hull.Tower,p.X,p.Y).Length==0) return true;
                }
                return false;
            }
            Duel Challenge(int seat)
            {
                foreach(var survey in new Func<RidgeMap>[]{()=>RidgeMap.Reference,()=>RidgeMap.Generate(615,false)})
                {
                    var chart=survey();
                    var tested=new System.Collections.Generic.HashSet<int>();
                    for(int starts=0;starts<chart.PairedDrawCount;starts++)
                    {
                        var trial=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,d.Config,survey:chart,deployments:starts);
                        Require(trial.Apply(0,Ready) && trial.Apply(1,Ready),"AI deployment");
                        var v=trial.View(seat);
                        if(!tested.Add(v.HomePad)) continue;
                        var home=Own(trial,seat,Hull.Base);
                        if(!WatchFront(v,home)) continue;
                        // Keep the threatening patrol clear of construction and
                        // out of the opening garrison's immediate firing range.
                        foreach(int n in Enumerable.Range(24,24).Reverse())
                        foreach(int sign in new[]{-1,1})
                        {
                            int x=home.X+sign*n*1000;
                            if(!RidgeConvoy.Fits(v.Layout,Hull.Patrol,x,home.Y)) continue;
                            trial.StageScaleActor(1-seat,Hull.Patrol,(x,home.Y),hold:true);
                            return trial;
                        }
                    }
                }
                throw new InvalidOperationException($"No open tower frontage for controller {seat}");
            }
            for(int seat=0;seat<2;seat++)
            {
                var game=Challenge(seat);
                var home=Own(game,seat,Hull.Base);
                var before=game.View(seat);
                Directive chosen=default;
                Duel.TrialOpponent()(before,(bank,order)=>
                {
                    if(!game.Apply(bank,order)) return false;
                    if(order.Action==Maneuver.PlaceTower) chosen=order;
                    return true;
                });
                Require(chosen.Action==Maneuver.PlaceTower,$"Controller {seat} did not protect its opening at {home.X},{home.Y} in basin {before.HomePad}");
                var proposed=ScalePiece(Hull.Tower,chosen.X,chosen.Y,chosen.Heading,seat);
                proposed.Reach=before.Config.Reach(Hull.Tower);
                Require(new RidgeDefence(before,home).Coverage(proposed)>0 &&
                    !RidgeTargeting.Within(before.Layout,proposed,home.X,home.Y,proposed.Reach),
                    $"Controller {seat} protected the pivot instead of a working approach");
            }
        }

        private static void ScalePersonalRange()
        {
            int key=GridField("Patrol.rangeMm");
            var cfg=Preset((key,8000),(GridField("rangePercent"),50),(GridField("fog"),0));
            var d=ScaleBattle(cfg,true);
            var lot=ScaleLot(d,Hull.Depot,6000);
            int target=d.StageScaleActor(1,Hull.Depot,(lot.X,lot.Y));
            int gun=d.StageScaleActor(0,Hull.Patrol,lot.ToWorld(-lot.LocalHalfX-6000,0));
            d.Step();
            Require(Actor(d,0,gun).Reach==4000 && d.View(0).EventSerial==0,"Short control reached 6 m");
            Order(d,0,Maneuver.TuneActor,gun,RidgeScope.Pack(key,12500),d.ConfigRevision);
            d.Step();
            Require(Actor(d,0,gun).Reach==6250 && d.Config.Reach(Hull.Patrol)==4000,
                "Personal range did not stay local to the Guard");
            var hit=CompleteGuardStrike(d,0,gun,target);
            Require(lot.Contains(hit.TX,hit.TY),"Personal range missed the depot wall");
        }

        private static void ScaleLastGuns()
        {
            foreach(var test in new (int Gap,bool Fog,bool Dead)[]{(12000,false,false),(12001,false,true),(9000,true,true)})
            {
                // A folded Far Shore shop can still provide a reserve
                // surveyor even at zero stock. Isolate the two last guns.
                var d=ScaleBattle(Preset((GridField("fog"),test.Fog?1:0),(GridField("sightPercent"),50),
                    (GridField("worksEnabled"),0)));
                var board=d.View(0).Layout;
                int half=RidgeScale.Site(Hull.Base).HalfX;
                bool staged=false;
                for(int x=OriginX+22000;!staged && x<=OriginX+OuterToe;x+=1000)
                for(int y=MinY+7000;!staged && y<=MaxY-7000;y+=1000)
                {
                    var a=new RidgeSite(0,0,Hull.Base,x,y);
                    var b=new RidgeSite(0,1,Hull.Base,x+2*half+test.Gap,y);
                    if(!board.Fits(a) || !board.Fits(b) || !board.FireLine(x+half,y,b.X-half,y)) continue;
                    d.StageScaleActor(0,Hull.Base,(a.X,a.Y),hold:true);
                    d.StageScaleActor(1,Hull.Base,(b.X,b.Y),hold:true);
                    staged=true;
                }
                Require(staged,"Last-gun free sites");
                d.Step();
                Require(d.View(0).DeadPosition==test.Dead && d.View(1).DeadPosition==test.Dead &&
                    d.Winner==(test.Dead ? RidgeOutcome.Draw : RidgeOutcome.Playing),$"Last guns disagreed with range or sight at {test.Gap}");
            }
        }

        private static void ScaleCoastalFire()
        {
            var chart=RidgeMap.Generate(615,false);
            var cfg=Preset((GridField("fog"),0),(GridField("worksEnabled"),0),(GridField("Cutter.rangeMm"),20000));
            var sea=chart.Coast!;
            var board=chart.WithSites(Array.Empty<RidgeSite>());
            int bow=RidgeScale.Site(Hull.Cutter).HalfY,reach=cfg.Range(Hull.Cutter);
            // Two public views of the same firing segment must reconstruct
            // the fleet's own heading and the opposing faction's true length.
            foreach(int owner in new[]{0,1})
            {
                var game=ScaleBattle(cfg,map:chart);
                var faction=game.View(owner).Own;
                int span=bow+reach+RidgeScale.For(faction,Hull.Ferry).HalfY;
                var start=sea.WaterBoxes.ToArray().Select(p=>(X:p.L+RidgeCoast.StandOff+1,Y:(p.T+p.B)/2))
                    .First(p=>sea.Clear(p.X,p.Y,p.X+span,p.Y));
                int gun=game.StageScaleActor(1-owner,Hull.Cutter,start);
                int ferry=game.StageScaleActor(owner,Hull.Ferry,(start.X+span,start.Y));
                game.Step();
                foreach(int seat in new[]{0,1})
                {
                    var view=ShelterPacket(game,seat);
                    var a=view.Units.Single(c=>c.Id==gun);
                    var b=view.Units.Single(c=>c.Id==ferry);
                    var hit=RidgeTargeting.Shot(view,a,b);
                    Require(b.Faction==faction && hit.X==start.X+bow && hit.TX-hit.X==reach &&
                        view.Events.Any(e=>e.Source==gun && e.Target==ferry && e.TX==hit.TX),
                        $"Wire and authority disagree on {faction} ship extent for seat {seat}");
                }
            }
            bool docked=false,coastal=false,screened=false;
            // Use a legal waterline, including an oblique one. The arm centre
            // and surface contact are each rounded once in the placed frame.
            foreach(var shore in sea.Beaches(OriginX,sea.ShelfTop,true).Where(p=>p.Region==1))
            {
                var pier=RidgeSiting.Site(board,0,1,Hull.Dock,shore.X,shore.Y,shore.Heading);
                if(!board.Fits(pier) || !sea.Navigable(shore.Exit.X,shore.Exit.Y)) continue;
                var game=ScaleBattle(cfg,map:chart);
                int target=game.StageScaleActor(1,Hull.Dock,(shore.X,shore.Y),shore.Heading);
                int gun=game.StageScaleActor(0,Hull.Cutter,shore.Exit);
                game.Step();
                double tolerance=shore.Heading%RidgeHeading.QuarterTurn==0 ? 0 : 2*pier.Rounding;
                Require(game.View(0).Events.Any(e=>e.Source==gun && e.Target==target &&
                    Math.Abs(shore.Across(e.TX,e.TY))>=shore.Pier.SlipHalf-tolerance &&
                    Math.Abs(shore.Across(e.TX,e.TY))<=shore.Pier.DockHalf+tolerance &&
                    Math.Abs(shore.Along(e.TX,e.TY)-shore.Pier.WetLength)<=tolerance),
                    $"Cutter shot missed both pier arms at {shore.X},{shore.Y} bearing {shore.Heading}");
                docked=true;
                break;
            }

            var size=board.Scale.Site(Hull.Depot);
            var control=Preset((GridField("fog"),0),(GridField("worksEnabled"),0));
            int limit=control.Range(Hull.Cutter);
            const int pitch=RidgeMap.ReliefPitch/2;
            // Work in cardinal millimetres across real shores and oblique
            // cuts. Keep exact range ties without rounding a rotated hull.
            int maxima=0,clear=0,fit=0;
            bool Lane(int x,int y,int dx,int dy)
            {
                (int X,int Y) Station(int forward,int side=0) =>
                    (x+forward*dx+side*dy,y+forward*dy-side*dx);
                bool Wet(int forward,int side)
                {
                    var p=Station(forward,side);
                    return sea.Navigable(p.X,p.Y);
                }
                // The ship must actually sail this approach. Refine the
                // last navigable station of the continuous run to one mm.
                int Last(int side)
                {
                    int open=-sea.Pier.ExitDistance,land=0;
                    var start=Station(open,side);
                    if(!Wet(open,side) || Wet(land,side)) return int.MinValue;
                    while(land-open>1)
                    {
                        int mid=open+(land-open)/2;
                        var test=Station(mid,side);
                        if(sea.Clear(start.X,start.Y,test.X,test.Y)) open=mid;
                        else land=mid;
                    }
                    return open;
                }
                int last=Last(0);
                if(last==int.MinValue) return false;
                int depth=dy==0 ? size.HalfX : size.HalfY;
                int width=dy==0 ? size.HalfY : size.HalfX;
                if(!screened)
                {
                    var face=Station(last+limit+bow);
                    var target=Station(last+limit+bow+depth);
                    var landing=Station(last);
                    var muzzle=Station(last+bow);
                    // Only the crest separates sensor and bow. Neither a
                    // stand of trees nor a solid obstacle is the occluder.
                    if(board.FireLine(landing.X,landing.Y,face.X,face.Y) &&
                        !board.FireLine(muzzle.X,muzzle.Y,face.X,face.Y) &&
                        board.Visible(muzzle.X,muzzle.Y,face.X,face.Y) &&
                        board.WoodlandSight(muzzle.X,muzzle.Y,face.X,face.Y) &&
                        board.Fits(new RidgeSite(0,1,Hull.Depot,target.X,target.Y)))
                    {
                        var game=ScaleBattle(control,map:chart);
                        int site=game.StageScaleActor(1,Hull.Depot,target);
                        int cutter=game.StageScaleActor(0,Hull.Cutter,Station(-sea.Pier.ExitDistance));
                        March(game,0,cutter,landing);
                        Until(game,15*Rate,()=>At(Actor(game,0,cutter),landing),"Screened coastal approach");
                        var report=game.View(0);
                        var ray=RidgeTargeting.Line(report.Units.Single(c=>c.Id==cutter),
                            report.Units.Single(c=>c.Id==site));
                        Require(ray.Square==(long)limit*limit && !ray.Within(report.Layout,limit) &&
                            report.EventSerial==0,"A sighting allowed a shot through the bank");
                        screened=true;
                    }
                }
                if(coastal) return screened;
                if(Wet(last+1,-pitch) || Wet(last+1,pitch)) return false;
                // Find the inner end of a cove between stations. At either
                // side of the depot, a diagonal approach must spend part
                // of the same range crossing the lateral gap to a corner.
                int lateral=0;
                for(int step=pitch/2;step>0;step/=2)
                for(int sign=-1;sign<=1;sign+=2)
                {
                    int side=lateral+sign*step;
                    if(!Wet(last+1,side)) continue;
                    int next=Last(side);
                    if(next>last) { lateral=side; last=next; }
                }
                if(Wet(last+1,lateral) || Wet(last+1,lateral-1) || Wet(last+1,lateral+1)) return false;
                maxima++;
                int span=reach+bow;
                var gun=Station(last+bow,lateral);
                var near=Station(last+span,lateral);
                if(!board.FireLine(gun.X,gun.Y,near.X,near.Y)) return false;
                clear++;

                // Place any point of a supported wall opposite the bow.
                // Sliding the plate along its face leaves the shot and
                // station fixed, but changes the two possible flank shots.
                bool Isolated(int centre,int half)
                {
                    for(int side=pitch;side<=half+span;side+=pitch)
                    {
                        int gap=Math.Max(0,side-half);
                        int first=last+1+span-(int)Math.Sqrt((long)span*span-(long)gap*gap);
                        if(Wet(first,centre-side) || Wet(first,centre+side)) return false;
                    }
                    return true;
                }
                for(int heading=0;heading<=RidgeHeading.QuarterTurn;heading+=RidgeHeading.QuarterTurn)
                {
                    int half=heading==0 ? width : depth;
                    int deep=heading==0 ? depth : width;
                    for(int shift=-half;shift<=half;shift+=pitch/2)
                    {
                        int centre=lateral+shift;
                        if(!Isolated(centre,half)) continue;
                        var p=Station(last+span+deep,centre);
                        var lot=new RidgeSite(0,1,Hull.Depot,p.X,p.Y,heading);
                        if(!board.Fits(lot) ||
                            !board.Fits(new RidgeSite(0,1,Hull.Depot,p.X+dx,p.Y+dy,heading))) continue;
                        fit++;
                        var berth=Station(last,lateral);
                        Require(lot.Nearest(berth.X,berth.Y)==near &&
                            !Wet(last+1,lateral),"Control missed the depot face or the last legal station");
                        for(int offset=1;offset>=0;offset--)
                        {
                            var game=ScaleBattle(cfg,map:chart);
                            int site=game.StageScaleActor(1,Hull.Depot,(p.X+offset*dx,p.Y+offset*dy),heading);
                            int cutter=game.StageScaleActor(0,Hull.Cutter,Station(-sea.Pier.ExitDistance,lateral));
                            game.Step();
                            Require(game.View(0).DeadPosition==(offset==1),
                                $"Last coastal shot plus {offset} mm at {p}, berth {berth}, heading {heading}");
                            if(offset!=0) continue;
                            Require(game.Apply(0,new Directive(Maneuver.Attack,cutter,site,flags:OrderFlags.Direct)),
                                "Last coastal attack rejected");
                            Until(game,15*Rate,()=>game.View(0).Events.Any(e=>e.Source==cutter && e.Target==site &&
                                (dx==0 ? e.TY==near.Y : e.TX==near.X)),"Last legal bow shot never struck the dry face");
                        }
                        coastal=true;
                        return screened;
                    }
                }
                return false;
            }
            bool Coast()
            {
                foreach(var edge in sea.Shores)
                {
                    for(int i=0;i<=edge.Length;i+=pitch)
                    {
                        var p=edge.At(i);
                        if(Lane(p.X,p.Y,-p.DX,-p.DY)) return true;
                    }
                }
                foreach(var cut in sea.Cuts)
                {
                    int dx=cut.AlongX ? 0 : Math.Sign(cut.Y-cut.EndY);
                    int dy=cut.AlongX ? Math.Sign(cut.EndX-cut.X) : 0;
                    var box=cut.Bounds;
                    int end=cut.AlongX ? box.R : box.B;
                    for(int u=cut.AlongX ? box.L : box.T;u<=end;u+=pitch)
                    {
                        var p=cut.Lip(u);
                        if(Lane(p.X,p.Y,dx,dy)) return true;
                    }
                }
                return false;
            }
            // A survey need not admit a buildable firing cove. Also inspect
            // the ordinary reference survey already used by the land tests.
            if(Coast() && docked) return;
            if(!coastal)
            {
                chart=RidgeMap.Reference;
                board=chart.WithSites(Array.Empty<RidgeSite>());
                sea=chart.Coast!;
                if(Coast() && docked) return;
            }
            throw new InvalidOperationException($"Missing coastal test geometry. Dock {docked}, shore {coastal}, crest {screened}, candidate maxima {maxima}, clear {clear}, supported {fit}");
        }

        internal static void ScaleCombat()
        {
            ScaleShotGeometry();
            ScaleTowerSight();
            ScaleAttackBoundary();
            ScalePursuitWreck();
            ScaleApproaches();
            ScaleFocus();
            ScaleVisibility();
            ScalePersonalRange();
            ScaleLastGuns();
            ScaleCoastalFire();
            ScaleTowerPlan();
            Console.WriteLine("PASS scale combat geometry, exact reach, rotated pursuit, focus, disclosure and approach coverage");
        }
    }
}
