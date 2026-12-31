#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal sealed record RawPreparationMarkere9ca3daffa98820a(int Patrol, int Axis, int Load, int Lane);
        internal sealed record RawPreparationMarker89f0fa61098d851d(int Replacement, int Seat, int Guard, int Worker, int Centre, int Sign, int Y, int Span);

        private static void CheckSupport(Duel d,int seat,int id,string status)
        {
            var view=ShelterPacket(d,seat);
            var unit=view.Units.Single(c=>c.Id==id);
            var report=RidgeStanding.Support(view,unit);
            Require(report.Status==status && report.Hint.Length>0,
                $"Expected {status}, got {report.Status} at tick {view.Tick}");
        }

        private static Duel EscortGround(out int span,RidgeConfig? config=null,bool solo=false)
        {
            // This horizontal formation exercises motion down both halves
            // of one uninterrupted tread, then the exact same site breached.
            static bool Fits(RidgeMap m,int i)
            {
                int x=m.SpanX(i),y=m.SpanY(i);
                if(!m.Open(i) || m.SpanNearY(i)!=m.SpanFarY(i) || m.GapHalf(i)>=5500) return false;
                foreach(int sign in new[]{-1,1})
                    if(!RidgeConvoy.Clear(m,Hull.Patrol,x+sign*11000,y,x,y) ||
                        !RidgeConvoy.Clear(m,Hull.Worker,x+sign*6200,y,x,y) ||
                        !RidgeConvoy.Fits(m,Hull.Scout,x+sign*8000,y+2500) ||
                        !RidgeConvoy.Fits(m,Hull.Patrol,x+sign*4300,y+2100)) return false;
                return true;
            }
            var survey=PassageBoard(m=>Enumerable.Range(0,m.PublicCount).Any(i=>Fits(m,i)),
                "clear escort formation");
            var game=CrossingMatch(survey,config??RidgeConfig.Standard,solo);
            var map=game.View(0).Layout;
            span=Enumerable.Range(0,map.PublicCount).First(i=>Fits(map,i));
            return game;
        }

        // Ambiguous reports must stay ambiguous. Exercise formatting on a
        // decoded copy only, including one hit with no disclosed source.
        private static void SupportFallbacks()
        {
            var d=EscortGround(out int span);
            int guard=d.SpanFixture(0,Hull.Patrol,span,-8000);
            int load=d.SpanFixture(0,Hull.Worker,span,-5200,ore:true);
            Order(d,0,Maneuver.Escort,guard,load);
            d.Step();
            var v=ShelterPacket(d,0);
            var g=v.Units.Single(c=>c.Id==guard);
            var w=v.Units.Single(c=>c.Id==load);
            g.Standby=Standby.Unsafe;
            var report=RidgeStanding.Support(v,g);
            v.Events=new[] { new BattleEvent { Tick=v.Tick, Source=-1, Target=load, Damage=1,
                X=w.X,Y=w.Y,TX=w.X,TY=w.Y } };
            Require(report.Status==$"Escort #{load} · route unverified" && report==RidgeStanding.Support(v,g),
                "An unlocated hit was treated as a visible weapon");
            g.Standby=Standby.NoLane;
            Require(RidgeStanding.Support(v,g).Status==$"Escort #{load} · no clear lane","Escort lane warning");
            g.Standby=Standby.Stalled;
            Require(RidgeStanding.Support(v,g).Status==$"Escort #{load} · path blocked","Escort obstruction warning");
            w.Standby=Standby.NoReceiver;
            Require(RidgeStanding.Support(v,w).Status.Contains("drop-off"),"Lost receiver warning");
            var site=v.Units.First(c=>c.Seat==v.Seat && c.Kind==Hull.Base);
            site.Queued=1;
            site.State=Work.Blocked;
            Require(RidgeStanding.Support(v,site).Status.Contains("clear the exit"),"Blocked recruit warning");
        }

        private static void EscortChecks()
        {
            SupportFallbacks();
            // Start beside one another, without an approach march from home.
            // Use real orders and physical movement from the first follow step.
            foreach (var (seat,sign) in new[] { (0,-1),(1,1) })
            {
                var d = EscortGround(out int span,Preset((GridField("fog"), 0)));
                int y=d.View(seat).Layout.SpanY(span), centre=d.View(seat).Layout.SpanX(span);
                int guard = d.SpanFixture(seat, Hull.Patrol, span, sign * 9000);
                int worker = d.SpanFixture(seat, Hull.Worker, span, sign * 6200, ore: true);
                int other = Own(d, 1 - seat, Hull.Worker).Id;
                int baseId = Own(d, seat, Hull.Base).Id;
                var follow = new Directive(Maneuver.Escort, guard, worker);
                Require(!d.Apply(1 - seat, follow) &&
                    !d.Apply(seat, new Directive(Maneuver.Escort, guard, other)) &&
                    !d.Apply(seat, new Directive(Maneuver.Escort, guard, guard)) &&
                    !d.Apply(seat, new Directive(Maneuver.Escort, guard, Own(d, seat, Hull.Patrol).Id)) &&
                    !d.Apply(seat, new Directive(Maneuver.Escort, guard, baseId)) &&
                    !d.Apply(seat, new Directive(Maneuver.Escort, worker, guard)) &&
                    !d.Apply(seat, new Directive(Maneuver.Escort, guard, worker, 1)),
                    "Foreign, self, chained, malformed or immobile escort accepted");
                var rival = SeatPacket(d.View(1 - seat));
                Require(d.Apply(seat, follow) && d.Apply(seat, follow) &&
                    ShelterPacket(d, seat).Units.Single(c => c.Id == guard).EscortId == worker &&
                    rival.SequenceEqual(SeatPacket(d.View(1 - seat))),
                    "Repeated assignment or observer privacy failed");
                Order(d, seat, Maneuver.March, worker, centre + sign * 1200, y);
                for (int tick = 0; tick < 120; tick++)
                {
                    d.Step();
                    var g = Actor(d, seat, guard);
                    var w = Actor(d, seat, worker);
                    int dx = g.X - w.X, dy = g.Y - w.Y;
                    Require(g.EscortId == worker && g.AttackId < 0 && g.Fire == FirePolicy.Hold &&
                        w.Cargo == 7 && dx * dx + dy * dy >= 1700 * 1700,
                        "Escort dropped policy, changed the load or overlapped the worker");
                }
                var escort = Actor(d, seat, guard);
                Require(Actor(d, seat, worker).X == centre + sign * 1200 &&
                    Math.Abs(escort.X - centre) < 5000 && escort.Standby == Standby.Ready,
                    "Guard failed to follow a moving friendly to its destination");
                int replacement = d.SpanFixture(seat, Hull.Scout, span, sign * 8000, 2500);
                Order(d, seat, Maneuver.Escort, guard, replacement);
                Require(Actor(d, seat, guard).EscortId == replacement &&
                    !d.Apply(seat, new Directive(Maneuver.Escort, guard, other)) &&
                    Actor(d, seat, guard).EscortId == replacement, "Failed replacement lost the old assignment");
                if (Scenario.Situation.WantsPreparationMarker("raw-escortchecks-89f0fa61098d851d"))
                    Scenario.Situation.MarkPreparation("raw-escortchecks-89f0fa61098d851d",d,new RawPreparationMarker89f0fa61098d851d(replacement, seat, guard, worker, centre, sign, y, span));
                d.StrikeSite(replacement);
                d.Step();
                Require(Actor(d, seat, guard).EscortId == 0 && Actor(d, seat, guard).Standby == Standby.EscortEnded,
                    "A fallen actor retained its escort");
                // Both this interruption and a failed queued attack can have
                // no target, no remaining orders and an idle patrol. The
                // owner's current report must distinguish them after restore.
                var restored = Duel.RestoreState(d.SaveState());
                var own = ShelterPacket(restored, seat);
                var ended = own.Units.Single(c => c.Id == guard);
                var result = RidgeOrderResult.Current(own, guard);
                var rivalView = ShelterPacket(restored, 1-seat);
                var rivalGuard = rivalView.Units.Single(c => c.Id == guard);
                Require(result.Stage == RidgeOrderStage.Interrupted && result.Reason == RidgeReason.EscortEnded &&
                    result.Pending == 0 && RidgeSeatOverview.WaitingForOrders(ended) &&
                    RidgeStanding.Support(own,ended) == RidgeOrderResult.Describe(result.Reason) &&
                    rivalGuard.Standby == Standby.Ready && rivalGuard.EscortId == 0 &&
                    RidgeOrderResult.Current(rivalView,guard).Reason == RidgeReason.Unavailable &&
                    RidgeStanding.Support(rivalView,rivalGuard) == ("",""), "Escort interruption mislabelled or disclosed");
                CheckSupport(d,seat,guard,"Escort ended · ally unavailable");
                // Corrupt only the decoded copy. Reject an unknown standby
                // and a valid code paired with a non-patrol hull.
                void RejectStatus(Contact actor, Standby invalid)
                {
                    var prior = actor.Standby;
                    actor.Standby = invalid;
                    try { SeatPacket(own); throw new InvalidOperationException("Invalid escort status accepted"); }
                    catch (System.IO.InvalidDataException) { }
                    finally { actor.Standby = prior; }
                }
                RejectStatus(ended, (Standby)((byte)Standby.EscortEnded + 1));
                RejectStatus(own.Units.Single(c => c.Id == worker), Standby.EscortEnded);
                Order(d, seat, Maneuver.Escort, guard, worker);
                Order(d, seat, Maneuver.March, guard, centre + sign * 8500, y);
                Advance(d, 120);
                Require(Actor(d, seat, guard).EscortId == 0 &&
                    Actor(d, seat, guard).X == centre + sign * 8500,
                    "Escort cancellation erased or replaced a manual march");
                Order(d, seat, Maneuver.Escort, guard, worker);
                d.Step();
                Order(d, seat, Maneuver.Stop, guard);
                int stopped = Actor(d, seat, guard).X;
                Advance(d, Rate);
                Require(Actor(d, seat, guard).EscortId == 0 && Actor(d, seat, guard).X == stopped &&
                    Actor(d, seat, worker).Cargo == 7, "Stop restarted escort or altered the protected load");

                // A known hostile covers both friendlies. Local defensive
                // fire is allowed. Pursuit still needs a direct player order.
                int raider = d.SpanFixture(1 - seat, Hull.Patrol, span, sign * 4300, 2100);
                Order(d, seat, Maneuver.Escort, guard, worker);
                d.Step();
                var held = Actor(d, seat, guard);
                Require(held.Standby == Standby.Unsafe && held.X == stopped && held.Fire == FirePolicy.Hold &&
                    held.FiringAt < 0 && held.AttackId < 0 && Actor(d, seat, raider).Health == Actor(d, seat, raider).Maximum,
                    "Even a threatened escort must obey hold fire");
                Order(d, seat, Maneuver.Stance, guard, (int)FirePolicy.ArmedOnly);
                d.Step();
                held = Actor(d, seat, guard);
                Require(held.Standby == Standby.Unsafe && held.X == stopped && held.AttackId < 0 &&
                    held.FiringAt == raider && Actor(d, seat, raider).Health == Actor(d, seat, raider).Maximum,
                    $"Local defence launch wrong: standby={held.Standby}, guard={held.X} expected {stopped}, attack={held.AttackId}, firing={held.FiringAt} expected {raider}");
                Require(CompleteGuardStrike(d,seat,guard,raider).Damage>0 &&
                    Actor(d,seat,guard).X == stopped && Actor(d,seat,guard).AttackId < 0 &&
                    Actor(d,seat,raider).Health < Actor(d,seat,raider).Maximum,
                    "Local defence pursued or failed to hit the exposed raider");
                CheckSupport(d,seat,guard,$"Escort #{worker} · armed enemy nearby");
                Order(d,1-seat,Maneuver.Attack,raider,worker);
                d.Step();
                CheckSupport(d,seat,guard,$"Escort #{worker} · enemy aiming");
                Order(d, seat, Maneuver.Attack, guard, raider);
                Require(Actor(d, seat, guard).EscortId == 0 && Actor(d, seat, guard).AttackId == raider,
                    "Manual attack did not replace the escort");
                Require(RidgeStanding.Support(d.View(seat),Actor(d,seat,guard)).Hint=="","Stale escort recovery after attack");
            }

            var match=EscortGround(out int lane);
            int axis=match.View(0).Layout.SpanX(lane);
            int patrol = match.SpanFixture(0, Hull.Patrol, lane, -5500);
            int load = match.SpanFixture(0, Hull.Worker, lane, 5500, ore: true);
            Order(match, 0, Maneuver.Escort, patrol, load);
            match.Step();
            Require(Actor(match, 0, patrol).State == Work.Move, "Expected an initial route across the deck");
            if (Scenario.Situation.WantsPreparationMarker("raw-escortchecks-e9ca3daffa98820a"))
                Scenario.Situation.MarkPreparation("raw-escortchecks-e9ca3daffa98820a",match,new RawPreparationMarkere9ca3daffa98820a(patrol, axis, load, lane));
            match.CutPublicSpans();
            Advance(match, Rate);
            var waiting = Actor(match, 0, patrol);
            Require(waiting.X == axis - 5500 && waiting.Standby == Standby.Unsafe &&
                Actor(match, 0, load).Cargo == 7, "Lost passage did not stop and warn the escort");
            CheckSupport(match,0,patrol,"Route held · K for crossings");

            match = EscortGround(out lane);
            axis=match.View(0).Layout.SpanX(lane);
            patrol = match.SpanFixture(0, Hull.Patrol, lane, -11000);
            load = Own(match, 0, Hull.Worker).Id;
            int hq = Own(match, 0, Hull.Base).Id;
            match.StageDoor(hq, load);
            Order(match, 0, Maneuver.Escort, patrol, load);
            Advance(match, Rate);
            Require(Actor(match, 0, patrol).X == axis - 11000 &&
                Actor(match, 0, patrol).Standby == Standby.Unsafe,
                "Guard chased a friendly outside personal sight");
            CheckSupport(match,0,patrol,$"Escort #{load} · no direct sight");
            Order(match, 0, Maneuver.Shelter, load, hq);
            Until(match, 90, () => match.View(0).Residents.Any(c => c.Id == load), "Escort boarding");
            Require(Actor(match, 0, patrol).EscortId == 0 && Actor(match, 0, patrol).Standby == Standby.EscortEnded,
                "Guard followed a resident through the door");

            // A wide interval needs no approach. Tightening the live rule
            // must move the guard physically without moving the carrier.
            match = EscortGround(out lane,Preset((GridField("escortGap"), 6500)), true);
            axis=match.View(0).Layout.SpanX(lane);
            patrol = match.SpanFixture(0, Hull.Patrol, lane, -7000);
            load = match.SpanFixture(0, Hull.Worker, lane, -1400, ore: true);
            Order(match, 0, Maneuver.Escort, patrol, load);
            Advance(match, Rate);
            Require(Actor(match, 0, patrol).X == axis - 7000, "Wide escort rule ignored");
            Order(match, 0, Maneuver.Pause, 1);
            Adjust(match, GridField("escortGap"), 2500);
            match.Step();
            Require(Actor(match, 0, patrol).X == axis - 7000, "Live tuning warped a guard while paused");
            Order(match, 0, Maneuver.Pause, 0);
            Advance(match, 3 * Rate);
            int spacing = Actor(match, 0, load).X - Actor(match, 0, patrol).X;
            Require(spacing >= 1700 && spacing <= 2500 && Actor(match, 0, load).Cargo == 7 &&
                Actor(match, 0, load).X == axis - 1400, "Live escort gap failed or displaced the protected worker");
            Console.WriteLine("PASS guards: both directions, load spacing, private orders, hold, fire, loss, replacement, halt, sight, gap and garrison.");
        }
    }
}
