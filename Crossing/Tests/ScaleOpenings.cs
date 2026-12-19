#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        private static void CheckOpeningCrew(DuelView v,string label)
        {
            var home=RidgeHomestead.FoundingHQ(v,v.Seat)!;
            var map=v.Layout;
            Require(home!=null && home.WorldScale && map.WorldScale && map.FreePlacement &&
                v.Config.Digest==RidgeConfig.Standard.Digest && v.Config.Capacity==Crossing.RidgeCapacity.Mobile,
                "New game did not deploy the active rules "+label);
            Require(v.Units.All(c=>c.Seat==v.Seat && c.Faction==v.Own) &&
                map.Structures.All(s=>s.Seat==v.Seat),"Opening privacy "+label);
            Require(v.Units.Length==2+v.Config.StartingWorkers+v.Config.StartingGuards,
                "Missing deployment units "+label);
            var site=new RidgeSite(home!);
            Require(site.LocalHalfX==RidgeScale.For(v.Own,Hull.Base).HalfX &&
                site.LocalHalfY==RidgeScale.For(v.Own,Hull.Base).HalfY &&
                site.Foundation(map).Supported,"HQ geometry or grade "+label);
            foreach(var c in v.Units)
            {
                if(!RidgeStats.Mobile(c.Kind)) continue;
                Require(RidgeHomestead.CanPlaceCrew(v,c.Id,c.X,c.Y),
                    $"Overlap {c.Kind} #{c.Id} ({c.X},{c.Y}) {label}");
            }
        }

        // These are live commands before either player commits. The other
        // seat's private starting point is used as a deliberately bad guess.
        private static void FreeOpening(Duel d,int seat)
        {
            using var recording=Scenario.Record(d,11,7);
            var v=d.View(seat);
            var away=d.View(1-seat);
            var home=RidgeHomestead.FoundingHQ(v,seat)!;
            var rival=RidgeHomestead.FoundingHQ(away,1-seat)!;
            var original=v.Units.Single(c=>c.Kind==Hull.Lead);
            Require(d.Apply(seat,new Directive(Maneuver.FoundHome,0,rival.X,rival.Y)),
                "An opponent's private home changed a preview");
            Require(d.Apply(1-seat,Ready) && d.Apply(seat,Ready) && !d.BothReady &&
                d.View(seat).DeploymentConflict && d.View(1-seat).DeploymentConflict,
                "Simultaneous overlap must reopen both private choices");
            Require(d.Tick==0 && d.View(seat).Stock==v.Stock && d.View(seat).Units.Length==v.Units.Length,
                "Conflict consumed resources or started play");

            // Deliberately leave the suggested base perimeter. No automatic
            // nearest legal location or restored default heading is acceptable.
            int heading=seat==0 ? 137 : 2903;
            RidgeHomestead? plan=null;
            for(int y=v.Layout.Bottom-14000;y>v.Layout.Top && plan==null;y-=8000)
            for(int x=26000;x<v.Layout.Margin-13000;x+=8000)
            {
                int px=OriginX+(seat==0 ? -x : x);
                if(Math.Abs(px-home.X)<35000 || Math.Abs(y-home.Y)<25000) continue;
                var probe=RidgeHomestead.Survey(v,px,y,heading);
                if(probe.Allowed) { plan=probe; break; }
            }
            if(plan==null) throw new Exception("Free placement needs supported ground");
            var site=plan.Site;
            Require(d.Apply(seat,new Directive(Maneuver.FoundHome,0,site.X,site.Y,heading)),
                "Free heading refused");
            var actor=RidgeHomestead.FoundingHQ(d.View(seat),seat)!;
            Require((actor.X,actor.Y,actor.Heading)==(site.X,site.Y,heading) && actor.Id==home.Id,
                "HQ was shifted or replaced");
            var active=d.View(seat);
            Require(RidgeHomestead.CanPlaceCrew(active,original.Id,original.X,original.Y) &&
                d.Apply(seat,new Directive(Maneuver.FoundHome,original.Id,original.X,original.Y,flags:OrderFlags.Exact)),
                "A remote independent lead deployment was refused");
            Require(!d.Apply(seat,new Directive(Maneuver.FoundHome,original.Id,site.X,site.Y,flags:OrderFlags.Exact)),
                "Crew inside the HQ");
            Require(d.Apply(seat,Ready) && d.Apply(1-seat,Ready) && d.BothReady &&
                !d.View(seat).DeploymentConflict,"Corrected plans did not start");
            d.Step();
            var fork=RecordedMatch.Decode(recording.Capture().Encode());
            fork.Verify();
            var resumed=fork.Fork(1).View(seat);
            Require(RidgeHomestead.FoundingHQ(resumed,seat)!.Heading==heading &&
                resumed.Units.Any(c=>c.Id==original.Id && (c.X,c.Y)==(original.X,original.Y)),
                "Restore moved an exact deployment");
        }

        // An untouched recommendation should work from any starting slot.
        // Leave the patrols, lead and four idle neighbours exactly where they
        // spawned. A player can still deliberately obstruct the same trip.
        internal static void OpeningDeliveries()
        {
            const int seed=68231;
            var survey=ConvoyBoard(seed);
            int total=0;
            for(int draw=0;draw<RidgeMap.StartsPerBank*RidgeMap.StartsPerBank;draw++)
            for(int slot=1;slot<=SlotCount;slot++)
            {
                var d=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,
                    survey:survey,deployments:draw,worldScale:true);
                Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.BothReady,"Default delivery readiness");
                for(int seat=0;seat<2;seat++) Order(d,seat,Maneuver.Found,0,1);
                var initial=new[]{d.View(0),d.View(1)};
                for(int seat=0;seat<2;seat++)
                    Order(d,seat,Maneuver.Gather,RidgeHomestead.OpeningId(seat,slot),HomeNode(initial[seat].HomePad));
                int[] loaded={0,0};
                for(int t=0;t<20*Duel.Rate;t++)
                {
                    d.Step();
                    for(int seat=0;seat<2;seat++)
                        if(loaded[seat]==0 && Actor(d,seat,RidgeHomestead.OpeningId(seat,slot)).Cargo>0)
                            loaded[seat]=d.Tick;
                    if(d.View(0).Delivered>0 && d.View(1).Delivered>0) break;
                }
                for(int seat=0;seat<2;seat++)
                {
                    int id=RidgeHomestead.OpeningId(seat,slot);
                    var a=Actor(d,seat,id);
                    Require(loaded[seat]>0 && d.View(seat).Delivered>0,
                        $"Draw {draw} seat {seat} worker {slot} pickup {loaded[seat]} tick {d.Tick} stalled at ({a.X},{a.Y}) to ({a.TargetX},{a.TargetY})");
                    foreach(var c in initial[seat].Units)
                        if(c.Id!=id && RidgeStats.Mobile(c.Kind))
                            Require(At(Actor(d,seat,c.Id),(c.X,c.Y)),"Unordered unit moved for a delivery");
                    total++;
                }
            }
            Console.WriteLine($"PASS {total} unassisted starting worker deliveries on the default layout");
        }

        // A remembered foundation remains useful for navigation. The player
        // may still send a worker to a lot they can no longer see, whether
        // the original occupant has gone or is waiting to be rediscovered.
        private static void RememberedLot()
        {
            var map=RidgeMap.Generate(68231,false).WithFrontier(true,true).WithWilds();
            var d=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,
                CapacityRules(("startAlloy",2000),("Depot.ticks",30)),false,map,worldScale:true);
            using var recording=Scenario.Record(d,30,5,seed:68231);
            CapacityStart(d);
            var crew=Own(d,0,Hull.Worker);
            var lot=ScaleLot(d,Hull.Depot,5700,137,1);
            var order=new Directive(Maneuver.PlaceDepot,crew.Id,lot.X,lot.Y,137,OrderFlags.Direct);
            bool Allowed(Duel game) => RidgeSiting.Probe(game.View(0),crew.Id,Hull.Depot,lot.X,lot.Y,137)=="";
            Require(Allowed(d),"Unexplored ground refused");
            int id=d.StageScaleActor(1,Hull.Depot,(lot.X,lot.Y),137);
            Require(!d.View(0).Units.Any(c=>c.Id==id) && Allowed(d),"Unseen lot blocked placement");
            d.StageReach(crew.Id,lot.ToWorld(-lot.LocalHalfX-5700,0));
            d.Step();
            Require(d.View(0).Units.Any(c=>c.Id==id) && !Allowed(d) && !d.Apply(0,order),
                "Occupied lot accepted in sight");
            d.StageReach(crew.Id,(crew.X,crew.Y));
            d.Step();
            var history=recording.Capture();
            history.Verify();
            var empty=Scenario.Fork(history,d.Tick);
            empty.StrikeSite(id);
            d.Step();
            empty.Step();
            Require(Actor(d,1,id).Health>0 && empty.View(1).Units.All(c=>c.Id!=id) &&
                SeatPacket(d.View(0)).SequenceEqual(SeatPacket(empty.View(0))),"Hidden destruction disclosed");
            foreach(var branch in new[]{d,empty})
            {
                var view=branch.View(0);
                Require(view.Units.All(c=>c.Id!=id) && view.Layout.Structures.Any(s=>s.Id==id) &&
                    Allowed(branch) && branch.Apply(0,order),"Remembered footprint vetoed a remote order");
                Require(branch.View(0).Layout.Structures.Any(s=>s.Id==id) &&
                    branch.View(0).Stock==view.Stock-view.Config.Price(Hull.Depot),
                    "Order erased route memory or did not reserve exactly one depot");
            }
            Require(SeatPacket(d.View(0)).SequenceEqual(SeatPacket(empty.View(0))),
                "Remote order revealed the occupant");
            Console.WriteLine("PASS live contact, stale memory and paired undisclosed construction sites");
        }

        internal static void ScaleOpenings()
        {
            RememberedLot();
            // The measured inland and coastal surveys,
            // both extents and every initial draw. The normal constructor is
            // intentional here, no fixture switch can activate the new rules.
            int count=0;
            foreach(int seed in new[]{68231,615,890,0,1,7721})
            foreach(bool compact in new[]{false,true})
            {
                var dry=RidgeMap.Generate(seed,compact).WithFrontier(true,true).WithWilds();
                foreach(var map in new[]{dry,dry.WithCoast()})
                for(int starts=0;starts<RidgeMap.StartsPerBank*RidgeMap.StartsPerBank;++starts)
                {
                    var first=starts%2==0 ? Side.Custodians : Side.FarShore;
                    var d=new Duel(Arena.Ridge,first,first,survey:map,deployments:starts);
                    for(int seat=0;seat<2;seat++)
                    {
                        var view=d.View(seat);
                        CheckOpeningCrew(view,$"{seed} {map.Code} draw {starts} seat {seat}");
                        Require(view.Layout.Width>=map.Width && view.Layout.Height>=map.Height,
                            "Map shrank at deployment");
                    }
                    Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.BothReady,
                        $"Suggested homes in conflict on {map.Code} draw {starts}");
                    d.Step();
                    count++;
                }
            }
            for(int seat=0;seat<2;seat++)
                FreeOpening(new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,
                    survey:ConvoyBoard(68231),deployments:7),seat);
            Console.WriteLine($"PASS {count} current openings, both seats, free rotated HQ, overlap, remote crew, replay");
        }
    }
}
