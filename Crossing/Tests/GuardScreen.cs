#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Same loaded worker, same explicit attack, same two guards and sight.
        // Change only permission to fire. Real volleys determine both losses.
        internal static void GuardScreen()
        {
            for (int seat = 0; seat < 2; seat++)
            {
                RunScreen(seat, FirePolicy.Hold);
                RunScreen(seat, FirePolicy.ArmedOnly);
                CounterVolley(seat);
                DepotRaid(seat);
            }
            Console.WriteLine("PASS both banks: escort versus held fire, loaded casualty, guard counter, retuned fight and depot raid");
        }

        internal sealed record RunScreenOutputs(int Dir, int Other, int Span);

        private static void RunScreen(int seat, FirePolicy stance)
        {
            string __preparedRecipe=(seat,stance) switch
            {
                (0,FirePolicy.Hold) => "run-screen-0-hold",
                (0,FirePolicy.ArmedOnly) => "run-screen-0-armedonly",
                (1,FirePolicy.Hold) => "run-screen-1-hold",
                (1,FirePolicy.ArmedOnly) => "run-screen-1-armedonly",
                _ => throw new ArgumentOutOfRangeException("prepared variant")
            };
            var (d,values)=Scenario.Situation.LoadTimeline<RunScreenOutputs>(__preparedRecipe,startGameplay:false);
            using var __assertions=Scenario.Situation.PreparationAssertions(__preparedRecipe);
            var dir=values.Dir;
            var other=values.Other;
            var span=values.Span;
            int load = FieldDeckActor(d,seat,Hull.Worker,span,-3500*dir,ore:true);
            int decoy = FieldDeckActor(d,other,Hull.Worker,span,1200*dir);
            int heavy = FieldDeckActor(d,other,Hull.Heavy,span,6000*dir);
            var guns = new[] { -1800, 1800 }.Select(y =>
                FieldDeckActor(d,seat,Hull.Patrol,span,-1500*dir,y)).ToArray();
            string policy=stance==FirePolicy.Hold ? "hold" : "armed-only";
            string predicate=$"GuardScreen/screen-{policy}/seat-{seat}";
            using var live=Scenario.TimedGameplay(d,predicate);
            foreach (int id in guns)
            {
                Order(d, seat, Maneuver.Escort, id, load);
                Order(d, seat, Maneuver.Stance, id, (int)stance);
            }
            Order(d, other, Maneuver.Attack, heavy, load);
            d.Step();
            Require(guns.All(id => Actor(d,seat,id).EscortId == load &&
                Actor(d,other,id).EscortId == 0), "Escort lost on stance or disclosed to opponent");
            int opened=d.Tick;
            Require(Actor(d,seat,load).Health == 67 && Actor(d,other,heavy).Health == 180,
                "Premature Guard impact or missing Heavy strike");
            var shots=d.View(seat).Events.Where(e=>e.Phase==RidgeEventPhase.Launch).ToArray();
            if(stance==FirePolicy.Hold)
                Require(shots.Length==0, "Held guards fired");
            else
            {
                Require(shots.Select(e=>e.Source).SequenceEqual(guns),"Screen failed to launch in guard order");
                var first=CompleteGuardStrike(d,seat,guns[0],heavy);
                var second=GuardTrace(d.View(seat),guns[1],heavy);
                Require(first.Damage==9 && second.Damage==9 && first.Tick==second.Tick &&
                    first.Serial<second.Serial && Actor(d,other,heavy).Health==162, "Guard volley lost an ordered impact");
            }
            // Ten paired volleys launch through tick 271. The Heavy
            // needs ten shots against an unarmoured hauler, through 325.
            Advance(d, opened+330-d.Tick);
            Require(Actor(d,other,decoy).Health == 75, "Unarmed decoy drew fire");
            if (stance == FirePolicy.Hold)
            {
                Require(d.View(seat).Units.All(u => u.Id != load) && Actor(d,other,heavy).Health == 180 &&
                    guns.All(id => Actor(d,seat,id).EscortId == 0 &&
                        Actor(d,seat,id).Standby == Standby.EscortEnded), "Stale escort after lethal raid");
            }
            else
            {
                var survivor = Actor(d,seat,load);
                Require(d.View(other).Units.All(u => u.Id != heavy) &&
                    survivor.Cargo == 7 && survivor.Health == 11 &&
                    guns.All(id => Actor(d,seat,id).EscortId == load), "Screen failed to preserve cargo or assignment");
                Order(d, seat, Maneuver.Attack, guns[0], decoy);
                d.Step();
                Require(Actor(d,seat,guns[0]).EscortId == 0 && Actor(d,seat,guns[1]).EscortId == load &&
                    Actor(d,other,decoy).Health == 75 && CompleteGuardStrike(d,seat,guns[0],decoy).Damage>0 &&
                    Actor(d,other,decoy).Health < 75, "Explicit raid should detach just one guard");
            }
            var worker=d.View(seat).Units.Find(unit=>unit.Id==load);
            var raider=d.View(other).Units.Find(unit=>unit.Id==heavy);
            Scenario.ObserveOutcome(predicate,new {
                Seat=seat,Tick=d.Tick,Stance=stance.ToString(),
                WorkerHealth=worker?.Health ?? 0,WorkerCargo=worker?.Cargo ?? 0,HeavyHealth=raider?.Health ?? 0,
                EscortCount=guns.Count(id=>Actor(d,seat,id).EscortId==load)
            },"RIDGE_SCENARIOS.DuelChecks.GuardScreen");
        }

        private static void CounterVolley(int seat)
        {
            var rules=Preset((GridField("frontalGuard"),0),(GridField("flankExposure"),0),(GridField("magazine"),16));
            int other = 1-seat, dir = seat == 0 ? 1 : -1;
            var (d,span)=DeployedFieldDeck("scoped Guard and Heavy volley",new[]
                { (Hull.Patrol,-4500*dir,0), (Hull.Heavy,4000*dir,0) },rules,solo:true);
            int g = FieldDeckActor(d,seat,Hull.Patrol,span,-4500*dir);
            int h = FieldDeckActor(d,other,Hull.Heavy,span,4000*dir);
            string predicate=$"GuardScreen/CounterVolley/seat-{seat}";
            using var live=Scenario.TimedGameplay(d,predicate);
            Order(d, seat, Maneuver.Stance, g, (int)FirePolicy.Free);
            Order(d, other, Maneuver.Stance, h, (int)FirePolicy.Free);
            d.Step();
            int opening=d.Tick;
            Require(Actor(d,seat,g).Health==114 && Actor(d,other,h).Health==180,"Unexpected Guard launch or Heavy strike");
            var first=CompleteGuardStrike(d,seat,g,h);
            Require(first.Damage==9 && Actor(d,other,h).Health==171, "Guard/heavy counter defaults");
            Advance(d,opening+6-d.Tick);
            void Edit(string key,int value) => Adjust(d, GridField(key), value);
            Edit("Patrol.hp",240);
            Edit("Patrol.rangeMm",8000);
            Edit("Patrol.damage",6);
            Edit("guardVsHeavy",250);
            Edit("heavyVsGuard",150);
            Edit("fireRatePercent",200);
            var revised = d.View(seat);
            Require(revised.Tick == opening+6 && Actor(d,seat,g).Health == 228 &&
                revised.Events.Single(e => e.Serial == first.Serial).Damage == 9 &&
                revised.Events.All(e => e.Tick <= first.Tick), "Edit changed a resolved shot or created healing");
            Advance(d,24);
            Require(Actor(d,other,h).Health == 171 && Actor(d,seat,g).Health == 228,
                "An early or out-of-range shot after retuning");
            Edit("Patrol.rangeMm",9000);
            d.Step();
            int launch=d.Tick;
            Require(Actor(d,other,h).Health==171,"Guard struck on launch");
            var second=CompleteGuardStrike(d,seat,g,h);
            var after=d.View(seat);
            Require(second.LaunchSerial>first.Serial && second.Damage==15 &&
                GuardTrace(after,g,h,first.LaunchSerial).Serial==first.Serial &&
                Actor(d,other,h).Health == 156, "In-range counter did not apply new terms");
            Advance(d,launch+4-d.Tick);
            Require(Actor(d,seat,g).Health == 228, "Existing heavy cooldown was shortened");
            d.Step();
            Require(Actor(d,seat,g).Health == 216, "Next heavy shot ignored new counter");
            Advance(d,9);
            Require(Actor(d,other,h).Health == 156, "Early follow-up by guard");
            d.Step();
            Require(Actor(d,other,h).Health==156 && CompleteGuardStrike(d,seat,g,h).Damage==15 &&
                Actor(d,other,h).Health==141, "Next guard interval ignored rate");
            Scenario.ObserveOutcome(predicate,new {
                Seat=seat,Tick=d.Tick,InitialImpact=first.Damage,RetunedImpact=second.Damage,
                HeavyHealth=Actor(d,other,h).Health
            },"RIDGE_SCENARIOS.DuelChecks.GuardScreen");
        }

        private static void DepotRaid(int seat)
        {
            var cfg=Preset((GridField("startAlloy"),RidgeConfig.Standard.Price(Hull.Depot)),(GridField("Depot.ticks"),30));
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,true,RidgeMap.Generate(68231));
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady,"Depot raid readiness");
            int other=1-seat;
            var crew=Own(d,other,Hull.Worker);
            int worker=crew.Id;
            int gun=Own(d,seat,Hull.Patrol).Id;
            var opening=d.View(other);
            int reach=Actor(d,seat,gun).Reach;
            System.Collections.Generic.IEnumerable<(int X,int Y)> FiringStands(RidgeSite site,RidgeBody body,RidgeMap map) =>
                Enumerable.Range(0,RidgeSite.ExitCount)
                    .Select(i=>site.ExitAt(i,d.Scale.Service(Hull.Patrol)+3000))
                    .Where(p=>d.OpenForStage(gun,p.X,p.Y) &&
                        RidgeBody.Point(p.X,p.Y).To(body).Within(map,reach));
            bool Usable(RidgeSite candidate) =>
                FiringStands(candidate,new RidgeBody(candidate),opening.Layout).Any() &&
                RidgeSiting.WorkFaces(opening.Layout,candidate).Any(p=>
                    d.OpenForStage(worker,p.X,p.Y) &&
                    Duel.FieldRoute(crew.X,crew.Y,p.X,p.Y,opening.Layout,Hull.Worker)!=null);

            // The raid needs a working depot and a clear approach. A
            // surveyed HQ has no guaranteed development flank.
            var lot=LotPoint(d,other,worker,Hull.Depot,0,suitable:Usable);
            string predicate=$"GuardScreen/DepotRaid/seat-{seat}";
            using var live=Scenario.TimedGameplay(d,predicate);
            Order(d,other,Maneuver.PlaceDepot,worker,lot.X,lot.Y);
            var build=Actor(d,other,worker);
            Require(build.Placement && !build.RouteHeld && build.PaidAlloy==cfg.Price(Hull.Depot) &&
                d.View(other).Stock==opening.Stock-build.PaidAlloy,"Raid depot did not reserve a paid approach");
            int travel=AdminTravelTicks(d,other,worker);
            Until(d,checked(travel+cfg.Duration(Hull.Depot)+Rate),
                ()=>d.View(other).Units.Any(c=>c.Seat==other && c.Kind==Hull.Depot && c.BuildTicks==0),
                "Raid requires a real working depot");
            var depot=Own(d,other,Hull.Depot);
            Require(At(depot,lot),"Paid depot completed at an unexpected position");

            // Check the actual occupied face again after construction.
            // Its centre ray need not match the guard's real shot.
            var fire=FiringStands(new RidgeSite(depot),RidgeBody.From(depot),d.View(other).Layout).First();
            d.SetObserverFixture(gun,fire);
            var view=d.View(seat);
            var target=view.ReportedContact(depot.Id) ??
                throw new InvalidOperationException($"Seat {seat} cannot see the completed depot from {fire}");
            Require(RidgeTargeting.Shot(view,Actor(d,seat,gun),target).InReach,
                $"Seat {seat} has no shot on the depot face from {fire}");
            Order(d,seat,Maneuver.Attack,gun,target.Id);
            d.Step();
            int Hp() => Actor(d,other,depot.Id).Health;
            int launch=d.Tick;
            Require(Hp()==depot.Health && CompleteGuardStrike(d,seat,gun,depot.Id).Damage==1 &&
                Hp() == depot.Health-1, "Default guard strike on building");
            Adjust(d,GridField("guardVsBuilding"),160);
            Advance(d,launch+29-d.Tick);
            Require(Hp() == depot.Health-1, "Building counter edit granted a free shot");
            d.Step();
            Require(Hp()==depot.Health-1 && CompleteGuardStrike(d,seat,gun,depot.Id).Damage==8 &&
                Hp() == depot.Health-9, "Next depot strike ignored building-specific terms");
            Scenario.ObserveOutcome(predicate,new {
                Seat=seat,Tick=d.Tick,build.PaidAlloy,Price=cfg.Price(Hull.Depot),depot.BuildTicks,
                InitialHealth=depot.Health,RemainingHealth=Hp()
            },"RIDGE_SCENARIOS.DuelChecks.GuardScreen");
        }
    }
}
