#nullable enable
using System;
using System.Buffers;

namespace Crossing
{
    // Simulation limits of one current match, independent of a lower match
    // rule. A paid ticket occupies its crew slot until exit or cancellation.
    public static class RidgeCapacity
    {
        public const int InitialMobile = RidgeCapacityData.InitialMobile;
        public const int ObserverFloor = RidgeCapacityData.ObserverFloor;
        public const int Mobile = RidgeCapacityData.Mobile, Queue = Mobile, Sites = RidgeCapacityData.Sites;
        public const int Contacts = RidgeMap.Players * (Mobile + Sites);
        public const int Walkers = RidgeMap.Players * Mobile;
        public const int Remembered = byte.MaxValue;
        public const int Outer = RidgeMap.MaxPassages - RidgeMap.PassageCount;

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
            public const int Contacts = RidgeMap.Players * (Mobile + Sites), Queue = Mobile;
            public const int Orders = RidgeCapacityData.SaveOrders, Remembered = RidgeCapacityData.SaveRemembered;
        }

        public static class Wire
        {
            public const int Mobile = RidgeCapacityData.WireMobile, Sites = RidgeCapacityData.WireSites;
            public const int Contacts = RidgeMap.Players * (Mobile + Sites);
            public const int Orders = RidgeCapacityData.WireOrders, Remembered = RidgeCapacityData.WireRemembered;
        }

        public static class Render
        {
            public const int Sites = RidgeCapacityData.RenderSites, Remembered = RidgeCapacityData.RenderRemembered;
            public const int Walkers = RidgeMap.Players * RidgeCapacityData.RenderMobile;
            public const int Contacts = Walkers + RidgeMap.Players * Sites;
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
        public static int SiteCount(DuelView view, int exceptWorker = 0)
        {
            int used = RidgeActions.InTransit(view, Hull.Workshop) +
                RidgeActions.InTransit(view, Hull.Radiator);
            foreach (var c in view.Units)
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
        public int Contacts => RidgeMap.Players * (Mobile + Sites);
        public int Walkers => RidgeMap.Players * Mobile;
        public int PlanBudget => PlanRow.OrdersPerActor * Mobile;
        public string Identity { get; }

        internal RidgeCapacityProfile(int mobile, int sites)
        {
            if (mobile <= 0 || mobile > RidgeCapacity.Mobile || sites <= 0 || sites > RidgeCapacity.Sites)
                throw new ArgumentOutOfRangeException(nameof(mobile), "Outside the installed storage profile.");
            Mobile = mobile;
            Sites = sites;
            // Keep the physical key of an ordinary opening stable as storage grows.
            // The actual match rule travels in RidgeConfig. An explicit fixture
            // ceiling must remain distinguishable even at the starting allowance.
            int opening = Math.Min(Mobile, RidgeCapacity.InitialMobile);
            Identity = FormattableString.Invariant(
                $"capacity/{Version}/{RidgeCapacity.InitialMobile}/{RidgeCapacity.Sites}/{opening}/{Sites}");
            if (Mobile >= RidgeCapacity.InitialMobile &&
                (Mobile < RidgeCapacity.Mobile || Mobile > RidgeCapacity.Render.Apertures))
                Identity += FormattableString.Invariant($"/limit/{Mobile}");
        }

        // The settings own the legal minimums and steps. Preserve any
        // deliberately lower host rules and reject an unsupported fixture.
        public RidgeConfig Settings(RidgeConfig? basis = null)
        {
            var values = (basis ?? RidgeConfig.Standard).ToArray();
            for (int i=0; i<values.Length; ++i)
            {
                var field = RidgeConfig.WorldSetting(i);
                var limit = field.AtScale(this);
                values[i] = Math.Min(values[i],limit.Max);
            }
            if (!RidgeConfig.TryCreate(values,true,out var resolved))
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
