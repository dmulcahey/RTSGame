#nullable enable
using System;

namespace Crossing
{
    // Operate identifies an actor, a specific action and, when needed, a target.
    // Enum values are append-only within the protocol.
    public enum FieldOp : byte
    {
        None, Deploy, Pack, Recover, Evacuate, BridgeKit, Treat, Repair, Dislodge, Transfer,
        Survey, Cooling, Cover, Sweep, MoveShop, Relocate, Return, Unload, Service, StandDown
    }

    public struct FieldDetail
    {
        public FieldOp Mode;
        public int Target, Left, Total, Charge, Partner, Load, OriginX, OriginY, Destination, Health, Maximum;
        public Hull Payload;
        public bool Deployed, Fitted, Offline, Returning;
        public int SurveyX, SurveyY;

        // A scouted posture is public. Routes, cooling budgets, crew IDs,
        // reserved origin, destination and the contents of a job are private.
        public readonly FieldDetail Observed(Hull kind) => new FieldDetail
        {
            Deployed = kind!=Hull.Base && Deployed, Fitted = Fitted, Offline = Offline,
            Mode = kind == Hull.Base ? FieldOp.None : Mode, Payload = Payload,
            Load = kind==Hull.Mover && Load>0 ? 1 : 0,
            Charge = kind==Hull.Eccentric && Charge>0 ? 1 : 0
        };
    }

    // A single catalogue feeds the engine, administration, construction,
    // command surfaces, opponent and presentation. Dimensions are millimetres.
    public readonly struct RidgeDesign
    {
        public readonly Hull Kind;
        public readonly Side Side;
        public readonly string Name;
        public readonly int Width, Depth, Hits, Range, Damage, Period, Speed, Alloy, Rare, Ticks, Limit;
        internal RidgeDesign(Hull kind, Side side, string name, int width, int depth,
            int hits, int alloy, int ticks, int speed = 0, int rare = 0, int limit = 0,
            int range = 0, int damage = 0, int period = 0)
        {
            Kind = kind; Side = side; Name = name; Width = width; Depth = depth;
            Hits = hits; Alloy = alloy; Ticks = ticks; Speed = speed; Rare = rare;
            Limit = limit; Range = range; Damage = damage; Period = period;
        }
    }

    public static partial class RidgeDesigns
    {
        private const Side CU = Side.Custodians, FS = Side.FarShore;
        public const Hull Last = Hull.Mover;
        public static readonly RidgeDesign[] All =
        {
            new RidgeDesign(Hull.Hall, CU, "Transit hall", 22000, 16000, 560, 160, 390, limit:4),
            new RidgeDesign(Hull.Clinic, CU, "Clinic", 19000, 15000, 400, 130, 330, limit:4),
            new RidgeDesign(Hull.Substation, CU, "Substation", 14000, 14000, 420, 150, 390, limit:2),
            new RidgeDesign(Hull.Radiator, FS, "Radiator yard", 12000, 8000, 340, 130, 330, limit:4),
            new RidgeDesign(Hull.Workshop, FS, "Satellite workshop", 12000, 8000, 500, 160, 390, limit:4),
            new RidgeDesign(Hull.Crane, FS, "Freight crane", 18000, 16000, 420, 150, 390, limit:2),
            new RidgeDesign(Hull.Sluice, CU, "Sluice", 3400, 6000, 145, 90, 300, 1000),
            new RidgeDesign(Hull.Cradle, CU, "Cradle", 13000, 9000, 255, 135, 390, 900),
            new RidgeDesign(Hull.Ward, CU, "Ward", 4600, 7200, 165, 120, 360, 1200),
            new RidgeDesign(Hull.Bailiff, CU, "Bailiff", 3200, 4100, 150, 100, 300, 1350),
            new RidgeDesign(Hull.Thimble, FS, "Thimble", 1800, 2000, 70, 35, 150, 1900),
            new RidgeDesign(Hull.Sifter, FS, "Sifter", 4600, 6200, 155, 90, 300, 1000),
            new RidgeDesign(Hull.Parasol, FS, "Parasol", 3500, 3800, 165, 120, 360, 1200),
            new RidgeDesign(Hull.Shuttle, FS, "Shuttle", 2600, 4000, 125, 105, 300, 1300),
            new RidgeDesign(Hull.Eccentric, FS, "Eccentric", 4100, 4100, 155, 130, 360, 1350, rare:10, range:8000, damage:5, period:30),
            new RidgeDesign(Hull.Procession, CU, "Procession", 11000, 36000, 720, 320, 900, 650, rare:30),
            new RidgeDesign(Hull.Mover, FS, "House mover", 10000, 15000, 620, 300, 840, 750, rare:30)
        };

        public static bool Added(Hull k) => k >= Hull.Hall && k <= Last;
        public static RidgeDesign Get(Hull k) => Added(k) ? All[(int)k - (int)Hull.Hall] :
            throw new ArgumentOutOfRangeException(nameof(k));
        public static bool Qualifies(Hull k) => k is Hull.Base or Hull.Depot or Hull.Tower;
        public static bool Building(Hull k) => Qualifies(k) || k == Hull.Dock || Added(k) && Get(k).Limit > 0;
        public static bool Supports(Side side, Hull k) => k <= Hull.Ferry || Added(k) && Get(k).Side == side;
        public static bool Landmark(Hull k) => k is Hull.Procession or Hull.Mover;
        public static bool Industrial(Hull k) => k is Hull.Sluice or Hull.Sifter or Hull.Thimble;
        public static bool CanProduce(Hull producer, Hull product) => product switch
        {
            Hull.Sluice => producer == Hull.Depot,
            Hull.Cradle or Hull.Ward or Hull.Bailiff => producer == Hull.Hall,
            Hull.Thimble => producer is Hull.Base or Hull.Depot or Hull.Workshop,
            Hull.Sifter or Hull.Parasol or Hull.Shuttle or Hull.Eccentric => producer is Hull.Workshop or Hull.Depot,
            Hull.Procession => producer == Hull.Substation,
            Hull.Mover => producer == Hull.Crane,
            _ => false
        };
        public static string Name(Side side, Hull k) => k switch
        {
            Hull.Base => "HQ", Hull.Lead => side == CU ? "April" : "Lintel",
            Hull.Skimmer => side == CU ? "Rill" : "Beachcomb",
            Hull.Cutter => side == CU ? "Cutwater" : "Sundog",
            Hull.Ferry => side == CU ? "Blueway" : "Pilgrim",
            Hull.Patrol => "Guard",
            _ => Added(k) ? Get(k).Name : k.ToString()
        };
    }
}
