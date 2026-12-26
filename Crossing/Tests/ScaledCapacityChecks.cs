#nullable enable
using System;
using System.IO;
using System.Linq;
using Capacity = Crossing.RidgeCapacity;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Only positions and the size of this test population are staged.
        // Use regular commands for admission, priority, refunds and studies.
        internal int[] CapacityFixture(int seat, Hull role, int count)
        {
            using var edit = new Scenario.Edit(this);
            int sign = seat == 0 ? -1 : 1;
            var ids = new int[count];
            bool mobile = RidgeStats.Mobile(role);
            int step = mobile ? 1950 : 13500;
            // The worker strip ends eleven rows south of its starting line.
            int columns = mobile ? Math.Max(12, (count + 10) / 11) : 12;
            for (int i = 0; i < count; ++i)
            {
                int x = RidgeLayout.OriginX + sign * (36000 + step * (i % columns));
                int y = (mobile ? layout.Bottom - 21000 : layout.Top + 7500) + step * (i / columns);
                if (!layout.Contains(x, y)) throw new InvalidOperationException("Staged roster outside the survey");
                ids[i] = RidgeAdd(seat, role, (x, y)).Id;
            }
            RefreshBuildings();
            return ids;
        }
    }

    public static partial class DuelChecks
    {
        internal static void ActiveScaleChecks()
        {
            var preset = CapacityRules(("fog", 1), ("capacity", Capacity.Mobile), ("queueLimit", Capacity.Queue));
            Require(RidgeConfig.TryParse(preset.Encode(), out var host) && host.Equals(preset),
                "Host could not parse the full-scale preset");
            ActiveScale(CapacityGame(host, solo:false));
        }

        public static void ScaledCapacityChecks()
        {
            CapacitySettings();
            CapacityCustom();
            CapacityConstruction();
            CapacityPaid();
            CapacityAdmin();
            CapacityRoster();
            CapacityPower();
            CapacityLabs();
            CapacityStorage();
        }

        private static RidgeConfig CapacityRules(params (string Key, int Value)[] changes)
        {
            var values = RidgeConfig.Standard.ToArray();
            foreach (var change in changes) values[GridField(change.Key)] = change.Value;
            Require(RidgeConfig.TryCreate(values, true, out var config), "Invalid test settings");
            return config;
        }

        private static Duel CapacityGame(RidgeConfig? config = null, bool solo = true, RidgeMap? survey = null) =>
            new Duel(Arena.Ridge, Side.Custodians, Side.FarShore, config, solo,
                survey:survey ?? RidgeMap.Generate(68231, extended:false), worldScale:true);

        private static void CapacityStart(Duel d)
        {
            Require(d.Apply(0, Ready) && d.Apply(1, Ready), "Capacity match readiness");
            d.Step();
        }

        private static Duel CapacityReplay(MatchRecording recorder, Duel d)
        {
            var history = RecordedMatch.Read(recorder.Capture().Encode());
            history.Verify();
            var fork = history.Fork(d.Tick);
            Require(fork.SaveState().SequenceEqual(d.SaveState()), "Restored capacity state differs");
            return fork;
        }

        private static void CapacitySettings()
        {
            var c = RidgeConfig.Standard;
            var old = RidgeConfig.Default;
            Require(c.Capacity == Capacity.InitialMobile && c.QueueLimit == Capacity.InitialMobile &&
                c.OuterLimit == Capacity.Outer && Capacity.Outer > 2 &&
                c.BuildingLimit(Hull.Base) == Capacity.Sites && c.BuildingLimit(Hull.Dock) == Capacity.Sites &&
                c.BuildingLimit(Hull.Tower) == Capacity.Sites && c.BuildingLimit(Hull.Depot) == Capacity.Sites &&
                RidgeAdvance.SetupExclusions(c) == "", "Starting allowances changed");
            foreach (var design in RidgeDesigns.All)
                if (design.Limit > 0)
                    Require(c.BuildingLimit(design.Kind) == Capacity.Sites, $"Starting allowance changed for {design.Kind}");
            Require(CapacityGame().Config.Equals(c) && CapacityGame(old).Config.Equals(old) &&
                old.Capacity == 50 && old.QueueLimit == 5 && old.OuterLimit == 2 &&
                old.BuildingLimit(Hull.Tower) == 6 && old.BuildingLimit(Hull.Crane) == 2,
                "Explicit old preset replaced, or current match chose old limits");
            var limited = CapacityRules(("outerLimit", 2), ("capacity", 51), ("queueLimit", 6),
                ("depotLimit", 1), ("Substation.limit", 1), ("Crane.limit", 1));
            string disabled = RidgeAdvance.SetupExclusions(limited);
            Require(disabled.Contains("Depot links") && disabled.Contains("Procession") && disabled.Contains("House mover") &&
                limited.OuterLimit == 2 && limited.Capacity == 51 && limited.QueueLimit == 6,
                "Intentional restrictions must be visible without granting prerequisites");
            var high = CapacityRules(("capacity", Capacity.Mobile), ("queueLimit", Capacity.Queue));
            Require(high.PresetVersion == RidgeConfig.WorldVersion && high.Hash != c.Hash &&
                CapacityGame(high, solo:false).Config.Equals(high), "Full preset did not reach host rules");
            foreach (var config in new[] { c, old, limited, high })
            {
                string text = config.ExportText();
                Require(RidgeConfig.TryParse(config.Encode(), out var parsed) && parsed.Equals(config) &&
                    RidgeConfig.TryImportText(text, out var imported, out _) && imported.Equals(config) &&
                    imported.Hash == config.Hash, "Scale preset round trip");
            }
            for (int i = 0; i < RidgeConfig.Count; i++)
            {
                var field = RidgeConfig.WorldSetting(i);
                if (field.Max == RidgeConfig.Setting(i).Max) continue;
                Require(c.TrySet(i,field.Min,true,out _) && !c.TrySet(i,field.Max + 1,true,out _) &&
                    !old.TrySet(i,field.Max,false,out _), "Wrong capacity range on " + field.Key);
            }
            string tagged = c.ExportText().Replace($"version={RidgeConfig.WorldVersion}", $"version={RidgeConfig.Version}");
            Require(!RidgeConfig.TryImportText(tagged, out _, out _) &&
                !RidgeConfig.TryParse(RidgeConfig.Version + "," + string.Join(",", c.ToArray()), out _),
                "Older format admitted out-of-range current limits");

            var local = Directory.CreateTempSubdirectory("CrossingScaleRules-");
            try
            {
                var presets = new RidgePresets(local.FullName, worldScale:true);
                Require(presets.TryBoot(out var first, out _) && first.Equals(c) &&
                    presets.TryReadEditable(out var draft, out _) && draft.Equals(c) &&
                    presets.TrySetDefault(old, out _) && presets.TryBoot(out var kept, out _) && kept.Equals(old) &&
                    presets.TrySave("Limited", limited, out int slot, out _) &&
                    presets.TryRead(slot, out _, out _, out var reread, out _) && reread.Equals(limited) &&
                    presets.TrySave("Expanded", high, out int expanded, out _) &&
                    presets.TryRead(expanded, out _, out _, out var selected, out _) && selected.Equals(high) &&
                    presets.TrySetDefault(selected, out _) && presets.TryBoot(out var loaded, out _) && loaded.Equals(high) &&
                    presets.TryResetDefault(out _) && presets.TryBoot(out var reset, out _) && reset.Equals(c),
                    "Modern first run, named copy or preservation of an explicit older default");
            }
            finally { local.Delete(true); }
            Console.WriteLine($"PASS current settings · {c.Capacity} mobile slots, host preset up to {high.Capacity}, {Capacity.Sites} sites, {Capacity.Outer} outer permits · old limits preserved");
        }

        private static void CapacityPaid()
        {
            var d = CapacityGame(CapacityRules(("startAlloy", 2000), ("Worker.alloy", 5)));
            using var history = Scenario.Record(d, 2, 1, seed:68231);
            CapacityStart(d);
            int hq = Own(d, 0, Hull.Base).Id;
            int free = d.Config.Capacity - RidgeRecruitment.From(d.View(0)).Occupied;
            var train = new Directive(Maneuver.Train, hq, (int)Hull.Worker);
            int initial = d.View(0).Stock;
            for (int i = 0; i < free; i++) Scenario.Order(d, 0, train);
            int price = d.Config.Price(Hull.Worker);
            int paid = initial - free * price;
            var v = ShelterPacket(d, 0);
            var jobs = v.Units.Single(u => u.Id == hq).Jobs;
            Require(free > 50 && jobs.Length == free && jobs.Select(j => j.Id).Distinct().Count() == free &&
                RidgeRecruitment.From(v).Full && !d.Apply(0, train) && d.View(0).Stock == paid &&
                !d.View(1).Units.Any(u => u.Seat == 0 && u.Jobs.Length != 0),
                "Tail, queue capacity, over-limit charge or opposing visibility");
            Order(d, 0, Maneuver.Pause, 1);
            Adjust(d, GridField("queueLimit"), 1);
            Adjust(d, GridField("capacity"), 9);
            Adjust(d, GridField("Worker.alloy"), 40);
            var fork = CapacityReplay(history, d);
            Require(ShelterPacket(fork, 0).Units.Single(u => u.Id == hq).Jobs.Select(j => j.Id)
                .SequenceEqual(jobs.Select(j => j.Id)) && !fork.Apply(0, train), "Lower limits lost paid IDs on restore");
            var cancel = new Directive(Maneuver.CancelJob, hq, jobs[^1].Id);
            Require(fork.Apply(0,cancel) && !fork.Apply(0,cancel) && fork.View(0).Stock == paid + price &&
                d.View(0).Stock == paid && Actor(d,0,hq).Queued == free, "Refund changed its quote, repeated, or leaked from fork");
            Order(d, 0, Maneuver.Pause, 0);
            d.Step();
            Require(Actor(d,0,hq).QueueTicks == jobs[0].Duration - 1, "Lower limits stopped already-paid work");
            CapacityReplay(history, d);
            Console.WriteLine($"PASS {jobs.Length} paid jobs in one queue, excess rejected, original terms restored, fork refunded once");
        }

        private static void CapacityAdmin()
        {
            var d = CapacityGame(CapacityRules(("startAlloy", 2000), ("Worker.alloy", 5)));
            using var history = Scenario.Record(d, 2, 1, seed:68231);
            CapacityStart(d);
            int cap = GridField("capacity"), queue = GridField("queueLimit");
            int hq = Own(d,0,Hull.Base).Id;
            var train = new Directive(Maneuver.Train,hq,(int)Hull.Worker);
            int live = RidgeRecruitment.From(d.View(0)).Live;
            for (int i = live; i < Capacity.InitialMobile; ++i) Scenario.Order(d,0,train);
            int balance = d.View(0).Stock;
            Require(!d.Apply(0,train) && d.View(0).Stock == balance, "Default roster admitted excess work");
            Order(d,0,Maneuver.Pause,1);
            foreach (int field in new[] {cap,queue})
            {
                var setting = RidgeConfig.WorldSetting(field);
                var tune = new Directive(Maneuver.Tune,field,setting.Max,d.ConfigRevision);
                Require(setting.Initial == Capacity.InitialMobile && setting.Max == Capacity.Mobile &&
                    !d.Apply(1,tune) && !d.Apply(0,new Directive(Maneuver.Tune,field,setting.Max+1,d.ConfigRevision)),
                    "Admin range or permissions changed");
                Adjust(d,field,setting.Max);
                Require(!d.Apply(0,tune), "Stale capacity edit accepted");
            }
            Order(d,0,Maneuver.Pause,0);
            int total = Capacity.InitialMobile + live + 1;
            for (int i = Capacity.InitialMobile; i < total; ++i) Scenario.Order(d,0,train);
            var fork = CapacityReplay(history,d);
            Require(fork.Config.Capacity == Capacity.Mobile && fork.Config.QueueLimit == Capacity.Queue &&
                Actor(fork,0,hq).Queued == Capacity.InitialMobile+1 &&
                RidgeRecruitment.From(ShelterPacket(fork,0)).Occupied == total &&
                fork.View(0).Stock == balance - (total-Capacity.InitialMobile)*d.Config.Price(Hull.Worker),
                "Admin raise lost paid work, admission or settings");
            Adjust(d,cap,Capacity.InitialMobile);
            Adjust(d,queue,Capacity.InitialMobile);
            Require(!d.Apply(0,train) && Actor(CapacityReplay(history,d),0,hq).Queued == Capacity.InitialMobile+1,
                "Lowering the allowance admitted or removed paid work");
            Console.WriteLine($"PASS Admin raised {Capacity.InitialMobile} to {Capacity.Mobile}, admitted {total} occupied including {Capacity.InitialMobile+1} paid, then lowered and restored");
        }

        private static void CapacityCustom()
        {
            // A specific v16 preset is still a valid choice on a current
            // survey. New limits may be raised later without losing overrides.
            var d = CapacityGame(RidgeConfig.Default);
            using var history = Scenario.Record(d, 5, 1, seed:68231);
            CapacityStart(d);
            int hq = Own(d,0,Hull.Base).Id, worker = Own(d,0,Hull.Worker).Id;
            int hp = GridField("Worker.hp");
            int personal = d.Config[hp] + 5, future = personal + 5;
            Order(d,0,Maneuver.TuneActor,worker,RidgeScope.Pack(hp,personal),d.ConfigRevision);
            Order(d,0,Maneuver.TuneFuture,hp,future,d.ConfigRevision);
            var train = new Directive(Maneuver.Train,hq,(int)Hull.Worker);
            for (int i=0; i<5; i++) Scenario.Order(d,0,train);
            int paid=d.View(0).Stock;
            Require(!d.Apply(0,train) && d.View(0).Stock==paid, "Explicit queue cap ignored");
            Adjust(d,GridField("queueLimit"),6);
            Require(d.Apply(0,train) && !d.Apply(0,train), "Raised queue cap failed to govern the next purchase");
            var current=ShelterPacket(d,0);
            Require(current.Units.Single(u => u.Id == worker).ActorStats?[hp] == personal &&
                current.FutureStats[hp] == future && current.Config.QueueLimit == 6 &&
                current.Config.Capacity == 50 && current.Config.OuterLimit == 2,
                "Raising one cap lost a profile or changed unrelated limits");
            CapacityReplay(history,d);
            Console.WriteLine("PASS explicit five-job cap raised to six, actor and future profiles retained");
        }

        private static void CapacityConstruction()
        {
            // Stage six completed sites, then use the real filtered preview
            // and three separate workers for a seventh through ninth site.
            var d = CapacityGame(CapacityRules(("startAlloy", 2000)));
            using var history = Scenario.Record(d, 2, 1, seed:68231);
            CapacityStart(d);
            d.CapacityFixture(0, Hull.Tower, 6);
            var workers = d.View(0).Units.Where(c => c.Seat == 0 && c.Kind == Hull.Worker).ToArray();
            int start = d.View(0).Stock;
            for (int i = 0; i < 3; ++i)
            {
                var v = d.View(0);
                var w = workers[i];
                bool placed = false;
                for (int y = v.Layout.Top + 10000; !placed && y < v.Layout.Bottom - 6000; y += 6000)
                for (int x = w.X; !placed && x < RidgeLayout.OriginX - 25000; x += 6000)
                {
                    if (RidgeSiting.Probe(v,w.Id,Hull.Tower,x,y) != "") continue;
                    Order(d,0,Maneuver.PlaceTower,w.Id,x,y);
                    placed = true;
                }
                Require(placed && RidgeSiting.Count(d.View(0),Hull.Tower) == 7 + i,
                    $"Could not place paid tower {7+i}");
            }
            int price = d.Config.Price(Hull.Tower);
            Require(d.View(0).Stock == start - 3 * price, "Paid construction quote");
            Adjust(d,GridField("towerLimit"),6);
            var restored = CapacityReplay(history,d);
            var current = ShelterPacket(restored,0);
            Require(RidgeSiting.Count(current,Hull.Tower) == 9 &&
                RidgeSiting.Ready(current,workers[3].Id,Hull.Tower).Contains("limit") &&
                current.Stock == start - 3 * price, "Lower limit lost reservations or let another order through");
            Order(restored,0,Maneuver.Stop,workers[2].Id);
            Require(restored.View(0).Stock == start - 2 * price && RidgeSiting.Count(restored.View(0),Hull.Tower) == 8,
                "Stopping a paid dispatch did not restore its one reservation");
            Console.WriteLine("PASS paid seventh through ninth tower, live cap, restore, owner cancellation");
        }

        private static void CapacityRoster()
        {
            foreach (bool emptied in new[] { false, true })
            {
                int limit = emptied ? Capacity.Mobile : Capacity.InitialMobile;
                var c = CapacityRules(("startAlloy", 2000), ("Worker.alloy", 5), ("fog", 0),
                    ("capacity", limit), ("queueLimit", limit));
                var d = CapacityGame(c,solo:false);
                using var history = Scenario.Record(d, 30, 15, seed:68231);
                CapacityStart(d);
                int hq = Own(d,0,Hull.Base).Id;
                if (emptied)
                {
                    // No remaining field crew. All places can be occupied by
                    // paid orders at one producer, including the last slot.
                    d.LastBanks(0,(limit+1)*c.Price(Hull.Worker));
                }
                else
                {
                    int worker = Own(d,0,Hull.Worker).Id;
                    Order(d,0,Maneuver.Shelter,worker,hq);
                    Until(d, 900, () => d.View(0).Residents.Any(g => g.Id == worker), "Worker did not enter the HQ");
                }
                var initial = RidgeRecruitment.From(d.View(0));
                Require(emptied ? initial.Live == 0 : initial.Housed == 1, "Wrong garrison fixture");
                var train = new Directive(Maneuver.Train,hq,(int)Hull.Worker);
                for (int i = initial.Occupied; i < limit; i++) Scenario.Order(d,0,train);
                var full = ShelterPacket(d,0);
                var roster = RidgeRecruitment.From(full);
                Require(roster.Full && roster.Live == initial.Live && roster.Housed == initial.Housed &&
                    roster.Queued == limit - initial.Live && !d.Apply(0,train) &&
                    d.View(0).Stock == full.Stock && full.Stock >= c.Price(Hull.Worker) &&
                    ShelterPacket(d,1).Units.Single(u => u.Id == hq).Jobs.Length == 0,
                    "Queued and resident crews did not share one budget, or a ticket leaked");
                var restored = CapacityReplay(history,d);
                Require(RidgeRecruitment.From(ShelterPacket(restored,0)).Occupied == limit &&
                    Actor(restored,0,hq).Queued == roster.Queued, "Lost the last paid or housed place on restore");
                Console.WriteLine($"PASS {roster.Mobile} field + {roster.Housed} garrison + {roster.Queued} paid, both seats and replay");
            }
        }

        private static void CapacityPower()
        {
            var d = CapacityGame(CapacityRules(("basePower", 2), ("towerPower", 2), ("fog", 0)), solo:false);
            using var history = Scenario.Record(d, 2, 1, seed:68231);
            CapacityStart(d);
            var towers = d.CapacityFixture(0, Hull.Tower, 2);
            int old = towers[0], next = towers[1];
            Require(Actor(d,0,old).GridHeld == 0 && Actor(d,0,next).GridHeld == RidgeGrid.Power,
                "Older tower did not get the initial supply");
            var first = new Directive(Maneuver.Grid, next, RidgeGrid.First);
            Require(!d.Apply(1,first) && !d.Apply(0,new Directive(Maneuver.Grid,next,3)) &&
                !d.Apply(0,new Directive(Maneuver.Grid,Own(d,0,Hull.Worker).Id,RidgeGrid.First)) &&
                d.Apply(0, first), "Invalid power order accepted or owner order refused");
            var west = ShelterPacket(d,0);
            Require(west.Units.Single(u => u.Id == old).GridHeld == RidgeGrid.Power &&
                west.Units.Single(u => u.Id == next).GridHeld == 0 && west.PowerUsed == 2 && west.PowerDemand == 4 &&
                ShelterPacket(d,1).Units.Single(u => u.Id == next).GridMode == 0,
                "Priority created power or disclosed a private order");
            d.Step();
            var fork = CapacityReplay(history, d);
            Order(fork,0,Maneuver.Grid,next,RidgeGrid.Suspended);
            Require(Actor(fork,0,old).GridHeld == 0 && Actor(fork,0,next).GridHeld == RidgeGrid.Power &&
                fork.View(0).PowerDemand == 2 && Actor(d,0,next).GridMode == RidgeGrid.First,
                "Suspended tower did not release its draw independently");
            Console.WriteLine("PASS forward tower wins a shortage, private mode restored, isolation releases the same supply");
        }

        private static void CapacityLabs()
        {
            var c = CapacityRules(("startAlloy", 2000), ("startRare", 500), ("fog", 0),
                ("baseCompute", 8), ("basePower", 8), ("doctrine.ticks", 30), ("fit.ticks", 30),
                ("siege.ticks", 30), ("network.ticks", 30), ("doctrine.requiredAlloy", 0),
                ("doctrine.requiredRare", 0), ("fit.requiredAlloy", 0), ("fit.requiredRare", 0),
                ("siege.requiredAlloy", 0), ("siege.requiredRare", 0), ("network.requiredAlloy", 0), ("network.requiredRare", 0));
            var d = CapacityGame(c);
            using var history = Scenario.Record(d, 10, 5, seed:68231);
            CapacityStart(d);
            int[] labs = d.CapacityFixture(0, Hull.Depot, 4);
            bool Start(int index,int project) => d.Apply(0,new Directive(Maneuver.Research,labs[index],project));
            Require(Start(0, 1) && !Start(1, 2), "Competing doctrines admitted");
            Advance(d, c.ProjectTicks(1));
            Require(d.View(0).Doctrine == 1 && Start(0,3) && Start(1,RidgeAdvance.Tools) && Start(2,RidgeAdvance.Network) &&
                !Start(3,RidgeAdvance.Optics) && !Start(3,3) && !Start(1,3), "Local or shared study locks");
            var current = ShelterPacket(d,0);
            Require(current.Units.Count(u => u.Lab.Id != 0) == 3 &&
                d.View(1).Units.All(u => u.Lab.Id == 0) &&
                !d.Apply(0,new Directive(Maneuver.Train,labs[1],(int)Hull.Worker)) &&
                !RidgeRecruitment.From(current).Available(current.Units.Single(u => u.Id == labs[2])),
                "Busy depot accepted recruits or leaked a private study");
            Order(d,0,Maneuver.Grid,labs[1],RidgeGrid.Suspended);
            Advance(d, 10);
            Require(Actor(d,0,labs[0]).Lab.Left == 20 && Actor(d,0,labs[1]).Lab.Left == 30 &&
                Actor(d,0,labs[2]).Lab.Left == 20, "A stopped lab blocked unrelated work");
            var fork = CapacityReplay(history, d);
            var casualty = history.Capture().Fork(d.Tick);
            int beforeLoss = casualty.View(0).Stock;
            casualty.StrikeSite(labs[0]);
            casualty.Step();
            Require(casualty.View(0).Stock == beforeLoss && casualty.View(0).ResearchSite == labs[1] &&
                Actor(casualty,0,labs[2]).Lab.Left == 19 && !casualty.View(0).Siege,
                "Destroying one lab refunded the order, unlocked the project or lost independent work");
            int stock = fork.View(0).Stock;
            Adjust(fork, GridField("fit.alloy"), 10);
            Order(fork,0,Maneuver.CancelResearch,labs[1]);
            Require(!fork.Apply(0,new Directive(Maneuver.CancelResearch,labs[1])) &&
                fork.View(0).Stock == stock + c.ProjectAlloy(RidgeAdvance.Tools) &&
                Actor(fork,0,labs[0]).Lab.Left == 20, "Refund used the new quote or changed another lab");
            Order(d,0,Maneuver.Grid,labs[1],RidgeGrid.Normal);
            Advance(d, 20);
            Require(d.View(0).Siege && d.View(0).NetworkBuilt && d.View(0).Fit == 0 &&
                d.View(0).ResearchSite == labs[1] && d.View(0).ResearchTicks == 10, "Independent completion or study summary");
            Advance(d,10);
            Require(d.View(0).Fit == RidgeAdvance.Tools && d.View(0).Research == 0, "Restored lab failed to finish once");
            CapacityReplay(history, d);
            Console.WriteLine("PASS independent siege, equipment and network studies, doctrine lock, per-site pause and original refund");
        }

        private static void CapacityStorage()
        {
            var d = CapacityGame(CapacityRules(("fog", 0), ("startAlloy", 2000),
                ("capacity", Capacity.Mobile), ("queueLimit", Capacity.Queue)), solo:false);
            using var history = Scenario.Record(d, 2, 1, seed:68231);
            CapacityStart(d);
            for (int seat = 0; seat < RidgeCapacity.PairedSeats; seat++)
            {
                var v = d.View(seat);
                d.CapacityFixture(seat, Hull.Tower, Capacity.Sites - Capacity.SiteCount(v));
                d.CapacityFixture(seat, Hull.Worker, Capacity.Mobile - RidgeRecruitment.From(v).Live);
            }
            for (int seat = 0; seat < RidgeCapacity.PairedSeats; seat++)
            {
                var v = ShelterPacket(d,seat);
                int worker = Own(d,seat,Hull.Worker).Id;
                Require(v.Units.Length == Capacity.Contacts && v.Units.Length > 176 &&
                    RidgeRecruitment.From(v).Live == Capacity.Mobile && Capacity.SiteCount(v) == Capacity.Sites &&
                    RidgeSiting.Ready(v,worker,Hull.Depot).Length != 0 &&
                    !d.Apply(seat,new Directive(Maneuver.Train,Own(d,seat,Hull.Base).Id,(int)Hull.Worker)),
                    $"Full seat {seat} lost contacts or admitted extra work");
            }
            CapacityReplay(history,d);
            Console.WriteLine($"PASS staged full storage and restored views for {Capacity.Contacts} contacts across both seats");
        }
    }
}
