#nullable enable
using System;
using System.Collections.Generic;

namespace Crossing
{
    // Millimetres. Source is the authored reference frame, including the working
    // envelope when the mesh folds. Width/Depth/Height are the editable dimensions.
    // Y in the simulation is south. Unity uses Y for height and -Z for south.
    public readonly struct RidgeSize
    {
        public readonly string Key;
        public readonly Side? Faction;
        public readonly Hull? Kind;
        public readonly int SourceWidth, SourceDepth, SourceHeight, Width, Depth, Height;
        public int HalfX => (Width + 1) / 2;
        public int HalfY => (Depth + 1) / 2;
        public float WidthM => Width * .001f;
        public float DepthM => Depth * .001f;
        public float HeightM => Height * .001f;
        public float ScaleX => (float)Width / SourceWidth;
        public float ScaleY => (float)Height / SourceHeight;
        public float ScaleZ => (float)Depth / SourceDepth;
        public bool Unchanged => SourceWidth == Width && SourceDepth == Depth && SourceHeight == Height;

        public RidgeSize(string key, Side? side, Hull? kind, int sourceWidth, int sourceDepth, int sourceHeight,
            int width, int depth, int height)
        {
            if (string.IsNullOrWhiteSpace(key) || side.HasValue != kind.HasValue ||
                sourceWidth <= 0 || sourceDepth <= 0 || sourceHeight <= 0 ||
                width <= 0 || depth <= 0 || height <= 0)
                throw new ArgumentException("A design needs a key and positive physical dimensions.");
            Key = key; Faction = side; Kind = kind;
            SourceWidth = sourceWidth; SourceDepth = sourceDepth; SourceHeight = sourceHeight;
            Width = width; Depth = depth; Height = height;
        }
        public RidgeSize Resized(int width, int depth, int height) =>
            new RidgeSize(Key, Faction, Kind, SourceWidth, SourceDepth, SourceHeight, width, depth, height);
    }

