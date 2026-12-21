#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;

namespace Crossing
{
    public enum Side : byte { Custodians, FarShore }
    // Stable map discriminator in Ridge checkpoints and replay fingerprints.
    public enum Arena : byte { Ridge = 2 }
    public enum Maneuver : byte { Commit, Train, March, Concede, Gather, Build, Attack, Rally, Stop, Tune, Pause, Step, Repair, Research, CancelResearch, Stance, Duty, Maintain, Reserve, RallyNode, Shelter, Evacuate, HoldPost, Grid, Recover, CancelJob, Breach, Engineer, Escort, TuneActor, TuneFuture, Face, Signal, Resupply, ClearSite, Found, SiteBridge, PlaceBase, PlaceDepot, PlaceTower, ResumeSite, SiteWorks, FoundHome, PlaceDock, Land,
        PlaceHall, PlaceClinic, PlaceSubstation, PlaceRadiator, PlaceWorkshop, PlaceCrane, Operate }
    public enum Hull : byte { Base, Patrol, Heavy, Lead, Worker, Depot, Tower, Scout, Dock, Skimmer, Cutter, Ferry,
        Hall, Clinic, Substation, Radiator, Workshop, Crane, Sluice, Cradle, Ward, Bailiff,
        Thimble, Sifter, Parasol, Shuttle, Eccentric, Procession, Mover }
    public enum Work : byte { Idle, Move, Gather, Return, Build, Attack, Train, Blocked, Repair, Board, Salvage, Breach, Engineer, Resupply, Commission, Fell, Land }

    [System.Flags]
    public enum OrderFlags : byte
    {
        None = 0, Append = 1, Direct = 2, Exact = 4, Cautious = 8, AttackMove = 16, Reset = 32
    }

    // Map coordinates are metres for the tactical boards and millimetres for Ridge.
    // On Ridge, Unit identifies the selected actor. March and Rally take coordinates,
    // Gather, Attack and Repair take an ID in X. Build takes pad X and hull Y.
    // Train takes hull X, Y is zero for purchase or the chosen crew ID for retraining.
    // PlaceDock and Land take the exact shore anchor. The server alone decides which seat acts.
    public readonly struct Directive
    {
        public readonly Maneuver Action;
        public readonly int Unit, X, Y;
        // Clockwise tenths of a degree around world up. The second point
        // is available to orders with two anchors, such as a span or a drop.
        public readonly int Heading, X2, Y2;
        public readonly OrderFlags Flags;
        public Directive(Maneuver action, int unit = 0, int x = 0, int y = 0,
            int heading = 0, OrderFlags flags = OrderFlags.None, int x2 = 0, int y2 = 0)
        {
            Action = action; Unit = unit; X = x; Y = y;
            Heading = heading; Flags = flags; X2 = x2; Y2 = y2;
        }
    }

    // These rows are private to a seat. They have no independent world position.
    public struct Wreck
    {
        public int Id, X, Y, Amount;
        public Hull Kind;
        public bool Reusable;
    }
    public struct Job
    {
        public int Id, Duration, Alloy, Rare, DeployTicks, DonorId;
        public Hull Kind;
        public bool Returning;
    }

    public struct Resident
    {
        public CrewInfo Crew;
        public int Id, Host, Health, Maximum, Veteran;
        public Hull Kind;
        public bool Leaving;
        public int DeckSlot, Ramp;
    }
    public sealed class Contact
    {
        // Jobs and orders have already been captured for this owner and
        // remain read-only through the entire lifetime of the publication.
        internal Contact Fork() => (Contact)MemberwiseClone();

