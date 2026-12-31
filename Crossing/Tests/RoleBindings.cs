#nullable enable
using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Crossing
{
    public static partial class RidgeTactics
    {
        // Count constructions at the consumer, including accidental direct
        // rebuilds. Only compare deltas on the calling test thread.
        [ThreadStatic] internal static int RangeBuilds;
        static partial void RangeBuilt() => RangeBuilds++;
    }

    public static partial class DuelChecks
    {
        private const int FixedRoleSightMm = 19000;

        internal static void RoleBindings()
        {
            CheckRoleExports();
            SpecialistSettings();
            CheckDerivedRoles();
            CheckProfileReuse();
            CheckSensorProfiles();
            CheckInteractions();
            CheckColdPresets();

            // Validate role bindings independently of the catalogue. A dash (-1)
            // means the actor has no such ability or uses fixed 19 m sight.
            (Hull Kind, int HP, int Hit, int Range, int Period, int CU, int FS, int Price, int Rare, int Time, int Sight, int Cap)[] rows =
            {
                (Hull.Lead,   29, 30, 31, 32, 33, 34, -1, -1, -1, -1,  -1),
                (Hull.Worker, 35, -1, -1, -1, 36, 36, 37, -1, 38, -1,  -1),
                (Hull.Patrol, 39, 40, 41, 42, 43, 43, 49, -1, 50, -1,  -1),
                (Hull.Heavy,  44, 45, 46, 47, 48, 48, 51, 53, 52, -1,  -1),
                (Hull.Base,   54, 55, 56, 57, -1, -1, 58, -1, 59, -1, 184),
                (Hull.Tower,  60, 61, 62, 63, -1, -1, 64, -1, 65, -1, 186),
                (Hull.Depot,  66, -1, -1, -1, -1, -1, 67, -1, 68, -1, 185),
                (Hull.Scout,  82, -1, -1, -1, 83, 83, 84, -1, 85, 86,  -1),
                (Hull.Dock,    188,  -1,  -1,  -1,  -1,  -1, 189, -1, 190,  -1, 187),
                (Hull.Skimmer, 191,  -1,  -1,  -1, 192, 192, 203, -1, 204, 193,  -1),
                (Hull.Cutter,  197, 198, 199, 200, 201, 201, 205, -1, 206, 202,  -1),
                (Hull.Ferry,   194,  -1,  -1,  -1, 195, 195, 207, -1, 208, 196,  -1)
            };
            var stock = RidgeConfig.Standard;
            var bound = new bool[218];
            foreach (var row in rows)
            {
                var role = row.Kind;
                void Check(int index, RidgeStat stat, Func<RidgeConfig, int> read, bool scoped, Side? faction = null)
                {
                    if (index < 0)
                    {
                        Require(read(stock) == (stat == RidgeStat.Sight ? FixedRoleSightMm : 0), $"Unexpected {role} {stat}");
                        return;
                    }
                    bound[index] = true;
                    var field = RidgeConfig.Setting(index);
                    int value = field.Initial == field.Max ? field.Min : field.Max;
                    Require(field.Role == role && field.Stat == stat && field.Faction == faction &&
                        read(stock) == field.Initial && stock.TrySet(index, value, out var changed) && read(changed) == value,
                        $"Wrong binding at {index} ({role} {stat})");
                    Require(RidgeScope.Supported(index) == scoped &&
                        RidgeScope.Renewable(index) == (scoped && role != Hull.Lead), $"Scope at {field.Key}");
                    foreach (var candidate in rows)
                        foreach (var side in new[] { Side.Custodians, Side.FarShore })
                            Require(RidgeScope.Matches(index, candidate.Kind, side) ==
                                (scoped && candidate.Kind == role && (faction == null || side == faction)),
                                $"Wrong {candidate.Kind}/{side} access to {field.Key}");
                }

                Check(row.HP, RidgeStat.Health, c => c.Hits(role), true);
                Check(row.Hit, RidgeStat.Damage, c => c.Damage(role), true);
                Check(row.Range, RidgeStat.Range, c => c.Range(role), true);
                Check(row.Period, RidgeStat.Period, c => c.Period(role), true);
                Check(row.CU, RidgeStat.Speed, c => c.Speed(role, Side.Custodians), true, row.CU == row.FS ? null : Side.Custodians);
                Check(row.FS, RidgeStat.Speed, c => c.Speed(role, Side.FarShore), true, row.CU == row.FS ? null : Side.FarShore);
                Check(row.Price, RidgeStat.Alloy, c => c.Price(role), false);
                Check(row.Rare, RidgeStat.Rare, c => c.RareCost(role), false);
                Check(row.Time, RidgeStat.Duration, c => c.Duration(role), false);
                Check(row.Sight, RidgeStat.Sight, c => c.Sight(role), false);
                Check(row.Cap, RidgeStat.BuildingLimit, c => c.ConfiguredBuildingLimit(role), false);
            }
            for (int i = 0; i < bound.Length; ++i)
            {
                if (bound[i]) continue;
                var field = RidgeConfig.Setting(i);
                Require(field.Role == null && field.Stat == RidgeStat.None && field.Faction == null &&
                    !RidgeScope.Supported(i) && !RidgeScope.Renewable(i), $"Global {field.Key} received a role");
            }
            Require(!RidgeScope.Supported(-1) && !RidgeScope.Renewable(RidgeConfig.Count) &&
                !RidgeScope.Matches(int.MaxValue, Hull.Base, Side.FarShore), "Invalid role field accepted");
            Console.WriteLine("PASS Ridge 144 role fields, both factions, typed scope and current preset fingerprints");
        }

        // Load the same assembly with fresh static fields in this process.
        private static void WithColdRules(string name, Action<System.Reflection.Assembly> test)
        {
            var cold=new System.Runtime.Loader.AssemblyLoadContext(name,isCollectible:true);
            try { test(cold.LoadFromAssemblyPath(typeof(RidgeConfig).Assembly.Location)); }
            finally { cold.Unload(); }
        }

        // A first slot read must not construct presets with partially initialized keys.
        private static void CheckColdPresets()
        {
            WithColdRules("cold rule slots",assembly=>
            {
                var rules=assembly.GetType(typeof(RidgeConfig).FullName!,throwOnError:true)!;
                var fog=rules.GetProperty(nameof(RidgeConfig.FogIndex),
                    System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)!;
                Require((int)fog.GetValue(null)! == GridField("fog"),"Cold fog binding");
                var preset=rules.GetProperty(nameof(RidgeConfig.Standard))!.GetValue(null);
                int ticks=(int)rules.GetProperty(nameof(RidgeConfig.GatherTicks))!.GetValue(preset)!;
                var basis=RidgeConfig.Standard;
                int expected=(basis[GridField("gatherTicks")]*basis[GridField("gatherPercent")]+50)/100;
                Require(ticks==expected,"Cold Standard gathering terms were bound before the slots");
            });

            foreach(string first in new[]{nameof(RidgeStats.Mobile),nameof(RidgeConvoy.Large),nameof(RidgeScale.Gap)})
                WithColdRules(first,assembly=>
                {
                    var probe=assembly.GetType(typeof(DuelChecks).FullName!,throwOnError:true)!
                        .GetMethod(nameof(ColdMovement),System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)!
                        .CreateDelegate<Func<string,int>>();
                    Require(probe(first)==RidgeScale.Gap(Hull.Mover,Hull.Worker),$"Cold {first} movement or clearance");
                });
        }

        // The catalogue reads the default scale. The scale's deferred gap
        // table in turn reads the installed convoy roles.
        private static int ColdMovement(string first)
        {
            bool ready=first switch
            {
                nameof(RidgeStats.Mobile)=>RidgeStats.Mobile(Hull.Mover),
                nameof(RidgeConvoy.Large)=>RidgeConvoy.Large(Hull.Mover),
                nameof(RidgeScale.Gap)=>RidgeScale.Gap(Hull.Mover,Hull.Worker)>0,
                _=>throw new ArgumentException(nameof(first))
            };
            return ready && RidgeStats.Mobile(Hull.Lead) && RidgeConvoy.Large(Hull.Mover)
                ? RidgeScale.Gap(Hull.Mover,Hull.Worker) : -1;
        }

        // Matchup, protection and extraction terms must follow the exact
        // snapshot quoted by Admin. Compare the small cross product here
        // so live battle checks need only exercise representative hits.
        private static void CheckInteractions()
        {
            var roles=Enum.GetValues<Hull>();
            int[] damages={0,1,5,100};
            var fields=new[]{"guardVsHeavy","heavyVsGuard","siege","guardVsBuilding",
                "frontalGuard","flankExposure","coverGuard","gatherPercent","yieldPercent",
                "gatherTicks","alloyLoad","rareLoad"}.Select(GridField).ToArray();
            void Verify(RidgeConfig c)
            {
                int Value(string key)=>c[RidgeConfig.IndexOf(key)];
                int Rounded(int basis,int percent)=>(int)Math.Round((decimal)basis*percent/100,
                    MidpointRounding.AwayFromZero);
                Require(c.GatherTicks==Rounded(Value("gatherTicks"),Value("gatherPercent")) &&
                    c.Load(false)==Rounded(Value("alloyLoad"),Value("yieldPercent")) &&
                    c.Load(true)==Rounded(Value("rareLoad"),Value("yieldPercent")),"Stale extraction terms");
                foreach(var attacker in roles)
                foreach(var target in roles)
                {
                    int pct=(attacker,target) switch
                    {
                        (Hull.Patrol,Hull.Heavy)=>Value("guardVsHeavy"),
                        (Hull.Heavy,Hull.Patrol)=>Value("heavyVsGuard"),
                        (Hull.Patrol,_) when RidgeDesigns.Building(target)=>Value("guardVsBuilding"),
                        (Hull.Heavy,_) when RidgeDesigns.Building(target)=>Value("siege"),
                        _=>100
                    };
                    // Zero damage, sub-point strikes, half steps and
                    // a full percentage unit distinguish all multipliers.
                    foreach(int raw in damages)
                    {
                        int hit=Rounded(raw,pct);
                        if(c.Shot(attacker,target,raw)!=hit)
                            throw new InvalidOperationException($"Shot {attacker} against {target} for {raw} in {c.Digest}");
                    }
                }
                for(int sector=-1;sector<=1;sector++)
                foreach(bool cover in new[]{false,true})
                {
                    int hit=100;
                    if(cover) hit-=Value("coverGuard");
                    if(sector==1) hit-=Value("frontalGuard");
                    if(sector==-1) hit+=Value("flankExposure");
                    Require(c.ProtectionPercent(sector,cover)==Math.Max(0,hit),"Stale directional protection");
                }
            }
            Verify(RidgeConfig.Standard);
            var low=Preset(fields.Select(i=>(i,RidgeConfig.Setting(i).Min)).ToArray());
            Verify(low);
            var rules=low;
            foreach(int i in fields.Concat(fields.Reverse()))
            {
                var setting=RidgeConfig.Setting(i);
                Require(!rules.TrySet(i,setting.Max+1,out var rejected) && ReferenceEquals(rejected,rules),
                    "Rejected interaction edit changed rules");
                int value=rules[i]==setting.Min ? setting.Max : setting.Min;
                Require(rules.TrySet(i,value,out var edited),"Legal interaction edit was rejected");
                Verify(edited);
                rules=edited;
            }
            Require(low.Equals(rules),"Interaction edits did not reverse");
            Verify(low);
        }

        private static void CheckProfileReuse()
        {
            int health=GridField("Worker.hp"),cost=GridField("costPercent");
            var low=Preset((health,RidgeConfig.Setting(health).Min));
            var active=new RidgeConfig.RoleTerms[Enum.GetValues<Side>().Length];
            System.Threading.Tasks.Parallel.For(0,active.Length,i=>active[i]=low.Profile(Hull.Worker));
            var worker=active[0];
            var scout=low.Profile(Hull.Scout);
            Require(active.All(row=>ReferenceEquals(row,worker)),"Concurrent readers split an immutable profile");
            Require(low.TrySet(health,RidgeConfig.Setting(health).Max,out var high) &&
                ReferenceEquals(scout,high.Profile(Hull.Scout)) && !ReferenceEquals(worker,high.Profile(Hull.Worker)) &&
                ReferenceEquals(worker,low.Profile(Hull.Worker)),"One role edit rebuilt or mutated unrelated terms");
            Require(high.TrySet(cost,RidgeConfig.Setting(cost).Max,out var dear) &&
                !ReferenceEquals(scout,dear.Profile(Hull.Scout)) && dear.Price(Hull.Scout)!=high.Price(Hull.Scout),
                "A global multiplier leaked through a cached profile");
            int yieldKey=GridField("yieldPercent");
            Require(high.TrySet(yieldKey,RidgeConfig.Setting(yieldKey).Max,out var stock) &&
                ReferenceEquals(scout,stock.Profile(Hull.Scout)) && ReferenceEquals(high.Profile(Hull.Worker),stock.Profile(Hull.Worker)),
                "An unrelated gather edit invalidated combat and production terms");
        }

        // RoleBindings owns this in-memory check for stale or cross-faction stats.
        // Keep the oracle tied to catalogue semantics when role rules change.
        // An omitted weather, fitting or role dependency can disclose an
        // unseen opponent. Exercise legal snapshot changes with an independent
        // integer oracle, including cases with two separate rounding steps.
        private static void CheckSensorProfiles()
        {
            static int Payload<T>() where T:unmanaged => System.Runtime.CompilerServices.Unsafe.SizeOf<T>();
            Require(Payload<RidgeVision.Source>()==5*sizeof(int) && RidgeAdvance.SensorCount<=ushort.MaxValue,
                "A shroud source grew beyond four integers and a packed flag word");
            static int Percent(int n,int p) =>
                (int)Math.Round(n*p/100m,MidpointRounding.AwayFromZero);
            static void Verify(RidgeConfig c)
            {
                var lights=new[]{100,c.RainSight,c.NightSight,(100+c.NightSight)/2,100};
                var switches=new[]{false,true};
                foreach(var role in Enum.GetValues<Hull>().Append((Hull)RidgeConfig.RoleCount))
                foreach(var side in Enum.GetValues<Side>())
                for(int phase=0;phase<lights.Length;phase++)
                foreach(bool fitted in switches)
                foreach(bool deployed in switches)
                {
                    int gain=role==Hull.Scout ? ((fitted ? 1 : 0)+(deployed ? 1 : 0))*c.OpticsPercent :
                        role==Hull.Depot && fitted && side==Side.FarShore ? c.NetworkPercent : 0;
                    int tick=c.WeatherTicks*phase;
                    int radius=Percent(Percent(c.Sight(role),100+gain),tick==0 ? 100 : lights[phase]);
                    int limit=Percent(radius,100+c.HighSight);
                    var sensor=RidgeAdvance.Observe(c,tick,side,role,fitted ? RidgeAdvance.Optics : 0,fitted,deployed);
                    if(sensor.Radius!=radius || sensor.Range.Limit!=limit || sensor!=c.SensorAt(sensor.Key))
                        throw new InvalidOperationException($"Wrong sensor for {role} {side} at {tick} in {c.Digest}");
                    int first=Array.IndexOf(lights,lights[phase]);
                    if(first!=phase && sensor!=RidgeAdvance.Observe(c,c.WeatherTicks*first,side,role,
                        fitted ? RidgeAdvance.Optics : 0,fitted,deployed))
                        throw new InvalidOperationException("Equal light split a retained sensor across weather phases");
                }
            }
            Verify(RidgeConfig.Standard);
            int scout=GridField("Scout.sightMm"),weather=GridField("weatherTicks");
            var fields=new[]{scout,weather,GridField("sightPercent"),GridField("opticsPercent"),
                GridField("networkPercent"),GridField("highSight"),GridField("rainSight"),GridField("nightSight")};
            var low=Preset(fields.Select(i=>(i,RidgeConfig.Setting(i).Min)).ToArray());
            RidgeAdvance.Sensor Read(RidgeConfig c,Hull role,bool fitted=false,bool deployed=false) =>
                RidgeAdvance.Observe(c,0,Side.FarShore,role,fitted ? RidgeAdvance.Optics : 0,false,deployed);
            int start=RidgeTactics.RangeBuilds;
            var active=Read(low,Hull.Scout,true);
            Require(Read(low,Hull.Scout,false,true)==active && RidgeTactics.RangeBuilds-start==1,
                "Equivalent scout fittings did not share one cold build");
            var worker=Read(low,Hull.Worker);
            var held=new RidgeVision.Source(1,0,0,active);
            Require(held.Range(low).Radius==active.Radius && RidgeTactics.RangeBuilds-start==2,
                "Shroud source rebuilt the live observer bounds");
            Require(low.TrySet(scout,RidgeConfig.Setting(scout).Max,out var edited) &&
                Read(edited,Hull.Scout,true)!=active && Read(edited,Hull.Worker)==worker &&
                Read(low,Hull.Scout,true)==active && RidgeTactics.RangeBuilds-start==3,
                "A sight edit replaced unrelated optics or retained the stale sensor");
            Require(held.Range(edited).Radius==active.Radius && held.Range(low).Radius==active.Radius &&
                RidgeTactics.RangeBuilds-start==4,"A held shroud source borrowed a later fitting");
            int armor=GridField("Worker.hp");
            Require(edited.TrySet(armor,RidgeConfig.Setting(armor).Max,out var tougher) &&
                Read(tougher,Hull.Worker)==worker,"Health invalidated optics");
            var readers=new RidgeAdvance.Sensor[Enum.GetValues<Side>().Length];
            System.Threading.Tasks.Parallel.For(0,readers.Length,i=>readers[i]=Read(edited,Hull.Scout,true,true));
            Require(readers.All(v=>v==readers[0]),"Concurrent readers split an immutable sensor");
            Verify(low);
            var rules=low;
            foreach(int i in fields.Concat(fields.Reverse()))
            {
                var setting=RidgeConfig.Setting(i);
                Require(!rules.TrySet(i,setting.Max+1,out var invalid) && invalid==rules,"Bad sensor edit accepted");
                Require(rules.TrySet(i,rules[i]==setting.Min ? setting.Max : setting.Min,out var next),
                    "Legal sensor edit rejected");
                Verify(next);
                rules=next;
            }
            int warm=RidgeTactics.RangeBuilds;
            Verify(rules);
            Verify(low);
            Require(low.Equals(rules) && warm==RidgeTactics.RangeBuilds,"Reversal changed optics or rebuilt warm rows");
        }

        private static void CheckDerivedRoles()
        {
            var fields = Enumerable.Range(0, RidgeConfig.Count).Select(RidgeConfig.Setting).ToArray();
            var indices = Enumerable.Range(0, fields.Length);
            var bindings = indices.ToLookup(i => fields[i].Role);
            var hulls = Enum.GetValues<Hull>();
            static int Scale(int value, int factor, int divisor = 100) =>
                (int)Math.Round((decimal)value * factor / divisor, MidpointRounding.AwayFromZero);

            void Verify(RidgeConfig c)
            {
                foreach (var role in hulls)
                {
                    int Raw(RidgeStat stat, Side? side = null)
                    {
                        foreach (int i in bindings[role])
                        {
                            var f = fields[i];
                            if (f.Stat == stat && (side == null || f.Faction == null || f.Faction == side)) return c[i];
                        }
                        return stat == RidgeStat.Sight ? FixedRoleSightMm : 0;
                    }
                    int sight = Scale(Raw(RidgeStat.Sight), c.SightPercent);
                    int range = Scale(Raw(RidgeStat.Range), c.RangePercent);
                    int time = bindings[role].Any(i => fields[i].Stat == RidgeStat.Speed) ? c.TrainPercent : c.BuildPercent;
                    Require(c.Speed(role, Side.Custodians) == Scale(Raw(RidgeStat.Speed, Side.Custodians), c.SpeedPercent) &&
                        c.Speed(role, Side.FarShore) == Scale(Raw(RidgeStat.Speed, Side.FarShore), c.SpeedPercent) &&
                        c.Hits(role) == Scale(Raw(RidgeStat.Health), c.HealthPercent) &&
                        c.Damage(role) == Scale(Raw(RidgeStat.Damage), c.DamagePercent) &&
                        c.Period(role) == Scale(Raw(RidgeStat.Period), 100, c.FireRatePercent) &&
                        c.Sight(role) == sight && c.Range(role) == range && c.Reach(role) == (c.Fog ? Math.Min(sight, range) : range),
                        $"Derived movement or combat for {role} in {c.Digest}");
                    int cap=Raw(RidgeStat.BuildingLimit);
                    int bound=bindings[role].Any(i=>fields[i].Stat==RidgeStat.BuildingLimit) ?
                        Math.Min(c.SiteLimit,cap==0 ? c.SiteLimit : cap) : 0;
                    Require(c.Price(role) == Scale(Raw(RidgeStat.Alloy), c.CostPercent) &&
                        c.RareCost(role) == Scale(Raw(RidgeStat.Rare), c.CostPercent) &&
                        c.Duration(role) == Scale(Raw(RidgeStat.Duration), time) &&
                        c.ConfiguredBuildingLimit(role)==cap && c.BuildingLimit(role)==bound, $"Derived production for {role} in {c.Digest}");
                }
            }

            // Keep sight low while toggling fog at maximum range. Reverse each
            // edit and revisit the original snapshots to expose shared mutations.
            var scales = new[] { "costPercent", "trainPercent", "buildPercent", "healthPercent", "damagePercent",
                "speedPercent", "fireRatePercent", "rangePercent", "fog", "sightPercent" }.Select(GridField).ToArray();
            var edits = indices.Where(i => fields[i].Role.HasValue).Concat(scales).ToArray();
            var low = Preset(edits.Select(i => (i, fields[i].Min)).ToArray());
            var current = low;
            Verify(RidgeConfig.Standard);
            Verify(Preset(scales.Select(i => (i, fields[i].Max)).ToArray())); // Odd base periods round up at half ticks.
            Verify(low);
            foreach (int i in edits.Concat(edits.Reverse()))
            {
                int prior = current[i], value = prior == fields[i].Min ? fields[i].Max : fields[i].Min;
                Require(current.TrySet(i, value, out var next) && next[i] == value && current[i] == prior,
                    $"Immutable edit of {fields[i].Key}");
                Verify(next);
                current = next;
            }
            Require(current.Equals(low), "Reversing role edits changed the preset");
            Verify(low);

            // Invalid hulls have three documented defaults. Other reads must reject them.
            var unknown = (Hull)(hulls.Max(h => (int)h) + 1);
            Require(low.BuildingLimit(unknown) == 0 && low.RareCost(unknown) == 0 &&
                low.Sight(unknown) == Scale(FixedRoleSightMm, low.SightPercent), "Invalid role defaults changed");
            foreach (var read in new Func<Hull, int>[] { low.Hits, low.Damage, low.Period, low.Range, low.Reach,
                low.Price, low.Duration, h => low.Speed(h, Side.Custodians), h => low.Speed(h, Side.FarShore) })
            {
                try { read(unknown); }
                catch (ArgumentOutOfRangeException) { continue; }
                Require(false, $"Invalid role accepted by {read.Method.Name}");
            }
        }

        // The packaged catalogue fixes the order, defaults, units and edit scopes.
        // Capacity and survey-space maxima can change independently of the
        // catalogue. Verify those bounds before comparing its fixed metadata.
        private static void CheckRoleExports()
        {
            static string Sha(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
            var table = new StringBuilder("index\tgroup\tkey\tlabel\tvalue\tmin\tmax\tstep\tlive\tunit\n");
            var current = RidgeConfig.Standard.ExportText().Replace("\r\n", "\n");
            for (int i = 0; i < RidgeConfig.Count; i++)
            {
                var f = RidgeConfig.Setting(i);
                string max = f.Max.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (f.Key == "outerLimit")
                {
                    // The v20 reference predates physical survey IDs above the byte range.
                    // Retain the original reference for every other field and export line.
                    const int priorMaximum = 255;
                    Require(f.Max == RidgeMap.MaxPassages && f.Initial == RidgeConfig.InitialFieldPermits &&
                        f.Max > priorMaximum, "Field bridge permits do not follow the survey bound");
                    foreach (int limit in new[] { priorMaximum, priorMaximum + 1, f.Max })
                        Require(RidgeConfig.Standard.TrySet(i, limit, out var rules) &&
                            RidgeConfig.TryParse(rules.Encode(), out var canonical) && canonical.OuterLimit == limit &&
                            RidgeConfig.TryImportText(rules.ExportText(), out var named, out _) && named.Equals(canonical),
                            $"Field bridge permit bound failed to round-trip at {limit}");
                    Require(!RidgeConfig.Standard.TrySet(i, checked(f.Max + 1), out _),
                        "Field bridge permits accepted a value outside the survey bound");
                    string line = FormattableString.Invariant($"# {f.Label} [{f.Min}..{f.Max}] step {f.Step} live\nouterLimit={f.Initial}\n");
                    Require(current.Contains(line, StringComparison.Ordinal), "Field bridge permit export misstates the bound");
                    current = current.Replace(line, line.Replace($"..{max}]", $"..{priorMaximum}]", StringComparison.Ordinal),
                        StringComparison.Ordinal);
                    max = priorMaximum.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
                bool site = f.Key=="siteLimit" || f.Stat==RidgeStat.BuildingLimit;
                if (site || f.Key is "capacity" or "queueLimit")
                {
                    var limit = site ? RidgeCapacity.Sites :
                        f.Key == "capacity" ? RidgeCapacity.Mobile : RidgeCapacity.Queue;
                    int initial=f.Stat==RidgeStat.BuildingLimit ? 0 : site ? RidgeConfig.InitialSites : RidgeCapacity.InitialMobile;
                    Require(f.Max == limit && f.Initial == initial,
                        $"Wrong installed limit for {f.Key}");
                    string start = $"# {f.Label} [{f.Min}..";
                    current = current.Replace(start + max + "]", start + "*]");
                    max = "*";
                }
                table.Append(FormattableString.Invariant(
                    $"{i}\t{f.Group}\t{f.Key}\t{f.Label}\t{f.Initial}\t{f.Min}\t{max}\t{f.Step}\t{f.Live}\t{f.Suffix}\n"));
            }
            string shared = FormattableString.Invariant(
                $"{RidgeCapacity.Walkers} unit places and {RidgeCapacity.Contacts} total unit and site places");
            Require(current.Contains(shared, StringComparison.Ordinal), "Wrong exported shared unit and site allowances");
            current = current.Replace(shared, "* unit places and * total unit and site places", StringComparison.Ordinal)
                .Replace($"siteLimit allows up to {RidgeCapacity.Sites} sites", "siteLimit allows up to * sites");
            var receipt=(Sha(table.ToString()),RidgeConfig.Standard.Digest,Sha(current));
            Require(receipt == ("693AA06D45C11CD59BB8A72F0434E7AB6369A614D88223AA973516248B124842",
                    "1A87CBB6","394F3BA73D6A27F4BB4D85841A348FEA8A0E92DD02EF8C0E8EEDC39372450075"),
                $"Catalog, Standard or exported rules changed {receipt}");
        }
    }
}
