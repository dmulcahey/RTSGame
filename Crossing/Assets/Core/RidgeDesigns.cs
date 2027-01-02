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
        public GuardBrace DamagedBraces;
        public int Target, Left, Total, Charge, Partner, Load, OriginX, OriginY, Destination, Health, Maximum;
        public Hull Payload;
        public bool Deployed, Fitted, Offline, Returning;
        public int SurveyX, SurveyY;

        // This discriminates stored field work. Some orders change posture
        // immediately and do not become a mode on the actor.
        internal readonly bool ValidModeFor(Hull kind) => Mode switch
        {
            FieldOp.None => true,
            FieldOp.Deploy => kind is Hull.Patrol or Hull.Heavy or Hull.Ward or Hull.Parasol,
            FieldOp.Pack => kind is Hull.Mover or Hull.Workshop or Hull.Radiator,
            FieldOp.Recover => kind is Hull.Cradle or Hull.Thimble,
            FieldOp.Evacuate or FieldOp.BridgeKit => kind==Hull.Cradle,
            FieldOp.Treat => kind==Hull.Clinic,
            FieldOp.Repair => kind is Hull.Clinic or Hull.Thimble,
            FieldOp.Dislodge => kind==Hull.Bailiff,
            FieldOp.Transfer => kind is Hull.Sifter or Hull.Thimble,
            FieldOp.Survey => kind==Hull.Thimble,
            FieldOp.Cooling or FieldOp.Cover => kind==Hull.Parasol,
            FieldOp.Sweep => kind==Hull.Eccentric,
            FieldOp.MoveShop or FieldOp.Relocate or FieldOp.Return or FieldOp.Unload => kind==Hull.Mover,
            FieldOp.Service => kind is Hull.Scout or Hull.Worker or Hull.Workshop or Hull.Procession,
            _ => false
        };

        // A Ward remembers its crew replacement count. A Mover retains
        // the detached building's identity. Only own or archive rows use this.
        internal readonly bool ValidOwnedLoad(Hull kind) => Load==0 || Load>0 &&
            (kind==Hull.Ward || kind==Hull.Mover && Payload is (Hull.Workshop or Hull.Radiator) &&
                Health>0 && Health<=Maximum);

        // A scouted posture is public. Routes, cooling budgets, crew IDs,
        // reserved origin, destination and the contents of a job are private.
        public readonly FieldDetail Observed(Hull kind) => new FieldDetail
        {
            Deployed = kind!=Hull.Base && Deployed, Fitted = Fitted, Offline = Offline,
            DamagedBraces = kind==Hull.Patrol ? DamagedBraces : GuardBrace.None,
            Mode = kind == Hull.Base ? FieldOp.None : Mode, Payload = Payload,
            Load = kind==Hull.Mover && Load>0 ? 1 : 0,
            Charge = kind==Hull.Eccentric && Charge>0 ? 1 : 0
        };
    }

    public enum RidgeDesignClass : byte { Mobile, Building }

    // A single catalogue feeds the engine, administration, construction,
    // command surfaces, opponent and presentation. Dimensions are millimetres.
    public readonly struct RidgeDesign
    {
        public readonly Hull Kind;
        public readonly Side Side;
        public readonly string Name;
        public readonly RidgeDesignClass Class;
        public readonly int Width, Depth, Hits, Range, Damage, Period, Speed, Alloy, Rare, Ticks;
        internal RidgeDesign(Hull kind, Side side, string name,
            int hits, int alloy, int ticks, int speed = 0, int rare = 0, RidgeDesignClass type = RidgeDesignClass.Mobile,
            int range = 0, int damage = 0, int period = 0)
        {
            // Catalogue displays use the immutable installed size.
            // Match readers take dimensions from their own survey.
            var size = RidgeScale.Default.Site(kind);
            Kind = kind; Side = side; Name = name; Width = size.Width; Depth = size.Depth;
            Hits = hits; Alloy = alloy; Ticks = ticks; Speed = speed; Rare = rare;
            Class = type; Range = range; Damage = damage; Period = period;
        }
    }

    public static partial class RidgeDesigns
    {
        private const Side CU = Side.Custodians, FS = Side.FarShore;
        public const Hull Last = Hull.Mover;
        // The compiled roles and configuration rows share this installed
        // order. Expose the entries without handing out the backing array.
        public static ReadOnlySpan<RidgeDesign> All => installed;
        private static readonly RidgeDesign[] installed =
        {
            new RidgeDesign(Hull.Hall, CU, "Transit hall", 560, 160, 390, type:RidgeDesignClass.Building),
            new RidgeDesign(Hull.Clinic, CU, "Clinic", 400, 130, 330, type:RidgeDesignClass.Building),
            new RidgeDesign(Hull.Substation, CU, "Substation", 420, 150, 390, type:RidgeDesignClass.Building),
            new RidgeDesign(Hull.Radiator, FS, "Radiator yard", 340, 130, 330, type:RidgeDesignClass.Building),
            new RidgeDesign(Hull.Workshop, FS, "Satellite workshop", 500, 160, 390, type:RidgeDesignClass.Building),
            new RidgeDesign(Hull.Crane, FS, "Freight crane", 420, 150, 390, type:RidgeDesignClass.Building),
            new RidgeDesign(Hull.Sluice, CU, "Sluice", 145, 90, 300, 1000),
            new RidgeDesign(Hull.Cradle, CU, "Cradle", 255, 135, 390, 900),
            new RidgeDesign(Hull.Ward, CU, "Ward", 165, 120, 360, 1200),
            new RidgeDesign(Hull.Bailiff, CU, "Bailiff", 150, 100, 300, 1350),
            new RidgeDesign(Hull.Thimble, FS, "Thimble", 70, 35, 150, 1900),
            new RidgeDesign(Hull.Sifter, FS, "Sifter", 155, 90, 300, 1000),
            new RidgeDesign(Hull.Parasol, FS, "Parasol", 165, 120, 360, 1200),
            new RidgeDesign(Hull.Shuttle, FS, "Shuttle", 125, 105, 300, 1300),
            new RidgeDesign(Hull.Eccentric, FS, "Eccentric", 155, 130, 360, 1350, rare:10, range:8000, damage:5, period:30),
            new RidgeDesign(Hull.Procession, CU, "Procession", 720, 320, 900, 650, rare:30),
            new RidgeDesign(Hull.Mover, FS, "House mover", 620, 300, 840, 750, rare:30)
        };

        public static bool Added(Hull k) => k >= Hull.Hall && k <= Last;
        public static RidgeDesign Get(Hull k) => Added(k) ? installed[(int)k - (int)Hull.Hall] :
            throw new ArgumentOutOfRangeException(nameof(k));
        public static bool Qualifies(Hull k) => k is Hull.Base or Hull.Depot or Hull.Tower;
        public static bool Building(Hull k) => Qualifies(k) || k == Hull.Dock || Added(k) && Get(k).Class==RidgeDesignClass.Building;
        public static bool Supports(Side side, Hull k) => k <= Hull.Ferry || Added(k) && Get(k).Side == side;
        // A single station builds the landmark. Both assembly stations must
        // remain operational while the paid job is in progress.
        public const int LandmarkProducers=2;
        private const string MissingClinic="Power a clinic first.", MissingRadiator="Restore a radiator yard first.";

        internal readonly struct LandmarkSupport
        {
            internal const int Plants=1, Sites=Plants+LandmarkProducers;
            internal readonly Hull Product, Plant, Station;
            internal readonly string PlantReason, StationReason;

            internal LandmarkSupport(Hull product,Hull plant,Hull station,string plantReason,string stationReason)
            {
                Product=product;
                Plant=plant;
                Station=station;
                PlantReason=plantReason;
                StationReason=stationReason;
            }
        }

        private static readonly LandmarkSupport procession=
            new(Hull.Procession,Hull.Clinic,Hull.Substation,MissingClinic,"Complete both substations first.");
        private static readonly LandmarkSupport mover=
            new(Hull.Mover,Hull.Radiator,Hull.Crane,MissingRadiator,"Complete both cranes first.");

        internal static LandmarkSupport? SupportForLandmark(Hull kind) =>
            kind==procession.Product ? procession : kind==mover.Product ? mover : null;
        internal static Hull LandmarkProduct(Hull station) =>
            station==procession.Station ? procession.Product : station==mover.Station ? mover.Product : default;
        public static bool Landmark(Hull k) => SupportForLandmark(k).HasValue;
        public static bool Industrial(Hull k) => k is Hull.Sluice or Hull.Sifter or Hull.Thimble;

        // Specialist menus are a strict subset of the economy's training rights.
        public static bool CanProduce(Hull producer, Hull product) => Added(product) && Roles.CanTrain(producer, product);

        private static bool SpecialistProduct(Hull producer, Hull product) => product switch
        {
            Hull.Sluice => producer == Hull.Depot,
            Hull.Cradle or Hull.Ward or Hull.Bailiff => producer == Hull.Hall,
            Hull.Thimble => producer is Hull.Base or Hull.Depot or Hull.Workshop,
            Hull.Sifter or Hull.Parasol or Hull.Shuttle or Hull.Eccentric => producer is Hull.Workshop or Hull.Depot,
            _ => SupportForLandmark(product) is { } landmark && landmark.Station==producer
        };

        [Flags]
        internal enum Role : byte { Recruit = 1, Armed = 2, Trainer = 4, WorkerProducer = 8, Mobile = 16 }

        // Only installed hull facts. No match settings, faction permission,
        // research or site state may enter this table. The nested initializer
        // reads the finished catalogue without constructing a RidgeConfig.
        internal static class Roles
        {
            private const int Bits = sizeof(uint) * 8, Words = (RidgeConfig.RoleCount + Bits - 1) / Bits;
            private static readonly Role[] roles = new Role[RidgeConfig.RoleCount];
            private static readonly uint[] products = new uint[RidgeConfig.RoleCount * Words];

            static Roles()
            {
                for (int i = 0; i < roles.Length; ++i)
                {
                    var kind = (Hull)i;
                    if (RidgeStats.Damage(kind) > 0) roles[i] |= Role.Armed;
                    if (RidgeStats.Speed(kind) > 0) roles[i] |= Role.Mobile;
                    // Scale construction calls Marine and TurningRadius before
                    // the catalogue is ready. Keep those independent of Roles.
                    bool marine = RidgeStats.Marine(kind);
                    bool specialist = Added(kind);
                    bool recruit = specialist ? !Building(kind) :
                        marine || kind is Hull.Patrol or Hull.Heavy or Hull.Worker or Hull.Scout;
                    if (recruit) roles[i] |= Role.Recruit;
                    else if (!specialist) continue;
                    for (int j = 0; j < roles.Length; ++j)
                    {
                        var producer = (Hull)j;
                        bool offers = specialist ? SpecialistProduct(producer, kind) :
                            marine ? producer == Hull.Dock : producer is Hull.Base or Hull.Depot;
                        if (!offers) continue;
                        products[j * Words + i / Bits] |= 1u << (i % Bits);
                        roles[j] |= Role.Trainer;
                        if (kind == Hull.Worker) roles[j] |= Role.WorkerProducer;
                    }
                }
            }

            internal static bool Has(Hull kind, Role role) =>
                kind <= Last && (roles[(int)kind] & role) != 0;

            // Like Speed, Mobile requires a known hull. Other predicates
            // deliberately return false for unrecognized wire values.
            internal static bool Mobile(Hull k) => k <= Last ? (roles[(int)k] & Role.Mobile) != 0 :
                throw new ArgumentOutOfRangeException(nameof(k));

            internal static bool CanTrain(Hull producer, Hull kind) =>
                producer <= Last && kind <= Last &&
                (products[(int)producer * Words + (int)kind / Bits] & (1u << ((int)kind % Bits))) != 0;
        }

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
