#nullable enable
using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static void RoleBindings()
        {
            CheckRoleExports();
            CheckRoleMigration();

            // Independent positions from the signed v11 catalogue. A dash (-1)
            // means the actor has no such ability or uses fixed 19 m sight.
            (Hull Kind, int HP, int Hit, int Range, int Period, int CU, int FS, int Price, int Rare, int Time, int Sight)[] rows =
            {
                (Hull.Lead,   29, 30, 31, 32, 33, 34, -1, -1, -1, -1),
                (Hull.Worker, 35, -1, -1, -1, 36, 36, 37, -1, 38, -1),
                (Hull.Patrol, 39, 40, 41, 42, 43, 43, 49, -1, 50, -1),
                (Hull.Heavy,  44, 45, 46, 47, 48, 48, 51, 53, 52, -1),
                (Hull.Base,   54, 55, 56, 57, -1, -1, 58, -1, 59, -1),
                (Hull.Tower,  60, 61, 62, 63, -1, -1, 64, -1, 65, -1),
                (Hull.Depot,  66, -1, -1, -1, -1, -1, 67, -1, 68, -1),
                (Hull.Scout,  82, -1, -1, -1, 83, 83, 84, -1, 85, 86)
            };
            var stock = RidgeConfig.Default;
            var bound = new bool[RidgeConfig.Count];
            foreach (var row in rows)
            {
                var role = row.Kind;
                void Check(int index, RidgeStat stat, Func<RidgeConfig, int> read, bool scoped, Side? faction = null)
                {
                    if (index < 0)
                    {
                        Require(read(stock) == (stat == RidgeStat.Sight ? 19000 : 0), $"Unexpected {role} {stat}");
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
            Console.WriteLine("PASS Ridge 45 role fields, both factions, typed scope, signed v11 catalogue and v1-v12 preset fingerprints");
        }

        // Independently reconstruct the signed 183-field fingerprint before
        // migration. That archived identity must never become a v12 ready token.
        private static string SignedV11(int[] values)
        {
            ulong hash = 14695981039346656037UL;
            foreach (int value in values.Take(183).Prepend(11))
                hash = unchecked((hash ^ (uint)value) * 1099511628211UL);
            return unchecked((uint)(hash ^ (hash >> 32))).ToString("X8");
        }

        private static void CheckRoleExports()
        {
            // Original Frontier receipt, then the same rows plus one outer limit.
            static string Sha(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
            var table = new StringBuilder("index\tgroup\tkey\tlabel\tvalue\tmin\tmax\tstep\tlive\tunit\n");
            for (int i = 0; i < RidgeConfig.Count; i++)
            {
                if (i == 183)
                    Require(Sha(table.ToString()) == "6D548335A71808AE5006F0BCA2EBB94349CD4CAE7A036AF418E8D909C7D8DFB8",
                        "The signed v11 catalogue changed");
                var f = RidgeConfig.Setting(i);
                table.Append(FormattableString.Invariant(
                    $"{i}\t{f.Group}\t{f.Key}\t{f.Label}\t{f.Initial}\t{f.Min}\t{f.Max}\t{f.Step}\t{f.Live}\t{f.Suffix}\n"));
            }
            Require(Sha(table.ToString()) == "95A8A8A96835E927C053B9F03318C5DCD113FC845616D0BB0C338874F91BAB20",
                "Ridge setting order, groups, keys, labels, units, limits or setup locks changed");
            var current = RidgeConfig.Default.ExportText().Replace("\r\n", "\n");
            var archived = string.Join("\n", current.Replace("version=12\n", "version=11\n").Split('\n')
                .Where(line => !line.StartsWith("# outerLimit ", StringComparison.Ordinal) &&
                    !line.StartsWith("# Outer bridge limit ", StringComparison.Ordinal) &&
                    !line.StartsWith("outerLimit=", StringComparison.Ordinal)));
            Require(Sha(archived) == "6C97727C8892EAE475BB64F8ED03229B9D575F96D6F2573E0CD1A895FACDD373" &&
                RidgeConfig.TryImportText(archived, out var prior, out _) && SignedV11(prior.ToArray()) == "65021D4B" &&
                prior.OuterLimit == 1 && prior.Digest == "4FF270AB", "The signed v11 default or its migration changed");
            Require(RidgeConfig.Default.Digest == "4FF27ED2" &&
                Sha(current) == "F44A40FA8F2E63289DF34975AEA6695343339B604E1656B2F09EB18F0B3749F6",
                "Standard fingerprint or editable rules changed");
        }

        private static void CheckRoleMigration()
        {
            // Change every supplied field. Each expected digest includes the
            // historical tail defaults after upgrade, including v2 attack strength.
            (int Count, string V11, string Digest)[] versions =
            {
                (10, "8355623E", "FB845613"), (69, "81BE13D6", "F29AE5D9"), (73, "43CB9976", "1210842F"),
                (82, "B3B0D918", "A9861478"), (102, "32682870", "69BDB3EC"), (109, "E57C64AB", "2D2C7C5D"),
                (124, "C87718E7", "1376AB19"), (125, "9B8154E8", "9244F1C7"), (149, "E8394E7C", "B00486AF"),
                (171, "C1C4A691", "7FE5E82A"), (183, "AA4FF099", "5A4EBD10"), (184, "AA4FF099", "5A4EBD10")
            };
            var fields = Enumerable.Range(0, RidgeConfig.Count).Select(RidgeConfig.Setting).ToArray();
            var values = fields.Select(f => f.Initial == f.Max ? f.Min : f.Max).ToArray();
            for (int version = 1; version <= versions.Length; version++)
            {
                var (count, v11, digest) = versions[version - 1];
                string compact = version + "," + string.Join(",", values.Take(count));
                string named = "version=" + version + "\n" + string.Join("\n", Enumerable.Range(0, count)
                    .Reverse().Select(i => fields[i].Key + "=" + values[i]));
                Require(RidgeConfig.TryParse(compact, out var parsed) && SignedV11(parsed.ToArray()) == v11 &&
                    parsed.OuterLimit == 1 && parsed.Digest == digest &&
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
