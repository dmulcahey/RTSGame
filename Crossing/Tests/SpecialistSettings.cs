#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Place a stationary subject for the personal edit only. All edits
        // and version checks still go through the normal match authority.
        internal int SettingsSubject()
        {
            using var edit = new Scenario.Edit(this);
            return RidgeAdd(0, Hull.Eccentric, (RidgeLayout.OriginX, layout.MainY)).Id;
        }
    }

    public static partial class DuelChecks
    {
        public static void SpecialistSettings()
        {
            // A writable array lets a caller replace a hull after its roles
            // and rule slots have been compiled. Guard the public signature.
            Require(typeof(RidgeDesigns).GetProperty(nameof(RidgeDesigns.All)) is { CanWrite: false } catalogue &&
                catalogue.PropertyType == typeof(ReadOnlySpan<RidgeDesign>), "Writable installed specialist catalogue");
            var stock = RidgeConfig.Standard;
            var fields = Enumerable.Range(0, RidgeConfig.Count).Select(RidgeConfig.Setting).ToArray();
            Require(RidgeConfig.Version == 20 && fields.Length == 302 && fields.Count(f => f.Live) == 292 &&
                fields.Count(f => f.Role.HasValue) == 144 && fields.Select(f => f.Key).Distinct().Count() == fields.Length &&
                RidgeDesigns.All.Length == 17, "Unexpected Ridge specialist catalogue");
            Require(RidgeScope.Pack(-1, 0) < 0 && RidgeScope.Pack(fields.Length, 0) < 0 &&
                RidgeScope.Pack(256, -1) < 0 && RidgeScope.Pack(256, ushort.MaxValue + 1) < 0,
                "Invalid specialist profile directive");

            int next = 218;
            void Check(string key, int expected, Func<RidgeConfig, int> read,
                RidgeStat stat = RidgeStat.None, Hull? role = null, Side? owner = null)
            {
                if (expected == 0 && stat!=RidgeStat.BuildingLimit)
                {
                    Require(read(stock) == 0 && !fields.Any(f => f.Key == key), $"Phantom capability {key}");
                    return;
                }
                int index = next++;
                var field = fields[index];
                Require(field.Key == key && field.Live && field.Role == role && field.Stat == stat &&
                    field.Faction == owner && field.Initial == expected && read(stock) == expected,
                    $"Specialist binding {index} {key}");
                bool local = stat is RidgeStat.Health or RidgeStat.Speed or RidgeStat.Damage or RidgeStat.Range or RidgeStat.Period;
                Require(RidgeScope.Supported(index) == local && RidgeScope.Renewable(index) == local,
                    $"Specialist scope {key}");
                foreach (var side in new[] { Side.Custodians, Side.FarShore })
                    foreach (Hull candidate in Enum.GetValues<Hull>())
                        Require(RidgeScope.Matches(index, candidate, side) == (local && owner == side && candidate == role),
                            $"Wrong {side} {candidate} scope for {key}");
                foreach (int value in new[] { field.Min, field.Max })
                {
                    int packed = RidgeScope.Pack(index, value);
                    Require(RidgeScope.Index(packed) == index && RidgeScope.Value(packed) == value &&
                        stock.TrySet(index, value, out var changed) && read(changed) == value &&
                        read(stock) == expected, $"Edit or packed index lost for {key}");
                }
                Require(!stock.TrySet(index, field.Min - 1, out _) && !stock.TrySet(index, field.Max + 1, out _) &&
                    (field.Step == 1 || !stock.TrySet(index, field.Min + 1, out _)), $"Invalid {key} accepted");
            }

            Check("clinicPower", 1, c => c.ClinicPower);
            Check("kilnDuty", 90, c => c.KilnDuty);
            Check("canopyRadius", 6500, c => c.CanopyRadius);
            var scaled = Preset((GridField("buildPercent"), 50), (GridField("trainPercent"), 200));
            foreach (var design in RidgeDesigns.All)
            {
                var role = design.Kind;
                var side = design.Side;
                bool building=role is Hull.Hall or Hull.Clinic or Hull.Substation or Hull.Radiator or Hull.Workshop or Hull.Crane;
                Require((design.Class==RidgeDesignClass.Building)==building && RidgeDesigns.Building(role)==building &&
                    RidgeDesigns.Get(role).Kind == role && stock.Sight(role) == 19000 &&
                    stock.Speed(role, side == Side.Custodians ? Side.FarShore : Side.Custodians) == 0 &&
                    scaled.Duration(role) == (building ? design.Ticks / 2 : 2 * design.Ticks),
                    $"Specialist identity, speed ownership, sight or duration class for {role}");
                Check(role + ".hp", design.Hits, c => c.Hits(role), RidgeStat.Health, role, side);
                Check(role + ".alloy", design.Alloy, c => c.Price(role), RidgeStat.Alloy, role, side);
                Check(role + ".rare", design.Rare, c => c.RareCost(role), RidgeStat.Rare, role, side);
                Check(role + ".ticks", design.Ticks, c => c.Duration(role), RidgeStat.Duration, role, side);
                if(building)
                    Check(role + ".limit", 0, c => c.ConfiguredBuildingLimit(role), RidgeStat.BuildingLimit, role, side);
                else Require(!fields.Any(f=>f.Key==role+".limit") && stock.BuildingLimit(role)==0,
                    $"Unexpected building limit for mobile {role}");
                Check(role + ".speedMm", design.Speed, c => c.Speed(role, side), RidgeStat.Speed, role, side);
                Check(role + ".damage", design.Damage, c => c.Damage(role), RidgeStat.Damage, role, side);
                Check(role + ".rangeMm", design.Range, c => c.Range(role), RidgeStat.Range, role, side);
                Check(role + ".periodTicks", design.Period, c => c.Period(role), RidgeStat.Period, role, side);
            }
            Require(fields[next++].Key == "reactionTicks", "Missing home patrol interval");
            // These shared rules occupy the end of the compact preset. Hold
            // their public units and accepted steps independently of the UI.
            var shared = new (string key, int initial, int min, int max, int step, string unit, Func<RidgeConfig,int> read)[]
            {
                ("shotRevealTicks", Duel.Rate, 1, BattleEvent.RetentionTicks, 1, " t", c => c.ShotRevealTicks),
                ("patchySight", 75, 10, 95, 5, "%", c => c.PatchySight),
                ("engineHearing", 13000, 2000, 24000, 500, " mm", c => c.EngineHearing),
                ("cutHearing", 16000, 2000, 30000, 500, " mm", c => c.CutHearing),
                ("siteLimit", RidgeConfig.InitialSites, 1, RidgeCapacity.Sites, 1, "", c => c.SiteLimit),
                ("frontierReserve", 150, 0, 200, 5, "%", c => c.FrontierReserve)
            };
            foreach (var rule in shared)
            {
                var field = fields[next];
                Require((field.Min,field.Max,field.Step,field.Suffix) == (rule.min,rule.max,rule.step,rule.unit),
                    $"Shared rule bounds or units changed for {rule.key}");
                Check(rule.key, rule.initial, rule.read);
            }
            Require(next == fields.Length, "Unbound Ridge rule");
            foreach (var side in new[] { Side.Custodians, Side.FarShore })
            {
                var limits = fields.Where(f => f.Stat == RidgeStat.BuildingLimit && f.Faction == side);
                Require(limits.Any() && limits.All(f => f.Max == RidgeCapacity.Sites),
                    $"Support capacity for {side}");
            }

            var draft = stock.ToArray();
            for (int i = 218; i < fields.Length; i++)
                draft[i] = fields[i].Initial == fields[i].Max ? fields[i].Min : fields[i].Max;
            Require(RidgeConfig.TryCreate(draft, out var custom), "Specialist draft");
            var hosted = DeployedMatch(custom);
            for (int seat = 0; seat < 2; seat++)
            {
                var packet = ShelterPacket(hosted, seat);
                Require(packet.Config.Equals(custom) && packet.Config.ToArray().SequenceEqual(draft) &&
                    !hosted.Apply(seat, new Directive(Maneuver.TuneFuture, 294, 900, 0)),
                    $"Specialist terms or authority lost on seat {seat}");
            }
            Scenario.ObserveOutcome("HostedSettings",new { Seats=hosted.SeatCount, Fields=draft.Length,
                ConfigVersion=RidgeConfig.Version, hosted.Tick },
                "RIDGE_ROLES.DuelChecks.SpecialistSettings");

            // Exercise indices on both sides of the old byte boundary, and
            // the last supported index, while the match clock stays paused.
            var d = DeployedMatch(solo: true);
            d.Step();
            Order(d, 0, Maneuver.Pause, 1);
            int tick = d.Tick;
            foreach (var rule in shared)
            {
                int index = GridField(rule.key);
                int revision = d.ConfigRevision;
                bool Tune(int value) => d.Apply(0, new Directive(Maneuver.Tune, index, value, revision));
                Require(!Tune(rule.min - 1) && !Tune(rule.max + 1) && (rule.step == 1 || !Tune(rule.min + 1)) &&
                    !d.Apply(1, new Directive(Maneuver.Tune, index, rule.min, revision)) &&
                    d.ConfigRevision == revision && rule.read(d.Config) == rule.initial,
                    $"Unauthorized or invalid {rule.key} changed the match");
                Adjust(d, index, rule.min);
                Require(!Tune(rule.max) && rule.read(d.Config) == rule.min, $"Stale edit accepted for {rule.key}");
                Adjust(d, index, rule.max);
                Require(rule.read(ShelterPacket(d, 0).Config) == rule.max, $"Lost {rule.key} at the wire boundary");
                Adjust(d, index, rule.initial);
            }
            Require(d.Config.Equals(stock) && d.Tick == tick, "Paused settings edits leaked");
            Adjust(d, 255, 600);
            FutureTerm(d, "Ward.speedMm", 1400);
            FutureTerm(d, "Mover.speedMm", 900);
            var view = ShelterPacket(d, 0);
            Require(view.Config.Duration(Hull.Ward) == 600 &&
                view.FutureStats.Speed(Hull.Ward, Side.Custodians) == 1400 &&
                view.FutureStats.Speed(Hull.Mover, Side.FarShore) == 900 &&
                view.Config.Speed(Hull.Mover, Side.FarShore) == stock.Speed(Hull.Mover, Side.FarShore),
                "High-index future terms aliased a different rule");
            int id = d.SettingsSubject();
            ChangeActor(d, id, "Eccentric.hp", 310);
            int hp = GridField("Eccentric.hp");
            Require(Actor(d, 0, id).Maximum == 310 && d.Config.Hits(Hull.Eccentric) == stock[hp] &&
                !d.Apply(0, new Directive(Maneuver.TuneActor, id,
                    RidgeScope.Pack(GridField("Bailiff.hp"), 250), d.ConfigRevision)) &&
                !d.Apply(0, new Directive(Maneuver.TuneFuture, GridField("Mover.rare"), 10, d.ConfigRevision)),
                "Personal specialist edit leaked or mismatched directive succeeded");
            Adjust(d, hp, stock[hp]);
            Require(Actor(d, 0, id).Maximum == stock[hp] && d.Tick == tick, "Paused specialist reset");
            Scenario.ObserveOutcome("PausedSettings",new { Actor=id, d.Paused, d.Tick, d.ConfigRevision, Maximum=stock[hp] },
                "RIDGE_ROLES.DuelChecks.SpecialistSettings");
            Console.WriteLine("PASS Ridge 17 specialists, 77 specialist fields, 4 reconnaissance controls, site and expansion rules, scoped edits and support limits");
        }
    }
}
