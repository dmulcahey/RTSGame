#nullable enable
using System;

namespace Crossing
{
    public sealed partial class Duel
    {
        private bool Contested(int mask) => RidgeOutcome.Settlement(Participants,mask)==RidgeOutcome.Playing;

        private void Withdraw(int seat) => Settle(ActiveMask & ~(1<<seat));

        // Settle a simultaneous volley exactly once. A surviving team wins
        // through its lowest active seat in stable roster order. A surrendered
        // army cannot continue industrial work or leave observers behind.
        private void Settle(int survivors)
        {
            survivors &= ActiveMask;
            int result=RidgeOutcome.Settlement(Participants,survivors);
            if(result!=RidgeOutcome.Playing)
            {
                Winner=result;
                // The paired match ends at the decision. Freeze both players'
                // last observation rights, including pending paid tickets.
                // Winner closes command admission and all future simulation.
                if(Participants.Paired) return;
            }
            if(survivors==ActiveMask) return;
            int lost=ActiveMask & ~survivors;
            ActiveMask=survivors;
            foreach(var actor in units)
                if((lost & (1<<actor.Seat))!=0)
                {
                    actor.Health=0;
                    DestroyOrders(actor);
                    CrewLost(actor);
                    if(actor.Kind==Hull.Worker) ReleaseTask(actor);
                    else if(actor.Kind==Hull.Clinic) CivicRelease(actor);
                }
            units.RemoveAll(actor=>(lost & (1<<actor.Seat))!=0);
            houseLifts.RemoveAll(lift=>(lost & (1<<lift.Mover.Seat))!=0);
            for(int i=quarters.Count-1;i>=0;--i)
                if((lost & (1<<quarters[i].Host.Seat))!=0) CloseRoom(i);
            for(int i=0;i<SeatCount;i++)
            {
                if((lost & (1<<i))!=0)
                {
                    opponents[i]=null;
                    reports[i]=null;
                }
                if((Participants.SightMask(i) & lost)==0) continue;
                if(sightings!=null) sightings[i]=null;
                retiredEffects[i]=shotSerial[i];
                if(flights!=null) flights.Revoke(i);
                recentShots[i].Clear();
                audience?[i+1].Clear();
            }
            InvalidateDerived();
            RefreshBuildings();
        }

        // Resolve elimination first, then evaluate the settled volley, deposits,
        // refunds and production. Never infer incapacity from elapsed time,
        // an empty map, one failed path or a seat's incomplete observations.
        private bool RidgeDeadPosition()
        {
            // A departed gun can still decide the match. Elimination and
            // surrender settle first. Recheck the draw on the terminal segment.
            if(flights is { count: >0 }) return false;
            for(int i=0;i<SeatCount;i++) if(HousedCount(i)!=0) return false;
            int fleets = 0, docks = 0;
            foreach (var u in units)
            {
                if (u.Training.Count != 0 || study[u.Seat].Id != 0) return false;
                if (RidgeStats.Marine(u.Kind)) fleets |= 1 << u.Seat;
                else if (RidgeStats.Mobile(u.Kind)) return false;
                else if (u.Kind == Hull.Dock && u.BuildTicks == 0) docks |= 1 << u.Seat;
            }
            for (int seat = 0; seat < SeatCount; ++seat)
            {
                if(!InPlay(seat)) continue;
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
                if(layout.WorldScale)
                {
                    if(CoastalShotPossible(u,reach)) return false;
                    continue;
                }
                if (!RidgeStats.Marine(u.Kind))
                {
                    // Even an unarmed boat could still enter a shore gun's arc.
                    if ((fleets & HostileMask(u.Seat)) != 0 &&
                        SeaWithinReach(u.MapX, u.MapY, reach)) return false;
                    continue;
                }
                foreach (var target in units)
                {
                    if (!Hostile(u.Seat,target.Seat)) continue;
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
                    else if (SeaWithinReach(target.MapX, target.MapY, reach)) return false;
                }
                foreach (var site in CurrentPassages.Supports)
                    if (Hostile(u.Seat,site.Seat) && works[site.Seat].Health > 0 &&
                        SeaWithinReach(site.X, site.Y, reach, site.HalfX, site.HalfY)) return false;
            }
            return true;
        }

