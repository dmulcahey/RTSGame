#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal sealed record RawPreparationMarker12e83391f5fa0ee4(int ExitX, int ExitY, int Highest);

        // Independent reserve oracle. Reconstruct the catalogue from
        // published prices rather than the production role slots, and the
        // physical regions from map IDs rather than the internal weights.
        private static int ExpectedExpansion(RidgeConfig c,bool rare,int raw,int seats,int sites=1)
        {
            var hulls=Enum.GetValues<Hull>().Where(h=>h!=Hull.Lead).ToArray();
            var buildings=hulls.Where(RidgeDesigns.Building).ToArray();
            var recruits=hulls.Where(h=>RidgeStats.Mobile(h)).ToArray();
            long Cost(Hull k)=>rare ? c.RareCost(k) : c.Price(k);
            long expected=checked((recruits.Sum(Cost)*c.Capacity*buildings.Length+
                buildings.Sum(Cost)*c.SiteLimit*recruits.Length)*c.FrontierReserve/
                (100L*recruits.Length*buildings.Length));
            int weight=rare ? c.CoastRare : c.ShoalAlloy+c.CoastAlloy;
            for(int bank=0;bank<RidgeMap.Banks;bank++)
                weight+=c.Deposit(bank*3+(rare ? 2 : 1))+c.Deposit(RidgeLayout.Mine(bank)+(rare ? 1 : 0));
            return checked((int)(raw+expected*seats*raw/weight/sites));
        }

        private static int ExpectedShore(RidgeConfig c,bool rare) =>
            ExpectedExpansion(c,rare,rare ? c.CoastRare : c.CoastAlloy,
                RidgeCapacity.PairedSeats,RidgeMap.MaxShoreSeams/2);
        private static int ExpectedShoal(RidgeConfig c) =>
            ExpectedExpansion(c,false,c.ShoalAlloy,RidgeCapacity.PairedSeats,RidgeMap.MaxWaterShoals);

        // Refine serves both a physical cargo and an AI quote for the
        // entire remaining deposit. Failed quotes must not consume carry.
        private static void CheckReserveArithmetic()
        {
            foreach(bool rare in new[]{false,true})
            {
                var rules=CapacityRules((rare ? "rareRecovery" : "alloyRecovery",300));
                int carry=99;
                foreach(int raw in new[]{int.MaxValue/300,int.MaxValue/300+1,int.MaxValue/3})
                {
                    int amount=rules.Refine(rare,raw,ref carry);
                    Require(amount==3L*raw && carry==99,"Full-seam quote or hundredths carry overflow");
                }
                bool rejected=false;
                try { rules.Refine(rare,int.MaxValue/3+1,ref carry); }
                catch(OverflowException) { rejected=true; }
                Require(rejected && carry==99,"Unrepresentable quote accepted or consumed carry");
                var odd=CapacityRules((rare ? "rareRecovery" : "alloyRecovery",295));
                rejected=false;
                try { odd.Refine(rare,int.MaxValue,ref carry); }
                catch(OverflowException) { rejected=true; }
                Require(rejected && carry==99,"Failed fractional quote mutated carry");
                foreach(var bad in new[]{(raw:-1,carry:0),(raw:1,carry:-1),(raw:1,carry:100)})
                {
                    carry=bad.carry;
                    rejected=false;
                    try { odd.Refine(rare,bad.raw,ref carry); }
                    catch(ArgumentOutOfRangeException) { rejected=true; }
                    Require(rejected && carry==bad.carry,"Invalid raw amount or carry accepted");
                }
            }
        }

        // New profiles and balance edits must keep an entire legal roster's
        // finite deposits and whole-seam quotes encodable. Reuse the matched
        // survey, and separate this budget check from physical haul tests.
        private static void CheckReserveEnvelope(RidgeMap map)
        {
            var baseline=CapacityRules(("frontierReserve",0));
            foreach(int seats in new[]{RidgeCapacity.PairedSeats,RidgeCapacity.Participants})
            {
                var draft=RidgeConfig.Standard.ToArray();
                for(int i=0;i<draft.Length;i++)
                {
                    var field=RidgeConfig.Setting(i);
                    if(field.Stat is RidgeStat.Alloy or RidgeStat.Rare ||
                        field.Key is "siteLimit" or "frontierReserve" or "costPercent" or
                            "alloyRecovery" or "rareRecovery" or "west.reserve")
                        draft[i]=field.Max;
                }
                draft[GridField("capacity")]=RidgeCapacity.MobilePerSeat(seats,RidgeCapacity.Default,draft[GridField("siteLimit")]);
                Require(RidgeConfig.TryCreate(draft,out var high) &&
                    RidgeCapacity.Admits(seats,high,RidgeCapacity.Default),"Reserve stress rules rejected");
                foreach(bool rare in new[]{false,true})
                {
                    long expansion=0;
                    int slots=0;
                    for(int id=0;id<map.SiteTotal;id++)
                    {
                        var site=map.DepositClass(id);
                        if(RidgeLayout.IsRare(site.Type)!=rare) continue;
                        int raw=map.Deposit(high,id,seats), carry=99;
                        Require(raw>0 && raw<=RidgeConfig.MaxDeposit &&
                            high.Refine(rare,raw,ref carry)==((long)raw*high.RecoveryRate(rare)+99)/100,
                            $"Full reserve quote for {seats} seats at {id}");
                        if(site.Type==0)
                        {
                            Require(raw==map.Deposit(baseline,id,seats),"Scaled opening bypassed expansion");
                            continue;
                        }
                        int baseRaw=map.WetNode(id) ? high.ShoalAlloy : map.CoastNode(id) ?
                            (rare ? high.CoastRare : high.CoastAlloy) : high.Deposit(map.ReserveBase(id));
                        int locations=map.WetNode(id) ? RidgeMap.MaxWaterShoals :
                            map.CoastNode(id) ? RidgeMap.MaxShoreSeams/2 : 1;
                        int full=ExpectedExpansion(high,rare,baseRaw,seats,locations);
                        int parts=map.Shares(id);
                        Require(raw==full/parts+(id==map.ReserveBase(id) ? full%parts : 0),
                            $"Wrong regional share for {seats} seats at {id}");
                        expansion+=raw;
                        if(map.CoastNode(id) || id==map.ReserveBase(id)) expansion-=baseRaw;
                        slots++;
                    }
                    long target=high.FrontierBudget(rare,seats);
                    Require(target>0 && expansion<=target && target-expansion<slots,
                        "Lost or duplicated reserve beyond per-site division remainders");
                }
            }
            foreach(int seats in new[]{RidgeCapacity.PairedSeats-1,RidgeCapacity.Participants+1})
            {
                bool refused=false;
                try { map.Deposit(baseline,0,seats); }
                catch(ArgumentOutOfRangeException) { refused=true; }
                Require(refused,"Unrepresentable reserve participant count");
            }
        }

        private static void RidgeHarvest()
        {
            CheckReserveArithmetic();
            // Both banks use all five home lanes. Choose a legal yield which
            // does not divide the finite deposit, so the last load is partial.
            // Isolate raw delivery and spending from the separate industrial commissioning cases.
            var config = CapacityRules(("startAlloy", 0), ("gatherPercent", 50), ("yieldPercent", 150),
                ("speedPercent", 200), ("west.home", 2200), ("east.home", 2200),
                ("progression", 0), ("worksEnabled", 0));
            var exact = DirectedFrontage(RidgeMap.Reference);
            var d = Scenario.Open(Arena.Ridge, Side.FarShore, Side.Custodians, config, survey:exact);
            Require(d.Apply(0, Ready) && d.Apply(1, Ready) && d.AllActiveSeatsReady, "Partial load readiness");
            CheckReserveEnvelope(d.View(0).Layout);
            var nodes = new[] { RidgeLayout.HomeNode(d.View(0).HomePad), RidgeLayout.HomeNode(d.View(1).HomePad) };
            int amount = config.Deposit(nodes[0]), load = config.Load(false);
            Require(nodes.Select((id, seat) => d.View(seat).Remaining[id]).All(raw => raw == amount),
                "Authored opening reserve changed");
            int last = amount % load;
            Require(last > 0, "Partial cargo fixture needs a remainder");
            bool[] sawPartial = new bool[2], sawReturn = new bool[2];
            for (int seat = 0; seat < 2; seat++)
            {
                int node = nodes[seat];
                var crew = d.View(seat).Units.Where(c => c.Kind == Hull.Worker).ToArray();
                Require(!d.Apply(seat, new Directive(Maneuver.Train, Own(d, seat, Hull.Base).Id,
                    (int)Hull.Worker)), "Spent future ore");
                foreach (var worker in crew) Order(d, seat, Maneuver.Gather, worker.Id, node);
            }

            for (int i = 0; i < 12000; i++)
            {
                d.Step();
                int finished = 0;
                for (int seat = 0; seat < 2; seat++)
                {
                    var v = d.View(seat);
                    int left = v.Remaining[nodes[seat]], cargo = 0;
                    foreach (var worker in v.Units.Where(c => c.Kind == Hull.Worker))
                    {
                        Require(worker.Cargo >= 0 && worker.Cargo <= load &&
                            !v.Layout.Blocked(worker.X, worker.Y), "Invalid ore carrier");
                        if (worker.Cargo == 0) continue;
                        Require(worker.CargoKind == 0 && worker.State == Work.Return, "Invalid return load");
                        cargo += worker.Cargo;
                        if (worker.Cargo == last) sawPartial[seat] = true;
                        if (v.Stock == 0 && !At(worker, (worker.TargetX, worker.TargetY)) &&
                            !Enumerable.Range(0, RidgeLayout.SlotCount).Any(i => At(worker, v.Layout.PickupAt(nodes[seat], i))))
                            sawReturn[seat] = true;
                    }
                    Require(left >= 0 && left + cargo + v.Stock == amount && v.Rare == 0,
                        $"Ore balance failed for seat {seat} at tick {d.Tick}");
                    if (v.Stock == amount) finished++;
                }
                if (finished == 2) break;
            }
            Advance(d, 300);
            foreach (int seat in new[] { 0, 1 })
            {
                var v = d.View(seat);
                Require(sawPartial[seat] && sawReturn[seat] && v.Stock == amount &&
                    v.Remaining[nodes[seat]] == 0 && v.Remaining[nodes[1 - seat]] == -1 &&
                    v.Units.All(u => u.Cargo == 0), $"Incomplete or leaked delivery on bank {seat}, " +
                    $"stock {v.Stock}, left {v.Remaining[nodes[seat]]}, partial {sawPartial[seat]}, return {sawReturn[seat]}");
                var home = Own(d, seat, Hull.Base);
                Require(!d.Apply(seat, new Directive(Maneuver.Train, home.Id, (int)Hull.Heavy)),
                    "Alloy alone funded heavy");
                Order(d, seat, Maneuver.Train, home.Id, (int)Hull.Patrol);
                Require(d.View(seat).Stock == amount - config.Price(Hull.Patrol),
                    "Purchase did not spend the delivery");
            }

            var rare = DeployedMatch(CapacityRules(("startAlloy", 400), ("progression", 0), ("worksEnabled", 0)));
            var carrier = Own(rare, 0, Hull.Worker);
            // Stage only the approach to a surveyed seam. The crew must still build and haul.
            var (_, mine) = StudyDepot(rare, 0, carrier.Id, RidgeLayout.Mine(0) + 1);
            int journey = RidgeHomestead.Radius * Duel.Rate / rare.MarchSpeed(carrier.Id);
            Until(rare, 4 * journey + rare.Config.Duration(Hull.Depot), () => rare.View(0).Units.Any(c => c.Kind == Hull.Depot && c.BuildTicks == 0),
                "Worker failed to commission inland yard");
            var producer = Own(rare, 0, Hull.Depot);
            int reported = rare.View(0).Remaining[mine];
            Require(reported > 0, "Remote mine was not surveyed by its builder");
            Order(rare, 0, Maneuver.Gather, carrier.Id, mine);
            Until(rare, 4 * journey + rare.Config.GatherTicks, () => Actor(rare, 0, carrier.Id).Cargo > 0, "Rare mine unreachable");
            var laden = Actor(rare, 0, carrier.Id);
            Require(laden.CargoKind == 1 && laden.Cargo == rare.Config.Load(true) &&
                rare.View(0).Rare == 0 && rare.View(0).Remaining[mine] == reported - laden.Cargo,
                "Rare load was spent at pickup");
            int price = rare.Config.RareCost(Hull.Heavy);
            int trips = (price + laden.Cargo - 1) / laden.Cargo;
            Until(rare, trips * (8 * journey + rare.Config.GatherTicks), () => rare.View(0).Rare >= price, "Rare cargo not delivered");
            Require(!rare.Apply(0, new Directive(Maneuver.Train, Own(rare,0,Hull.Base).Id, (int)Hull.Heavy)),
                "HQ bypassed depot requirement with sufficient funds");
            var funded = rare.View(0);
            Order(rare, 0, Maneuver.Train, producer.Id, (int)Hull.Heavy);
            Require(rare.View(0).Rare == funded.Rare - price &&
                rare.View(0).Stock == funded.Stock - rare.Config.Price(Hull.Heavy), "Heavy double debit");
            Console.WriteLine("PASS Ridge two-bank ore conservation, partial return, rare delivery and spend");
        }

        internal sealed record RidgeProductionReleasedOutputs(int Opening,int HeadquartersId);
        internal sealed record RidgeProductionReadyOutputs();
        private static void RidgeProduction()
        {
            var cfg=CapacityRules(("startAlloy",800),("trainPercent",50),("costPercent",150),("queueLimit",2));
            var (d,_)=Scenario.Situation.LoadTimeline<RidgeProductionReadyOutputs>("ridge-production-ready");
            if (!d.Config.Equals(cfg) || d.Solo) throw new System.IO.InvalidDataException("Saved production opening changed its authority.");
            using var __assertions=Scenario.Situation.PreparationAssertions("ridge-production-ready");
            var hq = Own(d, 0, Hull.Base);
            var site = new RidgeSite(hq);
            int opening = d.View(0).Units.Length;
            int duration = d.Config.Duration(Hull.Worker);
            int highest = 0;
            for (int i = 0; i < RidgeSite.ExitCount; i++)
            {
                var exit = site.Exit(i);
                Order(d, 0, Maneuver.Rally, hq.Id, exit.X, exit.Y);
                Order(d, 0, Maneuver.Train, hq.Id, (int)Hull.Worker);
                var job = Actor(d, 0, hq.Id);
                Require(job.Queued == 1 && job.Next == Hull.Worker && job.QueueTicks == duration,
                    "Producer did not reserve a complete job");
                Advance(d, duration - 1);
                Require(d.View(0).Units.Length == opening + i, "Instant recruit");
                if (Scenario.Situation.WantsPreparationMarker("raw-ridgeproduction-12e83391f5fa0ee4"))
                    Scenario.Situation.MarkPreparation("raw-ridgeproduction-12e83391f5fa0ee4",d,new RawPreparationMarker12e83391f5fa0ee4(exit.X, exit.Y, highest));
                d.Step();
                var child = d.View(0).Units.Single(u => At(u, exit));
                Require(child.Id > highest && child.Kind == Hull.Worker &&
                    (child.TargetX, child.TargetY) == exit, "Rally or identity changed at exit");
                highest = child.Id;
            }

            int before = d.View(0).Stock;
            Order(d, 0, Maneuver.Train, hq.Id, (int)Hull.Worker);
            Order(d, 0, Maneuver.Stop, hq.Id);
            Advance(d, duration + 120);
            var held = Actor(d, 0, hq.Id);
            int paid = before - d.Config.Price(Hull.Worker);
            Require(held.Queued == 1 && held.State == Work.Blocked && held.QueueTicks == 0 &&
                d.View(0).Stock == paid && d.View(0).Units.Length == opening + RidgeSite.ExitCount,
                "Blocked exit discarded a paid order or spawned through a unit");
            var free = site.Exit(2);
            int occupant = d.View(0).Units.Single(u => At(u, free)).Id;
            March(d, 0, occupant, (free.X, free.Y - 2200));
            Until(d, 90, () => Actor(d, 0, hq.Id).Queued == 0, "Paid order failed to resume");
            var released = d.View(0).Units.Single(u => At(u, free));
            Require(released.Id == highest + 2 && d.View(0).Stock == paid &&
                Actor(d, 0, occupant).Y <= free.Y - site.Scale.Gap(Hull.Worker, Hull.Worker), "Blocked spawn reused or skipped an ID, overlapped or charged twice");
            if (Scenario.Situation.WantsPreparationMarker("ridge-production-released"))
                Scenario.Situation.MarkPreparation("ridge-production-released",d,
                    new RidgeProductionReleasedOutputs(opening,hq.Id));
            Advance(d, 120);
            Require(d.View(0).Units.Length == opening + RidgeSite.ExitCount + 1, "Duplicate spawn");
            for (int i = 0; i < d.Config.QueueLimit; i++)
                Order(d, 0, Maneuver.Train, hq.Id, (int)Hull.Worker);
            before = d.View(0).Stock;
            Require(before >= d.Config.Price(Hull.Worker) && Actor(d, 0, hq.Id).Queued == d.Config.QueueLimit &&
                !d.Apply(0, new Directive(Maneuver.Train, hq.Id, (int)Hull.Worker)) &&
                d.View(0).Stock == before, "Queue overflow changed stock");
            Console.WriteLine("PASS Ridge real exits, paid blocked order, release, rally and queue limit");
        }

        private static void CheckRidgeCapacity()
        {
            // Keep this a 100-mobile casualty control even as the general capacity grows.
            const int paired = 100;
            var d = DeployedMatch(CapacityRules(("startAlloy", 2000), ("capacity", paired / RidgeCapacity.PairedSeats)));
            // Lose a middle ID before replacing it. New recruits must retain
            // their identity after the casualty compacts the server roster.
            int lost = Own(d, 0, Hull.Worker).Id;
            var hostile = new RidgeSite(Own(d, 1, Hull.Base)).Exit(0);
            March(d, 0, lost, hostile);
            Until(d, OrderedTravelTicks(d, 0, lost, hostile) + 3000,
                () => !d.View(0).Units.Any(c => c.Id == lost), "Worker raid did not take a loss");
            Require(!Go(d, 0, lost, RidgeLayout.OriginX, d.View(0).Layout.MainY) && d.View(0).Events.Count(e =>
                e.Target == lost && e.Lethal) == 1, "Casualty accepted orders or lost terminal hit");

            int[] producers = { Own(d, 0, Hull.Base).Id, Own(d, 1, Hull.Base).Id };
            int remaining = d.Config.Capacity - d.Config.StartingWorkers - d.Config.StartingGuards - 1;
            int[] recruits = { remaining + 1, remaining };
            // This is the population control. RidgeProduction covers holding
            // and releasing a paid job at an occupied exit. Choose a real
            // door and a clear outward march from the issuing seat's report.
            ((int X, int Y) Door, (int X, int Y)[] Path) Lane(DuelView view, int producer)
            {
                var map = view.Layout;
                var site = new RidgeSite(view.ReportedContact(producer)!);
                var parked = view.Units.Where(u => RidgeStats.Mobile(u.Kind)).Select(u =>
                {
                    int gap = map.Scale.Gap(Hull.Worker, u.Kind);
                    return (L: u.X - gap, T: u.Y - gap, R: u.X + gap, B: u.Y + gap);
                }).ToList();
                bool Open((int X, int Y) p) => RidgeConvoy.Fits(map, Hull.Worker, p.X, p.Y) &&
                    !parked.Any(b => p.X >= b.L && p.X <= b.R && p.Y >= b.T && p.Y <= b.B);
                var doors = Enumerable.Range(0, RidgeSite.ExitCount)
                    .Select(i => RidgeConvoy.Door(site, Hull.Worker, i)).Where(Open).ToArray();
                int pitch = Math.Max(RidgeSite.StandPitch, map.Scale.Gap(Hull.Worker, Hull.Worker) + 1);
                // Fill outer ranks first. On a wooded site the reachable
                // assembly ground can be around a bend beyond the doors.
                int radius = Math.Max(site.HalfX, site.HalfY) + RidgeHomestead.Radius;
                for (int rank = radius / pitch; rank > 0; rank--)
                for (int column = -rank; column < rank; column++)
                foreach (var (u, v) in new[] { (rank, column), (-column, rank), (-rank, -column), (column, -rank) })
                {
                    var goal = site.ToWorld(u * pitch, v * pitch);
                    if (!Open(goal)) continue;
                    foreach (var door in doors.OrderBy(p => Battlefield.Length(p.X - goal.X, p.Y - goal.Y)))
                    {
                        var path = RidgeConvoy.Plan(map, Hull.Worker, door.X, door.Y, goal.X, goal.Y, parked);
                        if (path != null && path.Count > 0 && RidgeStanding.RouteLength(door.X, door.Y, path) <= 2 * radius)
                            return (door, path.ToArray());
                    }
                }
                throw new InvalidOperationException($"No clear worker lane on {map.Code} for seat {view.Seat}");
            }
            var doors = new (int X, int Y)[producers.Length];
            var paths = new (int X, int Y)[producers.Length][];
            var children = new int[producers.Length];
            for (int i = 0; i < recruits[0]; i++)
            {
                for (int seat = 0; seat < producers.Length; seat++)
                {
                    if (i >= recruits[seat]) continue;
                    var view = d.View(seat);
                    (doors[seat], paths[seat]) = Lane(view, producers[seat]);
                    Order(d, seat, Maneuver.Rally, producers[seat], doors[seat].X, doors[seat].Y);
                    Order(d, seat, Maneuver.Train, producers[seat], (int)Hull.Worker);
                    int stock = d.View(seat).Stock;
                    Require(stock == view.Stock - d.Config.Price(Hull.Worker) && Actor(d, seat, producers[seat]).Queued == 1,
                        $"Worker reservation or charge changed for seat {seat} recruit {i + 1}");
                    if (i + 1 != recruits[seat]) continue;
                    Require(stock >= d.Config.Price(Hull.Worker) &&
                        !d.Apply(seat, new Directive(Maneuver.Train, producers[seat], (int)Hull.Worker)) &&
                        d.View(seat).Stock == stock, "Queued worker did not reserve the last population slot");
                }
                Until(d, d.Config.Duration(Hull.Worker) + 450, () =>
                    Actor(d, 0, producers[0]).Queued == 0 && Actor(d, 1, producers[1]).Queued == 0,
                    $"Full muster stalled at recruit {i + 1}");

                // Issue every march by the newly assigned ID, including the
                // replacement IDs beyond 100 and the last free slot.
                for (int seat = 0; seat < producers.Length; seat++)
                {
                    if (i >= recruits[seat]) continue;
                    var unit = d.View(seat).Units.Where(c => c.Seat == seat).MaxBy(c => c.Id)!;
                    Require(unit.Kind == Hull.Worker && At(unit, doors[seat]), $"Wrong recruit or exit for {unit.Id}");
                    children[seat] = unit.Id;
                }
                for (int step = 0; step < Math.Max(paths[0].Length, paths[1].Length); step++)
                {
                    int travel = 0;
                    for (int seat = 0; seat < producers.Length; seat++)
                    {
                        if (i >= recruits[seat] || step >= paths[seat].Length) continue;
                        var goal = paths[seat][step];
                        var march = new Directive(Maneuver.March, children[seat], goal.X, goal.Y,
                            flags: OrderFlags.Direct | OrderFlags.Exact);
                        Require(!d.Apply(1 - seat, march), $"Other seat commanded recruit {children[seat]}");
                        Scenario.Order(d, seat, march);
                        travel = Math.Max(travel, OrderedTravelTicks(d, seat, children[seat], goal));
                    }
                    bool Arrived(int seat) => i >= recruits[seat] || step >= paths[seat].Length ||
                        At(Actor(d, seat, children[seat]), paths[seat][step]);
                    Until(d, travel + Duel.Rate, () => Arrived(0) && Arrived(1),
                        $"Muster march failed for {children[0]} or {children[1]} at turn {step}");
                }
            }
            var roster = new[] { 0, 1 }.SelectMany(seat =>
                d.View(seat).Units.Where(u => u.Seat == seat && RidgeStats.Mobile(u.Kind))).ToArray();
            Require(roster.Length == paired && roster.Count(u => u.Seat == 0) == d.Config.Capacity &&
                roster.Select(u => u.Id).Distinct().Count() == roster.Length &&
                roster.All(u => u.Id != lost) && roster.Count(u => u.Id > paired) >= 2,
                "Missing, duplicate or recycled IDs at full muster");
            for (int seat = 0; seat < producers.Length; seat++)
            {
                int expected = d.Config.StartAlloy - recruits[seat] * d.Config.Price(Hull.Worker);
                Require(d.View(seat).Stock == expected && !d.Apply(seat,
                    new Directive(Maneuver.Train, producers[seat], (int)Hull.Worker)) &&
                    d.View(seat).Stock == expected && Actor(d, seat, producers[seat]).Queued == 0,
                    $"Full roster accepted another payment or job for seat {seat}");
            }
            var layouts = new[] { d.View(0).Layout, d.View(1).Layout };
            foreach (var u in roster)
            {
                Require(!layouts[u.Seat].Blocked(u.X, u.Y), $"Spawned inside terrain {u.Id}");
                foreach (var other in roster.Where(o => o.Id < u.Id)) CheckGap(u, other);
                Order(d, u.Seat, Maneuver.Stop, u.Id);
            }
            foreach (var u in roster)
                Require(At(Actor(d, u.Seat, u.Id), (u.X, u.Y)), "Roster changed during individual orders");
            var history = d.Recording!.Capture();
            Require(!history.Staged && history.Fork(d.Tick).SaveState().SequenceEqual(d.SaveState()),
                "Full muster did not restore the occupied roster and orders");
            Console.WriteLine($"PASS Ridge 100 simultaneous mobiles, paid capacity, casualty, owner commands and restore through ID {roster.Max(c => c.Id)}");
        }
    }
}
