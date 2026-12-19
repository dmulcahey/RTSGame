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
            new RidgeDesign(Hull.Hall, CU, "Transit hall", RidgeScale.Site(Hull.Hall).Width, RidgeScale.Site(Hull.Hall).Depth, 560, 160, 390, limit:4),
            new RidgeDesign(Hull.Clinic, CU, "Clinic", RidgeScale.Site(Hull.Clinic).Width, RidgeScale.Site(Hull.Clinic).Depth, 400, 130, 330, limit:4),
            new RidgeDesign(Hull.Substation, CU, "Substation", RidgeScale.Site(Hull.Substation).Width, RidgeScale.Site(Hull.Substation).Depth, 420, 150, 390, limit:2),
            new RidgeDesign(Hull.Radiator, FS, "Radiator yard", RidgeScale.Site(Hull.Radiator).Width, RidgeScale.Site(Hull.Radiator).Depth, 340, 130, 330, limit:4),
            new RidgeDesign(Hull.Workshop, FS, "Satellite workshop", RidgeScale.Site(Hull.Workshop).Width, RidgeScale.Site(Hull.Workshop).Depth, 500, 160, 390, limit:4),
            new RidgeDesign(Hull.Crane, FS, "Freight crane", RidgeScale.Site(Hull.Crane).Width, RidgeScale.Site(Hull.Crane).Depth, 420, 150, 390, limit:2),
            new RidgeDesign(Hull.Sluice, CU, "Sluice", RidgeScale.Site(Hull.Sluice).Width, RidgeScale.Site(Hull.Sluice).Depth, 145, 90, 300, 1000),
            new RidgeDesign(Hull.Cradle, CU, "Cradle", RidgeScale.Site(Hull.Cradle).Width, RidgeScale.Site(Hull.Cradle).Depth, 255, 135, 390, 900),
            new RidgeDesign(Hull.Ward, CU, "Ward", RidgeScale.Site(Hull.Ward).Width, RidgeScale.Site(Hull.Ward).Depth, 165, 120, 360, 1200),
            new RidgeDesign(Hull.Bailiff, CU, "Bailiff", RidgeScale.Site(Hull.Bailiff).Width, RidgeScale.Site(Hull.Bailiff).Depth, 150, 100, 300, 1350),
            new RidgeDesign(Hull.Thimble, FS, "Thimble", RidgeScale.Site(Hull.Thimble).Width, RidgeScale.Site(Hull.Thimble).Depth, 70, 35, 150, 1900),
            new RidgeDesign(Hull.Sifter, FS, "Sifter", RidgeScale.Site(Hull.Sifter).Width, RidgeScale.Site(Hull.Sifter).Depth, 155, 90, 300, 1000),
            new RidgeDesign(Hull.Parasol, FS, "Parasol", RidgeScale.Site(Hull.Parasol).Width, RidgeScale.Site(Hull.Parasol).Depth, 165, 120, 360, 1200),
            new RidgeDesign(Hull.Shuttle, FS, "Shuttle", RidgeScale.Site(Hull.Shuttle).Width, RidgeScale.Site(Hull.Shuttle).Depth, 125, 105, 300, 1300),
            new RidgeDesign(Hull.Eccentric, FS, "Eccentric", RidgeScale.Site(Hull.Eccentric).Width, RidgeScale.Site(Hull.Eccentric).Depth, 155, 130, 360, 1350, rare:10, range:8000, damage:5, period:30),
            new RidgeDesign(Hull.Procession, CU, "Procession", RidgeScale.Site(Hull.Procession).Width, RidgeScale.Site(Hull.Procession).Depth, 720, 320, 900, 650, rare:30),
            new RidgeDesign(Hull.Mover, FS, "House mover", RidgeScale.Site(Hull.Mover).Width, RidgeScale.Site(Hull.Mover).Depth, 620, 300, 840, 750, rare:30)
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
            Hull.Procession or Hull.Mover => RidgeFabrication.Product(producer) == product,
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
