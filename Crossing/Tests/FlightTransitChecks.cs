#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Test observations of the host only. Never publish these in a view.
        internal bool TravelVisibleForCheck(int seat,int x,int y,int tx,int ty) =>
            TravelVisible(seat,new RidgeFlightSweep.Segment(x,y,0,tx,ty,0),default);
        internal int GuardRoundsForCheck() => flights?.count??0;
        internal int GuardCooldownForCheck(int id) => Find(id)!.Cooldown;

        internal void StageClockPoses(int first,int second,int scout)
        {
            using var edit=new Scenario.Edit(this);
            Find(first)!.SetFacing(1000,0);
            Find(second)!.SetFacing(-1000,0);
            Find(scout)!.SetFacing(0,-1000);
            Find(scout)!.Health=1;
        }

        // Read only the actual two launches. The order control must exercise
        // unequal intervals, not a pair of full steps with the same result.
        internal void CheckClockIntervals(int target,int shift)
        {
            var u=Find(target)!;
            int x=u.MapX,y=u.MapY,z=CurrentPassages.Grade(x,y)+974;
            if(flights is not { count:2 } ledger ||
                !ledger.rounds[0].Path.Interval(4,out var a,out var full) ||
                !ledger.rounds[1].Path.Interval(4,out var b,out var partial))
                throw new InvalidOperationException("Missing fourth Guard intervals");
            if(full!=1 || partial!=1576d/2000 || (a.X,a.TX,b.X,b.TX)!=(x-440,x+1560,x+440+shift,x-1136+shift) ||
                (a.Y,a.TY,b.Y,b.TY)!=(y,y,y,y) || (a.Z,a.TZ,b.Z,b.TZ)!=(z,z,z,z))
                throw new InvalidOperationException($"Clock control changed: ({a.X-x},{a.TX-x}) / ({b.X-x},{b.TX-x}), durations {full:R}/{partial:R}, elevations {a.Z-z}/{b.Z-z}");
        }

        // Reuse the combat probes to establish which branch really ran,
        // including the delayed hit's entry into the wounded roster.
        internal void CheckTransitVolleyStep(int victim,bool indexed)
        {
            int count=units.Count,slot=units.Hot.Rank(Find(victim)!.Row);
            var sample=ObserveVolley();
            int[] expected=indexed ? Find(victim)==null ? new[]{slot} : Array.Empty<int>() :
                Enumerable.Range(0,count).ToArray();
            if(sample.Prepared!=indexed || !sample.Damage.SequenceEqual(expected))
                throw new InvalidOperationException($"Expected prepared {indexed}, rows {string.Join(",",expected)}, got {sample.Prepared}, rows {string.Join(",",sample.Damage)}");
        }

        // Deliberate displacement between two Steps isolates a miss and a
        // break in visibility. No launch, event, target or expiry is edited.
        internal void StageGuardShift(int id,int x,int y)
        {
            using var edit=new Scenario.Edit(this);
            var u=Find(id)!;
            u.X=x; u.Y=y;
        }
    }

    public static partial class DuelChecks
    {
        // A paid paired opening checks actual live play. Keep the focused
        // failure controls separate. A valid packet or matching replay alone
        // would also accept a premature hit, retarget or phantom sight link.
        //
        // Read this seat's observations in their published order. Derive
        // distance budgets directly from speed. Independent rounding of both
        // endpoints can change a segment's length by at most sqrt(3) mm.
        private static BattleEvent GuardTrace(DuelView view,int gun,int target,long? serial=null)
        {
            var rows=view.Events;
            var launches=rows.Where(e=>e.Phase==RidgeEventPhase.Launch && e.Source==gun &&
                (!serial.HasValue || e.Serial==serial)).ToArray();
            Require(launches.Length==1,$"Guard {gun} expected one launch, got {launches.Length}");
            var start=launches[0];
            Require(start.ValidPayload() && start.Target==-1 && start.LaunchSerial==start.Serial &&
                start.Damage==0 && !start.Lethal && start.Outcome==RidgeImpactOutcome.None,"Launch disclosed a future outcome");
            var linked=rows.Where(e=>e.LaunchSerial==start.Serial).ToArray();
            Require(linked.Length>=3 && linked[0].Serial==start.Serial,$"Guard {gun} incomplete flight, rows {linked.Length}");
            int step=view.GuardSpeedMmPerSecond/Duel.Rate;
            for(int i=1;i<linked.Length-1;i++)
            {
                var p=linked[i-1];
                var s=linked[i];
                long x=s.TX-s.X,y=s.TY-s.Y,z=s.TZ-s.Z;
                double length=Math.Sqrt(x*x+y*y+z*z);
                Require(s.Phase==RidgeEventPhase.Segment && s.Serial>p.Serial && s.Tick==p.Tick+1 &&
                    s.Source==-1 && s.Target==-1 && s.Damage==0 && !s.Lethal &&
                    (s.X,s.Y,s.Z)==(p.TX,p.TY,p.TZ) && length>0 && length<=step+Math.Sqrt(3) &&
                    (i==linked.Length-2 || length>=step-Math.Sqrt(3)),
                    $"Guard {gun} span {i} at tick {s.Tick}, expected continuous {step} mm stride, got {length:R}");
            }
            var last=linked[^2];
            var end=linked[^1];
            var terminal=target>0 ? RidgeEventPhase.Impact : RidgeEventPhase.Expire;
            Require(end.Phase==terminal && end.Tick==last.Tick && end.Serial>last.Serial && end.Source==-1 &&
                end.Target==target && (end.X,end.Y,end.Z)==(last.TX,last.TY,last.TZ) &&
                (end.X,end.Y,end.Z)==(end.TX,end.TY,end.TZ) && end.ValidPayload(),
                $"Guard {gun} expected {terminal} on {target}, got {end.Phase} on {end.Target} at {end.Tick}");
            return end;
        }

        internal static void PaidGuardFire()
        {
            // The opening orders name these two participants independently
            // of any target or source reported by the game.
            int[] guns={17,16};
            int launch=-1,last=-1;
            int[] impact={-1,-1};
            int[] damage={0,0};
            void Observe(Duel game)
            {
                int tick=game.Tick;
                if(launch<0) { launch=tick; last=tick-1; }
                ++last;
                Require(tick==last,$"Missed live Guard step {last}, observed {tick}");
                for(int seat=0;seat<2;seat++)
                {
                    var view=game.View(seat);
                    int self=guns[seat],other=guns[1-seat];
                    var own=view.Units.Single(u=>u.Id==self);
                    var observed=view.Events.Where(e=>e.Phase==RidgeEventPhase.Impact && e.Target==self).ToArray();
                    Require(view.Layout.SameSurvey(game.View(1-seat).Layout) &&
                        view.GuardSpeedMmPerSecond==Duel.GuardProjectileSpeed.Min &&
                        view.Events.Count(e=>e.Phase==RidgeEventPhase.Launch && e.Tick==launch &&
                            (e.Source==self || e.Source==other))==2,$"Paid launch pair missing seat {seat}, tick {tick}");
                    if(tick==launch)
                        Require(game.GuardRoundsForCheck()==2 && game.GuardCooldownForCheck(self)==game.Config.Period(Hull.Patrol) &&
                            !view.Events.Any(e=>e.Phase is RidgeEventPhase.Segment or RidgeEventPhase.Impact or RidgeEventPhase.Expire),
                            $"Flight advanced during launch, seat {seat}");
                    if(observed.Length>0)
                    {
                        Require(observed.Length==1 && observed[0].Tick>launch && observed[0].Damage>0 &&
                            !observed[0].Lethal && observed[0].Outcome==RidgeImpactOutcome.Hull,
                            $"Paid Guard {self} duplicate or invalid hit at tick {tick}");
                        if(impact[seat]<0)
                        {
                            var hit=GuardTrace(view,other,self);
                            var mirror=GuardTrace(game.View(1-seat),other,self);
                            Require(hit.Tick==tick && (hit.X,hit.Y,hit.Z,hit.Damage)==(mirror.X,mirror.Y,mirror.Z,mirror.Damage),
                                $"Paid Guard disagreement at {tick}, seat {seat}");
                            impact[seat]=tick;
                            damage[seat]=hit.Damage;
                        }
                    }
                    Require(own.Health==game.Config.Hits(Hull.Patrol)-damage[seat],
                        $"Paid Guard {self} health {own.Health}, observed loss {damage[seat]}, tick {tick}");
                }
            }

            // VerifyCombatArchiveApproach independently replays the six paid
            // approach orders. This case restores its exact authorized contact
            // and issues the two attacks again through the live simulation.
            var (_,contact,original)=OpenGuardArchive();
            RecordedMatch tape;
            using(Scenario.TimedGameplay(contact,"real-paid-guard-transit"))
                tape=RecordGuardContact(contact,GuardTransitRules(),contact.BoardCode,Observe);
            CheckGuardContactMarks(tape,original);
            Require(!tape.Staged && launch==tape.StartTick+1 && last==tape.EndTick && impact.All(t=>t>launch && t<last),"Incomplete paid Guard observation");
            Scenario.ObserveOutcome("real-paid-guard-transit",new
            {
                LaunchTick=launch, LastTick=last, ImpactTicks=impact, HullLosses=damage
            });
            Console.WriteLine($"PASS paid Guard Steps {launch}..{last}, impacts {impact[0]}/{impact[1]}, hull losses {damage[0]}/{damage[1]}");
        }

        private static Duel GuardSetup(RidgeConfig config)
        {
            var map=RidgeMap.Generate(ScenarioRules.DefaultSeed);
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,config,survey:map);
            Scenario.Order(d,0,Ready);
            Scenario.Order(d,1,Ready);
            d.StageScaleDuel();
            return d;
        }

        private static void FinishGuard(Duel game,int launches,Action? checkStep=null)
        {
            Require(game.GuardRoundsForCheck()==launches,$"Expected {launches} in flight, got {game.GuardRoundsForCheck()}");
            // One full horizontal diameter is the longest admitted 3D path.
            int bound=2*game.Config.Reach(Hull.Patrol)*Duel.Rate/game.GuardSpeedMmPerSecond+1;
            for(int i=0;i<bound && game.GuardRoundsForCheck()!=0;i++)
                if(checkStep==null) game.Step(); else checkStep();
            Require(game.GuardRoundsForCheck()==0,"Guard round survived its reach");
            game.Step();
            Require(game.GuardRoundsForCheck()==0,"Retired Guard round returned");
        }

        internal enum GuardCase { Clear,Displaced,VictimKilled,ShooterKilled,Friendly,Zero }

        internal static void GuardLane(GuardCase mode)
        {
            bool zero=mode==GuardCase.Zero;
            var rules=zero ? CapacityRules(("fog",0),("Patrol.damage",1),("guardVsHeavy",50),("frontalGuard",60)) :
                CapacityRules(("fog",0));
            var game=GuardSetup(rules);
            const int half=3500;
            int gun=game.SpanFixture(0,Hull.Patrol,0,-half);
            int victim=game.SpanFixture(1,zero || mode==GuardCase.ShooterKilled ? Hull.Heavy : Hull.Patrol,0,half);
            int blocker=mode==GuardCase.Friendly ? game.SpanFixture(0,Hull.Worker,0,0) : 0;
            var start=Actor(game,0,gun);
            var old=Actor(game,1,victim);
            if(mode==GuardCase.VictimKilled)
            {
                int heavy=game.SpanFixture(0,Hull.Heavy,0,-half,2400);
                game.DamagePost(victim,1);
                Order(game,0,Maneuver.Attack,heavy,victim);
            }
            if(mode==GuardCase.ShooterKilled)
            {
                game.DamagePost(gun,1);
                Order(game,1,Maneuver.Attack,victim,gun);
            }
            if(zero)
            {
                game.SpanFixture(1,Hull.Worker,0,half+3000);
                Order(game,1,Maneuver.Face,victim,start.X,start.Y);
            }
            var prior=zero ? game.ImpactState(gun,victim) : default;
            Order(game,0,Maneuver.Attack,gun,victim);
            game.Step();
            var view=game.View(0);
            Require(view.Events.Count(e=>e.Phase==RidgeEventPhase.Launch && e.Source==gun)==1 &&
                !view.Events.Any(e=>e.Phase==RidgeEventPhase.Impact),$"Missing launch or immediate hit {mode}");
            if(mode is GuardCase.VictimKilled or GuardCase.ShooterKilled)
            {
                int killed=mode==GuardCase.ShooterKilled ? gun : victim;
                Require(!view.Units.Any(u=>u.Id==killed) &&
                    view.Events.Any(e=>e.Phase==RidgeEventPhase.Instant && e.Target==killed && e.Lethal),
                    $"Missing simultaneous instant casualty {mode}");
            }
            if(mode==GuardCase.Displaced) game.StageGuardShift(victim,old.X,old.Y+2000);
            FinishGuard(game,1);
            bool miss=mode is GuardCase.Displaced or GuardCase.VictimKilled;
            int expected=miss ? -1 : blocker>0 ? blocker : victim;
            var end=GuardTrace(game.View(0),gun,expected);
            var other=GuardTrace(game.View(1),gun,expected);
            Require((end.Tick,end.X,end.Y,end.Z,end.Damage)==(other.Tick,other.X,other.Y,other.Z,other.Damage),
                $"Open sight diverged {mode}");
            if(miss)
            {
                var launch=view.Events.Single(e=>e.Phase==RidgeEventPhase.Launch);
                int distance=end.X-launch.X,step=game.GuardSpeedMmPerSecond/Duel.Rate;
                Require(end.X==start.X+rules.Reach(Hull.Patrol) && end.Y==start.Y && end.Damage==0 &&
                    distance%step!=0 && end.Tick==launch.Tick+distance/step+1,$"Incorrect partial expiry {mode} at {end.X},{end.Y}");
                if(mode==GuardCase.Displaced)
                    Require(Actor(game,1,victim).Health==old.Health,"Displaced target took homing damage");
            }
            else if(zero)
                Require(end.Damage==0 && end.Outcome==RidgeImpactOutcome.ZeroHull && !end.Lethal &&
                    Actor(game,1,victim).Health==old.Health && prior.Equals(game.ImpactState(gun,victim)),
                    "Zero hull changed health, crew, credit, repairs or wrecks");
            else if(blocker>0)
                Require(end.Damage>0 && Actor(game,0,blocker).Health==rules.Hits(Hull.Worker)-end.Damage &&
                    Actor(game,1,victim).Health==old.Health && Actor(game,0,gun).Crew.Credits==0,
                    "Friendly blocker failed to protect the intended target");
            else
                Require(end.Damage>0 && Actor(game,1,victim).Health==old.Health-end.Damage,
                    $"Missing post-launch loss {mode}");
        }

        // Deliberately stage the Scout's vertical scale at twice the
        // neutral CU muzzle elevation. Its stock 390 mm half-width is the
        // independent clock. Set both ranges through Admin and let ordinary
        // attacks produce the launches, ordered damage and private receipts.
        internal static void GuardClock()
        {
            var board=RidgeMap.Generate(ScenarioRules.DefaultSeed);
            var map=board.WithScale(board.Scale.With(new RidgeScaleEdit("FS-Scout",height:1948)));
            var rules=CapacityRules(("fog",0),("progression",1));
            foreach(int shift in new[]{0,-1,1})
            {
                var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,rules,true,map,guardProjectileSpeed:Duel.GuardProjectileSpeed.Min);
                using var recording=Scenario.Record(game,seed:ScenarioRules.DefaultSeed);
                Scenario.Order(game,0,Ready);
                if(!game.AllActiveSeatsReady) Scenario.Order(game,1,Ready);
                game.StageScaleDuel();
                game.Step(); // Personal live settings open after tick zero.
                int target=game.SpanFixture(1,Hull.Scout,0,0);
                int first=game.SpanFixture(0,Hull.Patrol,0,-6864);
                int second=game.SpanFixture(0,Hull.Patrol,0,6864+shift);
                game.StageClockPoses(first,second,target);
                ChangeActor(game,first,"Patrol.rangeMm",10000);
                ChangeActor(game,second,"Patrol.rangeMm",8000);
                var scout=Actor(game,1,target);
                Require(game.Scale.For(Side.FarShore,Hull.Scout).HalfX==390 &&
                    game.GuardSpeedMmPerSecond==2000*Duel.Rate,"Guard clock needs the measured Scout width and minimum speed");
                Order(game,0,Maneuver.Attack,first,target);
                Order(game,0,Maneuver.Attack,second,target);
                game.Step();
                int launchTick=game.Tick;
                game.CheckClockIntervals(target,shift);
                FinishGuard(game,2);
                // Age four closes 50 mm and 50+shift mm respectively,
                // at 2000 mm/tick. Equal time must keep launch order.
                bool leftWins=shift>=0;
                for(int seat=0;seat<2;seat++)
                {
                    var view=game.View(seat);
                    var a=GuardTrace(view,first,target);
                    var b=GuardTrace(view,second,target);
                    Require(a.Tick==launchTick+4 && b.Tick==a.Tick && a.LaunchSerial<b.LaunchSerial &&
                        (a.X,b.X)==(scout.X-390,scout.X+390) && (a.Serial<b.Serial)==leftWins &&
                        a.Lethal==leftWins && b.Lethal!=leftWins && !view.Units.Any(c=>c.Id==target),
                        $"Guard clock {shift} mm seat {seat}, expected left={leftWins}, got {a.Serial}/{a.Lethal} and {b.Serial}/{b.Lethal} at {a.Tick}/{b.Tick}");
                }
                int left=Actor(game,0,first).Crew.Credits,right=Actor(game,0,second).Crew.Credits;
                Require((left,right)==(leftWins ? (1,0) : (0,1)),
                    $"Guard clock {shift} mm, expected left={leftWins}, credits {left}/{right}");
            }
            Console.WriteLine("PASS staged Guard clock, 50/2000 tie and both one mm neighbors, both seats and one lethal credit");
        }

        // Staged bridge lane, stock bodies. Only the forward Scout starts
        // wounded. Real focus orders switch to the rear Scout after launch.
        // Both leading faces lie between five and six full strides from
        // the muzzle. A promotion on reload must affect only the next cycle.
        internal static void GuardPromotion(bool indexed)
        {
            const int cycle=6,baseHit=5,promoted=6; // 12 ticks at 200%, 5 + 25% rounded
            var rules=CapacityRules(("fog",0),("coverGuard",0),("progression",1),("veteranKills",1),
                ("veteranPercent",25),("Patrol.damage",baseHit),("Patrol.rangeMm",12500),
                ("Patrol.periodTicks",12),("fireRatePercent",200));
            var map=RidgeMap.Generate(ScenarioRules.DefaultSeed);
            var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,rules,survey:map,guardProjectileSpeed:Duel.GuardProjectileSpeed.Min);
            using var recording=Scenario.Record(game,seed:ScenarioRules.DefaultSeed);
            Scenario.Order(game,0,Ready);
            Scenario.Order(game,1,Ready);
            game.StageScaleDuel();
            int gun=game.SpanFixture(0,Hull.Patrol,0,-6000);
            int front=game.SpanFixture(1,Hull.Scout,0,4900);
            int rear=game.SpanFixture(1,Hull.Scout,0,6200);
            game.StageClockPoses(gun,rear,front);
            if(indexed) game.StageSensorReserve();
            int health=Actor(game,1,rear).Health;
            Order(game,0,Maneuver.Attack,gun,front);
            long[] prior=new long[2];
            for(int shot=0;shot<=3;shot++)
            {
                int tick=1+shot*cycle;
                while(game.Tick<tick-1) game.Step();
                if(shot==1) game.CheckTransitVolleyStep(front,indexed);
                else game.Step();
                int rank=shot==0 ? 0 : 1;
                var crew=Actor(game,0,gun).Crew;
                Require(crew.Rank==rank && crew.Credits==rank && game.GuardRoundsForCheck()==(shot<3 ? 1 : 0),
                    $"Guard promotion indexed {indexed}, tick {tick}, rank {crew.Rank}, credits {crew.Credits}, live {game.GuardRoundsForCheck()}");
                for(int seat=0;seat<2;seat++)
                {
                    var events=game.View(seat).Events;
                    if(shot!=0)
                    {
                        int target=shot==1 ? front : rear,expected=shot==3 ? promoted : baseHit;
                        var hit=events.Single(e=>e.Tick==tick && e.Phase==RidgeEventPhase.Impact && e.LaunchSerial==prior[seat]);
                        Require(hit.Target==target && hit.Lethal==(shot==1) && hit.Damage==expected,
                            $"Guard promotion indexed {indexed}, seat {seat}, tick {tick}, expected {target}/{expected}, got {hit.Target}/{hit.Damage}, lethal {hit.Lethal}");
                    }
                    if(shot==3) continue;
                    var launch=events.Single(e=>e.Tick==tick && e.Phase==RidgeEventPhase.Launch && e.Source==gun);
                    Require(launch.Serial>prior[seat] && launch.LaunchSerial==launch.Serial && launch.Target==-1 &&
                        launch.Damage==0 && !launch.Lethal,$"Guard promotion seat {seat} tick {tick} launch receipt");
                    prior[seat]=launch.Serial;
                }
                if(shot==0) Order(game,0,Maneuver.Attack,gun,rear);
                if(shot==2) Order(game,0,Maneuver.Stop,gun);
            }
            Require(Actor(game,1,rear).Health==health-baseHit-promoted,"Guard promotion hull loss");
            Console.WriteLine($"PASS staged Guard promotion, indexed {indexed}, reload and lethal tick 7, both seats 5/5/6");
        }

        internal static void GuardVolley(bool indexed)
        {
            var game=GuardSetup(CapacityRules(("fog",0),("progression",1)));
            int target=game.SpanFixture(1,Hull.Heavy,0,0);
            const int gap=7000;
            // Opposite shots, same FS mount, centre elevation, target and
            // path length. The first roster entry alone crosses zero.
            int first=game.SpanFixture(0,Hull.Patrol,0,-gap);
            int last=game.SpanFixture(0,Hull.Patrol,0,gap);
            game.DamagePost(target,1);
            if(indexed) game.StageSensorReserve();
            Order(game,0,Maneuver.Attack,first,target);
            Order(game,0,Maneuver.Attack,last,target);
            game.CheckTransitVolleyStep(target,indexed);
            Require(Actor(game,1,target).Health==1,"Guard pair struck on the launch tick");
            FinishGuard(game,2,()=>game.CheckTransitVolleyStep(target,indexed));
            for(int seat=0;seat<2;seat++)
            {
                var view=game.View(seat);
                var a=GuardTrace(view,first,target);
                var b=GuardTrace(view,last,target);
                Require(a.Tick==b.Tick && a.Serial<b.Serial && a.Damage>0 && b.Damage>0 &&
                    a.Lethal && !b.Lethal && !view.Units.Any(u=>u.Id==target),
                    $"Simultaneous Guard threshold seat {seat}, indexed {indexed}, first {a.Tick}/{a.Lethal}, last {b.Tick}/{b.Lethal}");
            }
            Require(Actor(game,0,first).Crew.Credits==1 && Actor(game,0,last).Crew.Credits==0,
                $"Expected one ordered kill credit, indexed {indexed}");
        }

        // As in ScaleVisibility, the near wall is inside one sensor, but
        // the other sensor is at the building centre. A later sight grant
        // cannot authorize a hidden launch or revive a broken correlation.
        internal static void GuardSight(bool visibleAtLaunch)
        {
            var game=GuardSetup(CapacityRules(("fog",1),("sightPercent",50)));
            const int gap=7000;
            var lot=GuardObservationLot(game,gap,fan:false);
            var origin=lot.ToWorld(-lot.LocalHalfX-gap,0);
            int depot=game.StageScaleActor(1,Hull.Depot,(lot.X,lot.Y));
            int gun=game.StageScaleActor(0,Hull.Patrol,origin,hold:true);
            var near=(X:origin.X,Y:origin.Y+2400);
            var far=(X:lot.X+lot.LocalHalfX+gap,Y:near.Y);
            int witness=game.StageScaleActor(1,Hull.Worker,visibleAtLaunch ? near : far);
            Order(game,0,Maneuver.Attack,gun,depot);
            game.Step();
            var defender=game.View(1);
            Require(defender.Units.Any(u=>u.Id==gun)==visibleAtLaunch &&
                defender.Events.Count(e=>e.Phase==RidgeEventPhase.Launch)==(visibleAtLaunch ? 1 : 0) &&
                game.View(0).Events.Any(e=>e.Phase==RidgeEventPhase.Launch && e.Source==gun),
                $"Expected independent launch sight, defender visible {visibleAtLaunch}");
            if(visibleAtLaunch) game.StageGuardShift(witness,far.X,far.Y);
            game.Step();
            defender=game.View(1);
            Require(game.GuardRoundsForCheck()==1 && !defender.Units.Any(u=>u.Id==gun) &&
                !defender.Events.Any(e=>e.Tick==game.Tick && e.Phase!=RidgeEventPhase.Instant),
                "Hidden travelling round leaked an observation");
            game.StageGuardShift(witness,near.X,near.Y);
            FinishGuard(game,1);
            var hit=GuardTrace(game.View(0),gun,depot);
            defender=game.View(1);
            var impact=defender.Events.Single(e=>e.Phase==RidgeEventPhase.Impact);
            Require(defender.Units.Any(u=>u.Id==gun) && impact.Source==-1 && impact.Target==depot &&
                impact.LaunchSerial==0 && impact.Tick==hit.Tick && impact.Damage==hit.Damage &&
                (impact.X,impact.Y,impact.Z)==(lot.X,lot.Y,defender.Layout.Grade(lot.X,lot.Y)) &&
                (impact.TX,impact.TY,impact.TZ)==(impact.X,impact.Y,impact.Z) &&
                !defender.Events.Any(e=>e.Phase is RidgeEventPhase.Segment or RidgeEventPhase.Expire ||
                    e.Phase==RidgeEventPhase.Launch && e.Tick>1),
                $"Unauthorized Guard link after new sight, visible at launch {visibleAtLaunch}");
        }

        private const int GuardFanDepth=20000;

        // Isolate the optical handoff from relief. Find gentle ground
        // under the actual 20 m fan or the shorter gun and Scout lane.
        private static RidgeSite GuardObservationLot(Duel game,int gap,bool fan)
        {
            const int pitch=RidgeMap.ReliefPitch;
            int depth=fan ? GuardFanDepth : 5000;
            var map=game.View(1).Layout;
            // The working shelf now extends well beyond the old start
            // strip. Pick the flattest legal opening without clearing it.
            int rise=RidgeTactics.SensorHeight;
            RidgeSite best=default;
            for(int y=map.Bottom-GuardFanDepth;y>=map.ShelfTop && rise>0;y-=pitch)
            for(int x=RidgeLayout.OriginX+30000;x<=RidgeLayout.OriginX+RidgeLayout.HomeDepth && rise>0;x+=pitch)
            {
                var lot=new RidgeSite(0,1,Hull.Depot,x,y);
                var p=lot.ToWorld(-lot.LocalHalfX-gap,0);
                int width=fan ? gap : x-p.X;
                var box=new RidgeSite(-1,1,Hull.Depot,p.X+width/2,y+depth/2,width/2,depth/2);
                int reference=map.Grade(p.X,y);
                if(reference<=RidgeCoast.Water || Math.Abs(reference-map.Grade(p.X+width,y))>=rise ||
                    Math.Abs(reference-map.Grade(p.X+width/2,y+depth))>=rise) continue;
                var band=box.Grade(map);
                if(band.Low<=RidgeCoast.Water || band.High-band.Low>=rise ||
                    // The handoff tests the overlap of pure detector discs.
                    // Reserve no stand: find an existing opening covering all
                    // the staged observers and the entire target chord.
                    !map.WoodlandClear(p.X+width*.5,y,p.X+width*.5,y+depth,(width+1)/2,0) ||
                    !map.Fits(lot) || !RidgeConvoy.Fits(map,Hull.Patrol,p.X,y) ||
                    !map.Clear(p.X,y,p.X+gap-pitch,y) || !map.Visible(p.X,y,p.X+gap,y) ||
                    !map.Visible(p.X+4000,y+depth,p.X,y) || !map.Visible(p.X+4000,y+depth,p.X+gap,y)) continue;
                rise=band.High-band.Low;
                best=lot;
            }
            Require(rise<RidgeTactics.SensorHeight,$"No clear Guard handoff lane for {gap} mm");
            return best;
        }

        // The same legal attack exposed a segment in both cases when only
        // its start, midpoint and end were checked. Deliberately stage one
        // witness just beyond continuous coverage. Leave launches, links,
        // commands, travel and contact entirely to the game.
        internal static void GuardSegmentPublication()
        {
            var rules=CapacityRules(("fog",1),("sightPercent",50),("Scout.sightMm",10000),("highSight",0));
            foreach(bool covered in new[]{false,true})
            {
                var game=GuardSetup(rules);
                const int gap=7000;
                var lot=GuardObservationLot(game,gap,fan:false);
                var p=lot.ToWorld(-lot.LocalHalfX-gap,0);
                int depot=game.StageScaleActor(1,Hull.Depot,(lot.X,lot.Y));
                int gun=game.StageScaleActor(0,Hull.Patrol,p,hold:true);
                game.StageScaleActor(1,Hull.Scout,(p.X,p.Y+(covered ? 4000 : 4800)));
                game.StageScaleActor(1,Hull.Scout,(p.X+5200,p.Y+4200));
                Order(game,0,Maneuver.Attack,gun,depot);
                game.Step();
                var launch=game.View(1).Events.Single(e=>e.Phase==RidgeEventPhase.Launch && e.Source==gun);
                game.Step();
                var s=game.View(0).Events.Single(e=>e.Phase==RidgeEventPhase.Segment);
                bool Visible(int x) => game.SurveyedNorth(1,x,p.Y);
                int hidden=p.X+2000;
                Require(s.Y==p.Y && s.TY==p.Y && s.X<hidden && hidden<s.TX &&
                    Visible(s.X) && Visible(s.TX) && Visible(s.X+(s.TX-s.X)/2) && Visible(hidden)==covered,
                    $"Guard lane at {p} covered {covered}, segment {s.X-p.X},{s.Y-p.Y} to {s.TX-p.X},{s.TY-p.Y}");
                var view=game.View(1);
                var linked=view.Events.Where(e=>e.Phase==RidgeEventPhase.Segment).ToArray();
                Require(view.Units.Any(u=>u.Id==gun) && linked.Length==(covered ? 1 : 0) &&
                    (!covered || linked[0].LaunchSerial==launch.Serial && linked[0].X==s.X && linked[0].TX==s.TX),
                    $"Guard segment disclosure, covered {covered}, received {linked.Length}");
            }
        }

        // Endpoint and midpoint grants leave an unsampled interior gap.
        // A standing trunk can cut that gap even on an otherwise clear fan.
        private static void GuardStemFan(RidgeMap map)
        {
            int arm=4*(RidgeMap.MaxFlare+1);
            foreach(var tree in map.HighlandForest())
            {
                int x=tree.X-arm,y=tree.Y,tx=tree.X+arm;
                int a=y-arm,b=y+3*arm,mid=y+arm;
                if(!map.Contains(x,y) || !map.Contains(tx,a) || !map.Contains(tx,b) ||
                    !map.StandingTree(tree.X,y) || !map.Visible(x,y,tx,y) ||
                    map.WoodlandSight(x,y,tx,y) || !map.FireLine(x,y,tx,a) ||
                    !map.FireLine(x,y,tx,mid) || !map.FireLine(x,y,tx,b) ||
                    !map.SightFan(x,y,tx,mid,tx,b)) continue;
                Require(!map.SightFan(x,y,tx,a,tx,b) && !map.SightFan(x,y,tx,b,tx,a) &&
                    !map.SightFan(x,y,tx,y,tx,y),$"Guard trace through a standing stem at {tree.X},{tree.Y}");
                return;
            }
            throw new InvalidOperationException($"No standing stem within a clear flight fan on {map.Code}.");
        }

        private static void GuardObliqueDeckFan()
        {
            // Public Ridge loopback survey. The original flight crossed this
            // diagonal deck along its centreline; use only the survey geometry.
            var map=RidgeMap.Generate(615,true,RidgeConfig.Standard.CoverCount).WithCapacity(4);
            var west=(X:260000,Y:-824000);
            var near=(X:261791,Y:-825791);
            var far=(X:264597,Y:-828597);
            var east=(X:265218,Y:-829218);
            var deck=map.TidalSpans.ToArray().Single(d=>d.Y!=d.TY &&
                d.Contains(west.X,west.Y) && d.Contains(east.X,east.Y));
            int crossing=map.DeckSection(deck);
            Require(map.PublicSpan(crossing),"Guard trace no longer crosses a public oblique deck");

            // Spread the targets across the deck. A deliberately staged plate
            // clips the quarter ray while leaving both ends and the midpoint clear.
            var left=(X:near.X-800,Y:near.Y-800);
            var right=(X:near.X+800,Y:near.Y+800);
            var quarter=(X:near.X-400,Y:near.Y-400);
            var plate=new RidgeSite(1,0,Hull.Depot,(east.X+quarter.X)/2,(east.Y+quarter.Y)/2,100,100);
            var screened=map.WithSites(new[]{plate});
            bool Sees(RidgeMap view,(int X,int Y) p)=>view.FireLine(east.X,east.Y,p.X,p.Y);
            Require(new[]{left,quarter,near,right}.All(p=>deck.Contains(p.X,p.Y) && Sees(map,p)) &&
                Sees(screened,left) && Sees(screened,near) && Sees(screened,right) && !Sees(screened,quarter),
                "Guard deck control needs one hidden interior ray and three clear samples");
            Require(!screened.SightFan(east.X,east.Y,left.X,left.Y,right.X,right.Y) &&
                !screened.SightFan(east.X,east.Y,right.X,right.Y,left.X,left.Y),
                "Guard fan granted sight through a deck obstruction");

            // Clearance over the whole centreline proves it for each subray.
            Require(ClearEdge(west,east),
                "Guard deck control needs an unobstructed centreline");
            foreach(var eye in new[]{west,east})
                CheckFan(map,eye,near,far,true,"clear oblique deck segment");

            // A real triangle over the deck must also be clear. The maximum
            // terrain-to-deck height occurs at a fan edge or a grid vertex
            // inside the fan, since both surfaces are planar per terrain face.
            CheckOpenFan(east,left,right);

            var breached=map.WithPassages(map.OpenMask.Without(crossing));
            int gapX=map.SpanX(crossing);
            var gap=(X:gapX,Y:(int)Math.Round(map.SpanYAt(crossing,gapX)));
            Require(deck.Contains(gap.X,gap.Y) && !breached.TidalSupport(gap.X,gap.Y,out _),
                "Guard breach control lost its unsupported observer");
            foreach(var section in breached.TidalSpans)
            {
                if(breached.DeckSection(section)!=crossing) continue;
                for(int i=1;i<4;i++)
                {
                    int x=section.X+(section.TX-section.X)*i/4,y=section.Y+(section.TY-section.Y)*i/4;
                    if(!breached.TidalSupport(x,y,out int target) ||
                        breached.FireLine(gap.X,gap.Y,x,y)) continue;
                    var ray=new RidgeFlightSweep.Segment(gap.X,gap.Y,SightHeight(breached.Grade(gap.X,gap.Y)),
                        x,y,SightHeight(target));
                    var hit=default(RidgeFlightSweep.Hit);
                    if(!RidgeFlightSweep.TidalDeck(ray,breached,ref hit)) continue;
                    var a=(X:x-100,Y:y-100);
                    var b=(X:x+100,Y:y+100);
                    if(!section.Contains(a.X,a.Y) || !section.Contains(b.X,b.Y)) continue;
                    CheckOpenFan(gap,a,b);
                    CheckFan(breached,gap,a,b,false,"steel lip occlusion from the unsupported breach");
                    return;
                }
            }
            throw new InvalidOperationException("Guard breach control needs a real occluding steel lip");

            static int SightHeight(int grade)=>Math.Max(grade,RidgeCoast.Water)+RidgeTactics.SensorHeight;

            bool ClearEdge((int X,int Y) a,(int X,int Y) b)
            {
                int Height((int X,int Y) p)=>(int)Math.Floor(deck.Elevation(p.X,p.Y))+RidgeTactics.SensorHeight-2;
                var ray=new RidgeFlightSweep.Segment(a.X,a.Y,Height(a),b.X,b.Y,Height(b));
                return FlightGeometryChecks.TriangleOracle(map.ReliefSurface,ray)==null &&
                    map.FireLine(a.X,a.Y,b.X,b.Y);
            }

            void CheckOpenFan((int X,int Y) eye,(int X,int Y) a,(int X,int Y) b)
            {
                static long Side((int X,int Y) u,(int X,int Y) v,(int X,int Y) p)=>
                    (long)(v.X-u.X)*(p.Y-u.Y)-(long)(v.Y-u.Y)*(p.X-u.X);
                long orientation=Side(eye,a,b);
                Require(orientation!=0 && new[]{eye,a,b}.All(p=>deck.Contains(p.X,p.Y)) &&
                    ClearEdge(eye,a) && ClearEdge(eye,b) && ClearEdge(a,b),"Expected a clear three-sided deck fan");
                var grid=map.ReliefSurface;
                const int pitch=RidgeMap.ReliefPitch;
                for(int row=(Math.Min(eye.Y,Math.Min(a.Y,b.Y))-grid.Top+pitch-1)/pitch;
                    row<=(Math.Max(eye.Y,Math.Max(a.Y,b.Y))-grid.Top)/pitch;row++)
                for(int col=(Math.Min(eye.X,Math.Min(a.X,b.X))-grid.Left+pitch-1)/pitch;
                    col<=(Math.Max(eye.X,Math.Max(a.X,b.X))-grid.Left)/pitch;col++)
                {
                    var p=(X:grid.Left+col*pitch,Y:grid.Top+row*pitch);
                    int sign=Math.Sign(orientation);
                    if(sign*Side(eye,a,p)<0 || sign*Side(a,b,p)<0 || sign*Side(b,eye,p)<0) continue;
                    Require(grid.Height(col,row)<deck.Elevation(p.X,p.Y)+RidgeTactics.SensorHeight-2,
                        $"Guard deck fan has a protruding surveyed vertex at {p}");
                }
                CheckFan(map,eye,a,b,true,"clear three-sided deck fan");
            }

            static void CheckFan(RidgeMap view,(int X,int Y) eye,(int X,int Y) a,(int X,int Y) b,
                bool visible,string label)
            {
                Require(view.SightFan(eye.X,eye.Y,a.X,a.Y,b.X,b.Y)==visible &&
                    view.SightFan(eye.X,eye.Y,b.X,b.Y,a.X,a.Y)==visible,
                    $"Guard {label} from {eye}, expected visible={visible}");
            }
        }

        // Deliberately staged sight geometry. The historical three samples
        // pass even with a gap. Keep a true handoff, a one-mm miss, an
        // intervening footprint and an unmodified surveyed crest separate.
        internal static void GuardSegmentSight()
        {
            const int length=8000;
            GuardObliqueDeckFan();
            var game=GuardSetup(CapacityRules(("fog",1),("sightPercent",50),("Scout.sightMm",10000),("highSight",0)));
            GuardStemFan(game.View(1).Layout);
            var lot=GuardObservationLot(game,length,fan:true);
            var p=lot.ToWorld(-lot.LocalHalfX-length,0);
            int x=p.X,y=p.Y;
            int a=game.StageScaleActor(1,Hull.Scout,(x,y+4500));
            int b=game.StageScaleActor(1,Hull.Scout,(x+6000,y+4400));
            bool Point(int i) => game.SurveyedNorth(1,x+i,y);
            void Check(bool expected,string label)
            {
                Require(Point(0) && Point(length/2) && Point(length),$"Changed {label} endpoints");
                Require(game.TravelVisibleForCheck(1,x,y,x+length,y)==expected &&
                    game.TravelVisibleForCheck(1,x+length,y,x,y)==expected,$"Guard segment {label}, expected {expected}");
            }
            Require(!Point(3000),"Expected gap between 5 m observer discs");
            Check(false,"unobserved interior");
            game.StageGuardShift(b,x+6000,y);
            Check(true,"overlapping discs");
            game.StageGuardShift(a,x,y+4000);
            game.StageGuardShift(b,x+6000,y+4000);
            Require(Point(3000),"A 3-4-5 boundary is inclusive");
            Check(true,"exact handoff");
            game.StageGuardShift(b,x+6000,y+4001);
            Require(!Point(3001),"Expected one hidden wire sample");
            Check(false,"one-mm break");
            game.StageGuardShift(a,x+4000,y+3000);
            Check(true,"one tangent observer");
            Require(game.TravelVisibleForCheck(1,x,y,x,y) && !game.TravelVisibleForCheck(1,x-1,y,x,y),
                "Stationary or outside endpoint changed");

            // Narrow collision-only plate. Its shadow crosses neither the
            // midpoint nor either endpoint, and it rotates with the site.
            var map=game.View(1).Layout;
            int ox=x+4000,oy=y+GuardFanDepth;
            var plate=new RidgeSite(1,0,Hull.Depot,x+2350,y+2000,600,600,heading:137);
            var wall=map.WithSites(new[]{plate});
            Require(wall.FireLine(ox,oy,x,y) && wall.FireLine(ox,oy,x+4000,y) &&
                wall.FireLine(ox,oy,x+length,y) && !wall.FireLine(ox,oy,x+2000,y) &&
                map.SightFan(ox,oy,x+1000,y,x+3000,y) && !wall.SightFan(ox,oy,x+1000,y,x+3000,y),
                "Guard sight through a rotated footprint");

            // Same occupied survey and chord, one low chassis and one
            // deliberately raised contact. The first permits the trace.
            var debris=new[]{new Wreck{Id=1,Kind=Hull.Patrol,Reusable=true,X=ox,Y=y+GuardFanDepth/2}};
            var low=map.WithWrecks(debris);
            var raised=map.Survey.WithScale(map.Scale.With(new RidgeScaleEdit("Wreck-Bare",
                height:2*RidgeTactics.SensorHeight))).WithSites(map.Structures,map.Supports).WithWrecks(debris);
            int half=map.WreckRadius;
            Require(low.FireLine(ox,oy,ox,y) && low.SightFan(ox,oy,ox-half,y,ox+half,y) &&
                !raised.FireLine(ox,oy,ox,y) && !raised.SightFan(ox,oy,ox-half,y,ox+half,y) &&
                !raised.SightFan(ox,oy,ox,y,ox,y),"Guard fan ignored a chassis or hid a clear overhead sight");

            // Default survey, public relief only. Both footprints and
            // terrain boxes clear the hidden points. Only grade blocks.
            var hill=GuardSetup(CapacityRules(("fog",1),("sightPercent",100),("Scout.sightMm",30000),("highSight",0)));
            var terrain=hill.View(1).Layout;
            const int distance=18000;
            // Choose the crest by an independent sweep over the survey
            // triangles. Never select it by the visibility under test.
            (int X,int Y) Crest()
            {
                const int pitch=RidgeMap.ReliefPitch;
                for(int x=RidgeLayout.OriginX+terrain.LandMargin/2;x<RidgeLayout.OriginX+terrain.LandMargin-length;x+=pitch)
                for(int y=terrain.Bottom-distance-pitch;y>terrain.ShelfTop+pitch;y-=pitch)
                {
                    int end=y+distance;
                    if(!RidgeConvoy.Fits(terrain,Hull.Scout,x,y)) continue;
                    int eye=terrain.Grade(x,y)+RidgeTactics.SensorHeight;
                    bool Ray(int offset,bool blocked)
                    {
                        int tx=x+offset;
                        int z=terrain.Grade(tx,end)+RidgeTactics.SensorHeight;
                        var s=new RidgeFlightSweep.Segment(x,y,eye,tx,end,z);
                        return Math.Min(eye,z)>RidgeCoast.Water+RidgeTactics.SensorHeight &&
                            terrain.Visible(x,y,tx,end) && terrain.WoodlandSight(x,y,tx,end) &&
                            FlightGeometryChecks.TriangleOracle(terrain.ReliefSurface,s).HasValue==blocked;
                    }
                    if(Ray(2000,true) && Ray(-4000,false) && Ray(0,false) && Ray(4000,false)) return (x,y);
                }
                throw new InvalidOperationException("Missing Guard surveyed interior crest");
            }
            var (sx,sy)=Crest();
            int ty=sy+distance;
            hill.StageScaleActor(1,Hull.Scout,(sx,sy));
            bool Seen(int i) => hill.SurveyedNorth(1,sx+i,ty);
            Require(Seen(-4000) && Seen(0) && Seen(4000) && !Seen(2000) &&
                hill.View(1).Layout.Visible(sx,sy,sx+2000,ty) &&
                !terrain.SightFan(sx,sy,sx-4000,ty,sx+4000,ty) &&
                !terrain.SightFan(sx,sy,sx+4000,ty,sx-4000,ty) &&
                !hill.TravelVisibleForCheck(1,sx-4000,ty,sx+4000,ty),"Guard sight through a surveyed crest");
        }

        // Stage the same open approach as GuardSight. Commands alone break
        // and restore optics between two flight intervals. A reader may miss
        // the entire gap. Bare saves do not carry the old sighting directory.
        internal static void GuardSightCut()
        {
            var rules=CapacityRules(("fog",1),("sightPercent",50),("Scout.sightMm",10000),
                ("opticsPercent",60),("highSight",0));
            var game=GuardSetup(rules);
            const int gap=7000;
            var lot=GuardObservationLot(game,gap,fan:false);
            var origin=lot.ToWorld(-lot.LocalHalfX-gap,0);
            int depot=game.StageScaleActor(1,Hull.Depot,(lot.X,lot.Y));
            int gun=game.StageScaleActor(0,Hull.Patrol,origin,hold:true);
            // The witness is outside its ordinary 5 m radius of the gun,
            // but its 8 m deployed reach covers the entire open approach.
            int scout=game.StageScaleActor(1,Hull.Scout,(origin.X+gap/2,origin.Y+4600),
                hold:RidgeStanding.Armed(Hull.Scout));
            using var owned=game.Recording==null ? Scenario.Record(game) : null;
            Scenario.Audience(game);
            var service=new Directive(Maneuver.Operate,scout,(int)FieldOp.Service);
            var leave=new Directive(Maneuver.Operate,scout,(int)FieldOp.StandDown);
            Scenario.Order(game,1,service);
            Order(game,0,Maneuver.Attack,gun,depot);
            game.Step();
            var launchState=game.SaveState();
            var held=game.View(1);
            var shot=held.Events.Single(e=>e.Phase==RidgeEventPhase.Launch && e.Source==gun);
            Require(held.Units.Single(u=>u.Id==gun).InSighting(shot),"Scout missed the original launch");

            // Positive control. The very same flight must be linked without
            // an interruption, including after a bare restore.
            var uninterrupted=Duel.RestoreState(launchState,game.Scale);
            FinishGuard(uninterrupted,1);
            GuardTrace(uninterrupted.View(1),gun,depot);

            Scenario.Order(game,1,leave);
            Require(!game.View(1).Units.Any(u=>u.Id==gun),"Standing down did not lose the shooter");
            Scenario.Order(game,1,service);
            var returned=game.View(1).Units.Single(u=>u.Id==gun);
            Require(game.Tick==shot.Tick && returned.SeenAfter>=shot.Serial && !returned.InSighting(shot),
                "Same-tick regrant inherited the original sighting");
            var cut=game.SaveState();
            var unread=Duel.RestoreState(launchState,game.Scale);
            Scenario.Order(unread,1,leave);
            Scenario.Order(unread,1,service);
            Require(unread.SaveState().SequenceEqual(cut),"A view changed the same-tick flight fence");
            var resumed=Duel.RestoreState(cut,game.Scale);
            FinishGuard(game,1);
            FinishGuard(resumed,1);
            var tape=game.Recording!.Capture();
            tape.Verify();
            var replay=tape.Fork(game.Tick);
            var expected=game.SaveState();
            Require(resumed.SaveState().SequenceEqual(expected) && replay.SaveState().SequenceEqual(expected),
                "The same-tick flight fence changed after restore or replay");
            var full=GuardTrace(game.AudienceView(),gun,depot);
            foreach(var lens in new[]{game.View(1),game.WatchReport(1),resumed.View(1),replay.View(1)})
            {
                var hit=lens.Events.Single(e=>e.Phase==RidgeEventPhase.Impact && e.Target==depot);
                Require(hit.LaunchSerial==0 && hit.Source==-1 && hit.Tick==full.Tick && hit.Damage==full.Damage &&
                    (hit.X,hit.Y,hit.Z)==(lot.X,lot.Y,lens.Layout.Grade(lot.X,lot.Y)) &&
                    !lens.Events.Any(e=>e.Phase is RidgeEventPhase.Segment or RidgeEventPhase.Expire),
                    "Same-tick scout regrant relinked a hidden trajectory");
            }
        }

        internal static void GuardRejected()
        {
            var game=GuardSetup(CapacityRules(("fog",0)));
            const int gap=2500;
            var lot=ScaleLot(game,Hull.Tower,gap);
            int tower=game.StageScaleActor(1,Hull.Tower,(lot.X,lot.Y),hold:true);
            var origin=lot.ToWorld(-lot.LocalHalfX-gap,0);
            int gun=game.StageScaleActor(0,Hull.Patrol,origin,hold:true);
            var view=game.View(0);
            var target=Actor(game,1,tower);
            int z=view.Layout.Grade(lot.X,lot.Y)+game.Scale.For(Side.Custodians,Hull.Tower).Height/2;
            int floor=view.Layout.Grade(origin.X,origin.Y);
            Require(RidgeMountGeometry.TryPatrol(game.Scale,Side.FarShore,out var mount) &&
                z-floor-mount.PivotUp>gap*mount.MaxRisePerRun+mount.PortUp &&
                RidgeTargeting.CanAttack(view,view.Units.Single(c=>c.Id==gun),view.Units.Single(c=>c.Id==tower)),
                "Expected an ordinary firing line above the Guard mount's rise limit");
            Order(game,0,Maneuver.Attack,gun,tower);
            game.Step();
            var guard=Actor(game,0,gun);
            Require(game.GuardCooldownForCheck(gun)==0 && game.GuardRoundsForCheck()==0 &&
                guard.AttackId==tower && guard.FiringAt==-1 && Actor(game,1,tower).Health==target.Health &&
                !game.View(0).Events.Any(e=>e.Source==gun) && !game.View(1).Events.Any(e=>e.Source==gun),
                $"Rejected mount spent cooldown or published fire, focus {guard.AttackId}, firing {guard.FiringAt}");
        }
    }
}