        // A ship may turn to expose either end of the keel. Its maximum
        // projection is half its length, never the larger navigation disc.
        // Treat interference and movable blockers as temporary, as before.
        private bool CoastalShotPossible(Unit gun,int reach)
        {
            bool sailing=RidgeStats.Marine(gun.Kind);
            int hull=sailing ? Scale.For(sides[gun.Seat],gun.Kind).HalfY : 0;
            foreach(var target in units)
            {
                if(!Hostile(gun.Seat,target.Seat) || target.Health<=0) continue;
                if(RidgeStats.Marine(target.Kind))
                {
                    int extent=Scale.For(sides[target.Seat],target.Kind).HalfY;
                    if(sailing ? reach+hull+extent+2>=layout.Marine.Separation :
                        ReachesSea(CombatBody(gun),reach,extent)) return true;
                }
                else if(sailing && ReachesSea(CombatBody(target),reach,hull,
                    target.Kind==Hull.Dock ? SiteOf(target) : (RidgeSite?)null)) return true;
            }
            for(int rival=0;sailing && rival<SeatCount;rival++)
            {
                if(!Hostile(gun.Seat,rival)) continue;
                var shop=works[rival];
                if(shop.Health>0 && shop.Phase!=SitePhase.None)
                {
                    var primary=shop.Footprint(rival,sides[rival]);
                    if(ReachesSea(new RidgeBody(primary),reach,hull) ||
                        !shop.Independent && sides[rival]==Side.Custodians &&
                        ReachesSea(new RidgeBody(CampusReport.Service(rival,layout)),reach,hull)) return true;
                }
            }
            return false;
        }