        public FieldDetail Detail;
        public int Id, Seat, X, Y, Health, Maximum, TargetX, TargetY, FiringAt;
        // These identify a continuous observation in one viewing session.
        // Owners and a local all-seats observer keep identity across ticks.
        public long Sighting;
        public int SeenFrom, SeenAfter;
        // A combat tick may be followed by a pause, loss and reacquisition
        // before delivery. The viewer's serial distinguishes that earlier hit.
        public bool InSighting(in BattleEvent shot) =>
            Sighting == 0 || shot.Tick >= SeenFrom && shot.Serial > SeenAfter;
        public bool SameSighting(Contact? other) => other != null && Id == other.Id &&
            Seat == other.Seat && Kind == other.Kind && Sighting == other.Sighting &&
            SeenFrom == other.SeenFrom && SeenAfter == other.SeenAfter;
        public bool WorldScale;
        // Detached reports retain the immutable dimensions used to create them.
        public RidgeScaleSnapshot Scale { get; internal set; }
        public Contact() : this(RidgeScale.Default) { }
        public Contact(RidgeScaleSnapshot scale) =>
            Scale = scale ?? throw new System.ArgumentNullException(nameof(scale));
        // Derived from the public seat assignment, never a separate wire value.
        public Side? Faction;
        public int Heading, PlannedHeading;
        public byte GridMode;
        public RidgeStudy Lab;
        public OrderFlags Flags;
        public Directive[] Orders = System.Array.Empty<Directive>();
        public Hull Kind;
        public int Pad = -1, NodeId = -1, Cargo, CargoKind, BuildTicks, AttackId = -1, RepairId = -1;
        public int QueueTicks, Queued, RallyX, RallyY, WorkTicks, DeployTicks;
        public Job[] Jobs=System.Array.Empty<Job>();
        public CrewInfo Crew;
        public int Veteran;
        public int QueueTotal, BuildTotal, PaidAlloy, PaidRare;
        // Plans are known to the ordering seat. Only committed foundations
        // take up physical space or acquire a public actor identity.
        public bool Placement;
        public Hull PlannedKind;
        public int PlannedX, PlannedY, FoundationId;
        public Hull Next;
        public FirePolicy Fire;
        public Duty Duty;
        public Standby Standby;
        public Hull Product;
        public int Maintain, RallyNode=-1;
        public bool HasRally;
        public bool RouteHeld;
        public int EscortId, FieldStage;
        // A visible landmark build has an assigned door and a coarse physical
        // stage. The producer's ticket, rates and clock remain owner-only.
        public byte Bay, Fabricated;
        public int Speed, Reach, Damage, Period;
        public RidgeConfig? ActorStats;
        public int Span=-1;
        public int BoardingId, WreckId, Scrap;
        public int Rounds, AmmoPack, ResupplyId, FaceX, FaceY, AimSite=-1;
        public bool Capturing, Concealed, Jamming;
        // A listening scout identifies only a currently visible disruptor.
        public int JammerId;
        public bool HoldPost, BlockedExit, Evacuating;
        public byte GridHeld;
        public Work State;
    }

    // Serial is local to one seat. A hidden shooter is represented by Source = -1
    // and both endpoints at the visible impact, even if visibility changes later.
    // Repairs carry the actual health restored and always identify their worker.
    public struct BattleEvent
    {
        // Reserve for a simultaneous volley from every mobile and structure.
        // Local previews retain a short history. Transport uses a separate bound.
        public const int Limit = RidgeCapacity.Contacts, Lifetime = 60;
        // Reserve one simultaneous volley across the entire installed wire
        // roster. The scale verifier requires room for every active contact.
        public const int Backlog = RidgeCapacity.Wire.Contacts > RidgeCapacity.ObserverFloor
            ? RidgeCapacity.Wire.Contacts : RidgeCapacity.ObserverFloor;
        // A missing prefix is legal only when the complete seat state
        // explicitly retires every omitted cue. Never accept overlap.
        public static bool Follows(int previous, int through, int count, int retired)
        {
            int start = through - count;
            return start == previous || (start > previous && start <= retired);
        }
        public static int HistoryLimit(bool worldScale) => worldScale ? Limit :
            RidgeMap.Players*(RidgeEconomy.Capacity + RidgeConfig.MaxBuildingsPerSide);
        // The recent tail participates in checkpoint fingerprints. A bigger
        // installation must not change a replay of the same match rules.
        // The physical profile pins the starting allowance and site count.
        internal static int SeatWindow(bool worldScale, RidgeConfig rules) => worldScale
            ? RidgeMap.Players * (Math.Max(RidgeCapacity.InitialMobile, rules.Capacity) + RidgeCapacity.Sites)
            : HistoryLimit(false);
        internal static int ObserverWindow(bool worldScale, RidgeConfig rules) =>
            Math.Max(RidgeCapacity.ObserverFloor, SeatWindow(worldScale, rules));

        // Lower admission can shorten the historical tail, but a host reads
        // once per tick. Do not drop the start of an unsent volley or size
        // this viewer's history from an opponent's hidden population.
        internal static void Retain(Queue<BattleEvent> events, BattleEvent item, int window, int reserve)
        {
            while (events.Count >= window && events.Peek().Tick < item.Tick) events.Dequeue();
            if (events.Count >= reserve)
                throw new InvalidOperationException("One tick exceeded the installed event reserve.");
            events.Enqueue(item);
        }

        public int Serial, Tick, Source, Target, X, Y, TX, TY, Damage, Repaired;
        public bool Lethal;
    }

