#nullable enable
using System;
using System.Buffers;

namespace Crossing
{
    // Match-local lifetime on disk and on the link. Dense rows and the
    // allocator's slot generations are meaningful only to their current owner.
    internal readonly struct ActorId
    {
        private readonly int value;
        private ActorId(int id) => value=id;
        internal int Value => value>0 ? value : throw new InvalidOperationException("Missing actor.");
        internal static bool TryCreate(int id,int limit,out ActorId actor)
        {
            actor=id>0 && id<=limit ? new ActorId(id) : default;
            return actor.value!=0;
        }
    }

    // Simulation limits of one current match, independent of a lower match
    // rule. A paid ticket occupies its crew slot until exit or cancellation.
    public static class RidgeCapacity
    {
        // The paired physical envelope is shared across the actual seats.
        // It reserves counts, never a prescribed mix of units and buildings.
        public const int PairedSeats = 2, Participants = 8;
        public const int InitialMobile = RidgeCapacityData.InitialMobile;
        public const int ObserverFloor = RidgeCapacityData.ObserverFloor;
        public const int Mobile = RidgeCapacityData.Mobile, Queue = Mobile, Sites = RidgeCapacityData.Sites;
        public const int Contacts = RidgeCapacity.PairedSeats * (Mobile + Sites);
        public const int Walkers = RidgeCapacity.PairedSeats * Mobile;
        // Simultaneous volley history retained per owner in paired matches.
        // Keep these simulation invariants independent of an editable opening
        // policy. Changing them changes the physical replay contract.
        internal const int PairedMobileFloor = 128, PairedSiteFloor = 64;
        // Actor IDs are monotone within a match, interleaved by creator only
        // in a paired game. An issued ID never returns to the pool on death,
        // relocation, capture or reuse of the dense actor slot. Its ordinal
        // is the persistent lifetime, not the allocator's private slot epoch.
        internal static int LastId(int streams) => streams is 1 or PairedSeats ?
            int.MaxValue-streams : throw new ArgumentOutOfRangeException(nameof(streams));
        internal static bool Issued(int id,ReadOnlySpan<int> next) =>
            ActorId.TryCreate(id,LastId(next.Length),out var actor) &&
            actor.Value<next[(actor.Value-1)%next.Length];
        public const int Outer = RidgeMap.MaxPassages;

        public readonly struct SiteLimits
        {
            public readonly int Live, IdLimit;
            public SiteLimits(RidgeMap map,int seats,bool paired)
            {
                if(seats<PairedSeats || seats>Participants || paired && seats!=PairedSeats)
                    throw new ArgumentOutOfRangeException(nameof(seats));
                // One row per unresolved lifetime, in addition to the live
                // roster. No authority or reader may evict an observation to
                // fit a presentation buffer or reveal a hidden casualty.
                Live=checked(seats*map.Scale.Profile.Sites);
                IdLimit=LastId(paired ? PairedSeats : 1);
            }

            public bool Fits(int live,int stale) =>
                IdLimit>0 && (uint)live<=Live && stale>=0 && checked((long)live+stale)<=IdLimit;

            // Available bytes are local to the reader. An advertised count
            // is never permission to allocate, disclose or retire a record.
            public bool FitsReader(int live,int stale,long available,int rowBytes) =>
                Fits(live,stale) && rowBytes>0 && checked((long)stale*rowBytes)<=available;
        }

        // Each participant has independent ceilings for crew, sites and the
        // sum of both. Old claims survive a reduction of the match policy.
        // The player projection independently has to fit these claims.
        public static int CombinedPerSeat(int count,RidgeCapacityProfile profile)
        {
            if(count<PairedSeats || count>Participants) throw new ArgumentOutOfRangeException(nameof(count));
            int total=Math.Min(Math.Min(profile.Contacts,Contacts),
                Math.Min(Save.Contacts,Wire.Contacts));
            return total/count;
        }

        // Admission reserves the configured site allowance. A reader uses
        // zero before the actual claims are known, then checks both together.
        public static int MobilePerSeat(int count,RidgeCapacityProfile profile,int siteLimit)
        {
            if((uint)siteLimit>profile.Sites) throw new ArgumentOutOfRangeException(nameof(siteLimit));
            int combined=CombinedPerSeat(count,profile);
            int mobile=Math.Min(profile.Walkers,Walkers);
            return Math.Min(mobile/count,combined-siteLimit);
        }

