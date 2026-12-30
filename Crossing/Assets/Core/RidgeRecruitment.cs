#nullable enable
using System.Collections.Generic;
using System.Linq;

namespace Crossing
{
    // Normalized facts for a single works. Selection, AI priorities and
    // committing a purchase stay with their callers.
    internal readonly struct RidgeProducer
    {
        internal readonly Hull Kind;
        internal readonly int Id, Queued;
        internal readonly bool Ready;

        internal RidgeProducer(Hull kind, int id, int queued, bool ready)
        { Kind = kind; Id = id; Queued = queued; Ready = ready; }

        internal RidgeProducer(int seat, Contact site) : this(site.Kind, site.Id, site.Queued,
            site.Seat == seat && site.Health > 0 && site.BuildTicks == 0) {}

        internal bool CanStudy => Ready && Kind == Hull.Depot;
        internal bool HasJobs => Queued != 0;
    }

    // One short-lived value per decision. Both adapters include all paid
    // positions, even the tail, deployment delay and blocked donor return.
    // Neither the price of a new purchase nor a lower cap rewrites old work.
    public struct RidgeRecruitment
    {
        private const Hull RefitProduct=Hull.Worker;
        internal static bool CanRefit(Hull product,Hull donor) =>
            product==RefitProduct && donor is Hull.Patrol or Hull.Heavy or Hull.Scout;

        private readonly RidgeConfig config;
        private readonly int seat;
        private readonly bool siege;
        private readonly int mobileLimit, siteLimit, combined;
        private RidgeCapacity.SeatClaims claims;
        private int researchSite, alloy, rare;
        private HashSet<int>? studies;
        private int guards, heavies, scouts, workers, queuedWorkers, skimmers, cutters, ferries;
        private int lightDonor, heavyDonor;
        private bool hasBase, hasDepot, hasDock;

        public int Mobile => claims.Field;
        public int Housed => claims.Housed;
        public int Queued => claims.Paid;
        public int Live => checked(Mobile + Housed);
        public int Occupied => claims.Occupied;
        public int SiteClaims => checked(claims.Complete + claims.Foundations + claims.Reserved);

        // Old work survives a smaller policy. Either category can grow only
        // into room left by the other's actual claims, including work in flight.
        public int MobileLimit => System.Math.Min(mobileLimit, System.Math.Max(0, combined - SiteClaims));
        public int SiteLimit => System.Math.Min(siteLimit, System.Math.Max(0, combined - Occupied));
        public bool Full => Occupied >= MobileLimit;
        public int LiveWorkers => workers - queuedWorkers;

        internal RidgeRecruitment(int seat, RidgeConfig config, bool siege, int researchSite, int alloy, int rare,
            int seats, RidgeCapacityProfile profile) : this()
        {
            combined = RidgeCapacity.CombinedPerSeat(seats, profile);
            mobileLimit = System.Math.Min(config.Capacity, RidgeCapacity.MobilePerSeat(seats, profile, 0));
            siteLimit = System.Math.Min(config.SiteLimit, profile.Sites);
            this.seat = seat;
            this.config = config;
            this.siege = siege;
            this.researchSite = researchSite;
            this.alloy = alloy;
            this.rare = rare;
        }

        public static RidgeRecruitment From(DuelView view) => Measure(view,null);

        internal static RidgeRecruitment Measure(DuelView view,RidgeSeatOverview? overview)
        {
            var roster = new RidgeRecruitment(view.Seat, view.Config, view.Siege,
                view.ResearchSite, view.Stock, view.Rare, view.SeatCount, view.Layout.Scale.Profile);
            foreach (var c in view.Contacts)
            {
                overview?.ObserveRecipients(c);
                if (c.Seat != view.Seat) continue;
                overview?.Observe(c);
                if (c.Health <= 0) continue;
                roster.AddActor(c.Id, c.Kind, c.BuildTicks,
                    c.Placement && c.FoundationId == 0 || c.Kind == Hull.Mover && c.Detail.Load > 0);
                if (c.Lab.Id != 0) roster.AddStudy(c.Id);
                foreach (var job in c.Jobs)
                {
                    roster.AddJob(job.Kind);
                    overview?.ObserveJob(c,job);
                }
            }
            foreach (var guest in view.Residents)
                if (RidgeShelter.HostedBySeat(view,guest)) roster.AddResident(guest.Kind);
            return roster;
        }

