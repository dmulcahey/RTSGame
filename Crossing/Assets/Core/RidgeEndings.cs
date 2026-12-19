#nullable enable
using System;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Resolve elimination first, then evaluate the settled volley, deposits,
        // refunds and production. Never infer incapacity from elapsed time,
        // an empty map, one failed path or a seat's incomplete observations.
        private bool RidgeDeadPosition()
        {
            if (HousedCount(0) != 0 || HousedCount(1) != 0) return false;
            int fleets = 0, docks = 0;
            foreach (var u in units)
            {
                if (u.Training.Count != 0 || study[u.Seat].Id != 0) return false;
                if (RidgeStats.Marine(u.Kind)) fleets |= 1 << u.Seat;
                else if (RidgeStats.Mobile(u.Kind)) return false;
                else if (u.Kind == Hull.Dock && u.BuildTicks == 0) docks |= 1 << u.Seat;
            }
            for (int seat = 0; seat < RidgeMap.Players; ++seat)
            {
                if (works[seat].Busy || works[seat].Phase == SitePhase.Moving) return false;
                if (LastRecruit(seat)) return false;
            }

            foreach (var u in units)
            {
                if (u.BuildTicks > 0) continue;
                if (u.Kind == Hull.Skimmer && (docks & (1 << u.Seat)) != 0 &&
                    (!ColdShop(u.Seat) || works[u.Seat].Phase == SitePhase.Cold && Sponsor(u.Seat) != null))
                {
                    if (u.Cargo > 0) return false;
                    // Grid renewal only replaces dry ore. A submerged load
                    // can still pay at a second dock after a disrupted return.
                    for (int i = layout.DrySites; i < remaining.Length; ++i)
                        if (remaining[i] > 0 && layout.Active(Config, i)) return false;
                }

                if (u.Damage == 0) continue;
                if (u.Kind == Hull.Tower && !GridRuns(u) &&
                    !(works[u.Seat].Phase == SitePhase.Cold && Sponsor(u.Seat) != null) &&
                    !LinkedCivic(u.Seat)) continue;
                if (RidgeAim(u, true) != null) return false;
                if (fleets == 0) continue;
                int reach = Config.Fog ? Math.Min(u.Range, FieldSight(u, true)) : u.Range;
                if (!RidgeStats.Marine(u.Kind))
                {
                    // Even an unarmed boat could still enter a shore gun's arc.
                    if ((fleets & (1 << (1 - u.Seat))) != 0 &&
                        SeaWithinReach(Round(u.X), Round(u.Y), reach)) return false;
                    continue;
                }
                foreach (var target in units)
                {
                    if (target.Seat == u.Seat) continue;
                    if (RidgeStats.Marine(target.Kind))
                    {
                        // Give both independently rounded hull centres room.
                        if (reach + 2 >= RidgeFleet.Separation) return false;
                        continue;
                    }
                    if (target.Kind == Hull.Dock)
                    {
                        var pier = SiteOf(target);
                        if (SeaWithinReach(pier.X, pier.Y, reach, exclusion: RidgeFleet.Buffer(pier))) return false;
                        continue;
                    }
                    if (RidgeDesigns.Added(target.Kind))
                    {
                        // A built specialist site exposes its nearest face.
                        var site = SiteOf(target);
                        if (SeaWithinReach(site.X, site.Y, reach, site.HalfX, site.HalfY)) return false;
                    }
                    else if (SeaWithinReach(Round(target.X), Round(target.Y), reach)) return false;
                }
                foreach (var site in CurrentPassages.Supports)
                    if (site.Seat != u.Seat && works[site.Seat].Health > 0 &&
                        SeaWithinReach(site.X, site.Y, reach, site.HalfX, site.HalfY)) return false;
            }
            return true;
        }

        // Test the same products, slots and prices as a purchase. A cold shop
        // can be commissioned without a builder. Allow a suspended clinic to
        // regain power instead of taking one allocation as a permanent outage.
        private bool LastRecruit(int seat)
        {
            var roster = Recruitment(seat);
            if (roster.Full) return false;
            var support = new RidgeDesigns.Support();
            var campus = works[seat];
            bool laboratory = false;
            if (campus.Phase == SitePhase.Cold && Sponsor(seat) != null) campus.Phase = SitePhase.Active;
            foreach (var u in units)
                if (u.Seat == seat && u.BuildTicks == 0) support.Add(u.Kind, true);
            foreach (var u in units)
            {
                if (u.Seat != seat || u.BuildTicks > 0 || !RidgeEconomy.Trainer(u.Kind)) continue;
                laboratory |= u.Kind == Hull.Depot;
                if (u.Kind == Hull.Base && sides[seat] == Side.FarShore && ColdShop(seat))
                {
                    var report = RidgeView(seat);
                    var hq = Array.Find(report.Units, c => c.Id == u.Id);
                    if (hq != null && RidgeActions.Need(report, hq, FieldOp.Recover, 0) == "") return true;
                }
                var producer = new RidgeProducer(u.Kind, u.Id, 0, true);
                for (Hull kind = 0; kind <= RidgeDesigns.Last; ++kind)
                {
                    if (!RidgeDesigns.Supports(sides[seat], kind) ||
                        roster.Check(producer, kind, false) != Standby.Ready) continue;
                    if (!RidgeDesigns.Added(kind) || layout.FreePlacement &&
                        support.Reason(kind, campus, !Config.Progression || study[seat].Branch != 0) == "") return true;
                }
            }
            return laboratory && LastSiege(seat);
        }

        // A custom rule set can make siege plus a Heavy cheaper than a
        // Worker. Reserve the recruit's cost in an isolated seat report and
        // use ordinary study qualifications. Both doctrines share a quote.
        private bool LastSiege(int seat)
        {
            const int doctrine = 1, siege = 3;
            if (!Config.Progression || study[seat].Siege ||
                !RidgeAdvance.Train(Config, true, Hull.Depot, Hull.Heavy) ||
                stock[seat] < Config.Price(Hull.Heavy) + Config.ProjectAlloy(siege) ||
                rare[seat] < Config.RareCost(Hull.Heavy) + Config.ProjectRare(siege) ||
                grid[seat].ComputeSupply < Config.StudyCompute) return false;
            var plan = RidgeView(seat);
            var lab = Array.Find(plan.Units, c => c.Seat == seat && c.Kind == Hull.Depot && c.BuildTicks == 0);
            if (lab == null) return false;
            plan.Stock -= Config.Price(Hull.Heavy);
            plan.Rare -= Config.RareCost(Hull.Heavy);
            if (plan.Doctrine == 0)
            {
                if (!RidgeAdvance.CanStudy(plan, lab, doctrine)) return false;
                plan.Doctrine = doctrine;
                plan.Stock -= Config.ProjectAlloy(doctrine);
                plan.Rare -= Config.ProjectRare(doctrine);
            }
            return RidgeAdvance.CanStudy(plan, lab, siege);
        }

        // Grant the entire sea except the target pier itself. Ignore other
        // traffic and sight blockers. Even this firing circle can miss a dry
        // target. Check the survey's actual navigable millimetres, including
        // the inlet walls omitted from the list of landing beaches.
        private bool SeaWithinReach(int x, int y, int reach, int halfX = 0, int halfY = 0,
            (int L, int T, int R, int B)? exclusion = null)
        {
            var sea = layout.Coast;
            if (sea == null) return true;
            const int gap = RidgeCoast.StandOff;
            int left = Math.Max(sea.Left + gap, x - halfX - reach);
            int right = Math.Min(sea.Right - gap, x + halfX + reach);
            int top = Math.Max(sea.Top + gap, y - halfY - reach);
            int bottom = Math.Min(sea.ShelfTop - gap, y + halfY + reach);
            if (left > right || top > bottom) return false;

            bool Reaches(int sx, int sy)
            {
                if (sy < top || sy > bottom) return false;
                if (exclusion is { } box && sx >= box.L && sx <= box.R && sy >= box.T && sy <= box.B) return false;
                int tx = Math.Clamp(sx, x - halfX, x + halfX), ty = Math.Clamp(sy, y - halfY, y + halfY);
                return RidgeSpan(sx, sy, tx, ty) <= (long)reach * reach && sea.Navigable(sx, sy);
            }

            // All hull exclusions are closed rectangles. Slide a candidate
            // towards the target along X, then Y, without increasing range.
            // Each slide stops at the target, the map bound, or the first
            // millimetre outside one of the expanded land rectangles.
            bool Column(int sx)
            {
                if (sx < left || sx > right) return false;
                if (Reaches(sx, Math.Clamp(y, top, bottom))) return true;
                if (exclusion is { } box && (Reaches(sx, box.T - 1) || Reaches(sx, box.B + 1))) return true;
                foreach (var land in sea.Land)
                    if (sx >= land.L - gap && sx <= land.R + gap &&
                        (Reaches(sx, land.T - gap - 1) || Reaches(sx, land.B + gap + 1))) return true;
                return false;
            }

            if (Column(Math.Clamp(x, left, right))) return true;
            if (exclusion is { } pier && (Column(pier.L - 1) || Column(pier.R + 1))) return true;
            foreach (var land in sea.Land)
                if (Column(land.L - gap - 1) || Column(land.R + gap + 1)) return true;
            return false;
        }
    }
}