        // Each founding roster includes a lead alongside the configured crews.
        internal static int OpeningMobiles(RidgeConfig config) =>
            1+config.StartingWorkers+config.StartingGuards;

        internal static bool Admits(int count,RidgeConfig config,RidgeCapacityProfile profile) =>
            config.Capacity>=OpeningMobiles(config) && config.SiteLimit<=profile.Sites &&
            config.Capacity<=MobilePerSeat(count,profile,config.SiteLimit) &&
            profile.Sites<=Math.Min(Save.Sites,Wire.Sites);

        // One short-lived counter per actual seat while decoding a snapshot.
        // These are physical claims, never a score for productive activity.
        // A refit donor occupies the paid ticket, not another mobile place.
        internal struct SeatClaims
        {
            internal int Field, Paid, Housed;
            internal int Complete, Foundations, Reserved;
            internal readonly int Occupied => checked(Field+Paid+Housed);

            internal readonly int FreeMobile(int mobile,int combined)
            {
                long left=Math.Min(mobile,(long)combined-Complete-Foundations-Reserved)-Field-Paid-Housed;
                return Field<0 || Paid<0 || Housed<0 || Complete<0 || Foundations<0 || Reserved<0 ||
                    left<0 ? -1 : checked((int)left);
            }

            internal readonly bool SitesFit(int limit) =>
                Complete>=0 && Foundations>=0 && Reserved>=0 &&
                (long)Complete+Foundations+Reserved<=limit;

            internal readonly bool Fits(int mobile,int sites,int combined) =>
                SitesFit(sites) && FreeMobile(mobile,combined)>=0;

            internal void AddLive(Hull kind,int buildTicks)
            {
                if(RidgeStats.Mobile(kind)) ++Field;
                else if(buildTicks>0) ++Foundations;
                else ++Complete;
            }
        }

        // Roster limits can be much larger than a worker thread's stack.
        // Fill the requested slice before reading. Keep the sole lease local
        // to a using declaration, including across early returns and errors.
        public readonly ref struct Scratch<T> where T : unmanaged
        {
            private readonly T[] storage;
            public Span<T> Items { get; }

            public Scratch(int length)
            {
                storage = ArrayPool<T>.Shared.Rent(length);
                Items = storage.AsSpan(0, length);
            }

            public void Dispose() => ArrayPool<T>.Shared.Return(storage, clearArray:true);
        }

        // Each reader reserves its own storage. A smaller roster or match
        // policy must never shrink a save parser, peer buffer or GPU array.
        public static class Command
        {
            public const int Orders = RidgeCapacityData.CommandOrders;
        }

        public static class Save
        {
            public const int Mobile = RidgeCapacityData.SaveMobile, Sites = RidgeCapacityData.SaveSites;
            public const int Contacts = RidgeCapacity.PairedSeats * (Mobile + Sites), Queue = Mobile;
            public const int Orders = RidgeCapacityData.SaveOrders;
            // The actual remaining archive payload and collection budget
            // further constrain these per-block maxima before allocation.
            public const int SiteBytes = 8*sizeof(int), MarkBytes = 6*sizeof(int)+sizeof(byte);
            public const int SiteRows = Duel.BlockLimit/SiteBytes, MarkRows = Duel.BlockLimit/MarkBytes;
        }

        public static class Wire
        {
            public const int Mobile = RidgeCapacityData.WireMobile, Sites = RidgeCapacityData.WireSites;
            public const int Contacts = RidgeCapacity.PairedSeats * (Mobile + Sites);
            public const int Orders = RidgeCapacityData.WireOrders;
            public const int SiteBytes = 6*sizeof(int)+sizeof(ushort)+2*sizeof(byte);
        }

        public static class Render
        {
            public const int Sites = RidgeCapacityData.RenderSites;
            public const int Walkers = RidgeCapacity.PairedSeats * RidgeCapacityData.RenderMobile;
            public const int Contacts = Walkers + RidgeCapacity.PairedSeats * Sites;
            public const int SiteCapacity = Participants * Sites;
            // Selection may include allies with explicit control grants.
            public const int Apertures = RidgeCapacityData.RenderApertures;
            public const int DrawBatch = RidgeCapacityData.RenderDrawBatch;
        }