    public static class RidgeScale
    {
        // The last three values of each row are authoritative. Do not bake
        // this ratio into an imported mesh, the next instance would apply it twice.
        // key, faction, role, source width/depth/top, operating width/depth/top
        private static readonly RidgeSize[] Catalogue =
        {
            new RidgeSize("CU-Tower", Side.Custodians, Hull.Tower, 2300, 2300, 3546, 12000, 12000, 16000),
            new RidgeSize("FS-Tower", Side.FarShore, Hull.Tower, 2300, 2300, 3538, 12000, 12000, 10500),
            new RidgeSize("CU-Base", Side.Custodians, Hull.Base, 5300, 3800, 4641, 16000, 12000, 11500),
            new RidgeSize("FS-Base", Side.FarShore, Hull.Base, 5300, 3800, 4633, 16000, 12000, 8500),
            new RidgeSize("CU-Depot", Side.Custodians, Hull.Depot, 5300, 4210, 3625, 11000, 8000, 4650),
            new RidgeSize("FS-Depot", Side.FarShore, Hull.Depot, 5300, 4210, 3625, 11000, 8000, 4650),
            new RidgeSize("CU-Signal", null, null, 2774, 1822, 3376, 2774, 1822, 3376),
            new RidgeSize("FS-Signal", null, null, 2782, 1951, 3368, 2782, 1951, 3368),
            new RidgeSize("HarborEast", null, null, 543, 694, 1703, 543, 694, 1703),
            new RidgeSize("HarborWest", null, null, 543, 694, 1703, 543, 694, 1703),
            new RidgeSize("FreightEast", null, null, 573, 734, 1808, 573, 734, 1808),
            new RidgeSize("FreightWest", null, null, 573, 734, 1808, 573, 734, 1808),
            new RidgeSize("CU-Lead", Side.Custodians, Hull.Lead, 1020, 1339, 1450, 1020, 1339, 1450),
            new RidgeSize("FS-Lead", Side.FarShore, Hull.Lead, 692, 779, 365, 692, 779, 365),
            new RidgeSize("CU-Worker", Side.Custodians, Hull.Worker, 765, 1004, 966, 765, 1004, 966),
            new RidgeSize("FS-Worker", Side.FarShore, Hull.Worker, 779, 1076, 956, 779, 1076, 956),
            new RidgeSize("CU-Scout", Side.Custodians, Hull.Scout, 765, 1004, 1323, 765, 1004, 1040),
            new RidgeSize("FS-Scout", Side.FarShore, Hull.Scout, 779, 1076, 1332, 779, 1076, 1100),
            new RidgeSize("CU-Patrol", Side.Custodians, Hull.Patrol, 765, 1004, 1172, 940, 1300, 1010),
            new RidgeSize("FS-Patrol", Side.FarShore, Hull.Patrol, 1018, 1553, 799, 1020, 1520, 840),
            new RidgeSize("CU-Heavy", Side.Custodians, Hull.Heavy, 839, 1285, 681, 1450, 1860, 1000),
            new RidgeSize("FS-Heavy", Side.FarShore, Hull.Heavy, 1018, 1348, 668, 1520, 1950, 980),
            new RidgeSize("FS-Thimble", Side.FarShore, Hull.Thimble, 1800, 2000, 1628, 1800, 2000, 1628),
            new RidgeSize("CU-Bailiff", Side.Custodians, Hull.Bailiff, 3200, 4100, 2139, 3200, 4100, 2139),
            new RidgeSize("FS-Eccentric", Side.FarShore, Hull.Eccentric, 4100, 4100, 1390, 4100, 4100, 1390),
            new RidgeSize("FS-Shuttle", Side.FarShore, Hull.Shuttle, 2600, 4000, 2471, 2600, 4000, 2471),
            new RidgeSize("CU-Sluice", Side.Custodians, Hull.Sluice, 3400, 6000, 2500, 3400, 6000, 2500),
            new RidgeSize("FS-Sifter", Side.FarShore, Hull.Sifter, 4600, 6200, 2000, 4600, 6200, 2000),
            new RidgeSize("FS-Parasol", Side.FarShore, Hull.Parasol, 3500, 3800, 3623, 3500, 3800, 3623),
            new RidgeSize("CU-Ward", Side.Custodians, Hull.Ward, 4600, 7200, 3147, 4600, 7200, 3147),
            new RidgeSize("CU-Cradle", Side.Custodians, Hull.Cradle, 13000, 9000, 6535, 13000, 9000, 6535),
            new RidgeSize("FS-Mover", Side.FarShore, Hull.Mover, 10000, 15000, 1959, 10000, 15000, 1959),
            new RidgeSize("CU-Procession", Side.Custodians, Hull.Procession, 11000, 36000, 7353, 11000, 36000, 7353),
            new RidgeSize("CU-Hall", Side.Custodians, Hull.Hall, 22000, 16000, 11432, 22000, 16000, 11432),
            new RidgeSize("CU-Clinic", Side.Custodians, Hull.Clinic, 19000, 15000, 7596, 19000, 15000, 7596),
            new RidgeSize("CU-Substation", Side.Custodians, Hull.Substation, 14000, 14000, 12590, 14000, 14000, 12590),
            new RidgeSize("FS-Radiator", Side.FarShore, Hull.Radiator, 12000, 8000, 4913, 12000, 8000, 4913),
            new RidgeSize("FS-Workshop", Side.FarShore, Hull.Workshop, 12000, 8000, 6144, 12000, 8000, 6144),
            new RidgeSize("FS-Crane", Side.FarShore, Hull.Crane, 18000, 16000, 12953, 18000, 16000, 12953),
            new RidgeSize("CU-Dock", Side.Custodians, Hull.Dock, 24000, 30000, 6077, 24000, 30000, 6077),
            new RidgeSize("FS-Dock", Side.FarShore, Hull.Dock, 24000, 30000, 8279, 24000, 30000, 8279),
            new RidgeSize("CU-Skimmer", Side.Custodians, Hull.Skimmer, 4600, 10000, 2762, 4600, 10000, 2762),
            new RidgeSize("FS-Skimmer", Side.FarShore, Hull.Skimmer, 4600, 10000, 1726, 4600, 10000, 1726),
            new RidgeSize("CU-Cutter", Side.Custodians, Hull.Cutter, 4000, 11500, 2280, 4000, 11500, 2280),
            new RidgeSize("FS-Cutter", Side.FarShore, Hull.Cutter, 4000, 11500, 2505, 4000, 11500, 2505),
            new RidgeSize("CU-Ferry", Side.Custodians, Hull.Ferry, 7500, 17000, 4729, 7500, 17000, 4729),
            new RidgeSize("FS-Ferry", Side.FarShore, Hull.Ferry, 7000, 16000, 4729, 7000, 16000, 4729),
            new RidgeSize("CU-District", null, null, 65000, 18000, 12907, 65000, 18000, 12907),
            new RidgeSize("CU-Service", null, null, 26000, 16000, 8359, 26000, 16000, 8359),
            new RidgeSize("CU-Plant", null, null, 32000, 24000, 11038, 32000, 24000, 11038),
            new RidgeSize("FS-Travelling", null, null, 25951, 23259, 12000, 25951, 23259, 12000),
            new RidgeSize("FS-Anchored", null, null, 35000, 35000, 11940, 35000, 35000, 11940),
            new RidgeSize("Dry-Alloy", null, null, 5300, 2200, 1160, 5300, 2200, 1160),
            new RidgeSize("Dry-Rare", null, null, 5300, 2200, 1165, 5300, 2200, 1165),
            new RidgeSize("Wet-Ore", null, null, 8175, 8077, 239, 8175, 8077, 239),
            new RidgeSize("Campus-Ore", null, null, 1420, 1530, 990, 1420, 1530, 990),
            new RidgeSize("Wreck-CU", null, null, 1347, 1209, 552, 1347, 1209, 552),
            new RidgeSize("Wreck-FS", null, null, 1347, 1209, 532, 1347, 1209, 532),
            new RidgeSize("Wreck-Bare", null, null, 1347, 1209, 458, 1347, 1209, 458),
            new RidgeSize("Wreck-cable", null, null, 310, 275, 142, 310, 275, 142),
            new RidgeSize("Handcart", null, null, 1443, 1094, 1453, 1443, 1094, 1453),
            new RidgeSize("Cart-drums", null, null, 1925, 1004, 1318, 1925, 1004, 1318),
            new RidgeSize("Cart-flowers", null, null, 1925, 1004, 1318, 1925, 1004, 1318),
            new RidgeSize("Cart-floats", null, null, 1925, 1004, 963, 1925, 1004, 963),
            new RidgeSize("Forklift", null, null, 1732, 3067, 2113, 1732, 3067, 2113),
            new RidgeSize("Lift-public", null, null, 2240, 2240, 2620, 2240, 2240, 2620),
            new RidgeSize("Lift-east", null, null, 2480, 2480, 3140, 2480, 2480, 3140),
            new RidgeSize("Booth-west", null, null, 3770, 3746, 3453, 3770, 3746, 3453),
            new RidgeSize("MarketRow", null, null, 12500, 5711, 3155, 12500, 5711, 3155),
            new RidgeSize("Canteen", null, null, 4620, 5144, 4636, 4620, 5144, 4636),
            new RidgeSize("Glasshouse", null, null, 4655, 5044, 4056, 4655, 5044, 4056),
            new RidgeSize("Cable-gantry", null, null, 4670, 4190, 6449, 4670, 4190, 6449),
            new RidgeSize("Loft", null, null, 4670, 7303, 8286, 4670, 7303, 8286),
            new RidgeSize("Market", null, null, 18305, 7598, 5920, 18305, 7598, 5920),
            new RidgeSize("Market-with-lift", null, null, 23652, 9766, 8286, 23652, 9766, 8286),
            new RidgeSize("QuayParasol", null, null, 7819, 7768, 6976, 7819, 7768, 6976),
            new RidgeSize("QuayTier", null, null, 12248, 10719, 11382, 12248, 10719, 11382),
            new RidgeSize("QuayUpright", null, null, 8072, 6836, 8875, 8072, 6836, 8875),
            new RidgeSize("Fir", null, null, 2802, 2676, 6000, 2802, 2676, 6000),
            new RidgeSize("FirSlim", null, null, 2223, 2163, 6017, 2223, 2163, 6017),
            new RidgeSize("FirWide", null, null, 2824, 3060, 6010, 2824, 3060, 6010),
            new RidgeSize("Larch", null, null, 2830, 2690, 6018, 2830, 2690, 6018),
            new RidgeSize("LarchSlim", null, null, 2398, 2047, 6054, 2398, 2047, 6054),
            new RidgeSize("LarchWide", null, null, 2640, 3239, 6038, 2640, 3239, 6038),
        };

