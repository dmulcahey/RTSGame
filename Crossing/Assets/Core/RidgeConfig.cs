#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace Crossing
{
    // A role binding describes the meaning of a row, independent of its wire
    // position, display group or spelling in a saved preset.
    public enum RidgeStat : byte { None, Health, Damage, Range, Period, Speed, Alloy, Rare, Duration, Sight, BuildingLimit }

    // The panel, personal presets and server all use the same bounds and steps.
    public readonly struct RidgeSetting
    {
        public readonly string Group, Key, Label, Suffix;
        public readonly int Min, Max, Step, Initial;
        public readonly bool Live;
        public readonly Hull? Role;
        public readonly RidgeStat Stat;
        public readonly Side? Faction;
        internal readonly bool ActorScope, FutureScope;

        internal RidgeSetting(string group, string key, string label, int initial = 100,
            int min = 50, int max = 200, int step = 10, string suffix = "%", bool live = true)
        {
            Group = group;
            Key = key;
            Label = label;
            Initial = initial;
            Min = min;
            Max = max;
            Step = step;
            Live = live;
            Suffix = suffix;
            Role = null;
            Stat = RidgeStat.None;
            Faction = null;
            ActorScope = FutureScope = false;
        }

        internal RidgeSetting(Hull role, RidgeStat stat, string group, string key, string label,
            int initial, int min, int max, int step, string suffix, Side? faction = null)
            : this(group, role + "." + key, label, initial, min, max, step, suffix)
        {
            Role = role;
            Stat = stat;
            Faction = RidgeDesigns.Added(role) ? RidgeDesigns.Get(role).Side : faction;
            // Personal values travel in the low 16 bits of a directive.
            // Price, time and sight remain shared. The lead cannot be trained.
            ActorScope = Live && Min >= 0 && Max <= ushort.MaxValue &&
                stat is RidgeStat.Health or RidgeStat.Speed or RidgeStat.Damage or RidgeStat.Range or RidgeStat.Period;
            FutureScope = ActorScope && role != Hull.Lead;
        }

        // A side's building allowance belongs to the rules, never to an
        // individual actor or a future trainee's quoted stats.
        internal RidgeSetting(Hull building, string key, string label)
            : this("Buildings", key, label, RidgeConfig.SharedPool, RidgeConfig.SharedPool, RidgeCapacity.Sites, 1, "")
        {
            Role = building;
            Stat = RidgeStat.BuildingLimit;
        }

        // Keep the same key, binding, step and edit scope. Only a smaller
        // profile can lower the starting allowance without a host edit.
        private RidgeSetting(RidgeSetting field, int maximum, int? initial = null)
        {
            this = field;
            Max = maximum;
            Initial = Math.Min(initial ?? maximum, maximum);
        }

        internal RidgeSetting AtScale(RidgeCapacityProfile profile) => Stat == RidgeStat.BuildingLimit
            ? new RidgeSetting(this, profile.Sites, Initial)
            : Key switch
            {
                "capacity" => new RidgeSetting(this, profile.Mobile, RidgeCapacity.InitialMobile),
                "queueLimit" => new RidgeSetting(this, profile.Queue, RidgeCapacity.InitialMobile),
                "siteLimit" => new RidgeSetting(this, profile.Sites, Initial),
                _ => this
            };

        internal bool Accepts(int n) => n >= Min && n <= Max && (n - Min) % Step == 0;
        public string Format(int value) => Stat==RidgeStat.BuildingLimit && value==RidgeConfig.SharedPool ? "Shared" :
            Key=="aiStyle" ? RidgeConfig.Style(value) : Min == 0 && Max == 1
            ? (value == 1 ? "On" : "Off")
            : value.ToString(CultureInfo.InvariantCulture) + Suffix;
    }

    // Only a resolved actor contact has an outcome. Zero hull loss can
    // follow from integer rounding alone. It proves neither a deflection
    // nor a damaged component.
    public enum RidgeImpactOutcome : byte { None, ZeroHull, Hull, BraceHit, BraceRepair }

    internal readonly struct RidgeImpactResult
    {
        internal readonly RidgeImpactOutcome Outcome;
        internal readonly int HullDamage;

        private RidgeImpactResult(int damage)
        {
            HullDamage=damage;
            Outcome=damage==0 ? RidgeImpactOutcome.ZeroHull : RidgeImpactOutcome.Hull;
        }

        internal static int Adjust(int amount,int percent)
        {
            if(amount<0) throw new ArgumentOutOfRangeException(nameof(amount));
            if(percent<0) throw new ArgumentOutOfRangeException(nameof(percent));
            return RidgeConfig.Scale(amount,percent);
        }

        // Preserve the separate half-up rounding points for counters,
        // facing with cover, and post protection. Never re-floor a zero.
        internal static RidgeImpactResult Resolve(int counter,int protection,int shelter)
        {
            if((uint)shelter>100) throw new ArgumentOutOfRangeException(nameof(shelter));
            int protectedHit=Adjust(counter,protection);
            return new RidgeImpactResult(shelter==0 ? protectedHit : Adjust(protectedHit,100-shelter));
        }
    }

    // A flight owns its identity, source, fringe and geometry. No pooled
    // actor, target or live rules reference survives in this payload.
    internal readonly struct RidgeLaunchContext
    {
        internal readonly Hull Attacker;
        internal readonly int Damage;
        internal readonly int special,structure;

        internal RidgeLaunchContext(Hull attacker,int damage,int special,int structure)
        {
            Attacker=attacker; Damage=damage;
            this.special=special; this.structure=structure;
        }

        internal int Counter(Hull target) => RidgeConfig.SelectCounter(Attacker,target,Damage,special,structure);
    }

    // Indices are part of the fixed wire format. New meanings require a version
    // change, including changes to the base stats from which percentages derive.
    public sealed class RidgeConfig : IEquatable<RidgeConfig>
    {
        public const int MagazineLimit = 60, Version = 20, CoverIndex=106;
        // Aggregate and per-kind host defaults stay fixed when site storage grows.
        public const int InitialSites = 64, InitialFieldPermits = 27;
        public const int SharedPool = 0;
        public static int Count => settings.Length;
        public const int MaxFerryCapacity = 8, MaxCoastAlloy = 10000;
        public const int MaxCoastSeams = RidgeCoast.SeamCount / RidgeMap.Banks;
        public const int MaxShoalPairs = RidgeCoast.ShoalCount / RidgeMap.Banks;
        public const int MaxTextLength = 32 * 1024;

        // The original per-role tables are the single source for stock stats.
        // Their limits and edit increments are shared by all three entry paths.
        private static RidgeSetting HealthField(string label, Hull k, string? group = null) =>
            new RidgeSetting(k, RidgeStat.Health, group ?? label, "hp", label + " HP", RidgeStats.Hits(k), 20, 1800, 5, "");
        private static RidgeSetting DamageField(string label, Hull k, string? group = null) =>
            new RidgeSetting(k, RidgeStat.Damage, group ?? label, "damage", label + " damage", RidgeStats.Damage(k), 1, 48, 1, "");
        private static RidgeSetting RangeField(string label, Hull k, int min = 8000, int max = 12500, string? group = null) =>
            new RidgeSetting(k, RidgeStat.Range, group ?? label, "rangeMm", label + " range", RidgeStats.Range(k), min, max, 500, " mm");
        private static RidgeSetting PeriodField(string label, Hull k, string? group = null) =>
            new RidgeSetting(k, RidgeStat.Period, group ?? label, "periodTicks", label + " interval", RidgeStats.Period(k), 12, 120, 3, " t");
        private static RidgeSetting SpeedField(string label, Hull k, string? group = null) =>
            new RidgeSetting(k, RidgeStat.Speed, group ?? label, "speedMm", label + " speed", RidgeStats.Speed(k),
                300, k == Hull.Scout || RidgeStats.Marine(k) || RidgeDesigns.Added(k) ? 3000 : 1500, 50, " mm/s");
        private static RidgeSetting MarineSight(string label, Hull k, string? group = null) =>
            new RidgeSetting(k, RidgeStat.Sight, group ?? label, "sightMm", label + " sight", RidgeStats.Sight(k),
                20000, 40000, 500, " mm");
        private static RidgeSetting PriceField(string label, Hull k, string? group = null) =>
            new RidgeSetting(k, RidgeStat.Alloy, group ?? label, "alloy", label + " alloy", RidgeEconomy.Price(k), 5, 500, 5, "");
        private static RidgeSetting RareField(string label, Hull k, string group) =>
            new RidgeSetting(k, RidgeStat.Rare, group, "rare", label + " rare", RidgeEconomy.RareCost(k), 1, 100, 1, "");
        private static RidgeSetting TimeField(string label, Hull k, string? group = null) =>
            new RidgeSetting(k, RidgeStat.Duration, group ?? label, "ticks", label + " time", RidgeEconomy.Duration(k), 30, 1800, 30, " t");

        private static RidgeSetting[] SharedSettings() => new[]
        {
            // 0..9 retain the original preset order.
            new RidgeSetting("Economy", "startAlloy", "Start alloy", 220, 0, 2000, 10, "", false),
            new RidgeSetting("Economy", "startRare", "Start rare", 0, 0, 500, 5, "", false),
            new RidgeSetting("Economy", "gatherPercent", "Gather time"),
            new RidgeSetting("Economy", "yieldPercent", "Load yield"),
            new RidgeSetting("Forces", "trainPercent", "Train time"),
            new RidgeSetting("Forces", "buildPercent", "Build time"),
            new RidgeSetting("Economy", "costPercent", "Train/build cost"),
            new RidgeSetting("Combat", "damagePercent", "Damage"),
            new RidgeSetting("Combat", "healthPercent", "Max HP"),
            new RidgeSetting("Forces", "speedPercent", "March speed"),
            // 10..21 keep physical site identity independent of the faction.
            new RidgeSetting("Combat", "fog", "Fog of war", 1, 0, 1, 1, ""),
            new RidgeSetting("Combat", "sightPercent", "Sight distance"),
            new RidgeSetting("Deposits", "west.home", "West home", 5000, 100, 10000, 100, ""),
            new RidgeSetting("Deposits", "west.reserve", "West reserve", 6800, 100, 10000, 100, ""),
            new RidgeSetting("Deposits", "west.rare", "West rare", 1600, 20, 2000, 20, ""),
            new RidgeSetting("Deposits", "east.home", "East home", 5000, 100, 10000, 100, ""),
            new RidgeSetting("Deposits", "east.reserve", "East reserve", 6800, 100, 10000, 100, ""),
            new RidgeSetting("Deposits", "east.rare", "East rare", 1600, 20, 2000, 20, ""),
            new RidgeSetting("Forces", "capacity", "Units per side", RidgeCapacity.InitialMobile, 9, RidgeCapacity.Mobile, 1, ""),
            new RidgeSetting("Forces", "queueLimit", "Queue per works", RidgeCapacity.InitialMobile, 1, RidgeCapacity.Queue, 1, ""),
            new RidgeSetting("Combat", "fireRatePercent", "Fire rate"),
            new RidgeSetting("Combat", "rangePercent", "Weapon range"),
            // 22..28 service and extraction. Repair values are absolute.
            new RidgeSetting("Service", "repairCost", "Repair alloy", 2, 1, 20, 1, ""),
            new RidgeSetting("Service", "repairAmount", "Repair HP", 10, 1, 100, 1, ""),
            new RidgeSetting("Service", "repairTicks", "Repair time", 30, 3, 300, 3, " t"),
            new RidgeSetting("Service", "recovery", "Crew retraining", 1, 0, 1, 1, ""),
            new RidgeSetting("Harvest", "gatherTicks", "Base gather time", 120, 15, 600, 15, " t"),
            new RidgeSetting("Harvest", "alloyLoad", "Base alloy load", 8, 1, 100, 1, ""),
            new RidgeSetting("Harvest", "rareLoad", "Base rare load", 5, 1, 100, 1, ""),
            // 29..34 lead, 35..38 worker.
            HealthField("Lead", Hull.Lead), DamageField("Lead", Hull.Lead),
            RangeField("Lead", Hull.Lead), PeriodField("Lead", Hull.Lead),
            new RidgeSetting(Hull.Lead, RidgeStat.Speed, "Lead", "cuSpeedMm", "CU lead speed", RidgeStats.Speed(Hull.Lead), 150, 1200, 10, " mm/s", Side.Custodians),
            new RidgeSetting(Hull.Lead, RidgeStat.Speed, "Lead", "fsSpeedMm", "FS lead speed", 480, 150, 1200, 10, " mm/s", Side.FarShore),
            HealthField("Worker", Hull.Worker), SpeedField("Worker", Hull.Worker),
            PriceField("Worker", Hull.Worker), TimeField("Worker", Hull.Worker),
            // 39..48 mobile weapons, 49..53 recruiting.
            HealthField("Guard", Hull.Patrol), DamageField("Guard", Hull.Patrol),
            RangeField("Guard", Hull.Patrol), PeriodField("Guard", Hull.Patrol), SpeedField("Guard", Hull.Patrol),
            HealthField("Heavy", Hull.Heavy), DamageField("Heavy", Hull.Heavy),
            RangeField("Heavy", Hull.Heavy), PeriodField("Heavy", Hull.Heavy), SpeedField("Heavy", Hull.Heavy),
            PriceField("Guard", Hull.Patrol, "Recruit"), TimeField("Guard", Hull.Patrol, "Recruit"),
            PriceField("Heavy", Hull.Heavy, "Recruit"), TimeField("Heavy", Hull.Heavy, "Recruit"),
            RareField("Heavy", Hull.Heavy, "Recruit"),
            // 54..59 HQ, 60..65 tower, 66..68 depot.
            HealthField("HQ", Hull.Base), DamageField("HQ", Hull.Base),
            RangeField("HQ", Hull.Base), PeriodField("HQ", Hull.Base),
            PriceField("HQ", Hull.Base), TimeField("HQ", Hull.Base),
            HealthField("Tower", Hull.Tower), DamageField("Tower", Hull.Tower),
            RangeField("Tower", Hull.Tower), PeriodField("Tower", Hull.Tower),
            PriceField("Tower", Hull.Tower), TimeField("Tower", Hull.Tower),
            HealthField("Depot", Hull.Depot), PriceField("Depot", Hull.Depot), TimeField("Depot", Hull.Depot),
            // 69..72. Both armies retain a lead and at least one worker.
            // Even the largest opening fits the smallest selectable unit cap.
            new RidgeSetting("Opening", "startingWorkers", "Initial workers", 5, 1, 5, 1, "", false),
            new RidgeSetting("Opening", "startingGuards", "Initial guards", 3, 0, 3, 1, "", false),
            new RidgeSetting("Opening", "thinkTicks", "AI decision time", 60, 15, 300, 15, " t"),
            new RidgeSetting("Opening", "attackStrength", "AI attack strength", 7, 1, 7, 1, ""),
            new RidgeSetting("Inland", "west.yardAlloy", "West inland alloy", 5000, 100, 10000, 100, ""),
            new RidgeSetting("Inland", "west.yardRare", "West inland rare", 420, 20, 2000, 20, ""),
            new RidgeSetting("Inland", "east.yardAlloy", "East inland alloy", 5000, 100, 10000, 100, ""),
            new RidgeSetting("Inland", "east.yardRare", "East inland rare", 420, 20, 2000, 20, ""),
            new RidgeSetting("Counterplay", "guardVsHeavy", "Guard vs heavy", 180, 50, 400, 10),
            new RidgeSetting("Counterplay", "heavyVsGuard", "Heavy vs guard", 80, 20, 200, 10),
            new RidgeSetting("Counterplay", "siege", "Heavy vs buildings", 180, 50, 300, 10),
            new RidgeSetting("Counterplay", "heavyYard", "Depot-only heavies", 1, 0, 1, 1, ""),
            new RidgeSetting("Counterplay", "guardVsBuilding", "Guard vs buildings", 20, 10, 200, 10),
            // 82..86 unarmed scout. Stock values come from the same role tables as the player.
            HealthField("Scout", Hull.Scout),
            SpeedField("Scout", Hull.Scout),
            PriceField("Scout", Hull.Scout), TimeField("Scout", Hull.Scout),
            new RidgeSetting(Hull.Scout, RidgeStat.Sight, "Scout", "sightMm", "Scout sight", RidgeStats.Sight(Hull.Scout), 10000, 30000, 500, " mm"),
            // 87..96. Qualification is by cumulative deliveries. Only the fee is spent.
            new RidgeSetting("Doctrine", "doctrine.alloy", "Alloy cost", 160, 10, 2000, 10, ""),
            new RidgeSetting("Doctrine", "doctrine.rare", "Rare cost", 20, 0, 500, 5, ""),
            new RidgeSetting("Doctrine", "doctrine.ticks", "Study time", 900, 30, 9000, 30, " t"),
            new RidgeSetting("Doctrine", "doctrine.requiredAlloy", "Alloy delivered", 260, 0, 10000, 10, ""),
            new RidgeSetting("Doctrine", "doctrine.requiredRare", "Rare delivered", 20, 0, 2000, 5, ""),
            new RidgeSetting("Siege", "siege.alloy", "Alloy cost", 400, 10, 2000, 10, ""),
            new RidgeSetting("Siege", "siege.rare", "Rare cost", 120, 0, 500, 5, ""),
            new RidgeSetting("Siege", "siege.ticks", "Study time", 1800, 30, 9000, 30, " t"),
            new RidgeSetting("Siege", "siege.requiredAlloy", "Alloy delivered", 1400, 0, 10000, 10, ""),
            new RidgeSetting("Siege", "siege.requiredRare", "Rare delivered", 180, 0, 2000, 5, ""),
            // 97..101. Progression and awards are fixed before either seat commits.
            new RidgeSetting("Progression", "progression", "Progression", 1, 0, 1, 1, "", false),
            new RidgeSetting("Progression", "doctrinePercent", "Doctrine bonus", 25, 5, 50, 5, "%"),
            new RidgeSetting("Progression", "veteranPercent", "Bonus per rank", 10, 5, 25, 5, "%"),
            new RidgeSetting("Progression", "veteranWork", "Jobs per rank", 10, 1, 100, 1, ""),
            new RidgeSetting("Progression", "veteranKills", "Kills per rank", 2, 1, 20, 1, ""),
            // 102..108. Never remove a home deposit or a bank's last rare source.
            new RidgeSetting("Density","alloyFronts","Extra alloy sites",2,1,2,1,""),
            new RidgeSetting("Density","rareFronts","Rare sites",2,1,2,1,""),
            new RidgeSetting("Density","alloyRegion","Single alloy zone",0,0,2,1,""),
            new RidgeSetting("Density","rareRegion","Single rare zone",0,0,2,1,""),
            new RidgeSetting("Density","coverCount","Cover per bank",4,2,4,1,"",false),
            new RidgeSetting("Processing","alloyRecovery","Alloy recovery",100,25,300,5),
            new RidgeSetting("Processing","rareRecovery","Rare recovery",100,25,300,5),
            new RidgeSetting("Shelter","bunks","Places per building",4,1,8,1,"",false),
            new RidgeSetting("Shelter","evacPercent","Evacuate below HP",35,5,90,5),
            new RidgeSetting("Power","basePower","HQ supply",3,2,8,1," MW"),
            new RidgeSetting("Power","depotPower","Depot supply",2,2,8,1," MW"),
            new RidgeSetting("Compute","baseCompute","HQ compute",1,1,8,1,""),
            new RidgeSetting("Compute","depotCompute","Depot compute",1,1,8,1,""),
            new RidgeSetting("Power","trainPower","Recruit demand",2,0,2,1," MW"),
            new RidgeSetting("Compute","trainCompute","Recruit allocation",1,0,1,1,""),
            new RidgeSetting("Power","studyPower","Research demand",2,0,2,1," MW"),
            new RidgeSetting("Compute","studyCompute","Study allocation",2,0,4,1,""),
            new RidgeSetting("Power","towerPower","Tower demand",2,0,5,1," MW"),
            new RidgeSetting("Recovery","salvagePercent","Enemy salvage",0,0,50,5),
            new RidgeSetting("Recovery","renewTicks","Ore renewal",0,0,900,Duel.Rate," t"),
            new RidgeSetting("Shelter","coverPerGuard","Hold per gunner",8,0,20,1),
            new RidgeSetting("Recovery","salvageTicks","Recover scrap",60,3,900,3," t"),
            new RidgeSetting("Forces","deployTicks","Deployment",0,0,900,3," t"),
            new RidgeSetting("Crossings","spanHP","Span strength",400,100,1500,50," HP",false),
            new RidgeSetting("Crossings","collapseTicks","Evacuation warning",150,30,600,30," t"),
            new RidgeSetting("Crossings","fs.repairBridge","FS restore",60,10,500,10," A"),
            new RidgeSetting("Crossings","cu.repairBridge","CU restore",80,10,500,10," A"),
            new RidgeSetting("Crossings","fs.newBridge","FS new deck",120,10,500,10," A"),
            new RidgeSetting("Crossings","cu.newBridge","CU new deck",150,10,500,10," A"),
            new RidgeSetting("Crossings","fs.repairBridgeTicks","FS restoration",450,30,1800,30," t"),
            new RidgeSetting("Crossings","cu.repairBridgeTicks","CU restoration",360,30,1800,30," t"),
            new RidgeSetting("Crossings","fs.newBridgeTicks","FS assembly",720,30,1800,30," t"),
            new RidgeSetting("Crossings","cu.newBridgeTicks","CU assembly",630,30,1800,30," t"),
            new RidgeSetting("Forces","escortGap","Escort spacing",3500,2500,6500,250," mm"),
            new RidgeSetting("Equipment","fit.alloy","Alloy cost",100,10,2000,10,""),
            new RidgeSetting("Equipment","fit.rare","Rare cost",15,0,500,5,""),
            new RidgeSetting("Equipment","fit.ticks","Study time",300,30,9000,30," t"),
            new RidgeSetting("Equipment","fit.requiredAlloy","Alloy delivered",300,0,10000,10,""),
            new RidgeSetting("Equipment","fit.requiredRare","Rare delivered",40,0,2000,5,""),
            new RidgeSetting("Works","network.alloy","Alloy cost",460,10,2000,10,""),
            new RidgeSetting("Works","network.rare","Rare cost",130,0,500,5,""),
            new RidgeSetting("Works","network.ticks","Study time",1500,30,9000,30," t"),
            new RidgeSetting("Works","network.requiredAlloy","Alloy delivered",1600,0,10000,10,""),
            new RidgeSetting("Works","network.requiredRare","Rare delivered",220,0,2000,5,""),
            new RidgeSetting("Field effects","opticsPercent","Scout sight",25,5,60,5,"%"),
            new RidgeSetting("Field effects","toolsPercent","Gather speed",25,5,60,5,"%"),
            new RidgeSetting("Field effects","networkPercent","Linked service",25,5,60,5,"%"),
            new RidgeSetting("Ammunition","magazine","Heavy magazine",16,1,MagazineLimit,1," rounds"),
            new RidgeSetting("Ammunition","packCost","Pack cost",8,1,100,1," alloy"),
            new RidgeSetting("Ammunition","packTicks","Pack assembly",60,3,450,3," t"),
            new RidgeSetting("Recovery crew","capturePercent","Rebuild price",50,1,100,1,"%"),
            new RidgeSetting("Recovery crew","captureTicks","Rebuild time",180,3,900,3," t"),
            new RidgeSetting("Recovery crew","recommissionPercent","Returned health",35,1,100,1,"%"),
            new RidgeSetting("Protection","frontalGuard","Frontal reduction",20,0,60,5,"%"),
            new RidgeSetting("Protection","flankExposure","Rear exposure",15,0,60,5,"%"),
            new RidgeSetting("Protection","coverGuard","Edge reduction",20,0,60,5,"%"),
            new RidgeSetting("Protection","highSight","Downhill sight",15,0,50,5,"%"),
            new RidgeSetting("Conditions","weatherTicks","Phase length",7200,0,18000,300," t"),
            new RidgeSetting("Conditions","nightSight","Night sight",75,50,100,5,"%"),
            new RidgeSetting("Conditions","rainSight","Rain sight",85,50,100,5,"%"),
            new RidgeSetting("Reconnaissance","closeDetect","Close detection",5500,2000,10000,500," mm"),
            new RidgeSetting("Reconnaissance","scanRadius","Stationary scan",16500,10000,26000,500," mm"),
            new RidgeSetting("Reconnaissance","jamRadius","Counter-signal",20000,10000,30000,500," mm"),
            new RidgeSetting("Reconnaissance","edgeDepth","Wooded edge",2400,1000,4000,100," mm"),
            new RidgeSetting("Civil works","treeHealth","Canopy strength",55,5,500,5," HP"),
            new RidgeSetting("Civil works","relayHealth","Civil relay",100,5,600,5," HP"),
            new RidgeSetting("Civil works","relaySight","Local observation",12000,4000,18000,500," mm"),
            new RidgeSetting("Solo opponent","aiStyle","Strategy",0,0,2,1,""),
            new RidgeSetting("Solo opponent","aiMemory","Raid memory",900,0,5400,30," t"),
            // Commissioning is locked when the match starts.
            new RidgeSetting("Commissioning","worksEnabled","Industrial support",1,0,1,1,"",false),
            new RidgeSetting("Commissioning","worksHP","Support strength",300,50,1200,25," HP"),
            new RidgeSetting("Commissioning","worksSpeed","Folded travel",2000,500,4500,100," mm/s"),
            new RidgeSetting("Commissioning","worksSeat","Seat or connect",90,30,900,15," t"),
            new RidgeSetting("Commissioning","worksBuild","Independent build",300,30,1800,15," t"),
            new RidgeSetting("Commissioning","worksRecovery","Rebuild cost",65,0,500,5," alloy"),
            new RidgeSetting("Terrace supply","worksPower","Power output",4,1,18,1," MW"),
            new RidgeSetting("Terrace supply","worksReserve","Civic demand",2,0,6,1," MW"),
            new RidgeSetting("Terrace supply","worksStock","Raw reserve",120,10,1000,10," raw"),
            new RidgeSetting("Terrace supply","worksPrime","Front deposit",200,10,1500,10," raw"),
            new RidgeSetting("Terrace supply","worksRelease","Rack draw per return",2,1,10,1," raw"),
            new RidgeSetting("Terrace supply","worksBuildPrice","Independent price",260,0,1000,10," alloy"),
            new RidgeSetting("Crossings","outerLimit","Field bridge permits",InitialFieldPermits,1,RidgeCapacity.Outer,1,""),
            new RidgeSetting(Hull.Base, "hqLimit", "HQs per side"),
            new RidgeSetting(Hull.Depot, "depotLimit", "Depots per side"),
            new RidgeSetting(Hull.Tower, "towerLimit", "Towers per side"),
            new RidgeSetting(Hull.Dock, "dockLimit", "Docks per side"),
            HealthField("Dock", Hull.Dock), PriceField("Dock", Hull.Dock), TimeField("Dock", Hull.Dock),
            HealthField("Skimmer", Hull.Skimmer, "Workboats"), SpeedField("Skimmer", Hull.Skimmer, "Workboats"),
            MarineSight("Skimmer", Hull.Skimmer, "Workboats"),
            HealthField("Ferry", Hull.Ferry, "Workboats"), SpeedField("Ferry", Hull.Ferry, "Workboats"),
            MarineSight("Ferry", Hull.Ferry, "Workboats"),
            // Two moving hulls already require 19 m of centre separation.
            HealthField("Cutter", Hull.Cutter), DamageField("Cutter", Hull.Cutter),
            RangeField("Cutter", Hull.Cutter, 20000, 30000), PeriodField("Cutter", Hull.Cutter),
            SpeedField("Cutter", Hull.Cutter), MarineSight("Cutter", Hull.Cutter),
            PriceField("Skimmer", Hull.Skimmer, "Shipyard"), TimeField("Skimmer", Hull.Skimmer, "Shipyard"),
            PriceField("Cutter", Hull.Cutter, "Shipyard"), TimeField("Cutter", Hull.Cutter, "Shipyard"),
            PriceField("Ferry", Hull.Ferry, "Shipyard"), TimeField("Ferry", Hull.Ferry, "Shipyard"),
            // 209..212. Passenger slots are fixed before play. Work orders
            // quote the active duration and load at the start of each cycle.
            new RidgeSetting("Shelter", "ferryCapacity", "Ferry capacity", 4, 1, MaxFerryCapacity, 1, "", false),
            new RidgeSetting("Civil works", "fellTicks", "Clear one grove", 90, 3, 900, 3, " t"),
            new RidgeSetting("Harvest", "skimmerTicks", "Skimmer pickup", 120, 15, 600, 15, " t"),
            new RidgeSetting("Harvest", "skimmerLoad", "Skimmer load", 40, 1, 100, 1, " raw"),
            // 213..217. Availability and raw stock are independent. Geometry
            // and discovery stay on the survey and its seat-specific reports.
            new RidgeSetting("Coastal ore", "coastSeams", "Shore seams", 2, 1, MaxCoastSeams, 1, ""),
            new RidgeSetting("Coastal ore", "shoalPairs", "Shoal pairs", 3, 1, MaxShoalPairs, 1, ""),
            new RidgeSetting("Coastal ore", "coastAlloy", "Shore alloy", 7400, 500, MaxCoastAlloy, 100, " raw"),
            new RidgeSetting("Coastal ore", "coastRare", "Shore rare", 1200, 50, 3000, 50, " raw"),
            new RidgeSetting("Coastal ore", "shoalAlloy", "Shoal alloy", 8000, 500, MaxCoastAlloy, 100, " raw")
        };

        // Each specialist has a single owner and exposes only its real capabilities.
        // A tool without a gun cannot acquire one by editing another unit's damage.
        private static RidgeSetting[] Catalogue()
        {
            var rows = new List<RidgeSetting>(SharedSettings())
            {
                new RidgeSetting("Power", "clinicPower", "Clinic demand", 1, 1, 5, 1, " MW"),
                new RidgeSetting("FS kiln", "kilnDuty", "Hot batch", 90, 30, 900, 15, " t"),
                new RidgeSetting("FS kiln", "canopyRadius", "Shelter radius", 6500, 4000, 12000, 500, " mm")
            };
            foreach (var design in RidgeDesigns.All)
            {
                Hull role = design.Kind;
                string label = role.ToString();
                string group = (design.Side == Side.Custodians ? "CU " : "FS ") + design.Name;
                rows.Add(HealthField(label, role, group));
                rows.Add(PriceField(label, role, group));
                if (design.Rare > 0) rows.Add(RareField(label, role, group));
                rows.Add(TimeField(label, role, group));
                if (design.Class==RidgeDesignClass.Building)
                    rows.Add(new RidgeSetting(role, RidgeStat.BuildingLimit, group, "limit",
                        label + " limit", SharedPool, SharedPool, RidgeCapacity.Sites, 1, ""));
                if (design.Speed > 0) rows.Add(SpeedField(label, role, group));
                if (design.Damage > 0)
                {
                    rows.Add(DamageField(label, role, group));
                    rows.Add(RangeField(label, role, group: group));
                    rows.Add(PeriodField(label, role, group));
                }
            }
            rows.Add(new RidgeSetting("Solo opponent", "reactionTicks", "Home patrol reaction", 0, 0, 300, 15, " t"));
            // One simulation second by default, up to the existing event history.
            // Duration is quoted on discharge. The optical and bearing limits
            // are consulted again on the next seat projection.
            rows.Add(new RidgeSetting("Reconnaissance", "shotRevealTicks", "Firing exposure", Duel.Rate, 1, BattleEvent.RetentionTicks, 1, " t"));
            rows.Add(new RidgeSetting("Reconnaissance", "patchySight", "Sight through patchy canopy", 75, 10, 95, 5, "%"));
            rows.Add(new RidgeSetting("Reconnaissance", "engineHearing", "Moving engine bearing", 13000, 2000, 24000, 500, " mm"));
            rows.Add(new RidgeSetting("Reconnaissance", "cutHearing", "Cutting bearing", 16000, 2000, 30000, 500, " mm"));
            // One site per occupied building or reserved foundation. Independent
            // of individual building limits, the mobile roster and storage.
            rows.Add(new RidgeSetting("Buildings", "siteLimit", "Sites per side", InitialSites, 1, RidgeCapacity.Sites, 1, ""));
            rows.Add(new RidgeSetting("Deposits", "frontierReserve", "Expansion reserve", 150, 0, 200, 5, "%"));
            foreach (var row in rows)
                if (!row.Accepts(row.Initial))
                    throw new InvalidOperationException($"Invalid design value for {row.Key}.");
            return rows.ToArray();
        }

        private static readonly RidgeSetting[] settings = Catalogue();
        public static RidgeSetting Setting(int index) => settings[index];

        // Bind once by stable preset key. Adding or moving an unrelated row
        // cannot change which setting a reader uses. The catalogue remains
        // the sole owner of serialization order, limits and initial values.
        private static readonly Dictionary<string,int> byKey = BindKeys();
        // A first read of Slot.Fog can itself initialize byKey. Construct
        // Standard only on demand, after the catalogue has been bound.
        private static class Presets
        {
            internal static readonly RidgeConfig Standard;
            static Presets() => Standard = new RidgeConfig(Array.ConvertAll(settings,s=>s.Initial));
        }
        public static RidgeConfig Standard => Presets.Standard;

        private static Dictionary<string,int> BindKeys()
        {
            var indices = new Dictionary<string,int>(settings.Length, StringComparer.Ordinal);
            for (int i=0; i<settings.Length; ++i) indices.Add(settings[i].Key,i);
            // Board readers share this fixed slot with the rules catalogue.
            if (indices["coverCount"] != CoverIndex)
                throw new InvalidOperationException("Cover index disagrees with the board layout.");
            return indices;
        }

        public static int IndexOf(string key) => byKey.TryGetValue(key,out int index) ? index : -1;

        private readonly struct ProjectFields
        {
            internal readonly int Alloy, Rare, Ticks, RequiredAlloy, RequiredRare;
            internal ProjectFields(string prefix)
            {
                Alloy = byKey[prefix+".alloy"];
                Rare = byKey[prefix+".rare"];
                Ticks = byKey[prefix+".ticks"];
                RequiredAlloy = byKey[prefix+".requiredAlloy"];
                RequiredRare = byKey[prefix+".requiredRare"];
            }
        }

        private static class Slot
        {
            internal static readonly int StartAlloy = byKey["startAlloy"];
            internal static readonly int StartRare = byKey["startRare"];
            internal static readonly int GatherPercent = byKey["gatherPercent"];
            internal static readonly int YieldPercent = byKey["yieldPercent"];
            internal static readonly int TrainPercent = byKey["trainPercent"];
            internal static readonly int BuildPercent = byKey["buildPercent"];
            internal static readonly int CostPercent = byKey["costPercent"];
            internal static readonly int DamagePercent = byKey["damagePercent"];
            internal static readonly int HealthPercent = byKey["healthPercent"];
            internal static readonly int SpeedPercent = byKey["speedPercent"];
            internal static readonly int Fog = byKey["fog"];
            internal static readonly int SightPercent = byKey["sightPercent"];
            internal static readonly int WestHome = byKey["west.home"];
            internal static readonly int WestReserve = byKey["west.reserve"];
            internal static readonly int WestRare = byKey["west.rare"];
            internal static readonly int EastHome = byKey["east.home"];
            internal static readonly int EastReserve = byKey["east.reserve"];
            internal static readonly int EastRare = byKey["east.rare"];
            internal static readonly int Capacity = byKey["capacity"];
            internal static readonly int QueueLimit = byKey["queueLimit"];
            internal static readonly int FireRatePercent = byKey["fireRatePercent"];
            internal static readonly int RangePercent = byKey["rangePercent"];
            internal static readonly int RepairCost = byKey["repairCost"];
            internal static readonly int RepairAmount = byKey["repairAmount"];
            internal static readonly int RepairTicks = byKey["repairTicks"];
            internal static readonly int Recovery = byKey["recovery"];
            internal static readonly int GatherTicks = byKey["gatherTicks"];
            internal static readonly int AlloyLoad = byKey["alloyLoad"];
            internal static readonly int RareLoad = byKey["rareLoad"];
            internal static readonly int StartingWorkers = byKey["startingWorkers"];
            internal static readonly int StartingGuards = byKey["startingGuards"];
            internal static readonly int ThinkTicks = byKey["thinkTicks"];
            internal static readonly int AttackStrength = byKey["attackStrength"];
            internal static readonly int WestYardAlloy = byKey["west.yardAlloy"];
            internal static readonly int WestYardRare = byKey["west.yardRare"];
            internal static readonly int EastYardAlloy = byKey["east.yardAlloy"];
            internal static readonly int EastYardRare = byKey["east.yardRare"];
            internal static readonly int GuardVsHeavy = byKey["guardVsHeavy"];
            internal static readonly int HeavyVsGuard = byKey["heavyVsGuard"];
            internal static readonly int Siege = byKey["siege"];
            internal static readonly int HeavyYard = byKey["heavyYard"];
            internal static readonly int GuardVsBuilding = byKey["guardVsBuilding"];
            internal static readonly int Progression = byKey["progression"];
            internal static readonly int DoctrinePercent = byKey["doctrinePercent"];
            internal static readonly int VeteranPercent = byKey["veteranPercent"];
            internal static readonly int VeteranWork = byKey["veteranWork"];
            internal static readonly int VeteranKills = byKey["veteranKills"];
            internal static readonly int AlloyFronts = byKey["alloyFronts"];
            internal static readonly int RareFronts = byKey["rareFronts"];
            internal static readonly int AlloyRegion = byKey["alloyRegion"];
            internal static readonly int RareRegion = byKey["rareRegion"];
            internal static readonly int CoverCount = byKey["coverCount"];
            internal static readonly int AlloyRecovery = byKey["alloyRecovery"];
            internal static readonly int RareRecovery = byKey["rareRecovery"];
            internal static readonly int Bunks = byKey["bunks"];
            internal static readonly int EvacPercent = byKey["evacPercent"];
            internal static readonly int BasePower = byKey["basePower"];
            internal static readonly int DepotPower = byKey["depotPower"];
            internal static readonly int BaseCompute = byKey["baseCompute"];
            internal static readonly int DepotCompute = byKey["depotCompute"];
            internal static readonly int TrainPower = byKey["trainPower"];
            internal static readonly int TrainCompute = byKey["trainCompute"];
            internal static readonly int StudyPower = byKey["studyPower"];
            internal static readonly int StudyCompute = byKey["studyCompute"];
            internal static readonly int TowerPower = byKey["towerPower"];
            internal static readonly int SalvagePercent = byKey["salvagePercent"];
            internal static readonly int RenewTicks = byKey["renewTicks"];
            internal static readonly int CoverPerGuard = byKey["coverPerGuard"];
            internal static readonly int SalvageTicks = byKey["salvageTicks"];
            internal static readonly int DeployTicks = byKey["deployTicks"];
            internal static readonly int SpanHP = byKey["spanHP"];
            internal static readonly int CollapseTicks = byKey["collapseTicks"];
            internal static readonly int FsRepairBridge = byKey["fs.repairBridge"];
            internal static readonly int CuRepairBridge = byKey["cu.repairBridge"];
            internal static readonly int FsNewBridge = byKey["fs.newBridge"];
            internal static readonly int CuNewBridge = byKey["cu.newBridge"];
            internal static readonly int FsRepairBridgeTicks = byKey["fs.repairBridgeTicks"];
            internal static readonly int CuRepairBridgeTicks = byKey["cu.repairBridgeTicks"];
            internal static readonly int FsNewBridgeTicks = byKey["fs.newBridgeTicks"];
            internal static readonly int CuNewBridgeTicks = byKey["cu.newBridgeTicks"];
            internal static readonly int EscortGap = byKey["escortGap"];
            internal static readonly int OpticsPercent = byKey["opticsPercent"];
            internal static readonly int ToolsPercent = byKey["toolsPercent"];
            internal static readonly int NetworkPercent = byKey["networkPercent"];
            internal static readonly int Magazine = byKey["magazine"];
            internal static readonly int PackCost = byKey["packCost"];
            internal static readonly int PackTicks = byKey["packTicks"];
            internal static readonly int CapturePercent = byKey["capturePercent"];
            internal static readonly int CaptureTicks = byKey["captureTicks"];
            internal static readonly int RecommissionPercent = byKey["recommissionPercent"];
            internal static readonly int FrontalGuard = byKey["frontalGuard"];
            internal static readonly int FlankExposure = byKey["flankExposure"];
            internal static readonly int CoverGuard = byKey["coverGuard"];
            internal static readonly int HighSight = byKey["highSight"];
            internal static readonly int WeatherTicks = byKey["weatherTicks"];
            internal static readonly int NightSight = byKey["nightSight"];
            internal static readonly int RainSight = byKey["rainSight"];
            internal static readonly int CloseDetect = byKey["closeDetect"];
            internal static readonly int ScanRadius = byKey["scanRadius"];
            internal static readonly int ShotRevealTicks = byKey["shotRevealTicks"];
            internal static readonly int PatchySight = byKey["patchySight"];
            internal static readonly int EngineHearing = byKey["engineHearing"];
            internal static readonly int CutHearing = byKey["cutHearing"];
            internal static readonly int SiteLimit = byKey["siteLimit"];
            internal static readonly int FrontierReserve = byKey["frontierReserve"];
            internal static readonly int JamRadius = byKey["jamRadius"];
            internal static readonly int EdgeDepth = byKey["edgeDepth"];
            internal static readonly int TreeHealth = byKey["treeHealth"];
            internal static readonly int RelayHealth = byKey["relayHealth"];
            internal static readonly int RelaySight = byKey["relaySight"];
            internal static readonly int AiStyle = byKey["aiStyle"];
            internal static readonly int AiMemory = byKey["aiMemory"];
            internal static readonly int WorksEnabled = byKey["worksEnabled"];
            internal static readonly int WorksHP = byKey["worksHP"];
            internal static readonly int WorksSpeed = byKey["worksSpeed"];
            internal static readonly int WorksSeat = byKey["worksSeat"];
            internal static readonly int WorksBuild = byKey["worksBuild"];
            internal static readonly int WorksRecovery = byKey["worksRecovery"];
            internal static readonly int WorksPower = byKey["worksPower"];
            internal static readonly int WorksReserve = byKey["worksReserve"];
            internal static readonly int WorksStock = byKey["worksStock"];
            internal static readonly int WorksPrime = byKey["worksPrime"];
            internal static readonly int WorksRelease = byKey["worksRelease"];
            internal static readonly int WorksBuildPrice = byKey["worksBuildPrice"];
            internal static readonly int OuterLimit = byKey["outerLimit"];
            internal static readonly int FerryCapacity = byKey["ferryCapacity"];
            internal static readonly int FellTicks = byKey["fellTicks"];
            internal static readonly int SkimmerTicks = byKey["skimmerTicks"];
            internal static readonly int SkimmerLoad = byKey["skimmerLoad"];
            internal static readonly int CoastSeams = byKey["coastSeams"];
            internal static readonly int ShoalPairs = byKey["shoalPairs"];
            internal static readonly int CoastAlloy = byKey["coastAlloy"];
            internal static readonly int CoastRare = byKey["coastRare"];
            internal static readonly int ShoalAlloy = byKey["shoalAlloy"];
            internal static readonly int ClinicPower = byKey["clinicPower"];
            internal static readonly int KilnDuty = byKey["kilnDuty"];
            internal static readonly int CanopyRadius = byKey["canopyRadius"];
            internal static readonly int ReactionTicks = byKey["reactionTicks"];

            internal static readonly ProjectFields Doctrine = new("doctrine"), SiegeStudy = new("siege"),
                Fit = new("fit"), Network = new("network");
            internal static readonly int[] Deposits =
            {
                WestHome, WestReserve, WestRare, EastHome, EastReserve, EastRare,
                WestYardAlloy, WestYardRare, EastYardAlloy, EastYardRare,
                WestHome, EastHome, WestHome, EastHome
            };
        }

        private readonly int[] values;
        public int this[int index] => values[index];
        public int StartAlloy => values[Slot.StartAlloy];
        public int StartRare => values[Slot.StartRare];
        public int GatherPercent => values[Slot.GatherPercent];
        public int YieldPercent => values[Slot.YieldPercent];
        public int TrainPercent => values[Slot.TrainPercent];
        public int BuildPercent => values[Slot.BuildPercent];
        public int CostPercent => values[Slot.CostPercent];
        public int DamagePercent => values[Slot.DamagePercent];
        public int HealthPercent => values[Slot.HealthPercent];
        public int SpeedPercent => values[Slot.SpeedPercent];
        internal static int FogIndex => Slot.Fog;
        public bool Fog => values[FogIndex] == 1;
        public int SightPercent => values[Slot.SightPercent];
        public int Capacity => values[Slot.Capacity];
        public int QueueLimit => values[Slot.QueueLimit];
        public int FireRatePercent => values[Slot.FireRatePercent];
        // Read the compiled role bindings, including both sides if the shared
        // Guard gains distinct range settings. Avoid scanning the catalogue
        // for each ray, and bind only after the preset keys are available.
        internal static int MaximumGuardReach => FlightBounds.Reach;
        private static class FlightBounds
        {
            internal static readonly int Reach = Scale(Math.Max(
                settings[custodians.Get(Hull.Patrol, RidgeStat.Range)].Max,
                settings[farShore.Get(Hull.Patrol, RidgeStat.Range)].Max),
                settings[Slot.RangePercent].Max);
        }

        public int RangePercent => values[Slot.RangePercent];
        public int RepairCost => values[Slot.RepairCost];
        public int RepairAmount => values[Slot.RepairAmount];
        public int RepairTicks => values[Slot.RepairTicks];
        public bool Recovery => values[Slot.Recovery] == 1;
        public int StartingWorkers => values[Slot.StartingWorkers];
        public int StartingGuards => values[Slot.StartingGuards];
        public int ThinkTicks => values[Slot.ThinkTicks];
        // Zero keeps home patrol targeting on the planning clock, including
        // when that clock is edited during play. Both start at tick one.
        public int ReactionTicks => values[Slot.ReactionTicks];
        public int PatrolInterval => ReactionTicks == 0 ? ThinkTicks : ReactionTicks;
        internal bool PlanDue(int tick) => (tick - 1) % ThinkTicks == 0;
        internal bool PatrolDue(int tick) => (tick - 1) % PatrolInterval == 0;
        internal bool AIDue(int tick) => PlanDue(tick) || (ReactionTicks != 0 && PatrolDue(tick));
        public int AttackStrength => values[Slot.AttackStrength];
        public bool HeavyYard => values[Slot.HeavyYard] == 1;
        public int Fronts(bool rare) => values[rare ? Slot.RareFronts : Slot.AlloyFronts];
        public int Region(bool rare) => values[rare ? Slot.RareRegion : Slot.AlloyRegion];
        public int Bunks => values[Slot.Bunks];
        public int EvacPercent => values[Slot.EvacPercent];
        public int BasePower => values[Slot.BasePower];
        public int DepotPower => values[Slot.DepotPower];
        public int BaseCompute => values[Slot.BaseCompute];
        public int DepotCompute => values[Slot.DepotCompute];
        public int TrainPower => values[Slot.TrainPower];
        public int TrainCompute => values[Slot.TrainCompute];
        public int StudyPower => values[Slot.StudyPower];
        public int StudyCompute => values[Slot.StudyCompute];
        public int TowerPower => values[Slot.TowerPower];
        public int ClinicPower => values[Slot.ClinicPower];
        public int KilnDuty => values[Slot.KilnDuty];
        public int CanopyRadius => values[Slot.CanopyRadius];
        public int SalvagePercent => values[Slot.SalvagePercent];
        public int RenewTicks => values[Slot.RenewTicks];
        public int CoverPerGuard => values[Slot.CoverPerGuard];
        public int OpticsPercent => values[Slot.OpticsPercent];
        public int ToolsPercent => values[Slot.ToolsPercent];
        public int Magazine => values[Slot.Magazine];
        public int PackCost => values[Slot.PackCost];
        public int PackTicks => values[Slot.PackTicks];
        public int CapturePercent => values[Slot.CapturePercent];
        public int CaptureTicks => values[Slot.CaptureTicks];
        public int RecommissionPercent => values[Slot.RecommissionPercent];
        public int FrontalGuard => values[Slot.FrontalGuard];
        public int FlankExposure => values[Slot.FlankExposure];
        public int CoverGuard => values[Slot.CoverGuard];
        public int HighSight => values[Slot.HighSight];
        public int WeatherTicks => values[Slot.WeatherTicks];
        public int NightSight => values[Slot.NightSight];
        public int RainSight => values[Slot.RainSight];
        public int CloseDetect => values[Slot.CloseDetect];
        public int ScanRadius => values[Slot.ScanRadius];
        public int ShotRevealTicks => values[Slot.ShotRevealTicks];
        public int PatchySight => values[Slot.PatchySight];
        public int EngineHearing => values[Slot.EngineHearing];
        public int CutHearing => values[Slot.CutHearing];
        public int SiteLimit => values[Slot.SiteLimit];
        public int JamRadius => values[Slot.JamRadius];
        public int EdgeDepth => values[Slot.EdgeDepth];
        public int TreeHealth => values[Slot.TreeHealth];
        public int RelayHealth => values[Slot.RelayHealth];
        public int RelaySight => values[Slot.RelaySight];
        public static string Style(int style)=>style switch { 1=>"Pressure", 2=>"Defend", _=>"Balanced" };
        public int AIStyle=> values[Slot.AiStyle];
        public int AIMemory=>values[Slot.AiMemory];
        public int NetworkPercent => values[Slot.NetworkPercent];
        public int EscortGap => values[Slot.EscortGap];
        public int SpanHP => values[Slot.SpanHP];
        public int CollapseTicks => values[Slot.CollapseTicks];
        public int BridgePrice(Side s,bool fresh) => values[fresh
            ? s == Side.Custodians ? Slot.CuNewBridge : Slot.FsNewBridge
            : s == Side.Custodians ? Slot.CuRepairBridge : Slot.FsRepairBridge];
        public int BridgeTicks(Side s,bool fresh) => values[fresh
            ? s == Side.Custodians ? Slot.CuNewBridgeTicks : Slot.FsNewBridgeTicks
            : s == Side.Custodians ? Slot.CuRepairBridgeTicks : Slot.FsRepairBridgeTicks];
        public int DeployTicks => values[Slot.DeployTicks];
        public int SalvageTicks => values[Slot.SalvageTicks];
        public static int MaxWorkQuote=>Math.Max(settings[Slot.WorksSeat].Max,settings[Slot.WorksBuild].Max);
        public static int MaxPriceQuote=>Math.Max(settings[Slot.WorksRecovery].Max,settings[Slot.WorksBuildPrice].Max);
        public bool WorksEnabled => values[Slot.WorksEnabled]!=0;
        public int WorksHP=>values[Slot.WorksHP];
        public int WorksSpeed=>values[Slot.WorksSpeed];
        public int WorksSeat=>values[Slot.WorksSeat];
        public int WorksBuild=>values[Slot.WorksBuild];
        public int WorksRecovery=>values[Slot.WorksRecovery];
        public int WorksPower=>values[Slot.WorksPower];
        public int WorksReserve=>values[Slot.WorksReserve];
        public int WorksStock=>values[Slot.WorksStock];
        public int WorksPrime=>values[Slot.WorksPrime];
        public int WorksRelease=>values[Slot.WorksRelease];
        public int WorksBuildPrice=>values[Slot.WorksBuildPrice];
        public int OuterLimit => values[Slot.OuterLimit];
        public int CoverCount => values[Slot.CoverCount];
        public int RecoveryRate(bool rare) => values[rare ? Slot.RareRecovery : Slot.AlloyRecovery];
        public int Refine(bool rare,int raw,ref int fraction)
        {
            if ((uint)fraction>=100 || raw<0) throw new ArgumentOutOfRangeException();
            long hundredths=checked((long)raw*RecoveryRate(rare)+fraction);
            int credit=checked((int)(hundredths/100));
            fraction=(int)(hundredths%100);
            return credit;
        }
        public int FerryCapacity => values[Slot.FerryCapacity];
        public int FellTicks => values[Slot.FellTicks];
        public int SkimmerTicks => Scale(values[Slot.SkimmerTicks], GatherPercent);
        public int SkimmerLoad => Scale(values[Slot.SkimmerLoad], YieldPercent);
        public int CoastSeams => values[Slot.CoastSeams];
        public int ShoalPairs => values[Slot.ShoalPairs];
        public int CoastAlloy => values[Slot.CoastAlloy];
        public int CoastRare => values[Slot.CoastRare];
        public int ShoalAlloy => values[Slot.ShoalAlloy];
        public bool Progression => values[Slot.Progression] == 1;
        public int DoctrinePercent => values[Slot.DoctrinePercent];
        public int VeteranPercent => values[Slot.VeteranPercent];
        public int VeteranWork => values[Slot.VeteranWork];
        public int VeteranKills => values[Slot.VeteranKills];

        // The two mutually exclusive first studies share the same terms.
        private static ProjectFields Project(int project) => project switch
        {
            1 or 2 => Slot.Doctrine, 3 => Slot.SiegeStudy,
            RidgeAdvance.Optics or RidgeAdvance.Tools => Slot.Fit,
            RidgeAdvance.Network => Slot.Network,
            _ => throw new ArgumentOutOfRangeException(nameof(project))
        };

        public int ProjectAlloy(int project) => values[Project(project).Alloy];
        public int ProjectRare(int project) => values[Project(project).Rare];
        public int ProjectTicks(int project) => values[Project(project).Ticks];
        public int RequiredAlloy(int project) => values[Project(project).RequiredAlloy];
        public int RequiredRare(int project) => values[Project(project).RequiredRare];

        public bool CanTrain(Hull works, Hull kind) => RidgeEconomy.CanTrain(works, kind) &&
            (kind != Hull.Heavy || !HeavyYard || works == Hull.Depot);

        // Only two attackers have counterplay modifiers. Bind targets to
        // catalogue positions once. Every shot reads its own snapshot, so a
        // live rules edit never leaves a stale multiplier on an actor.
        private static class Counters
        {
            private static readonly (int Patrol,int Heavy)[] slots=new (int,int)[RoleCount];

            static Counters()
            {
                for(int i=0;i<slots.Length;i++)
                {
                    var role=(Hull)i;
                    bool mobile=RidgeStats.Mobile(role);
                    slots[i]=(role==Hull.Heavy ? Slot.GuardVsHeavy : mobile ? -1 : Slot.GuardVsBuilding,
                        role==Hull.Patrol ? Slot.HeavyVsGuard : mobile ? -1 : Slot.Siege);
                }
            }

            internal static int Index(Hull attacker,Hull target)
            {
                if((int)target>=slots.Length) throw new ArgumentOutOfRangeException(nameof(target));
                return attacker==Hull.Patrol ? slots[(int)target].Patrol : slots[(int)target].Heavy;
            }
        }

        internal static int SelectCounter(Hull attacker,Hull target,int direct,int special,int structure)
        {
            if(attacker is not (Hull.Patrol or Hull.Heavy)) return direct;
            int index=Counters.Index(attacker,target);
            return index<0 ? direct : index==Slot.Siege || index==Slot.GuardVsBuilding ? structure : special;
        }
        internal RidgeLaunchContext CaptureLaunch(Hull attacker,int damage)
        {
            if(damage<=0) throw new ArgumentOutOfRangeException(nameof(damage));
            if(!RidgeStanding.Armed(attacker)) throw new ArgumentOutOfRangeException(nameof(attacker));
            return new RidgeLaunchContext(attacker,damage,
                Shot(attacker,attacker==Hull.Patrol ? Hull.Heavy : Hull.Patrol,damage),
                Shot(attacker,Hull.Depot,damage));
        }

        // Minimum for a positive strike at a fully protected bearing.
        // Derive it through the same rounding as actual hits.
        public static int PositiveHitFloor() => RidgeImpactResult.Adjust(1,0);

        public int Shot(Hull attacker,Hull target,int damage)
        {
            int index=attacker is Hull.Patrol or Hull.Heavy ? Counters.Index(attacker,target) : -1;
            if(index>=0) return RidgeImpactResult.Adjust(damage,values[index]);
            if(damage<0) throw new ArgumentOutOfRangeException(nameof(damage));
            return damage;
        }

        // Bind the protection, extraction and weather terms once with
        // the validated snapshot. Keep these short tables inline.
        // Sector, current cover, cargo and veteran damage remain live.
        private readonly struct FieldTerms
        {
            // A shared token also certifies every live disclosure rule,
            // including those outside the precomputed weather phases.
            internal readonly object ObservationIdentity;
            internal readonly int Gather,Alloy,Rare;
            private readonly (int Front,int Side,int Rear) exposed,covered;
            private readonly byte rain,night,dawn;

            internal FieldTerms(RidgeConfig rules)
            {
                ObservationIdentity=new object();
                Gather=Scale(rules[Slot.GatherTicks],rules.GatherPercent);
                Alloy=Scale(rules[Slot.AlloyLoad],rules.YieldPercent);
                Rare=Scale(rules[Slot.RareLoad],rules.YieldPercent);
                (int,int,int) Protection(int reduction)
                {
                    int side=100-reduction;
                    return (Math.Max(0,side-rules.FrontalGuard),Math.Max(0,side),
                        Math.Max(0,side+rules.FlankExposure));
                }
                exposed=Protection(0);
                covered=Protection(rules.CoverGuard);
                // The knowledge index refreshes on a change of light. Equal
                // phases must select the same profile even on a sparse cut.
                byte First(int phase)
                {
                    int light=RidgeTactics.PhaseLight(rules,phase);
                    for(byte i=0;i<phase;i++)
                        if(RidgeTactics.PhaseLight(rules,i)==light) return i;
                    return (byte)phase;
                }
                rain=First(1); night=First(2); dawn=First(3);
            }

            internal int SensorPhase(int phase) => phase switch { 1=>rain, 2=>night, 3=>dawn, _=>0 };

            internal int Percent(int sector,bool cover)
            {
                ref readonly var row=ref (cover ? ref covered : ref exposed);
                return sector>0 ? row.Front : sector<0 ? row.Rear : row.Side;
            }
        }
        private readonly FieldTerms fieldTerms;
        internal int ProtectionPercent(int sector,bool covered)=>fieldTerms.Percent(sector,covered);
        internal int SensorPhase(int tick)=>fieldTerms.SensorPhase(RidgeTactics.Phase(this,tick));

        public string Name => Equals(Standard) ? "Standard" : "Custom";
        public int Hash { get; }
        public string Digest => Hash.ToString("X8", CultureInfo.InvariantCulture);

        internal object ObservationIdentity => fieldTerms.ObservationIdentity;

        private RidgeConfig(int[] snapshot,RidgeConfig? source=null,Hull? changed=null,bool movementOnly=false)
        {
            values = snapshot;
            fieldTerms=movementOnly && source!=null ? source.fieldTerms : new FieldTerms(this);
            // A single setting edit or a future quote changes at most one
            // role when the shared multipliers are unchanged. Never link
            // snapshots into a chain or mutate a previous profile.
            if(source!=null && SameMultipliers(source))
            {
                if(changed==null) profiles=source.profiles;
                else
                {
                    profiles=new RoleTerms?[RoleCount];
                    for(int i=0;i<profiles.Length;i++)
                        if(i!=(int)changed.Value) profiles[i]=Volatile.Read(ref source.profiles[i]);
                }
            }
            else profiles=new RoleTerms?[RoleCount];
            if(source!=null) sensors=ReuseSensors(source,changed);
            // Reuse Drill's fingerprint for display and ready acknowledgements.
            // Semantic comparisons also verify every field below.
            ulong h = 14695981039346656037UL;
            void Add(int value) => h = unchecked((h ^ (uint)value) * 1099511628211UL);
            Add(Version);
            foreach (int value in values) Add(value);
            Hash = unchecked((int)(h ^ (h >> 32)));
        }

        public bool Equals(RidgeConfig? other)
        {
            if (ReferenceEquals(this, other)) return true;
            if (other == null || Hash != other.Hash) return false;
            for (int i = 0; i < Count; i++)
                if (values[i] != other.values[i]) return false;
            return true;
        }

        public override bool Equals(object? obj) => Equals(obj as RidgeConfig);
        public override int GetHashCode() => Hash;
        public int[] ToArray() => (int[])values.Clone();

        public static bool TryCreate(int[]? draft, out RidgeConfig result)
        {
            result = Standard;
            if (draft == null || draft.Length != Count) return false;
            var snapshot = (int[])draft.Clone();
            bool standard = true;
            for (int i = 0; i < Count; i++)
            {
                if (!settings[i].Accepts(snapshot[i])) return false;
                if (snapshot[i] != settings[i].Initial) standard = false;
            }
            if (!standard) result = new RidgeConfig(snapshot);
            return true;
        }

        public bool TrySet(int index, int value, out RidgeConfig result)
        {
            result = this;
            if ((uint)index >= Count || !settings[index].Accepts(value)) return false;
            if (value == values[index]) return true;
            var copy = ToArray();
            copy[index] = value;
            // Speed affects later motion. The current cut observes positions,
            // headings and scanner state independently. Rebuild for all other
            // edits, including new rules until their dependencies are known.
            var field=settings[index];
            bool movement=field.Stat==RidgeStat.Speed || index==Slot.SpeedPercent;
            result = new RidgeConfig(copy,this,field.Role,movement);
            return true;
        }

        // Canonical ASCII, safe as a single server launch argument.
        public string Encode()
        {
            var text = new StringBuilder(Version.ToString(CultureInfo.InvariantCulture));
            foreach (int value in values)
                text.Append(',').Append(value.ToString(CultureInfo.InvariantCulture));
            return text.ToString();
        }

        public static bool TryParse(string? text, out RidgeConfig result)
        {
            result = Standard;
            if (text == null || text.Length > 6 * Count + 8) return false;
            string[] parts = text.Split(',');
            if (parts.Length != Count + 1 || !WholeNumber(parts[0], out int version) || version != Version)
                return false;
            var draft = new int[Count];
            for (int i = 0; i < Count; i++)
                if (!WholeNumber(parts[i + 1], out draft[i])) return false;
            return TryCreate(draft, out result);
        }

        private static bool WholeNumber(string number, out int value)
        {
            value = 0;
            if (number.Length == 0 || (number.Length > 1 && number[0] == '0')) return false;
            foreach (char c in number) if (c < '0' || c > '9') return false;
            return int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out value);
        }

        // This named form is for human editing. The helper process, Unity and
        // tests share it without a UnityEngine or reflection serializer dependency.
        public string ExportText()
        {
            var text = new StringBuilder();
            text.AppendLine("# Ridge match rules. Use whole numbers. A switch is 1 for on, 0 for off.");
            text.AppendLine("# Each accepted order locks its fee, training and deployment. Cancel before exit to recover payment.");
            text.AppendLine("# Bridge jobs reserve alloy on dispatch. Stop before arrival for a refund. Assembly and evacuation use their original quotes.");
            text.AppendLine("# outerLimit is the shared field bridge budget for the map. Lower limits preserve paid work, footings and repairs.");
            text.AppendLine($"# siteLimit allows up to {RidgeCapacity.Sites} sites per side. Existing buildings and paid reservations survive a reduction.");
            text.AppendLine("# Each new building must also fit its type limit. Paid crews and site reservations count toward capacity.");
            text.AppendLine($"# Units start at a limit of {RidgeCapacity.InitialMobile} per side. Each match shares up to {RidgeCapacity.Walkers} unit places and {RidgeCapacity.Contacts} total unit and site places across its players.");
            text.AppendLine("# Salvage is the share of a destroyed enemy guard or heavy available for worker recovery.");
            text.AppendLine("# Renewal adds one raw unit per active depleted land deposit per interval. Zero disables it. Shoals never renew.");
            text.AppendLine("# Power is continuous. Compute is simultaneous capacity. A shortage pauses the affected job.");
            text.AppendLine($"# One second is {Duel.Rate} ticks. Ranges are millimetres and speeds are mm/s.");
            text.AppendLine("# Percentages scale the base fields. Higher fire rate shortens the shot interval.");
            text.AppendLine("# Live changes require solo play. Pause is optional. Purchases retain their quoted cost and time.");
            text.AppendLine("# Existing repairs and weapon cooldowns finish under their original rules.");
            text.AppendLine("# Each harvest sets its duration and load when gathering begins. Edits affect later harvests.");
            text.AppendLine("# Workers take only what remains. Cancelling ends the cycle. Cargo in transit stays unchanged.");
            text.AppendLine("# Changing HP preserves the current health fraction. Turning fog off reveals both armies.");
            text.AppendLine("# Both sides start with a lead and HQ plus the chosen workers and guards.");
            text.AppendLine("# Solo AI plans on tick 1 and then every thinkTicks ticks.");
            text.AppendLine("# reactionTicks sets the home patrol response interval from tick 1. Zero follows planning. Automatic fire is unchanged.");
            text.AppendLine("# shotRevealTicks is quoted per discharge. patchySight scales optical range from above patchy crowns.");
            text.AppendLine("# engineHearing and cutHearing set bearing ranges in mm. A bearing alone never identifies a target.");
            text.AppendLine("# Its normal attack threshold counts armed mobiles. Without a heavy it asks for two more.");
            text.AppendLine("# Counterplay applies once on firing. Only completed depots can train heavies when heavyYard is on.");
            text.AppendLine("# With progression on, study one doctrine at a depot, then unlock siege to train heavies.");
            text.AppendLine("# Deliveries qualify a study. Training and building percentages do not affect its cost or duration.");
            text.AppendLine("# A veteran can earn two ranks. Research and experience last for this match only.");
            text.AppendLine("# Home always has alloy. Expansion counts are per bank. A single zone uses 0 surveyed, 1 inland or 2 crossing.");
            text.AppendLine("# Turning a site off releases empty workers. Loads in transit still arrive. Restoring a site never resets mined stock.");
            text.AppendLine("# Home stock is absolute. Expansion and sea amounts are raw bases and weights for a finite additional reserve.");
            text.AppendLine("# frontierReserve is a percentage of each seat's mobile and site allowances at their mean catalogue costs.");
            text.AppendLine("# Costs, limits and deposit edits recalculate that raw reserve less ore already mined. Density only changes availability.");
            text.AppendLine("# Population and queue limits govern new orders. Paid research keeps the original duration and refund.");
            text.AppendLine("# A building limit of 0 shares siteLimit. A positive value adds a per-type cap within that pool.");
            text.AppendLine("# Paid orders, foundations and completed sites count per side. Lower limits block new orders only.");
            text.AppendLine("# Coastal stocks are per site. Skimmer pickups use gather and yield percentages. Felling time is per grove.");
            text.AppendLine("# Recovery pays stock per 100 raw delivered. Each seat carries separate hundredths, including after rate changes.");
            text.AppendLine("# Research counts credited stock. The fee and training gates apply when the order is placed.");
            text.AppendLine("# Heavy ammunition is spent per committed shot. Lower magazines cap remaining rounds. Raising capacity gives no free refill.");
            text.AppendLine("# A worker pays for a repairable wreck once when the new crew can deploy. Stripping the first load forecloses capture.");
            text.AppendLine("# Phase length 0 keeps clear daylight. Day, rain, night and dawn cycle in simulation time. Game end never depends on weather.");
            text.AppendLine($"# Solo aiStyle 0 = {Style(0)}, 1 = {Style(1)}, 2 = {Style(2)}.");
            text.Append("version=").AppendLine(Version.ToString(CultureInfo.InvariantCulture));
            for (int i = 0; i < Count; i++)
            {
                var f = settings[i];
                text.Append("# ").Append(f.Label).Append(f.Suffix)
                    .AppendFormat(CultureInfo.InvariantCulture, " [{0}..{1}] step {2}", f.Min, f.Max, f.Step)
                    .AppendLine(f.Live ? " live" : " setup only");
                text.Append(f.Key).Append('=').AppendLine(values[i].ToString(CultureInfo.InvariantCulture));
            }
            return text.ToString();
        }

        public static bool TryImportText(string? text, out RidgeConfig result, out string error)
        {
            result = Standard;
            if (text == null || text.Length > MaxTextLength)
            {
                error = "Missing or oversized rules file.";
                return false;
            }
            var draft = new int[Count];
            var seen = new bool[Count];
            bool versionSeen = false;
            using var reader = new StringReader(text);
            int lineNumber = 0;
            while (reader.ReadLine() is string raw)
            {
                lineNumber++;
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                int equals = line.IndexOf('=');
                if (equals < 1 || !WholeNumber(line.Substring(equals + 1).Trim(), out int value))
                {
                    error = $"Line {lineNumber} needs a key and a whole number.";
                    return false;
                }
                string key = line.Substring(0, equals).Trim();
                if (key == "version")
                {
                    if (versionSeen || value != Version)
                    {
                        error = $"Line {lineNumber} requires one declaration of rules version {Version}.";
                        return false;
                    }
                    versionSeen = true;
                    continue;
                }
                int index = IndexOf(key);
                if (index < 0 || seen[index])
                {
                    error = $"Unknown or repeated key on line {lineNumber}.";
                    return false;
                }
                draft[index] = value;
                seen[index] = true;
            }
            if (!versionSeen) { error = "Missing rules version."; return false; }
            for (int i = 0; i < Count; i++)
            {
                var field = settings[i];
                if (!seen[i]) { error = $"Missing {field.Key}."; return false; }
                if (!field.Accepts(draft[i]))
                {
                    error = $"{field.Key} requires {field.Min} to {field.Max} in steps of {field.Step}.";
                    return false;
                }
            }
            error = "";
            return TryCreate(draft, out result);
        }

        // Always derive from base values. A zero cost, passive weapon or fixed
        // building remains zero. Positive quantities round to the nearest unit.
        internal static int Scale(int basis, int percent) =>
            checked((int)(((long)basis * percent + 50) / 100));

        // Bind once for all immutable snapshots, including personal and future
        // quotes. A shared role can have a faction-specific speed. A specialist
        // binds all its stats to the owning faction. Holes represent passive stats.
        private sealed class RoleIndex
        {
            private readonly int stride;
            private readonly int[] slots;

            internal RoleIndex(Side faction)
            {
                int roles = 0;
                foreach (var field in settings)
                {
                    if (field.Role is not Hull role) continue;
                    roles = Math.Max(roles, (int)role + 1);
                    stride = Math.Max(stride, (int)field.Stat + 1);
                }
                slots = new int[roles * stride];
                Array.Fill(slots, -1);
                for (int i = 0; i < settings.Length; i++)
                {
                    var field = settings[i];
                    if (field.Role is not Hull role || field.Faction is Side side && side != faction) continue;
                    int slot = (int)role * stride + (int)field.Stat;
                    if (slots[slot] >= 0 || field.Stat == RidgeStat.None)
                        throw new InvalidOperationException($"Invalid role binding for {field.Key}.");
                    slots[slot] = i;
                }
            }

            internal int Get(Hull role, RidgeStat stat)
            {
                int slot = (int)role * stride + (int)stat;
                if (slot < slots.Length) return slots[slot];
                // These queries supply defaults even for an unknown hull.
                if (stat is RidgeStat.Sight or RidgeStat.Rare or RidgeStat.BuildingLimit) return -1;
                throw new ArgumentOutOfRangeException(nameof(role));
            }

            internal ReadOnlySpan<int> Fields(Hull role) => slots.AsSpan((int)role*stride,stride);
        }

        private static readonly RoleIndex custodians = new RoleIndex(Side.Custodians);
        private static readonly RoleIndex farShore = new RoleIndex(Side.FarShore);

        private int BaseStat(Hull kind, RidgeStat stat, Side? side = null)
        {
            side ??= RidgeDesigns.Added(kind) ? RidgeDesigns.Get(kind).Side : Side.Custodians;
            int index = (side == Side.FarShore ? farShore : custodians).Get(kind, stat);
            if (index >= 0) return values[index];
            return stat == RidgeStat.Sight ? RidgeStats.Sight(kind) : 0;
        }

        // Derived only. The original validated values still own serialization,
        // scope, hashes and equality. An unused specialist has no compiled row.
        internal const int RoleCount=(int)RidgeDesigns.Last+1;
        private readonly RoleTerms?[] profiles;

        // The key names a fitting and a weather phase, never a seat or
        // actor. Published slots never change. A clock edit selects a new
        // phase at the legal tick without changing what each phase means.
        private RidgeAdvance.Sensor?[]? sensors;
        private RidgeAdvance.Sensor?[]? ReuseSensors(RidgeConfig source,Hull? changed)
        {
            var prior=Volatile.Read(ref source.sensors);
            if(prior==null || SightPercent!=source.SightPercent || HighSight!=source.HighSight) return null;
            Hull? changedSight=changed is Hull role &&
                BaseStat(role,RidgeStat.Sight)!=source.BaseStat(role,RidgeStat.Sight) ? role : null;
            if(changedSight==null && OpticsPercent==source.OpticsPercent && NetworkPercent==source.NetworkPercent &&
                RainSight==source.RainSight && NightSight==source.NightSight) return prior;
            // Copy only already materialized unaffected rows. A concurrent
            // builder on the old snapshot can safely miss this copy.
            RidgeAdvance.Sensor?[]? next=null;
            for(int i=0;i<prior.Length;i++)
                if(Volatile.Read(ref prior[i]) is { } sensor && sensor.Reusable(source,this,changedSight))
                    (next??=new RidgeAdvance.Sensor?[prior.Length])[i]=sensor;
            return next;
        }

        // An older observation may reach a reader with different rules.
        // A miss must not materialize a private fitting in the new table.
        internal RidgeAdvance.Sensor? BoundSensor(int key)
        {
            var table=Volatile.Read(ref sensors);
            return table==null ? null : Volatile.Read(ref table[key]);
        }

        internal RidgeAdvance.Sensor SensorAt(int key)
        {
            var table=Volatile.Read(ref sensors);
            if(table==null)
            {
                var fresh=new RidgeAdvance.Sensor?[RidgeAdvance.SensorCount];
                table=Interlocked.CompareExchange(ref sensors,fresh,null) ?? fresh;
            }
            ref var slot=ref table[key];
            if(Volatile.Read(ref slot) is { } existing) return existing;
            var row=new RidgeAdvance.Sensor(this,key);
            return Interlocked.CompareExchange(ref slot,row,null) ?? row;
        }

        private bool SameMultipliers(RidgeConfig prior) =>
            DamagePercent==prior.DamagePercent && HealthPercent==prior.HealthPercent &&
            RangePercent==prior.RangePercent && SpeedPercent==prior.SpeedPercent &&
            SightPercent==prior.SightPercent && FireRatePercent==prior.FireRatePercent &&
            CostPercent==prior.CostPercent && TrainPercent==prior.TrainPercent &&
            BuildPercent==prior.BuildPercent && Fog==prior.Fog;

        internal sealed class RoleTerms
        {
            internal readonly int Hits,Damage,Range,Period,Sight,Reach,Price,Rare,Duration,Limit;
            private readonly int custodialSpeed,farSpeed;

            internal RoleTerms(RidgeConfig rules,Hull role)
            {
                int Basis(RidgeStat stat) => rules.BaseStat(role,stat);
                Hits=Scale(Basis(RidgeStat.Health),rules.HealthPercent);
                Damage=Scale(Basis(RidgeStat.Damage),rules.DamagePercent);
                Range=Scale(Basis(RidgeStat.Range),rules.RangePercent);
                Sight=Scale(Basis(RidgeStat.Sight),rules.SightPercent);
                Reach=rules.Fog ? Math.Min(Range,Sight) : Range;
                Period=(Basis(RidgeStat.Period)*100+rules.FireRatePercent/2)/rules.FireRatePercent;
                custodialSpeed=Scale(rules.BaseStat(role,RidgeStat.Speed,Side.Custodians),rules.SpeedPercent);
                farSpeed=Scale(rules.BaseStat(role,RidgeStat.Speed,Side.FarShore),rules.SpeedPercent);
                Price=rules.QuotedCost(role,false);
                Rare=rules.QuotedCost(role,true);
                Duration=Scale(Basis(RidgeStat.Duration),RidgeStats.Mobile(role) ? rules.TrainPercent : rules.BuildPercent);
                Limit=Basis(RidgeStat.BuildingLimit);
            }

            internal int Speed(Side side) => side==Side.FarShore ? farSpeed : custodialSpeed;
        }

        internal RoleTerms Profile(Hull role)
        {
            if((int)role>=RoleCount) throw new ArgumentOutOfRangeException(nameof(role));
            ref var slot=ref profiles[(int)role];
            var ready=Volatile.Read(ref slot);
            if(ready!=null) return ready;
            var compiled=new RoleTerms(this,role);
            return Interlocked.CompareExchange(ref slot,compiled,null) ?? compiled;
        }

        // Both snapshots already passed the catalogue. Copy only the
        // matching role's personal fields and fingerprint the quote once.
        internal RidgeConfig Quote(RidgeConfig future,Side side,Hull role)
        {
            int[]? draft=null;
            foreach(int key in (side==Side.FarShore ? farShore : custodians).Fields(role))
                if(key>=0 && values[key]!=future[key] && RidgeScope.Matches(key,role,side))
                    (draft??=ToArray())[key]=future[key];
            return draft==null ? this : new RidgeConfig(draft,this,role);
        }

        // Keep the explicit host choice even while a smaller shared pool
        // binds it. Raising the pool must not restore a removed type cap.
        public int ConfiguredBuildingLimit(Hull kind) => (int)kind<RoleCount ? Profile(kind).Limit : SharedPool;
        public int BuildingLimit(Hull kind)
        {
            if(!RidgeDesigns.Building(kind)) return 0;
            int cap=ConfiguredBuildingLimit(kind);
            return cap==SharedPool ? SiteLimit : Math.Min(SiteLimit,cap);
        }
        public int Price(Hull kind) => Profile(kind).Price;
        public int RareCost(Hull kind) => (int)kind<RoleCount ? Profile(kind).Rare : 0;
        public int Duration(Hull kind) => Profile(kind).Duration;
        public int GatherTicks => fieldTerms.Gather;
        public int Load(bool rare) => rare ? fieldTerms.Rare : fieldTerms.Alloy;
        private int QuotedCost(Hull kind,bool rare) =>
            Scale(BaseStat(kind,rare ? RidgeStat.Rare : RidgeStat.Alloy),CostPercent);

        public int FrontierReserve => values[Slot.FrontierReserve];

        // Use the prices paid under these rules. Each trainable crew and
        // buildable site contributes once to its category mean. No prescribed
        // army, proportional building quota or hidden map information.
        private int frontierAlloy=-1,frontierRare=-1;
        internal int FrontierBudget(bool rare,int seats)
        {
            if(seats<RidgeCapacity.PairedSeats || seats>RidgeCapacity.Participants)
                throw new ArgumentOutOfRangeException(nameof(seats));
            if(FrontierReserve==0) return 0;
            ref int cache=ref (rare ? ref frontierRare : ref frontierAlloy);
            int perSeat=Volatile.Read(ref cache);
            if(perSeat<0)
            {
                long mobiles=0,sites=0;
                int mobileCount=0,siteCount=0;
                for(int i=0;i<RoleCount;i++)
                {
                    var kind=(Hull)i;
                    if(kind==Hull.Lead) continue;
                    int price=QuotedCost(kind,rare);
                    if(RidgeDesigns.Building(kind)) { sites+=price; siteCount++; }
                    else if(RidgeStats.Mobile(kind)) { mobiles+=price; mobileCount++; }
                }
                checked
                {
                    long estimate=mobiles*Capacity*siteCount+sites*SiteLimit*mobileCount;
                    perSeat=(int)(estimate*FrontierReserve/(100L*siteCount*mobileCount));
                }
                Volatile.Write(ref cache,perSeat);
            }
            return checked(perSeat*seats);
        }

        // Each inland grant, the coastal belt and the shoal network have
        // one weight apiece. A denser survey splits an allocation. Turning a
        // site off never reallocates ore that may already have been mined.
        internal int ExpansionShare(bool rare,int raw,int seats,int locations)
        {
            int weights=rare ? values[Slot.WestRare]+values[Slot.EastRare]+
                values[Slot.WestYardRare]+values[Slot.EastYardRare]+CoastRare :
                values[Slot.WestReserve]+values[Slot.EastReserve]+
                values[Slot.WestYardAlloy]+values[Slot.EastYardAlloy]+CoastAlloy+ShoalAlloy;
            return checked(raw+(int)((long)FrontierBudget(rare,seats)*raw/(weights*locations)));
        }

        // A dated observation can outlive a live edit. Bound it even if
        // one reservoir received the entire largest legal match budget.
        public static int MaxDeposit => DepositBounds.Amount;
        private static class DepositBounds
        {
            internal static readonly int Amount;
            static DepositBounds()
            {
                int price=0,stock=Math.Max(settings[Slot.ShoalAlloy].Max,
                    Math.Max(settings[Slot.CoastAlloy].Max,settings[Slot.CoastRare].Max));
                foreach(int slot in Slot.Deposits) stock=Math.Max(stock,settings[slot].Max);
                foreach(var field in settings)
                    if(field.Stat is RidgeStat.Alloy or RidgeStat.Rare) price=Math.Max(price,field.Max);
                long roster=RidgeCapacity.Contacts;
                long maximum=checked(roster*Scale(price,settings[Slot.CostPercent].Max)*settings[Slot.FrontierReserve].Max/100);
                Amount=checked((int)(stock+maximum));
            }
        }

        public int Deposit(int siteId) => (uint)siteId < Slot.Deposits.Length
            ? values[Slot.Deposits[siteId]] : throw new ArgumentOutOfRangeException(nameof(siteId));

        public int Damage(Hull kind) => Profile(kind).Damage;
        public int Hits(Hull kind) => Profile(kind).Hits;
        public int Speed(Hull kind, Side side) => Profile(kind).Speed(side);
        public int Sight(Hull kind) => (int)kind<RoleCount ? Profile(kind).Sight : Scale(RidgeStats.Sight(kind),SightPercent);
        public int Range(Hull kind) => Profile(kind).Range;
        public int Reach(Hull kind) => Profile(kind).Reach;
        public int Period(Hull kind) => Profile(kind).Period;
    }
}