        // Isolated rules may reserve fewer slots. Never raise the storage or
        // protocol envelope of a running match to admit a fixture.
        public static RidgeCapacityProfile Default { get; } = new(Mobile, Sites);
        public static RidgeCapacityProfile Resolve(int? mobile = null, int? sites = null)
        {
            var profile = new RidgeCapacityProfile(mobile ?? Mobile, sites ?? Sites);
            _ = profile.Settings();
            return profile;
        }

        // A foundation replaces its dispatch. A carried building still needs
        // its original place on the roster until unloaded or lost.
        public static int SiteCount(DuelView view, int exceptWorker = 0) =>
            SiteCount(new RuleQuery(view),exceptWorker);

        internal static int SiteCount(RuleQuery view, int exceptWorker = 0)
        {
            int used = RidgeActions.InTransit(view, Hull.Workshop) +
                RidgeActions.InTransit(view, Hull.Radiator);
            foreach (var c in view.Construction)
                if (c.Seat == view.Seat && c.Health > 0 && (!RidgeStats.Mobile(c.Kind) ||
                    c.Placement && c.FoundationId == 0 && c.Id != exceptWorker)) used++;
            return used;
        }
    }

    // The match policy is separate from the compiled storage, queue and wire
    // widths. An explicit fixture chooses a smaller policy before play starts.
    public sealed class RidgeCapacityProfile
    {
        public int Version => RidgeCapacityData.Version;
        public int Mobile { get; }
        public int Sites { get; }
        public int Queue => Mobile;
        public int Contacts => RidgeCapacity.PairedSeats * (Mobile + Sites);
        public int Walkers => RidgeCapacity.PairedSeats * Mobile;
        public int PlanBudget => PlanRow.OrdersPerActor * Mobile;
        public string Identity { get; }

        internal RidgeCapacityProfile(int mobile, int sites)
        {
            if (mobile <= 0 || mobile > RidgeCapacity.Mobile || sites <= 0 || sites > RidgeCapacity.Sites)
                throw new ArgumentOutOfRangeException(nameof(mobile), "Outside the installed storage profile.");
            Mobile = mobile;
            Sites = sites;
            // Capacity for spare slots must not change the physical survey.
            // Keep the event floors and every reduced fixture distinct. Host
            // rules, peer storage widths and actual counts are checked separately.
            int opening = Math.Min(Mobile, RidgeCapacity.PairedMobileFloor);
            int openingSites = Math.Min(Sites, RidgeCapacity.PairedSiteFloor);
            Identity = FormattableString.Invariant(
                $"capacity/{Version}/{RidgeCapacity.PairedMobileFloor}/{RidgeCapacity.PairedSiteFloor}/{opening}/{openingSites}");
            if (Mobile >= RidgeCapacity.PairedMobileFloor &&
                (Mobile < RidgeCapacity.Mobile || RidgeCapacityData.HeadlessTrial))
                Identity += FormattableString.Invariant($"/limit/{Mobile}");
            if (Sites >= RidgeCapacity.PairedSiteFloor && Sites < RidgeCapacity.Sites)
                Identity += FormattableString.Invariant($"/sites/{Sites}");
        }

        // The settings own the legal minimums and steps. Preserve any
        // deliberately lower host rules and reject an unsupported fixture.
        public RidgeConfig Settings(RidgeConfig? basis = null)
        {
            var values = (basis ?? RidgeConfig.Standard).ToArray();
            for (int i=0; i<values.Length; ++i)
            {
                var field = RidgeConfig.Setting(i);
                var limit = field.AtScale(this);
                values[i] = Math.Min(values[i],limit.Max);
            }
            if (!RidgeConfig.TryCreate(values,out var resolved))
                throw new ArgumentException("Capacity profile conflicts with match minimums.");
            return resolved;
        }

        // Use the same paid jobs, embarked crews and field roster as the
        // production admission reader. A lower policy never deletes an actor.
        public bool Fits(DuelView view)
        {
            int sites=RidgeCapacity.SiteCount(view);
            return sites<=Sites &&
                RidgeRecruitment.From(view).Occupied<=RidgeCapacity.MobilePerSeat(view.SeatCount,this,sites);
        }

        public bool Compatible(string identity) => StringComparer.Ordinal.Equals(Identity,identity);
    }
}
