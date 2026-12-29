#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Only the late position is staged. Both seats commit normally.
        // Use the same physical map, orders and fogged packets as a live match.
        internal void LastBanks(int seat, int alloy = 0)
        {
            using var edit = new Scenario.Edit(this);
            units.RemoveAll(u => u.Kind != Hull.Base);
            stock[seat] = alloy;
            stock[1 - seat] = rare[0] = rare[1] = 0;
            for (int i = 0; i < mined.Length; ++i) mined[i] = InitialDeposit(layout, Config, i, SeatCount);
            RefreshSeams();
            if (remaining.Any(n => n != 0)) throw new InvalidOperationException("Exhausted ending retained ore");
            RefreshBuildings();
        }

        internal int LastShoal(int seat)
        {
            using var edit = new Scenario.Edit(this);
            int node = layout.DrySites + seat;
            if (!layout.WetNode(node) || !layout.Active(Config, node) || mined[node] == 0)
                throw new InvalidOperationException("A finite submerged deposit is required");
            --mined[node];
            RefreshSeams();
            return node;
        }

        internal int LastSite(int owner, Hull kind, (int X, int Y) p)
        {
            using var edit = new Scenario.Edit(this);
            if (!CurrentPassages.Fits(new RidgeSite(0, owner, kind, p.X, p.Y)))
                throw new InvalidOperationException($"No ground for {kind} at {p}");
            var site = RidgeAdd(owner, kind, p);
            RefreshBuildings();
            return site.Id;
        }

        internal void LastQualifications(int seat)
        {
            using var edit = new Scenario.Edit(this);
            study[seat].Delivered = Math.Max(Config.RequiredAlloy(1), Config.RequiredAlloy(3));
            study[seat].Rare = Math.Max(Config.RequiredRare(1), Config.RequiredRare(3));
            rare[seat] = Config.ProjectRare(1) + Config.ProjectRare(3) + Config.RareCost(Hull.Heavy);
        }
    }

    public static partial class DuelChecks
    {
        private static Duel LastCoast(int seat, RidgeConfig config, int alloy = 0)
        {
            var board = RidgeMap.Generate(615, seat != 0);
            Side west = seat == 0 ? Side.FarShore : Side.Custodians;
            var d = Scenario.Open(Arena.Ridge, west, Side.Custodians, config, false, board);
            Require(d.Apply(0, Ready) && d.Apply(1, Ready), "Endings admission");
            d.LastBanks(seat, alloy);
            return d;
        }

        private static void SharedDead(Duel match, string name)
        {
            int due = match.Tick + 1;
            match.Step();
            foreach (int seat in new[] { 0, 1 })
            {
                var v = ShelterPacket(match, seat);
                Require(v.Winner == RidgeOutcome.Draw && v.DeadPosition && v.Tick == due, $"No shared dead position after {name}");
                Require(!match.Apply(seat, new Directive(Maneuver.Concede)), $"Late command changed {name}");
            }
            match.Step();
            Require(match.Winner == RidgeOutcome.Draw && match.Tick == due, $"Terminal tick moved after {name}");
        }

        private static void LastPassengers(int seat, ShoreSite shore, RidgeConfig cfg)
        {
            var d = LastCoast(seat, cfg);
            int boat = d.FleetActor(seat, Hull.Ferry, shore.LandingBerth);
            int hand = d.FleetActor(seat, Hull.Worker, shore.Landing, loaded: true);
            Order(d, seat, Maneuver.Shelter, hand, boat);
            Until(d, 5, () => d.View(seat).Residents.Length == 1, "Last passenger never boarded");
            d.Step();
            var held = ShelterPacket(d, seat);
            Require(held.Winner < 0 && held.Residents.Single().Id == hand &&
                held.Units.All(u => u.Kind is Hull.Base or Hull.Ferry) &&
                ShelterPacket(d, 1 - seat).Residents.Length == 0, "Last passenger lost or disclosed");
            Order(d, seat, Maneuver.Evacuate, boat, hand);
            d.Step();
            Require(d.Winner < 0 && Actor(d, seat, hand).Cargo == 7 &&
                d.View(seat).Residents.Length == 0, "Valid evacuation, identity or cargo lost");
        }

        private static void LastDelivery(int seat, ShoreSite shore, RidgeConfig cfg, bool loseDock)
        {
            var d = LastCoast(seat, cfg);
            int dock = d.FleetActor(seat, Hull.Dock, (shore.X, shore.Y));
            int node = d.LastShoal(seat);
            // Stage the skimmer on host ground. Its actual sight must
            // disclose the offshore fragment before it can be ordered.
            var src = d.ResourceFixtureMap.Site(node);
            int boat = d.FleetActor(seat, Hull.Skimmer, (src.X, src.Y));
            d.Step();
            var sight = d.View(seat);
            Require(d.Winner < 0 && sight.Observed(node) && sight.Remaining[node] == 1 &&
                sight.Layout.TrySite(node,out var known) && known == src, "A legal offshore claim drew or lost its survey");
            Order(d, seat, Maneuver.Gather, boat, node);
            Until(d, 5 * Duel.Rate, () => Actor(d, seat, boat).Cargo == 1, "Final ore never lifted");
            var held = ShelterPacket(d, seat);
            Require(held.Winner < 0 && held.Stock == 0 && held.Remaining[node] == 0,
                "Final offshore fragment drew or paid in transit");
            Order(d, seat, Maneuver.Stop, boat);
            d.Step();
            Require(d.Winner < 0, "Stopping a loaded boat forfeited the last receipt");
            Order(d, seat, Maneuver.Gather, boat, node);
            if (loseDock)
            {
                d.StrikeSite(dock);
                SharedDead(d, "last receiver lost with cargo at sea");
                Require(Actor(d, seat, boat).Cargo == 1 && d.View(seat).Stock == 0,
                    "Lost receiver paid a stranded load");
                return;
            }
            Until(d, 90 * Duel.Rate, () => d.Winner >= 0, "Bad last-berth settlement");
            var paid = ShelterPacket(d, seat);
            Require(paid.Winner == RidgeOutcome.Draw && paid.DeadPosition && paid.Stock == 1 && paid.Delivered == 1 &&
                Actor(d, seat, boat).Cargo == 0 && At(Actor(d, seat, boat), shore.Berth) &&
                ShelterPacket(d, 1 - seat).DeadPosition, "Ending must follow one physical ore credit");
        }

        private static void LastGuns(int seat, ShoreSite shore, RidgeConfig cfg)
        {
            var d = LastCoast(seat, cfg);
            int inset = cfg.Range(Hull.Cutter) - RidgeCoast.StandOff - 100;
            int depot = d.LastSite(1 - seat, Hull.Depot, shore.At(-inset));
            int cutter = d.FleetActor(seat, Hull.Cutter, shore.Exit);
            d.Step();
            Require(d.Winner < 0 && ShelterPacket(d, seat).Units.All(c => c.Id != depot),
                "A reachable hidden structure drew or became visible");
            March(d, seat, cutter, shore.At(RidgeCoast.StandOff + 100));
            Until(d, 15 * Duel.Rate, () => d.View(seat).EventSerial > 0, "Last ship never fired on dry ground");
            Require(d.Winner < 0 && ShelterPacket(d, seat).Events.Any(e => e.Source == cutter && e.Target == depot),
                "Legal shore broadside was not reported");

            var reach = Preset((GridField("worksEnabled"), 0), (GridField("rangePercent"), 150));
            d = LastCoast(seat, reach);
            int tower = d.LastSite(1 - seat, Hull.Tower, shore.At(-5000));
            int ferry = d.FleetActor(seat, Hull.Ferry, shore.Exit);
            d.Step();
            Require(d.Winner < 0 && ShelterPacket(d, 1 - seat).EventSerial == 0,
                "A shore battery could still engage");
            March(d, seat, ferry, shore.LandingBerth);
            Until(d, 15 * Duel.Rate, () => d.View(seat).EventSerial > 0, "Last boat evaded the shore battery");
            Require(ShelterPacket(d, 1 - seat).Events.Any(e => e.Source == tower && e.Target == ferry),
                "Shore battery never fired");

            d = LastCoast(seat, cfg);
            ferry = d.FleetActor(1 - seat, Hull.Ferry, shore.LandingBerth);
            cutter = d.FleetActor(seat, Hull.Cutter, shore.At(36000));
            d.Step();
            Require(d.Winner < 0 && d.View(seat).EventSerial == 0, "Opposing ships cannot settle early");
            March(d, seat, cutter, shore.Exit);
            Until(d, 10 * Duel.Rate, () => d.View(seat).EventSerial > 0, "Last broadside never fired");
            Require(ShelterPacket(d, seat).Events.Any(e => e.Source == cutter && e.Target == ferry),
                "Missing ship engagement");

            var shortGuns = Preset((GridField("worksEnabled"), 0), (GridField("rangePercent"), 50));
            d = LastCoast(seat, shortGuns);
            d.FleetActor(1 - seat, Hull.Ferry, shore.LandingBerth);
            d.FleetActor(seat, Hull.Cutter, shore.At(36000));
            SharedDead(d, "short gun cannot reach across minimum hull separation");
        }

        private static void LastPier(int seat, ShoreSite shore)
        {
            foreach (int reach in new[] { 20000, 24000 })
            {
                var cfg = Preset((GridField("worksEnabled"), 0), (GridField("Cutter.rangeMm"), reach));
                var d = LastCoast(seat, cfg);
                int dock = d.FleetActor(1 - seat, Hull.Dock, (shore.X, shore.Y));
                var map = d.View(1 - seat).Layout;
                var broadside = new[] { 22000, -22000 }.Select(along =>
                    (Turn: shore.At(RidgeCoast.ExitDistance, along), Fire: shore.At(11000, along)))
                    .First(q => RidgeFleet.Clear(map, seat, shore.Exit.X, shore.Exit.Y, q.Turn.X, q.Turn.Y) &&
                        RidgeFleet.Clear(map, seat, q.Turn.X, q.Turn.Y, q.Fire.X, q.Fire.Y));
                int cutter = d.FleetActor(seat, Hull.Cutter, shore.Exit);
                if (reach == 20000) { SharedDead(d, "target pier excludes all firing positions"); continue; }
                d.Step();
                Require(d.Winner < 0, "An exposed broadside was overlooked");
                // The direct diagonal meets the unseen enemy slip before
                // sight. That failed order cannot prove mutual incapacity.
                March(d, seat, cutter, broadside.Fire);
                Until(d, 5 * Duel.Rate, () => Actor(d, seat, cutter).RouteHeld, "Hidden slip was ignored");
                Require(d.Winner < 0 && ShelterPacket(d, seat).Units.All(c => c.Id != dock),
                    "Physical denial drew or exposed the unseen berth");
                March(d, seat, cutter, broadside.Turn);
                Until(d, 20 * Duel.Rate, () => At(Actor(d, seat, cutter), broadside.Turn), "Turn abeam failed");
                March(d, seat, cutter, broadside.Fire);
                Until(d, 40 * Duel.Rate, () => d.View(seat).EventSerial > 0, "Pier never entered reach");
                Require(ShelterPacket(d, seat).Events.Any(e => e.Source == cutter && e.Target == dock),
                    "Cutter never reached the exposed berth");
            }
        }

        // Expose only the clinic's near face. Its centre is too far inland
        // for every legal ship position, even in the successful control.
        private static void LastFacade(int seat, RidgeConfig cfg)
        {
            int owner = 1 - seat;
            var board = LastCoast(seat, cfg).View(owner).Layout;
            var sea = board.Coast;
            var box = RidgeDesigns.Get(Hull.Clinic);
            int stop = RidgeCoast.StandOff + 1;
            int inset = cfg.Range(Hull.Cutter) - stop;
            int margin = box.Width / 2 + inset + 2;
            foreach (var edge in sea.Shores)
            {
                if (edge.Region != owner || edge.DY != -1) continue;
                for (int along = margin; along <= edge.Length - margin; along += 1000)
                {
                    var q = edge.At(along);
                    var shot = q.At(stop);
                    var p = q.At(-inset - box.Depth / 2);
                    if (!sea.Clear(q.Exit.X, q.Exit.Y, shot.X, shot.Y) ||
                        !board.FireLine(shot.X, shot.Y, p.X, p.Y - box.Depth / 2) ||
                        !board.Fits(new RidgeSite(0, owner, Hull.Clinic, p.X, p.Y)) ||
                        !board.Fits(new RidgeSite(0, owner, Hull.Clinic, p.X, p.Y + 1))) continue;
                    foreach (int offset in new[] { 1, 0 })
                    {
                        var d = LastCoast(seat, cfg);
                        int clinic = d.LastSite(owner, Hull.Clinic, (p.X, p.Y + offset));
                        int ship = d.FleetActor(seat, Hull.Cutter, q.Exit);
                        if (offset != 0) { SharedDead(d, "one millimetre beyond the last legal shot"); continue; }
                        d.Step();
                        Require(d.Winner < 0, "Clinic face in range lost to a draw");
                        March(d, seat, ship, shot);
                        Until(d, 15 * Duel.Rate, () => d.View(seat).EventSerial > 0, "Last shot never reached the clinic");
                        Require(ShelterPacket(d, seat).Events.Any(e => e.Source == ship && e.Target == clinic &&
                            e.TY == p.Y - box.Depth / 2), "Clinic shot missed its legal face");
                    }
                    return;
                }
            }
            throw new InvalidOperationException("No clear clinical shore arc");
        }

        private static void LastLaunch(int seat, ShoreSite shore, RidgeConfig cfg)
        {
            int fee = cfg.Price(Hull.Cutter);
            var d = LastCoast(seat, cfg, fee);
            int dock = d.FleetActor(seat, Hull.Dock, (shore.X, shore.Y));
            int blocker = d.FleetActor(seat, Hull.Ferry, shore.Exit);
            var remote = FleetShore(d.View(1 - seat).Layout, 1 - seat);
            d.FleetActor(1 - seat, Hull.Dock, (remote.X, remote.Y));
            Order(d, seat, Maneuver.Train, dock, (int)Hull.Cutter);
            int ticket = Actor(d, seat, dock).Jobs.Single().Id;
            int batch = cfg.Duration(Hull.Cutter) + cfg.DeployTicks;
            Advance(d, batch + 1);
            var paid = Actor(d, seat, dock);
            Require(d.Winner < 0 && paid.State == Work.Blocked && paid.Jobs.Single().Id == ticket &&
                d.View(seat).Stock == 0, "Held launch drew or lost its ticket");
            Order(d, seat, Maneuver.CancelJob, dock, ticket);
            d.Step();
            Require(d.Winner < 0 && d.View(seat).Stock == fee &&
                !d.Apply(seat, new Directive(Maneuver.CancelJob, dock, ticket)),
                "Last launch refund failed or duplicated");
            Order(d, seat, Maneuver.Train, dock, (int)Hull.Cutter);
            var free = RidgeFleet.ExitOptions(shore).First(p =>
                RidgeFleet.Navigable(d.View(seat).Layout, p.X, p.Y, seat));
            March(d, seat, blocker, free);
            Advance(d, batch + 1);
            var live = ShelterPacket(d, seat);
            Require(live.Winner < 0 && live.Stock == 0 && Actor(d, seat, dock).Queued == 0 &&
                live.Units.Count(c => c.Seat == seat && c.Kind == Hull.Cutter) == 1,
                "Reopened launch or distant opposing pier ignored");
        }

        // A custom preset can make a doctrine, siege study and a Heavy
        // together cost less than any single currently available recruit.
        private static void LastStudy(int seat, ShoreSite shore)
        {
            var cfg = Preset((GridField("worksEnabled"), 0), (GridField("Heavy.alloy"), 5),
                (GridField("doctrine.alloy"), 10), (GridField("siege.alloy"), 10),
                (GridField("doctrine.ticks"), 30), (GridField("siege.ticks"), 30));
            int cost = cfg.Price(Hull.Heavy) + cfg.ProjectAlloy(1) + cfg.ProjectAlloy(3);
            Require(cost < cfg.Price(Hull.Worker), "The study must be the last way out");
            foreach (bool paid in new[] { false, true })
            {
                var d = LastCoast(seat, cfg, paid ? cost : cost - 1);
                int lab = d.LastSite(seat, Hull.Depot, shore.At(-10000));
                d.LastQualifications(seat);
                if (!paid) { SharedDead(d, "one alloy short of the last legal purchase"); continue; }
                d.Step();
                Require(d.Winner < 0, "A fully funded path through study was ignored");
                foreach (int project in new[] { 1, 3 })
                {
                    Order(d, seat, Maneuver.Research, lab, project);
                    Advance(d, cfg.ProjectTicks(project));
                    Require(d.Winner < 0 && d.View(seat).Research == 0, "Study was interrupted by a draw");
                }
                Order(d, seat, Maneuver.Train, lab, (int)Hull.Heavy);
                Advance(d, cfg.Duration(Hull.Heavy) + cfg.DeployTicks);
                var last = ShelterPacket(d, seat);
                Require(last.Winner < 0 && last.Stock == 0 && last.Rare == 0 && Own(d, seat, Hull.Heavy).Health > 0,
                    "The earned Heavy did not launch on its original budget");
            }
        }

        private static void LastSalvage(int seat)
        {
            var cfg = Preset((GridField("worksEnabled"), 0), (GridField("salvagePercent"), 50));
            foreach (bool crew in new[] { false, true })
            {
                var d = LastCoast(seat, cfg);
                var map = d.View(seat).Layout;
                var home = new RidgeSite(Own(d, seat, Hull.Base));
                var p = Enumerable.Range(0, RidgeSite.ExitCount).Select(home.Exit)
                    .First(q => !map.Blocked(q.X, q.Y) && map.FireLine(home.X, home.Y, q.X, q.Y));
                var q = Enumerable.Range(0, RidgeSite.ExitCount).Select(home.Exit)
                    .First(t => !map.Blocked(t.X, t.Y) && Math.Abs(t.X - p.X) + Math.Abs(t.Y - p.Y) > 3500);
                int hand = crew ? d.FleetActor(seat, Hull.Worker, q) : 0;
                int guard = d.FleetActor(1 - seat, Hull.Patrol, p, 1);
                Order(d, 1 - seat, Maneuver.Stance, guard, (int)FirePolicy.Hold);
                d.Step();
                var wreck = ShelterPacket(d, seat);
                Require(wreck.Wrecks.Single().Id == guard && wreck.Stock == 0 &&
                    wreck.DeadPosition == !crew && (wreck.Winner < 0) == crew,
                    "Stranded salvage confused with an attainable load");
                if (!crew) continue;
                Order(d, seat, Maneuver.Recover, hand, guard);
                Until(d, 30 * Duel.Rate, () => d.View(seat).Salvaged > 0, "Final salvage never reached HQ");
                var paid = ShelterPacket(d, seat);
                Require(paid.Winner < 0 && paid.Stock == paid.Salvaged && paid.Delivered == 0 &&
                    paid.Salvaged + paid.Wrecks.Single().Amount == wreck.Wrecks.Single().Amount,
                    "The last salvaged load changed the material budget");
            }
        }

        private static void LastObserver(int seat, ShoreSite shore, RidgeConfig cfg)
        {
            var map = RidgeMap.Generate(615, seat != 0);
            Side west = seat == 0 ? Side.FarShore : Side.Custodians;
            byte[]? owner = null, rival = null;
            foreach (int speed in new[] { 10, 37, 80 })
            {
                var watch = Scenario.Watch(west, cfg, map, 0, speed:speed);
                var d = watch.WatchFixture;
                Require(d.Apply(0, Ready) && d.Apply(1, Ready), "Watch admission");
                d.LastBanks(seat);
                int boat = d.FleetActor(seat, Hull.Ferry, shore.Exit);
                Require(watch.Advance(100000) == 1 && watch.Advance(100000) == 0 && watch.Winner == RidgeOutcome.Draw,
                    "Watch missed or crossed the terminal tick");
                var visible = watch.Display(seat);
                var hidden = watch.Display(1 - seat);
                var all = watch.Display(RidgeWatch.All);
                Require(visible.DeadPosition && hidden.DeadPosition && all.DeadPosition &&
                    visible.Units.Any(c => c.Id == boat) && hidden.Units.All(c => c.Id != boat) &&
                    all.Units.Any(c => c.Id == boat), "Observer transfer changed the terminal report");
                owner ??= SeatPacket(visible);
                rival ??= SeatPacket(hidden);
                Require(owner.SequenceEqual(SeatPacket(visible)) && rival.SequenceEqual(SeatPacket(hidden)),
                    "Watch rate changed a final private packet");
            }
            var next = Scenario.Watch(west, cfg, map, 0);
            var initial = next.Display(seat);
            Require(next.Winner < 0 && next.Tick == 0 && !initial.DeadPosition && initial.EventSerial == 0 &&
                initial.Units.All(c => !RidgeStats.Marine(c.Kind)) && next.Advance(100000) == 3 && next.Winner < 0,
                "New Watch match inherited result, events or fleet");
        }

        // Stage only the last forces on a public survey. An instant countershot
        // kills the gun in the launch tick. For a miss the other HQ also
        // kills the Heavy, leaving the flight with an empty line of fire.
        private static void LastGuardRound(bool miss, bool concede = false)
        {
            var map = RidgeMap.Generate(ScenarioRules.DefaultSeed);
            var cfg = CapacityRules(("worksEnabled", 0), ("fog", 0));
            var d = Scenario.Open(Arena.Ridge, Side.Custodians, Side.FarShore, cfg, survey: map);
            Scenario.Order(d, 0, Ready);
            Scenario.Order(d, 1, Ready);
            d.LastBanks(0);
            var hq = Own(d, miss ? 0 : 1, Hull.Base);
            // Eight metres from the HQ centre, parallel to its service face.
            int x = hq.X, y = hq.Y - 8000;
            var board = d.View(0).Layout;
            Require(RidgeConvoy.Fits(board, Hull.Patrol, x, y), "No room for the last Patrol");
            int gun = d.FleetActor(0, Hull.Patrol, (x, y), hp: 1);
            int target = hq.Id;
            if (miss)
            {
                // Same seven-metre shot as GuardLane, clear of the HQ wall.
                int flank = x + 7000;
                Require(RidgeConvoy.Fits(board, Hull.Heavy, flank, y), "No room for the last Heavy");
                target = d.FleetActor(1, Hull.Heavy, (flank, y), hp: 1);
                Order(d, 1, Maneuver.Attack, target, gun);
            }
            else d.DamagePost(target, 1);
            Order(d, 0, Maneuver.Attack, gun, target);
            d.Step();
            var start = d.View(0);
            Require(start.Units.Length == 2 && start.Units.All(u => u.Kind == Hull.Base) &&
                start.Events.Any(e => e.Phase == RidgeEventPhase.Instant && e.Target == gun && e.Lethal) &&
                start.Events.Any(e => e.Phase == RidgeEventPhase.Launch && e.Source == gun) &&
                d.GuardRoundsForCheck() == 1, "Expected a live round after the last Patrol fell");
            Require(d.Winner == RidgeOutcome.Playing && !start.DeadPosition,
                $"Premature draw with one pending round, miss={miss}");
            if (concede)
            {
                Scenario.Order(d, 0, new Directive(Maneuver.Concede));
                d.Step();
                Require(d.Winner == 1 && d.Tick == start.Tick && !d.View(1).DeadPosition,
                    "A pending round delayed surrender");
                return;
            }
            FinishGuard(d, 1);
            foreach (int seat in new[] { 0, 1 })
            {
                var view = d.View(seat);
                var end = GuardTrace(view, gun, miss ? -1 : target);
                Require(end.Tick == view.Tick && view.DeadPosition == miss &&
                    (miss ? view.Winner == RidgeOutcome.Draw && end.Damage == 0 && !end.Lethal :
                        view.Winner == 0 && end.Damage > 0 && end.Lethal),
                    $"Last round failed to settle seat {seat} on {end.Phase} at {end.Tick}");
            }
        }

        public static void Endings()
        {
            LastGuardRound(miss: false);
            LastGuardRound(miss: true);
            LastGuardRound(miss: false, concede: true);
            var cfg = Preset((GridField("worksEnabled"), 0), (GridField("renewTicks"), 30),
                (GridField("Worker.alloy"), 40));
            foreach (int seat in new[] { 0, 1 })
            {
                var d = LastCoast(seat, cfg, cfg.Price(Hull.Thimble));
                int hq = Own(d, seat, Hull.Base).Id;
                Require(d.View(seat).Stock < cfg.Price(Hull.Worker) &&
                    RidgeDesigns.Eligible(d.View(seat), Actor(d, seat, hq), Hull.Thimble) == "",
                    "Last paid surveyor is not a legal recovery");
                d.Step();
                Require(d.Winner < 0, "Specialist-only purchase lost to a draw");
                Order(d, seat, Maneuver.Train, hq, (int)Hull.Thimble);
                Advance(d, cfg.Duration(Hull.Thimble) + cfg.DeployTicks);
                Require(d.Winner < 0 && Own(d, seat, Hull.Thimble).Health > 0 &&
                    d.View(seat).Stock == 0, "The last paid surveyor never left HQ");

                d = LastCoast(seat, RidgeConfig.Standard);
                hq = Own(d, seat, Hull.Base).Id;
                Require(RidgeActions.Need(d.View(seat), Actor(d, seat, hq), FieldOp.Recover, 0) == "",
                    "The cold works needs a reserve surveyor");
                d.Step();
                Require(d.Winner < 0, "Reserve surveyor lost to a draw");
                Order(d, seat, Maneuver.Operate, hq, (int)FieldOp.Recover);
                d.Step();
                Require(Actor(d, seat, hq).Queued == 1 && d.View(seat).Stock == 0 && d.Winner < 0,
                    "Free emergency recovery failed");
                Advance(d, d.Config.Duration(Hull.Thimble) + d.Config.DeployTicks);
                Require(Own(d, seat, Hull.Thimble).Health > 0 &&
                    !d.Apply(seat, new Directive(Maneuver.Operate, hq, (int)FieldOp.Recover)),
                    "Emergency crew failed or duplicated");
                d.StrikeSite(Own(d, seat, Hull.Thimble).Id);
                Require(!d.Apply(seat, new Directive(Maneuver.Operate, hq, (int)FieldOp.Recover)),
                    "Spent surveyor returned after loss");
                SharedDead(d, "spent reserve with no other crew");

                d = LastCoast(seat, cfg);
                var shore = FleetShore(d.View(seat).Layout, seat);
                foreach (var kind in new[] { Hull.Ferry, Hull.Skimmer, Hull.Cutter })
                {
                    d = LastCoast(seat, cfg);
                    int ship = d.FleetActor(seat, kind, shore.Exit);
                    if (kind == Hull.Skimmer) d.LastShoal(seat);
                    var rival = ShelterPacket(d, 1 - seat);
                    Require(rival.Winner < 0 && rival.Units.All(c => c.Id != ship), "Opponent saw the lone boat");
                    SharedDead(d, $"isolated {kind} on bank {seat}");
                    Require(ShelterPacket(d, 1 - seat).Units.All(c => c.Id != ship), "Dead position exposed the boat");
                }
                d = LastCoast(seat, cfg);
                d.FleetActor(seat, Hull.Dock, (shore.X, shore.Y));
                d.FleetActor(seat, Hull.Skimmer, shore.Exit);
                SharedDead(d, "spent sea with dry renewal");
                LastPassengers(seat, shore, cfg);
                LastDelivery(seat, shore, cfg, loseDock: false);
                LastDelivery(seat, shore, cfg, loseDock: true);
                LastGuns(seat, shore, cfg);
                LastFacade(seat, cfg);
                LastPier(seat, shore);
                LastLaunch(seat, shore, cfg);
                LastStudy(seat, shore);
                LastSalvage(seat);
                LastObserver(seat, shore, cfg);
                Console.WriteLine($"PASS bank {seat} specialist, one reserve, legal evacuation, last credit or dock loss, " +
                    "held launch, funded siege, salvage, Watch at 1/3.7/8x and fresh Watch match");
                Console.WriteLine($"PASS bank {seat} land, ship, tower, last millimetre of a clinic and pier broadside " +
                    "after a hidden route denial, with short gun controls");
            }
            Console.WriteLine("PASS both shores, inert hulls, hidden boats, spent shoals and shared terminal lock");
            NetworkChecks.DeadPosition();
            RecoveryEdges();
            LastWatch();
            TerminalVolley();
        }
    }
}