        internal void AddActor(int id, Hull kind, int buildTicks, bool reserved)
        {
            claims.AddLive(kind, buildTicks);
            if (reserved) ++claims.Reserved;
            if (!RidgeStats.Mobile(kind))
            {
                hasBase |= kind == Hull.Base && buildTicks == 0;
                hasDepot |= kind == Hull.Depot && buildTicks == 0;
                hasDock |= kind == Hull.Dock && buildTicks == 0;
                return;
            }
            CountRole(kind);
            if (!CanRefit(RefitProduct,kind)) return;
            if (kind == Hull.Heavy)
            {
                if (heavyDonor == 0 || id < heavyDonor) heavyDonor = id;
            }
            else
            {
                if (lightDonor == 0 || id < lightDonor) lightDonor = id;
            }
        }

        internal void AddResident(Hull kind) { ++claims.Housed; CountRole(kind); }

        internal void ReserveSite() => ++claims.Reserved;

        internal void AddStudy(int id)
        {
            if (id != researchSite) (studies ??= new HashSet<int>()).Add(id);
        }

        internal void AddJob(Hull kind)
        {
            ++claims.Paid;
            if (kind == Hull.Worker) queuedWorkers++;
            CountRole(kind);
        }

        private void CountRole(Hull kind)
        {
            switch (kind)
            {
                case Hull.Worker: workers++; break;
                case Hull.Scout: scouts++; break;
                case Hull.Heavy: heavies++; break;
                case Hull.Patrol: guards++; break;
                case Hull.Skimmer: skimmers++; break;
                case Hull.Cutter: cutters++; break;
                case Hull.Ferry: ferries++; break;
            }
        }

        // A strength floor covers the entire seat. A housed crew has a
        // place but is neither a free donor nor a field combatant.
        public int Strength(Hull kind) => kind switch
        {
            Hull.Worker => workers, Hull.Scout => scouts,
            Hull.Heavy => heavies, Hull.Patrol => guards,
            Hull.Skimmer => skimmers, Hull.Cutter => cutters, Hull.Ferry => ferries, _ => 0
        };

        public bool Licensed(Hull kind) =>
            hasBase && RidgeAdvance.Train(config, siege, Hull.Base, kind) ||
            hasDepot && RidgeAdvance.Train(config, siege, Hull.Depot, kind) ||
            hasDock && RidgeAdvance.Train(config, siege, Hull.Dock, kind);

        public int RetrainId
        {
            get
            {
                if (!config.Recovery || LiveWorkers > 0 || Queued > 0 || !Licensed(RefitProduct) ||
                    alloy >= config.Price(RefitProduct) && rare >= config.RareCost(RefitProduct)) return -1;
                return lightDonor > 0 ? lightDonor : heavyDonor > 0 ? heavyDonor : -1;
            }
        }

        // The AI reserves other expenses and may already have started a
        // study in this decision. Only the local copy changes.
        internal void Plan(int stock, int premium, int lab)
        { alloy = stock; rare = premium; researchSite = lab; }

        // The panel still names a full producer so it can show its queue.
        public bool Available(Contact site) =>
            SiteStatus(new RidgeProducer(seat, site), false, false) == Standby.Ready;

        internal bool Accepting(Contact site, bool convert) =>
            SiteStatus(new RidgeProducer(seat, site), true, convert) == Standby.Ready;