        private bool ReachesSea(RidgeBody target,int reach,int hull,RidgeSite? dock=null)
        {
            for(int i=0;i<target.Parts;i++)
            {
                var piece=target.Part(i);
                var core=piece.Core;
                if(SeaWithinReach(core.X,core.Y,reach,core.HalfX,core.HalfY,
                    body:piece,hull:hull,dock:dock)) return true;
            }
            return false;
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
            foreach (var u in units.Sites)
                if (u.Seat == seat && u.BuildTicks == 0) support.Add(u.Kind, true);
            foreach (var u in units.Sites)
            {
                if (u.Seat != seat || u.BuildTicks > 0 || !RidgeEconomy.Trainer(u.Kind)) continue;
                laboratory |= u.Kind == Hull.Depot;
                if (u.Kind == Hull.Base && sides[seat] == Side.FarShore && ColdShop(seat))
                {
                    var report = new RuleQuery(this,seat);
                    var hq = report.Contact(u.Id);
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
        // Worker. Reserve the recruit's cost in a local study quote and
        // use ordinary study qualifications. Both doctrines share a quote.
        private bool LastSiege(int seat)
        {
            const int doctrine = 1, siege = 3;
            if (!Config.Progression || study[seat].Siege ||
                !RidgeAdvance.Train(Config, true, Hull.Depot, Hull.Heavy) ||
                stock[seat] < Config.Price(Hull.Heavy) + Config.ProjectAlloy(siege) ||
                rare[seat] < Config.RareCost(Hull.Heavy) + Config.ProjectRare(siege) ||
                grid[seat].ComputeSupply < Config.StudyCompute) return false;
            var plan = new RuleQuery(this,seat);
            Contact? lab=null;
            foreach(var depot in units.ForSeat(seat).Depots)
                if(depot.Health>0 && depot.BuildTicks==0) { lab=plan.Contact(depot.Id); break; }
            if(lab==null) return false;
            int alloy=plan.Stock-Config.Price(Hull.Heavy), premium=plan.Rare-Config.RareCost(Hull.Heavy);
            int branch=plan.Doctrine;
            if(branch==0)
            {
                if(RidgeAdvance.Need(plan,lab,doctrine,branch,alloy,premium)!="") return false;
                branch=doctrine;
                alloy-=Config.ProjectAlloy(doctrine);
                premium-=Config.ProjectRare(doctrine);
            }
            return RidgeAdvance.Need(plan,lab,siege,branch,alloy,premium)=="";
        }

        // Grant the entire sea except the target pier itself. Ignore other
        // traffic and sight blockers. Even this firing circle can miss a dry
        // target. Check the survey's actual navigable millimetres, including
        // the inlet walls omitted from the list of landing beaches.
        private bool SeaWithinReach(int x, int y, int reach, int halfX = 0, int halfY = 0,
            (int L, int T, int R, int B)? exclusion = null,RidgeBody? body=null,int hull=0,RidgeSite? dock=null)
        {
            var sea = layout.Coast;
            if (sea == null) return true;
            int gap = sea.Marine.StandOff;
            int search=reach+hull+(body?.Radius??0);
            int left = Math.Max(sea.Left + gap, x - halfX - search);
            int right = Math.Min(sea.Right - gap, x + halfX + search);
            int top = Math.Max(sea.Top + gap, y - halfY - search);
            int bottom = Math.Min(sea.Bottom - gap, y + halfY + search);
            if (left > right || top > bottom) return false;

            bool Reaches(int sx, int sy)
            {
                if (sx < left || sx > right || sy < top || sy > bottom) return false;
                if (exclusion is { } box && sx >= box.L && sx <= box.R && sy >= box.T && sy <= box.B) return false;
                if(body is RidgeBody shape)
                    return (dock==null || dock.Value.Distance(sx,sy)>sea.Marine.HullRadius) &&
                        RidgeBody.Point(sx,sy,hull).To(shape).Square<=(long)reach*reach && sea.Navigable(sx,sy);
                int tx = Math.Clamp(sx, x - halfX, x + halfX), ty = Math.Clamp(sy, y - halfY, y + halfY);
                return RidgeSpan(sx, sy, tx, ty) <= (long)reach * reach && sea.Navigable(sx, sy);
            }

            // On the rectangular part of the chart slide a candidate
            // towards the target along X, then Y, without increasing range.
            // Each slide stops at the target, the map bound, or the first
            // millimetre outside one of the expanded land rectangles.
            // With a rotated face, the minimum on an open water edge is
            // opposite a real vertex or at an endpoint of the edge.
            (int X,int Y) Corner(int i)
            {
                var site=body.GetValueOrDefault().Core;
                return site.ToWorld((i&1)==0 ? -site.LocalHalfX : site.LocalHalfX,
                    (i&2)==0 ? -site.LocalHalfY : site.LocalHalfY);
            }
            bool Column(int sx)
            {
                if (sx < left || sx > right) return false;
                if (Reaches(sx, Math.Clamp(y, top, bottom))) return true;
                if(body.HasValue)
                    for(int i=0;i<4;i++)
                        if(Reaches(sx,Math.Clamp(Corner(i).Y,top,bottom))) return true;
                if (exclusion is { } box && (Reaches(sx, box.T - 1) || Reaches(sx, box.B + 1))) return true;
                foreach (var land in sea.Land)
                    if (sx >= land.L - gap && sx <= land.R + gap &&
                        (Reaches(sx, land.T - gap - 1) || Reaches(sx, land.B + gap + 1))) return true;
                foreach(var cut in sea.Cuts)
                {
                    var p=cut.Bounds;
                    if(sx>=p.L-gap && sx<=p.R+gap &&
                       (Reaches(sx,p.T-gap-1) || Reaches(sx,p.B+gap+1))) return true;
                }
                return false;
            }

            // A curved shore can place the only legal shot between two
            // rectangle projections. Test the first open integer station
            // along each diagonal, clipping to this shot's search window.
            // The offset frontier is monotone, so an interval whose nearest
            // possible corner is out of range never needs individual probes.
            bool Frontier(ShoreCut cut,bool alongX,int lo,int hi)
            {
                if(lo>hi) return false;
                int a=cut.Outside(lo,alongX,gap),b=cut.Outside(hi,alongX,gap);
                int u=Math.Clamp(alongX ? x : y,lo,hi);
                int v=Math.Clamp(alongX ? y : x,Math.Min(a,b),Math.Max(a,b));
                int dx=Math.Max(0,Math.Abs((alongX ? u : v)-x)-halfX);
                int dy=Math.Max(0,Math.Abs((alongX ? v : u)-y)-halfY);
                if((long)dx*dx+(long)dy*dy>(long)(search+2)*(search+2)) return false;
                int mid=lo+(hi-lo)/2,other=cut.Outside(mid,alongX,gap);
                if(alongX ? Reaches(mid,other) : Reaches(other,mid)) return true;
                return Frontier(cut,alongX,lo,mid-1) || Frontier(cut,alongX,mid+1,hi);
            }

            if (Column(Math.Clamp(x, left, right))) return true;
            if(body.HasValue)
                for(int i=0;i<4;i++)
                    if(Column(Math.Clamp(Corner(i).X,left,right))) return true;
            if(dock is RidgeSite lot)
                for(int i=0;i<RidgeSite.Faces;i++)
                {
                    var stand=lot.ExitAt(i,sea.Marine.HullRadius+1);
                    if(stand.X>=left && stand.X<=right && Reaches(stand.X,stand.Y)) return true;
                }
            if (exclusion is { } pier && (Column(pier.L - 1) || Column(pier.R + 1))) return true;
            foreach (var land in sea.Land)
                if (Column(land.L - gap - 1) || Column(land.R + gap + 1)) return true;
            foreach(var cut in sea.Cuts)
            {
                var p=cut.Bounds;
                if(p.R+gap+1<left || p.L-gap-1>right || p.B+gap+1<top || p.T-gap-1>bottom) continue;
                if(Column(p.L-gap-1) || Column(p.R+gap+1)) return true;
                int dx=cut.EndX-cut.X,dy=cut.EndY-cut.Y;
                bool alongX=Math.Abs(dx)>=Math.Abs(dy);
                int shift=gap*Math.Sign(alongX ? dy : -dx);
                int lo=alongX ? Math.Max(left,p.L+shift) : Math.Max(top,p.T+shift);
                int hi=alongX ? Math.Min(right,p.R+shift) : Math.Min(bottom,p.B+shift);
                if(Frontier(cut,alongX,lo,hi)) return true;
            }
            return false;
        }
    }
}