    public sealed class DuelView
    {
        public int Tick, Seat, Winner = -1, Stock, Plan, Rare, KeepAlloy, KeepRare;
        public RidgeConfig Config = RidgeConfig.Default, FutureStats = RidgeConfig.Default;
        public bool Solo, Paused, DeadPosition, DeploymentConflict;
        // Only the local all-seats Watch report has this privilege. A paired
        // client cannot request or receive it over the wire.
        public bool PublicAudience { get; internal set; }
        public bool Reports(Contact actor) => PublicAudience || actor.Seat==Seat;
        public Resident[] Residents=System.Array.Empty<Resident>();
        public CrewInfo[] HonourRoll=System.Array.Empty<CrewInfo>();
        public Job Cancelled;
        public RidgePassage[] Passages=System.Array.Empty<RidgePassage>();
        public Wreck[] Wrecks=System.Array.Empty<Wreck>();
        public int Evacuated, LostCrew;
        public int PowerSupply, PowerUsed, PowerDemand, ComputeSupply, ComputeUsed, ComputeDemand, GridPriority, Salvaged;
        public RidgeMap Layout = RidgeMap.Reference;
        public int AlloyFraction, RareFraction;
        public int HomePad, RivalHomePad = -1;
        public int Doctrine, Research, ResearchSite = -1, ResearchTicks, ResearchTotal, Delivered, DeliveredRare;
        public bool Siege, NetworkReady, NetworkBuilt, NetworkActive;
        public int Fit, StudyPaidAlloy, StudyPaidRare;
        public int ConfigRevision;
        public Side Own, Rival;
        public Arena Map;
        private ContactRows contacts=ContactRows.Empty;
        public Contact[] Units
        {
            get => contacts.Rows;
            set => contacts=value.Length==0 ? ContactRows.Empty : new ContactRows(value);
        }
        // Known home-bank geology permits a scouting or work order. The
        // published survey is a site budget, not a live reading outside sight.
        public ulong ObservedSeams;
        public bool Observed(int id) => (uint)id<Layout.SiteTotal && (ObservedSeams & (1UL<<id))!=0;
        public int[] Remaining = System.Array.Empty<int>();
        public int EventSerial;
        // Suppress transient cues through this serial after sight narrows,
        // a replay cut, or expiration at either end of the live connection.
        public int EffectsThrough;
        public CampusReport HomeWorks, AwayWorks;
        public RidgeFeature[] Features = System.Array.Empty<RidgeFeature>();
        public BattleEvent[] Events = System.Array.Empty<BattleEvent>();

        // WithEvents shares these viewer-filtered rows and their lazy index,
        // even if the first lookup happens after cloning. Replacing the array
        // starts a new membership lifetime, including on a same-tick cut.
        private sealed class ContactRows
        {
            internal static readonly ContactRows Empty=new(System.Array.Empty<Contact>());
            internal readonly Contact[] Rows;
            private ContactIndex? index;
            internal ContactRows(Contact[] rows) => Rows=rows;

            internal Contact? Find(int id)
            {
                if(id<=0 || Rows.Length==0) return null;
                var lookup=Volatile.Read(ref index);
                if(lookup==null)
                {
                    var built=new ContactIndex(Rows);
                    lookup=Interlocked.CompareExchange(ref index,built,null) ?? built;
                }
                int i=lookup.Position(id);
                return i>=0 ? Rows[i] : null;
            }
        }

        private sealed class ContactIndex
        {
            private readonly int first;
            private readonly int[]? slots;
            private readonly Dictionary<int,int>? sparse;

            internal ContactIndex(Contact[] units)
            {
                // Reports have unique positive IDs but no required sort order.
                int last=first=units[0].Id;
                foreach (var unit in units)
                {
                    if (unit.Id<first) first=unit.Id;
                    if (unit.Id>last) last=unit.Id;
                }
                // Use a direct table only when it fits in the space of one
                // (ID, position) pair per contact. Zero denotes a missing ID.
                int span=last-first+1;
                if (span<=2*units.Length)
                {
                    slots=new int[span];
                    for (int i=0;i<units.Length;i++) slots[units[i].Id-first]=i+1;
                }
                else
                {
                    sparse=new Dictionary<int,int>(units.Length);
                    for (int i=0;i<units.Length;i++) sparse.Add(units[i].Id,i);
                }
            }

            internal int Position(int id)
            {
                if (slots==null) return sparse!.TryGetValue(id,out int i) ? i : -1;
                int offset=id-first;
                return (uint)offset<slots.Length ? slots[offset]-1 : -1;
            }
        }

        // Membership includes reported casualties until the casualty pass.
        // Presentation applies its own health policy after this lookup.
        public Contact? ReportedContact(int id) => contacts.Find(id);

        // Check only this report's authorized set, never the simulation roster.
        // A quiet report with no outgoing references needs no membership table.
        // Only while constructing a report. Never change a shared owner
        // row on behalf of one viewer. The ID index points to array slots.
        internal Contact EditContact(int index,bool shared)
        {
            var rows=Units;
            if(shared && Reports(rows[index])) rows[index]=rows[index].Fork();
            return rows[index];
        }

        internal void RedactTargets(bool shared=false)
        {
            bool Missing(int id) => id>=0 && ReportedContact(id)==null;
            for(int i=0;i<Units.Length;i++)
            {
                var c=Units[i];
                bool firing=Missing(c.FiringAt), attack=Missing(c.AttackId), repair=Missing(c.RepairId);
                if(!firing && !attack && !repair) continue;
                c=EditContact(i,shared);
                if(firing) c.FiringAt=-1;
                if(attack) c.AttackId=-1;
                if(!repair) continue;
                c.RepairId=-1;
                c.BoardingId=0;
                c.State=Work.Idle;
                c.WorkTicks=0;
                c.TargetX=c.X;
                c.TargetY=c.Y;
            }
        }

        // Published contact arrays are read-only snapshots. Attach a consumer's
        // unread batch without mutating the frame seen by other readers.
        public DuelView WithEvents(BattleEvent[] events)
        {
            var copy = (DuelView)MemberwiseClone();
            copy.Events = events;
            return copy;
        }
    }
}