        private Standby SiteStatus(RidgeProducer site, bool requireSlot, bool convert)
        {
            if (!site.Ready || !RidgeEconomy.Trainer(site.Kind)) return Standby.NoReceiver;
            if (requireSlot && (site.Queued >= config.QueueLimit || !convert && Full)) return Standby.Capacity;
            return site.Id == researchSite || studies?.Contains(site.Id) == true ? Standby.Study : Standby.Ready;
        }

        public static bool Prefer(Contact site, Contact? current) => current == null ||
            site.Queued < current.Queued || site.Queued == current.Queued && site.Id < current.Id;

        // Choose only among the facilities the issuer selected. Queue depth
        // then ID breaks ties. A busy but eligible site remains available if
        // the player chose it alone. Use this roster only with its own report.
        public Contact? Next(DuelView view,IReadOnlyCollection<int> selected,Hull kind,out int donor)
        {
            donor=0;
            if (view.Seat!=seat || !RidgeStanding.Recruit(kind)) return null;
            if (kind==RefitProduct && RetrainId>0) donor=RetrainId;
            bool specialist=RidgeDesigns.Added(kind);
            Contact? best=null;
            // Prefer breaks equal queues by ID, independent of selection order.
            foreach (int id in selected)
            {
                var site=view.ReportedContact(id);
                if (site==null || site.Seat!=seat || site.Health<=0 || site.BuildTicks!=0 ||
                    !Prefer(site,best)) continue;
                if (specialist ? RidgeDesigns.Eligible(view,site,kind,this).Length==0 :
                    Check(site,kind,donor>0)==Standby.Ready) best=site;
            }
            return best;
        }

        public Standby Check(Contact site, Hull product, bool convert = false) =>
            Check(new RidgeProducer(seat, site), product, convert);

        internal bool RecoveryWorker(Contact worker) => worker.Seat == seat && worker.Health > 0 &&
            worker.BuildTicks == 0 && CampusReport.EmptyWorker(worker.Kind, worker.Cargo, worker.Scrap, worker.AmmoPack);

        // A visible wreck uses a free roster place without entering a queue.
        // Only the selected worker's outstanding reservation can fund a switch.
        public Standby CheckCapture(Contact worker, Wreck wreck)
        {
            if (!wreck.Reusable || !RecoveryWorker(worker)) return Standby.NoWork;
            return CheckCapture(wreck.Kind, config, worker.PaidAlloy, worker.PaidRare,
                worker.Placement && worker.FoundationId == 0);
        }

        // At the wreck the original quote survives a retune. Capacity and
        // the licence are checked against the roster at the time of deployment.
        internal Standby CheckCapture(Hull kind, RidgeConfig terms, int escrow, int rareEscrow, bool releaseSite)
        {
            if (RidgeStats.Marine(kind) || !Licensed(kind)) return Standby.Research;
            // A change of task releases only this worker's unfounded site.
            var after = this;
            if (releaseSite && after.claims.Reserved > 0) --after.claims.Reserved;
            if (after.Full) return Standby.Capacity;
            if ((long)alloy + escrow < RidgeGrid.CaptureCost(terms.Price(kind), terms) ||
                (long)rare + rareEscrow < RidgeGrid.CaptureCost(terms.RareCost(kind), terms))
                return Standby.Budget;
            return Standby.Ready;
        }

        // A conversion swaps one field crew for a reserved job. The server
        // must still verify the requested donor identity before moving it.
        internal Standby Check(RidgeProducer site, Hull product, bool convert,
            int keepAlloy = 0, int keepRare = 0)
        {
            var status = SiteStatus(site, true, convert);
            if (status != Standby.Ready) return status;
            if (!RidgeAdvance.Train(config, siege, site.Kind, product)) return Standby.Research;
            if (convert) return product == RefitProduct && RetrainId > 0 ? Standby.Ready : Standby.NoWork;
            int cost = config.Price(product), premium = config.RareCost(product);
            if (cost > 0 && alloy - cost < keepAlloy || premium > 0 && rare - premium < keepRare)
                return Standby.Budget;
            return Standby.Ready;
        }
    }