        public static IReadOnlyList<RidgeSize> All { get; } = Array.AsReadOnly(Catalogue);
        private static readonly Dictionary<string, RidgeSize> Names = new(StringComparer.Ordinal);
        private static readonly RidgeSize[,] Roles = new RidgeSize[2, (int)Hull.Mover + 1];
        static RidgeScale()
        {
            foreach (var size in Catalogue)
            {
                Names.Add(size.Key, size);
                if (size.Kind is Hull hull && size.Faction is Side side)
                {
                    ref var entry = ref Roles[(int)side,(int)hull];
                    if (entry.Width != 0) throw new InvalidOperationException("Duplicate role " + size.Key);
                    entry = size;
                    Sweeps[(int)hull] = Math.Max(Sweeps[(int)hull], Sweep(size));
                }
            }
        }

        public static RidgeSize Get(string key) => Names[key];
        public static RidgeSize DryOre(int type) => Get(RidgeLayout.IsRare(type) ? "Dry-Rare" : "Dry-Alloy");
        public static RidgeSize WetOre => Get("Wet-Ore");

        // Joint excursion beyond the measured travel box. Round the swept
        // diameter outwards in 100 mm steps so each edit also updates traffic.
        public static int Sweep(RidgeSize size)
        {
            int movement = size.Kind switch
            {
                Hull.Worker or Hull.Scout => 120,
                Hull.Patrol => 80,
                Hull.Heavy => 100,
                _ => 0
            };
            long d = (long)size.Width * size.Width + (long)size.Depth * size.Depth;
            return (int)Math.Ceiling((Math.Sqrt(d) * .5 + movement) / 50) * 50;
        }
        private static readonly int[] Sweeps = new int[(int)Hull.Mover + 1];
        public static int Sweep(Hull kind) => Sweeps[(int)kind];
        public static int Wall(Hull kind) => RidgeConvoy.Large(kind) ? RidgeConvoy.Radius(kind) :
            kind == Hull.Lead ? RidgeLayout.Clearance : Math.Max(RidgeLayout.Clearance, Sweep(kind) + 100);
        public static int Service(Hull kind) => Wall(kind) + (RidgeSite.Access - RidgeLayout.Clearance);
        public static int Gap(Hull a, Hull b)
        {
            int minimum = Duel.Gap(a,b);
            if (RidgeStats.Marine(a) || RidgeStats.Marine(b)) return minimum;
            if (RidgeConvoy.Large(a) || RidgeConvoy.Large(b))
                return Math.Max(minimum, Wall(a) + Wall(b));
            if (a == Hull.Lead && b == Hull.Lead) return minimum;
            return Math.Max(minimum, Sweep(a) + Sweep(b) + 100);
        }
        public static RidgeSize For(Side side, Hull kind)
        {
            var size = Roles[(int)side,(int)kind];
            if (size.Width == 0) throw new ArgumentException("Role is unavailable to this faction.");
            return size;
        }

        // Combat and routing can consult the physical role without learning
        // the faction. Shared buildings have identical ground dimensions.
        public static RidgeSize Site(Hull kind)
        {
            var size = Roles[0,(int)kind];
            return size.Width > 0 ? size : Roles[1,(int)kind];
        }
    }
}
