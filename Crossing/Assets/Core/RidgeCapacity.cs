#nullable enable
using System;
using System.Buffers;

namespace Crossing
{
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
        // One byte counts additional stale reports on the wire. Live sites
        // already travel as contacts and use a separate per-owner allowance.
        public const int Remembered = byte.MaxValue;
        public const int Outer = RidgeMap.MaxPassages - RidgeMap.PassageCount;

        public readonly struct SiteLimits
        {
            public readonly int Live, Layer;
            public SiteLimits(RidgeMap map,int seats,bool paired)
            {
                if(seats<PairedSeats || seats>Participants || paired && seats!=PairedSeats)
                    throw new ArgumentOutOfRangeException(nameof(seats));
                // Every live building travels as a contact. The byte count
                // applies only to additional last-seen rows, even in a duel.
                Live=checked(seats*map.Scale.Profile.Sites);
                Layer=checked(Live+Remembered);
            }

            public int WithMemory(int live) => checked(Math.Min(live,Live)+Remembered);
            public bool Fits(int live,int stale) =>
                (uint)live<=Live && (uint)stale<=Remembered;
        }

        // Every participant can fill its own site allowance. Reserve enough
        // aggregate space for the entire configured population at admission.
        // A shared-control selection can span the admitted mobile roster.
        public static int MobilePerSeat(int count,RidgeCapacityProfile profile)
        {
            if(count<PairedSeats || count>Participants) throw new ArgumentOutOfRangeException(nameof(count));
            int total=Math.Min(Math.Min(profile.Contacts,Contacts),
                Math.Min(Save.Contacts,Math.Min(Wire.Contacts,Render.Contacts)));
            int mobile=Math.Min(profile.Walkers,Math.Min(Walkers,Render.Walkers));
            return Math.Min(mobile/count,total/count-profile.Sites);
        }

        // Each founding roster includes a lead alongside the configured crews.
        internal static int OpeningMobiles(RidgeConfig config) =>
            1+config.StartingWorkers+config.StartingGuards;

        internal static bool Admits(int count,RidgeConfig config,RidgeCapacityProfile profile) =>
            config.Capacity>=OpeningMobiles(config) && config.SiteLimit<=profile.Sites &&
            config.Capacity<=MobilePerSeat(count,profile) && count*profile.Sites<=Render.SiteCapacity &&
            count*profile.Sites+Remembered<=Math.Min(Save.SiteLayerCapacity,
                Math.Min(Wire.SiteLayerCapacity,Render.SiteLayerCapacity));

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
            public const int Orders = RidgeCapacityData.SaveOrders, Remembered = RidgeCapacityData.SaveRemembered;
            public const int SiteLayerCapacity = Participants * Sites + Remembered;
        }

        public static class Wire
        {
            public const int Mobile = RidgeCapacityData.WireMobile, Sites = RidgeCapacityData.WireSites;
            public const int Contacts = RidgeCapacity.PairedSeats * (Mobile + Sites);
            public const int Orders = RidgeCapacityData.WireOrders, Remembered = RidgeCapacityData.WireRemembered;
            public const int SiteLayerCapacity = Participants * Sites + Remembered;
        }

        public static class Render
        {
            public const int Sites = RidgeCapacityData.RenderSites, Remembered = RidgeCapacityData.RenderRemembered;
            public const int Walkers = RidgeCapacity.PairedSeats * RidgeCapacityData.RenderMobile;
            public const int Contacts = Walkers + RidgeCapacity.PairedSeats * Sites;
            public const int SiteCapacity = Participants * Sites;
            public const int SiteLayerCapacity = SiteCapacity + Remembered;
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
                (Mobile < RidgeCapacity.Mobile || Walkers > RidgeCapacity.Render.Walkers))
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
        public bool Fits(DuelView view) =>
            RidgeRecruitment.From(view).Occupied <= Mobile && RidgeCapacity.SiteCount(view) <= Sites;

        public bool Compatible(string identity) => StringComparer.Ordinal.Equals(Identity,identity);
    }
}