    // Pick a crew per action. Stripping scrap must not displace a paid
    // project just because a second worker can fund its own rebuild.
    public readonly struct RidgeWreckRecovery
    {
        public readonly int Carrier, Builder;
        public readonly bool Assigned, CanStrip;
        public readonly Standby Rebuild;
        public bool CanRebuild => !Assigned && Builder > 0;

        public static RidgeWreckRecovery Preview(DuelView view, Wreck wreck, ISet<int> selected) =>
            new RidgeWreckRecovery(view, wreck, selected, 0);

        // Re-read the exact actor and visible wreck on click and plan replay.
        // No other selected worker can contribute escrow or replace the actor.
        public static bool Allows(DuelView view, Directive order)
        {
            if (order.Action != Maneuver.Recover ||
                !RidgeStanding.Valid(order.Action, order.Unit, order.X, order.Y)) return false;
            foreach (var wreck in view.Wrecks)
            {
                if (wreck.Id != order.X) continue;
                var choice = new RidgeWreckRecovery(view, wreck, null, order.Unit);
                return order.Y == 0 ? choice.CanStrip : choice.CanRebuild;
            }
            return false;
        }

        private RidgeWreckRecovery(DuelView view, Wreck wreck, ISet<int>? selected, int actor)
        {
            var roster = RidgeRecruitment.From(view);
            Contact? carrier = null, builder = null;
            Assigned = false;
            Rebuild = Standby.NoWork;
            foreach (var worker in view.Contacts)
            {
                if (worker.Seat != view.Seat) continue;
                if (worker.WreckId == wreck.Id) { Assigned = true; break; }
                if (worker.WreckId != 0 || !roster.RecoveryWorker(worker) ||
                    !(selected?.Contains(worker.Id) ?? worker.Id == actor)) continue;
                if (Prefer(worker, carrier)) carrier = worker;
                var status = roster.CheckCapture(worker, wreck);
                if (builder == null) Rebuild = status;
                if (status == Standby.Ready && Prefer(worker, builder)) builder = worker;
            }
            Carrier = carrier?.Id ?? 0;
            Builder = builder?.Id ?? 0;
            CanStrip = !Assigned && Carrier > 0 && wreck.Amount > 0;
        }

        private static bool Prefer(Contact worker, Contact? current)
        {
            if (current == null) return true;
            bool paid = worker.PaidAlloy > 0 || worker.PaidRare > 0;
            bool committed = current.PaidAlloy > 0 || current.PaidRare > 0;
            return paid != committed ? !paid : worker.Id < current.Id;
        }
    }

    public sealed partial class Duel
    {
        private bool ReservedSite(Unit u) => layout.FreePlacement && u.Kind == Hull.Worker &&
            u.State == Work.Build && u.Foundation <= 0;

        internal RidgeRecruitment Recruitment(int seat)
        {
            var roster = new RidgeRecruitment(seat, Config, study[seat].Siege, study[seat].Site,
                stock[seat], rare[seat], SeatCount, Scale.Profile);
            foreach (var u in units.ForSeat(seat).Actors)
            {
                if (u.Health <= 0) continue;
                roster.AddActor(u.Id, u.Kind, u.BuildTicks,
                    ReservedSite(u) || u.Kind == Hull.Mover && u.Detail.Load > 0);
                if (u.Lab.Id != 0) roster.AddStudy(u.Id);
                foreach (var ticket in u.Training) roster.AddJob(ticket.Kind);
            }
            foreach (var q in quarters)
                if (q.Host.Seat == seat && q.Host.Health > 0)
                    foreach (var g in q.Guests) roster.AddResident(g.Crew.Kind);
            return roster;
        }
    }
}
