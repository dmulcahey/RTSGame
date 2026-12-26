#nullable enable
using System;
using System.IO;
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
            CheckRoleMigration();
            SpecialistSettings();
            CheckDerivedRoles();
            CheckProfileReuse();
            CheckSensorProfiles();
            CheckInteractions();
            CheckColdPresets();

            // The signed v11 positions, v13 limits and v14 maritime roles. A dash (-1)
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
            var stock = RidgeConfig.Default;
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
                Check(row.Cap, RidgeStat.BuildingLimit, c => c.BuildingLimit(role), false);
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
            Console.WriteLine("PASS Ridge 144 role fields, both factions, typed scope, v11-v16 catalogues and v1-v16 preset fingerprints");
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
                foreach(string key in new[]{nameof(RidgeConfig.Default),nameof(RidgeConfig.Standard)})
                {
                    var preset=rules.GetProperty(key)!.GetValue(null);
                    int ticks=(int)rules.GetProperty(nameof(RidgeConfig.GatherTicks))!.GetValue(preset)!;
                    var basis=key==nameof(RidgeConfig.Default) ? RidgeConfig.Default : RidgeConfig.Standard;
                    int expected=(basis[GridField("gatherTicks")]*basis[GridField("gatherPercent")]+50)/100;
                    Require(ticks==expected,$"Cold {key} gathering terms were bound before the slots");
                }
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
                    // Zero damage, the one-point floor, half steps and
                    // a full percentage unit distinguish all multipliers.
                    foreach(int raw in damages)
                    {
                        int hit=raw==0 ? 0 : Math.Max(1,Rounded(raw,pct));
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
            Verify(RidgeConfig.Default);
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
            Verify(RidgeConfig.Default);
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
            var fields = Enumerable.Range(0, RidgeConfig.Count).Select(RidgeConfig.WorldSetting).ToArray();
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
                    Require(c.Price(role) == Scale(Raw(RidgeStat.Alloy), c.CostPercent) &&
                        c.RareCost(role) == Scale(Raw(RidgeStat.Rare), c.CostPercent) &&
                        c.Duration(role) == Scale(Raw(RidgeStat.Duration), time) &&
                        c.BuildingLimit(role) == Raw(RidgeStat.BuildingLimit), $"Derived production for {role} in {c.Digest}");
                }
            }

            // Keep sight low while toggling fog at maximum range. Reverse each
            // edit and revisit the original snapshots to expose shared mutations.
            var scales = new[] { "costPercent", "trainPercent", "buildPercent", "healthPercent", "damagePercent",
                "speedPercent", "fireRatePercent", "rangePercent", "fog", "sightPercent" }.Select(GridField).ToArray();
            var edits = indices.Where(i => fields[i].Role.HasValue).Concat(scales).ToArray();
            var low = Preset(edits.Select(i => (i, fields[i].Min)).ToArray());
            var current = low;
            Verify(RidgeConfig.Default);
            Verify(RidgeConfig.Standard);
            Verify(Preset(scales.Select(i => (i, fields[i].Max)).ToArray())); // Odd base periods round up at half ticks.
            Verify(low);
            foreach (int i in edits.Concat(edits.Reverse()))
            {
                int prior = current[i], value = prior == fields[i].Min ? fields[i].Max : fields[i].Min;
                Require(current.TrySet(i, value, true, out var next) && next[i] == value && current[i] == prior,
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

        // Preserve historical identities as independent checks on the unchanged
        // prefix. Only the upgraded config is used for live agreement.
        private static string ArchivedDigest(int[] values, int version, int count)
        {
            ulong hash = 14695981039346656037UL;
            foreach (int value in values.Take(count).Prepend(version))
                hash = unchecked((hash ^ (uint)value) * 1099511628211UL);
            return unchecked((uint)(hash ^ (hash >> 32))).ToString("X8");
        }

        private static void CheckRoleExports()
        {
            // Frontier, outer limit, role-specific allowances and maritime fields.
            static string Sha(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
            var table = new StringBuilder("index\tgroup\tkey\tlabel\tvalue\tmin\tmax\tstep\tlive\tunit\n");
            for (int i = 0; i < RidgeConfig.Count; i++)
            {
                if (i == 183)
                    Require(Sha(table.ToString()) == "6D548335A71808AE5006F0BCA2EBB94349CD4CAE7A036AF418E8D909C7D8DFB8",
                        "The signed v11 catalogue changed");
                if (i == 184)
                    Require(Sha(table.ToString()) == "95A8A8A96835E927C053B9F03318C5DCD113FC845616D0BB0C338874F91BAB20",
                        "The v12 catalogue changed");
                if (i == 187)
                    Require(Sha(table.ToString()) == "1E83F0B6F74BE28415DBFF78A69EDB2A75DEB7450E53DADC48C1BA289A10705D",
                        "The v13 catalogue changed");
                if (i == 218)
                    Require(Sha(table.ToString()) == "F257027E7E00CA3AAEC23EC17888F5152DD1F5F2906B89D24BA0B75FF1B35639",
                        "The v14 catalogue changed");
                if (i == 295)
                    Require(Sha(table.ToString()) == "B6FEF300249D3DC7220301188B9F5F37E26668AC2C32AE6DE53D08E21D78FC7A",
                        "The v15 catalogue changed");
                var f = RidgeConfig.Setting(i);
                table.Append(FormattableString.Invariant(
                    $"{i}\t{f.Group}\t{f.Key}\t{f.Label}\t{f.Initial}\t{f.Min}\t{f.Max}\t{f.Step}\t{f.Live}\t{f.Suffix}\n"));
            }
            Require(Sha(table.ToString()) == "09AA7F11EB9A2CB459D500E1BE171C683E475BFDA1325966275C1B7C7D6058CD",
                "Ridge setting order, groups, keys, labels, units, limits or setup locks changed");
            var current = RidgeConfig.Default.ExportText().Replace("\r\n", "\n");
            Require(RidgeConfig.Default.Digest == "56F0DE88" &&
                Sha(current) == "FAB7B596662DEF8CE172BB6B370FFAD56FF230239BF85C6BB87B18751BB58C55",
                "Standard fingerprint or editable rules changed");
            int patrol = current.IndexOf("# Home patrol reaction ", StringComparison.Ordinal);
            Require(patrol > 0, "Missing home patrol rule");
            var roles = current.Substring(0, patrol).Replace("version=16\n", "version=15\n")
                .Replace("# Solo AI plans on tick", "# Solo AI decides on tick")
                .Replace("# reactionTicks sets the home patrol response interval from tick 1. Zero follows planning. Automatic fire is unchanged.\n", "");
            Require(Sha(roles) == "43961CD8D649552038DFA3AF72BCAE030E047171EE28FDF8620E4BCBB1B27FCC" &&
                RidgeConfig.TryImportText(roles, out var specialist, out _) && ArchivedDigest(specialist.ToArray(), 15, 295) == "F22A0993" &&
                specialist.Equals(RidgeConfig.Default), "The v15 default or its migration changed");
            CheckPresetHistory("Roles", roles.Replace("thinkTicks=60", "thinkTicks=90"), Preset((71, 90)),
                "650938C04D80708061FD5A98B952F01658487C3DAD0E6CAF03F77943E70EFEBD");
            int clinic = roles.IndexOf("# Clinic demand ", StringComparison.Ordinal);
            Require(clinic > 0, "Missing clinic demand in the editable rules");
            var coast = roles.Substring(0, clinic).Replace("version=15\n", "version=14\n");
            Require(Sha(coast) == "523F45CEC1089A51969D2B501152BA37B3FE4AD0505EF62A83C72C6CCC231EAD" &&
                RidgeConfig.TryImportText(coast, out var shore, out _) && ArchivedDigest(shore.ToArray(), 14, 218) == "219A2C6E" &&
                shore.Equals(RidgeConfig.Default), "The v14 default or its migration changed");
            CheckPresetHistory("Coast", coast.Replace("shoalAlloy=8000", "shoalAlloy=7900"), Preset((217, 7900)),
                "33E2E9BA6FDB27FAF0D0A849B3A84645EF7FC0EF882A551504CE35134F274588");
            int dock = coast.IndexOf("# Docks per side ", StringComparison.Ordinal);
            Require(dock > 0, "Missing dock limit in the editable rules");
            var placement = coast.Substring(0, dock).Replace("version=14\n", "version=13\n")
                .Replace("# Renewal adds one raw unit per active depleted land deposit per interval. Zero disables it. Shoals never renew.",
                    "# Renewal adds one raw unit per active depleted deposit per interval. Zero disables it.")
                .Replace("# Coastal stocks are per site. Skimmer pickups use gather and yield percentages. Felling time is per grove.\n", "");
            Require(Sha(placement) == "AFB6B1C53D54A63C973996DB3B24BE5A020AFF95D544F7639FCD75A5E6D3D4BF" &&
                RidgeConfig.TryImportText(placement, out var land, out _) && ArchivedDigest(land.ToArray(), 13, 187) == "EC9A5042" &&
                land.Equals(RidgeConfig.Default), "The v13 default or its migration changed");
            int appended = placement.IndexOf("# HQs per side ", StringComparison.Ordinal);
            Require(appended > 0, "Missing building limits in the editable rules");
            var previous = placement.Substring(0, appended).Replace("version=13\n", "version=12\n")
                .Replace("# Building limits count paid orders, foundations and completed sites per side. Lower limits block new orders only.\n", "");
            Require(Sha(previous) == "F44A40FA8F2E63289DF34975AEA6695343339B604E1656B2F09EB18F0B3749F6" &&
                RidgeConfig.TryImportText(previous, out var permit, out _) && ArchivedDigest(permit.ToArray(), 12, 184) == "4FF27ED2" &&
                permit.Equals(RidgeConfig.Default), "The v12 default or its migration changed");
            var archived = string.Join("\n", previous.Replace("version=12\n", "version=11\n").Split('\n')
                .Where(line => !line.StartsWith("# outerLimit ", StringComparison.Ordinal) &&
                    !line.StartsWith("# Outer bridge limit ", StringComparison.Ordinal) &&
                    !line.StartsWith("outerLimit=", StringComparison.Ordinal)));
            Require(Sha(archived) == "6C97727C8892EAE475BB64F8ED03229B9D575F96D6F2573E0CD1A895FACDD373" &&
                RidgeConfig.TryImportText(archived, out var prior, out _) && ArchivedDigest(prior.ToArray(), 11, 183) == "65021D4B" &&
                prior.OuterLimit == 1 && ArchivedDigest(prior.ToArray(), 12, 184) == "4FF270AB" &&
                ArchivedDigest(prior.ToArray(), 13, 187) == "D6A7C6C9" &&
                ArchivedDigest(prior.ToArray(), 14, 218) == "A7289656",
                "The signed v11 default or its migration changed");
        }

        // A pre-upgrade numbered revision carries its original checksum.
        // Appending a current copy must leave the v14 and v15 files untouched.
        private static void CheckPresetHistory(string name, string draft, RidgeConfig expected, string checksum)
        {
            var root = Directory.CreateTempSubdirectory("RidgePresetHistory-");
            try
            {
                var local = new RidgePresets(root.FullName);
                string path = Path.Combine(root.FullName, "00000001.txt");
                string chosen = Path.Combine(root.FullName, "default.txt");
                string original = $"# SHA256 {checksum}\n# Local revision 00000001\n# Name {name}\n" + draft;
                File.WriteAllText(path, original);
                File.WriteAllText(chosen, draft);
                File.WriteAllText(local.EditablePath, draft);
                Require(local.TryBoot(out var loaded, out _) && loaded.Equals(expected) &&
                    local.TryReadEditable(out var edited, out _) && edited.Equals(expected) &&
                    local.TryRead(1, out _, out var title, out var saved, out _) && title == name &&
                    saved.Equals(expected) && local.TrySave(title, saved, out int slot, out _) && slot == 2 &&
                    local.TryRead(slot, out _, out _, out var copy, out _) && copy.Equals(expected) &&
                    File.ReadAllText(path) == original && File.ReadAllText(chosen) == draft &&
                    File.ReadAllText(local.EditablePath) == draft, $"Personal {name} history changed or failed migration");
            }
            finally { root.Delete(recursive: true); }
        }

        private static void CheckRoleMigration()
        {
            // Change every supplied field. Each expected digest includes the
            // historical tail defaults after upgrade, including v2 attack strength.
            (int Count, string V11, string V12, string V13, string V14, string V15)[] versions =
            {
                (10,  "8355623E", "FB845613", "FAB03D88", "AC60D3BD", "AE258374"),
                (69,  "81BE13D6", "F29AE5D9", "03DEEA15", "201F8EBA", "7A43193D"),
                (73,  "43CB9976", "1210842F", "CA6FD8BF", "27860434", "A07A77F2"),
                (82,  "B3B0D918", "A9861478", "5376677A", "9A0F922A", "EE4490A7"),
                (102, "32682870", "69BDB3EC", "3D4E2B8B", "91931901", "8BE5D45B"),
                (109, "E57C64AB", "2D2C7C5D", "E1BFDA4E", "FC025A87", "F8BDD9E6"),
                (124, "C87718E7", "1376AB19", "45C75013", "34B16CD8", "0D23ED81"),
                (125, "9B8154E8", "9244F1C7", "53E142FE", "F45E7B7D", "1E983B09"),
                (149, "E8394E7C", "B00486AF", "AC3D83C7", "2BD4076B", "FE263AE0"),
                (171, "C1C4A691", "7FE5E82A", "700D344A", "F9192BC6", "EACCB559"),
                (183, "AA4FF099", "5A4EBD10", "E27C65BA", "F87C1B0C", "CE34DFCB"),
                (184, "AA4FF099", "5A4EBD10", "E27C65BA", "F87C1B0C", "CE34DFCB"),
                (187, "AA4FF099", "5A4EBD10", "A649C9B8", "445D5745", "3E3865AF"),
                (218, "AA4FF099", "5A4EBD10", "A649C9B8", "6FD8619B", "04316283"),
                (295, "AA4FF099", "5A4EBD10", "A649C9B8", "6FD8619B", "0DBAB0F7"),
                (296, "AA4FF099", "5A4EBD10", "A649C9B8", "6FD8619B", "0DBAB0F7")
            };
            var fields = Enumerable.Range(0, RidgeConfig.Count).Select(RidgeConfig.Setting).ToArray();
            var values = fields.Select(f => f.Initial == f.Max ? f.Min : f.Max).ToArray();
            for (int version = 1; version <= versions.Length; version++)
            {
                var (count, v11, v12, v13, v14, v15) = versions[version - 1];
                string compact = version + "," + string.Join(",", values.Take(count));
                string named = "version=" + version + "\n" + string.Join("\n", Enumerable.Range(0, count)
                    .Reverse().Select(i => fields[i].Key + "=" + values[i]));
                Require(RidgeConfig.TryParse(compact, out var parsed) && ArchivedDigest(parsed.ToArray(), 11, 183) == v11 &&
                    ArchivedDigest(parsed.ToArray(), 12, 184) == v12 &&
                    ArchivedDigest(parsed.ToArray(), 13, 187) == v13 &&
                    ArchivedDigest(parsed.ToArray(), 14, 218) == v14 &&
                    ArchivedDigest(parsed.ToArray(), 15, 295) == v15 && parsed.OuterLimit == 1 &&
                    (version < 16 ? parsed.ReactionTicks == 0 : parsed.ReactionTicks == 300 && parsed.Digest == "D7A491A1") &&
                    !RidgeConfig.TryParse(compact + ",1", out _) &&
                    !RidgeConfig.TryParse(compact.Substring(0, compact.LastIndexOf(',')), out _),
                    $"Compact preset v{version} migration or length");
                bool imported = RidgeConfig.TryImportText(named, out var reordered, out _);
                Require(version == 1 ? !imported : imported && reordered.Equals(parsed),
                    $"Named preset v{version} migration");
            }
        }
    }
}
