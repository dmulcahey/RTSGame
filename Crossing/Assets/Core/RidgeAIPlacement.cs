#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    // One decision from the ordering seat's reports. Sample the actual
    // doors and the exposed routes to them. A sealed lane has no value as
    // an approach, even when it lies inside the nominal range circle.
    internal sealed class RidgeDefence
    {
        private readonly DuelView view;
        private readonly List<(int X,int Y,int Weight)> lanes=new();
        internal readonly RidgeSite Producer;
        internal bool Exposed => lanes.Count!=0;

        internal RidgeDefence(DuelView report,Contact producer)
        {
            view=report;
            Producer=new RidgeSite(producer,bank:view.BankOf(producer.Seat));
            // A reported attacker takes precedence over the normal route
            // from the nearest open span. Never query the other seat.
            Contact? enemy=null;
            long best=long.MaxValue;
            foreach(var c in view.Units)
            {
                if(!view.Hostile(c.Seat) || c.Health<=0 || c.BuildTicks!=0 || view.Config.Damage(c.Kind)==0) continue;
                long d=RidgeTargeting.Line(c,producer).Square;
                if(d>best || d==best && enemy!=null && enemy.Id<c.Id) continue;
                best=d;
                enemy=c;
            }
            int x=enemy?.X??OriginX,y=enemy?.Y??producer.Y;
            if(enemy==null)
            {
                int distance=int.MaxValue;
                for(int i=0;i<view.Layout.SpanCount;i++)
                {
                    if(!view.Layout.Open(i)) continue;
                    int gap=Math.Abs(producer.Y-view.Layout.SpanY(i));
                    if(gap>=distance) continue;
                    distance=gap;
                    y=view.Layout.SpanY(i);
                }
            }
            int frontX=x-producer.X,frontY=y-producer.Y;
            foreach(var p in Producer.WorkFrontage(view.Layout))
            {
                var edge=Producer.Nearest(p.X,p.Y);
                int dx=p.X-edge.X,dy=p.Y-edge.Y;
                int qx=p.X+dx,qy=p.Y+dy;
                if(view.Layout.Blocked(p.X,p.Y) || view.Layout.Blocked(qx,qy) ||
                    !view.Layout.Clear(p.X,p.Y,qx,qy)) continue;
                // Cover an open frontage first, then working freight lanes.
                bool front=(long)frontX*dx+(long)frontY*dy>0;
                bool freight=Math.Abs(Producer.ToLocal(p.X,p.Y).Y)>Producer.LocalHalfY;
                int weight=(front?3:1)+(freight?1:0);
                lanes.Add((p.X,p.Y,weight));
                lanes.Add((qx,qy,weight));
            }
        }

        internal int Coverage(Contact tower)
        {
            int total=0;
            var lot=new RidgeSite(tower,bank:view.BankOf(tower.Seat));
            var gun=RidgeBody.From(tower);
            var sight=RidgeAdvance.Observe(view,tower)?.Range ?? default;
            foreach(var p in lanes)
            {
                if(lot.Blocks(p.X,p.Y) || !gun.To(RidgeBody.Point(p.X,p.Y)).Within(view.Layout,tower.Reach)) continue;
                if(view.Config.Fog)
                {
                    long x=tower.X-p.X,y=tower.Y-p.Y;
                    if(!sight.Contains(view.Layout,tower.X,tower.Y,p.X,p.Y,x*x+y*y) ||
                        !view.Layout.FireLine(tower.X,tower.Y,p.X,p.Y)) continue;
                }
                total+=p.Weight;
            }
            return total;
        }
    }

    public sealed partial class Duel
    {
        private sealed partial class RidgeOpponent
        {
            // Prepare authorized optics alongside the other seat work.
            // Never retain answers across reports. The same position and
            // range can yield different sight after a passage or wall edit.
            internal sealed class SurveySight
            {
                private readonly PhaseColumn<RidgeVision.Source> eyes=new(ColumnUse.Planning);
                internal readonly InfluenceField Coverage=new();
                private int capacity;

                internal void Reserve(Duel game,ControllerInput input)
                {
                    var view=input.Rules;
                    capacity=0;
                    int possible=view.Contacts.Length;
                    if(view.SightMask==(1<<view.Seat)) possible-=input.Foreign;
                    if(!view.Config.Fog || possible<CandidateGrid.MinRoster) return;
                    int required=RidgeVision.Observers.Capacity(possible);
                    eyes.Reserve(game,required);
                    Coverage.Reserve(game,required);
                    capacity=required;
                }

                internal void End() => capacity=0;

                internal bool Prepare(DuelView view)
                {
                    if(capacity==0) return false;
#if CROSSING_CHECKS
                    if(Coverage.ForceScan) return false;
#endif
                    var sources=eyes.Span.Slice(0,capacity);
                    int used=new RidgeVision.Observers(view).Fill(sources);
                    Coverage.Survey(view,sources.Slice(0,used));
                    return true;
                }

                internal bool Current(DuelView view,int x,int y)
                {
                    var local=Coverage.At(x,y);
                    var sources=eyes.Span;
                    for(int i=local.Next();i>=0;i=local.Next())
                    {
#if CROSSING_CHECKS
                        Coverage.Refined++;
#endif
                        if(sources[i].Covers(view,x,y)) return true;
                    }
                    return false;
                }
            }

            // A returning hauler still owns the pickup it was seen approaching.
            // Retain only uninterrupted jobs from this seat's private reports.
            private Dictionary<int, (int Node, (int X, int Y) Point)> pickups = new(), priorPickups = new();

            private void ObservePickups(Contact[] team)
            {
                (priorPickups, pickups) = (pickups, priorPickups);
                pickups.Clear();
                foreach (var worker in team)
                {
                    if (worker.Kind != Hull.Worker || worker.NodeId < 0) continue;
                    if (worker.State == Work.Gather)
                        pickups[worker.Id] = (worker.NodeId, (worker.TargetX, worker.TargetY));
                    else if (worker.State == Work.Return && priorPickups.TryGetValue(worker.Id, out var old) &&
                        worker.NodeId == old.Node)
                        pickups[worker.Id] = old;
                }
            }

            static partial void SurveyPickup();

            private struct PickupSlot
            {
                internal bool Known, Closed;
                internal Contact? Only;
            }

            private struct PickupNode
            {
                internal int Claims;
                internal PickupSlot[]? Slots;
                private int open, personal;

                internal void Observe(PickupSlot slot)
                {
                    if(slot.Closed) return;
                    if(slot.Only==null) open++;
                    else personal++;
                }

                // The survey fills a prefix in slot order. Only a complete
                // survey can rule a seam out before scoring it. Assignments
                // can change after each accepted order, even on this report.
                internal bool MayOffer(Contact worker,int assigned)
                {
                    if(Slots==null || !Slots[^1].Known) return true;
                    int needed=Math.Max(0,assigned-Claims)+1;
                    if(needed<=open) return true;
                    if(needed>open+personal) return false;
                    foreach(var lane in Slots)
                        if(!lane.Closed && lane.Only==worker && --needed<=open) return true;
                    return false;
                }
            }

            private static bool Obstruct(ref PickupSlot lane,Contact actor)
            {
                if(lane.Only==actor) return false;
                if(lane.Only!=null) return lane.Closed=true;
                lane.Only=actor;
                return false;
            }

            // A returning pickup and a march target can block the same slot.
            // One distinct blocker leaves it open to that worker alone. For a
            // direct query skip the worker and stop at the first obstruction.
            private PickupSlot InspectPickup(Decision plan,int node,int slot,Contact? skip,
                Contact? builder,InfluenceField? field,ref long visited)
            {
                SurveyPickup();
                var map=plan.View.Layout;
                var point=map.PickupAt(node,slot);
                var lane=new PickupSlot { Known=true, Closed=map.Blocked(point.X,point.Y) };
                // Only haulers query this survey. The dispatched builder
                // cannot claim a lane and its previous target is obsolete.
                if(builder!=null && AssignedTarget(map,Hull.Worker,point.X,point.Y,
                    builder.Kind,builder.TargetX,builder.TargetY)) lane.Closed=true;
                if(lane.Closed) return lane;
                int moved=builder?.Id ?? 0;
                if(field!=null)
                {
                    var local=field.At(point.X,point.Y);
                    for(int i=local.Next();i>=0;i=local.Next())
                    {
#if CROSSING_CHECKS
                        field.Refined++;
#endif
                        var other=plan.Team[i];
                        if(other.Id!=moved && AssignedTarget(map,Hull.Worker,point.X,point.Y,other.Kind,other.TargetX,other.TargetY) &&
                            Obstruct(ref lane,other)) return lane;
                    }
                    // A returning worker's reserved pickup can be far from
                    // its new destination, even across a seam boundary.
                    foreach(var claim in pickups)
                        if(claim.Key!=moved && PickupsOverlap(point,claim.Value.Point,map.Scale) &&
                            plan.Own(claim.Key) is Contact other && other.State==Work.Return &&
                            Obstruct(ref lane,other)) break;
                    return lane;
                }
                var kind=skip?.Kind ?? Hull.Worker;
                foreach(var other in plan.Team)
                {
                    visited++;
                    if(other==skip || other==lane.Only || other.Id==moved) continue;
                    if(AssignedTarget(map,kind,point.X,point.Y,other.Kind,other.TargetX,other.TargetY) ||
                        other.State==Work.Return && pickups.TryGetValue(other.Id,out var claim) &&
                        PickupsOverlap(point,claim.Point,map.Scale))
                    {
                        if(skip!=null || lane.Only!=null) { lane.Closed=true; break; }
                        lane.Only=other;
                    }
                }
                return lane;
            }

            // Compare consecutive private reports. A carrier can switch doors
            // without moving, so track its position, not its destination.
            private Dictionary<int, (int X, int Y, int Tick, int Cargo)> returns = new(), lastReturns = new();
            private readonly List<Contact> waitingCarriers = new();

            internal void ReleaseCarriers() => waitingCarriers.Clear();

            private void ObserveReturns(Contact[] team, int tick)
            {
                (lastReturns, returns) = (returns, lastReturns);
                returns.Clear();
                waitingCarriers.Clear();
                foreach (var c in team)
                {
                    if (c.Kind != Hull.Worker || c.State != Work.Return || c.Cargo == 0 || c.RouteHeld) continue;
                    returns[c.Id] = (c.X, c.Y, tick, c.Cargo);
                    if (!lastReturns.TryGetValue(c.Id, out var prior) || tick <= prior.Tick || c.Cargo != prior.Cargo)
                        continue;
                    int expected = c.Speed * (tick - prior.Tick) / Rate;
                    if (Distance(c, prior.X, prior.Y) < Squared(Math.Min(Clearance, expected / 2)))
                        waitingCarriers.Add(c);
                }
            }

            // A site appears at most once. Compare exactly the survey's
            // original three keys, including the ID tie breaker.
            internal readonly struct SupplyRank
            {
                private readonly double cost;
                private readonly int later;
                internal readonly int Id;
                internal SupplyRank(int id,bool later,double cost)
                { Id=id; this.later=later ? 1 : 0; this.cost=cost; }
                internal bool Before(in SupplyRank other)
                {
                    if(later!=other.later) return later<other.later;
                    int order=cost.CompareTo(other.cost);
                    return order==0 ? Id<other.Id : order<0;
                }
            }

            // A one-decision projection from the owner's report. The map supplies
            // geography, never a list of places where buildings must go. Prices,
            // authority, collision on arrival and cargo routing remain in Core.
            private sealed partial class SupplyMap
            {
                private readonly Decision plan;
                private readonly DuelView view;
                private readonly Contact[] ours, safe;
                private PickupNode[]? pickupNodes;
                private readonly PlanWriter writer;
                private readonly Columns? columns;
                private long pickupTests;
                private InfluenceField? pickupField;
                private readonly List<int> seams = new List<int>();
                // A fallback estimates rank only. It cannot make an obstructed
                // return qualify as a direct haul for rare ore or construction.
                private struct Delivery
                {
                    internal double Direct, Estimate;
                }
                private readonly Delivery[] haul;
                private readonly int local;
                private readonly bool noReceiver;
                private readonly Func<int,int,bool> overrun;
                internal readonly Contact? Rear, Front;
                internal readonly bool LocalAlloy;
                internal readonly int Mills, Wanted;
                internal readonly (int X, int Y) Forward;

                // One dispatch precedes all pickup surveys. Overlay its
                // confirmed destination on the frozen owner report without
                // changing shared rows, indexed fields or recorded memory.
                private Contact? builder;
                internal void ReserveBuilder(Contact worker) => builder=writer.Builder(view,worker);

                // Accepted gather orders still change assigned.
                internal bool HasPickup(RidgeOpponent memory,Contact worker,int node,int assigned)
                {
                    PickupSlot[]? slots=null;
                    if(ours.Length>=CandidateGrid.MinRoster && plan.Workers.Length>1 && worker.Kind==Hull.Worker)
                    {
                        if(pickupNodes==null)
                        {
                            pickupNodes=new PickupNode[view.Layout.SiteTotal];
                            foreach(var claim in memory.pickups)
                                if(claim.Key!=builder?.Id && (uint)claim.Value.Node<pickupNodes.Length)
                                    pickupNodes[claim.Value.Node].Claims++;
                        }
                        assigned-=pickupNodes[node].Claims;
                        slots=pickupNodes[node].Slots??=new PickupSlot[SlotCount];
                    }
                    else
                    {
                        foreach(var claim in memory.pickups)
                            if(claim.Key!=builder?.Id && claim.Value.Node==node) assigned--;
                    }

                    for(int i=0;i<SlotCount;i++)
                    {
                        var lane=slots==null ? memory.InspectPickup(plan,node,i,worker,builder,null,ref pickupTests) : slots[i];
                        if(!lane.Known)
                        {
                            if(pickupField==null && pickupTests>=2L*ours.Length)
                                pickupField=writer.Prepare(columns?.Pickup,view,ours,Influence.Pickup);
                            slots![i]=lane=memory.InspectPickup(plan,node,i,null,builder,pickupField,ref pickupTests);
                            pickupNodes![node].Observe(lane);
                        }
                        if(lane.Closed || lane.Only!=null && lane.Only!=worker) continue;
                        if(assigned<=0) return true;
                        assigned--;
                    }
                    return false;
                }

                internal SupplyMap(Decision plan, bool[] exhausted, Func<int,int,bool> overrunAt,
                    Dictionary<Hull,int> retry,Columns? columns,PlanWriter writer)
                {
                    this.columns=columns;
                    this.writer=writer;
                    reconsider=retry;
                    this.plan=plan;
                    view=plan.View;
                    ours=plan.Team;
                    var team=ours;
                    overrun = overrunAt;
                    noReceiver=plan.Works==0;
                    safe = Array.FindAll(plan.Producers, c => c.BuildTicks == 0 &&
                        !overrun(c.X,c.Y));
                    var depots = safe.Where(c => c.Kind == Hull.Depot)
                        .OrderBy(c => FrontDistance(c)).ThenBy(c => c.Id).ToArray();
                    Mills = depots.Length;
                    Front = depots.FirstOrDefault();
                    Rear = depots.LastOrDefault();
                    var reserve = Front ?? safe.FirstOrDefault() ?? team.FirstOrDefault();
                    if (reserve != null) Forward = (reserve.X,reserve.Y);

                    local = Math.Max(2*Clearance,view.Config.Speed(Hull.Worker,view.Own)*LocalHaulSeconds);
                    haul = new Delivery[view.Layout.SiteTotal];
                    int work = 0;
                    for (int id=0; id<view.Layout.SiteTotal; ++id)
                    {
                        if (view.Layout.WetNode(id)) continue;
                        var node=view.Layout.Site(id);
                        if (view.Remaining[id]<=0 || exhausted[id] || node.Seat!=view.BankOf(view.Seat) && !view.Observed(id)) continue;
                        if (overrun(node.X,node.Y)) continue;
                        if (node.Seat==view.BankOf(view.Seat) && !IsRare(node.Type)) LocalAlloy=true;
                        seams.Add(id);
                        double distance=double.PositiveInfinity;
                        foreach (var receiver in safe)
                            distance=Math.Min(distance,DeliveryLeg(id,ReportedSite(view,receiver)));
                        haul[id]=new Delivery { Direct=distance, Estimate=distance };
                        if (distance<=local && !IsRare(node.Type)) work++;
                    }
                    // One short shift per served alloy vein. The conventional
                    // recruitment cap and queued workers still count elsewhere.
                    Wanted = LocalAlloy ? Math.Max(work,1)*SlotCount : seams.Count>0 ? 2 : 0;
                }

                // A straight clear segment is already a shortest legal leg. Try
                // both actual receiving faces. Longer detours are left to the
                // delivery planner, not replanned for every unit every decision.
                private double DeliveryLeg(int id, RidgeSite receiver)
                {
                    var pickup=view.Layout.PickupAt(id,SlotCount/2);
                    double best=double.PositiveInfinity;
                    for (int face=0;face<2;++face)
                    {
                        bool north=face==0;
                        double across=receiver.WorldScale ? receiver.ToLocal(pickup.X,pickup.Y).Y : pickup.Y-receiver.Y;
                        if (north ? across>0 : across<0) continue;
                        var p=receiver.Delivery(SlotCount/2,north);
                        if (receiver.Blocks(pickup.X,pickup.Y) ||
                            !view.Layout.Clear(pickup.X,pickup.Y,p.X,p.Y)) continue;
                        double leg=Math.Sqrt(Squared((long)p.X-pickup.X)+Squared((long)p.Y-pickup.Y));
                        best=Math.Min(best,leg);
                    }
                    return best;
                }

                private long FrontDistance(Contact site) => FrontDistance(site.X,site.Y);

                private long FrontDistance(int x,int y)
                {
                    long cost=long.MaxValue;
                    for (int i=0;i<view.Layout.SpanCount;++i)
                    {
                        if (!view.Layout.Open(i)) continue;
                        cost=Math.Min(cost,Squared(x-OriginX)+Squared(y-view.Layout.SpanY(i)));
                    }
                    return cost;
                }

                internal const int PlacementPasses=4;
                private long siteTests;
                private int indexedExtent;
                private InfluenceField? blockers;

                // Site and facility proposals share a report. Amortize the
                // field only after repeated scans. A wider or rotated site
                // must include its full world-space bounds before refinement.
                internal bool Occupied(in RidgeSite site)
                {
                    var rows=view.Units;
                    int extent=Math.Max(site.HalfX,site.HalfY);
                    // A stamp can touch four tiles. Skip the field for short
                    // searches that tend to collide with an early row.
                    if(extent>indexedExtent && siteTests>=(long)PlacementPasses*rows.Length)
                    {
                        blockers=writer.Placement(columns?.Placement,view,site,extent);
                        indexedExtent=extent;
                    }
                    if(blockers==null)
                    {
                        foreach(var c in rows)
                        {
                            siteTests++;
                            if(RidgeStats.Mobile(c.Kind) && RidgeConvoy.Blocks(site,c.Kind,c.X,c.Y)) return true;
                        }
                        return false;
                    }
                    var local=blockers.At(site.X,site.Y);
                    for(int i=local.Next();i>=0;i=local.Next())
                    {
#if CROSSING_CHECKS
                        blockers.Refined++;
#endif
                        var c=rows[i];
                        if(RidgeStats.Mobile(c.Kind) && RidgeConvoy.Blocks(site,c.Kind,c.X,c.Y)) return true;
                    }
                    return false;
                }

                internal int Priority(Contact works) => works == Front ? 0 : works == Rear ? 1 :
                    works.Kind == Hull.Base ? 2 : 3;

                internal int Rank(Contact worker,int[] assigned,int oreHands,int total,Span<SupplyRank> choices)
                {
                    if (worker.Placement || worker.AmmoPack!=0 || worker.Scrap!=0 || worker.Duty!=Duty.Off) return 0;
                    int rareHands=total-oreHands;
                    bool seekRare=oreHands>=3 && rareHands<Math.Max(1,Mills);
                    // Prefer a short walk and a clear return, then permit longer
                    // hauls on our own survey. Remote ore needs a current sighting.
                    double Cost(int id)
                    {
                        var n=view.Layout.Site(id);
                        double walk=Math.Sqrt(Distance(worker,n.X,n.Y));
                        double leg=haul[id].Estimate;
                        if (double.IsInfinity(leg))
                        {
                            long nearest=long.MaxValue;
                            foreach(var c in safe) nearest=Math.Min(nearest,Distance(c,n.X,n.Y));
                            leg=safe.Length==0 ? local : local + Math.Sqrt(nearest);
                            haul[id].Estimate=leg;
                        }
                        return walk+2*leg;
                    }
                    bool Candidate(int id)
                    {
                        var n=view.Layout.Site(id);
                        if (assigned[id]>=SlotCount) return false;
                        if (n.Seat!=view.BankOf(view.Seat) && LocalAlloy && Distance(worker,n.X,n.Y)>Squared(local)) return false;
                        if (worker.Cargo>0) return IsRare(n.Type)==(worker.CargoKind!=0);
                        if (pickupNodes!=null && !pickupNodes[id].MayOffer(worker,assigned[id])) return false;
                        return !IsRare(n.Type) || seekRare && haul[id].Direct<=local;
                    }
                    int used=0;
                    foreach(int id in seams)
                    {
                        if(!Candidate(id)) continue;
                        var offer=new SupplyRank(id,seekRare && !IsRare(view.Layout.Site(id).Type),Cost(id));
                        int pos=used++;
                        while(pos>0 && offer.Before(choices[pos-1]))
                        {
                            choices[pos]=choices[pos-1];
                            pos--;
                        }
                        choices[pos]=offer;
                    }
                    return used;
                }

                private bool Eligible(Contact w)
                {
                    if (w.Placement || w.RouteHeld || w.Duty!=Duty.Off || w.WorkTicks!=0) return false;
                    // After losing the last receiver a laden worker cannot
                    // deliver first. Construction preserves that physical load.
                    if (noReceiver && w.Cargo>0 && w.State is Work.Idle or Work.Return) return true;
                    return CampusReport.EmptyWorker(w.Kind,w.Cargo,w.Scrap,w.AmmoPack) &&
                        w.State is Work.Idle or Work.Move or Work.Gather;
                }

                // Only spare crews step away from a congested unloading face.
                // Leave active orders, cargo and the carrier's own route alone.
                internal bool ClearDelivery(Contact idle, Contact carrier, Func<int, Directive, bool> apply)
                {
                    if (idle.State != Work.Idle || !Eligible(idle) || idle.Cargo != 0 || idle.NodeId >= 0 ||
                        Distance(idle, carrier.X, carrier.Y) > Squared(2 * WalkerGap)) return false;
                    foreach (var receiver in safe)
                    {
                        var site = ReportedSite(view,receiver);
                        int apron = site.HalfX + RidgeSite.Access + WalkerGap;
                        if (Distance(idle, site.X, site.Y) > Squared(apron) ||
                            Distance(carrier, site.X, site.Y) > Squared(apron + WalkerGap) ||
                            Distance(receiver, carrier.TargetX, carrier.TargetY) > Squared(apron)) continue;
                        long best = long.MaxValue;
                        (int X, int Y) goal = default;
                        for (int i = 0; i < BerthCount; i++)
                        {
                            var p = site.Muster(i);
                            long cost = Distance(idle, p.X, p.Y);
                            if (cost >= best || Distance(carrier, p.X, p.Y) < Squared(2 * WalkerGap) ||
                                !view.Layout.Clear(idle.X, idle.Y, p.X, p.Y) ||
                                plan.UnderFire(p.X, p.Y, (int)Math.Ceiling(Math.Sqrt(cost))) ||
                                ours.Any(u => u != idle &&
                                    (TargetOverlap(idle.Kind, p.X, p.Y, u.Kind, u.TargetX, u.TargetY,view.Layout.Scale) ||
                                     TargetOverlap(idle.Kind, p.X, p.Y, u.Kind, u.X, u.Y,view.Layout.Scale)))) continue;
                            best = cost;
                            goal = p;
                        }
                        if (best < long.MaxValue && apply(view.Seat,
                            new Directive(Maneuver.March, idle.Id, goal.X, goal.Y))) return true;
                    }
                    return false;
                }

                internal bool CanAssign(Contact[] workers) => workers.Any(Eligible);

                // Coordinates here are objectives (veins, occupied facilities
                // or an available crew), never implied construction locations.
                internal Hull? Plan(Contact[] workers, Contact? threatened, bool raid, bool power,
                    out (int X,int Y,int Resume,int Node) focus)
                {
                    focus=default;
                    if (workers.Length==0 || ours.Any(c=>c.Placement && c.PlannedKind!=Hull.Dock)) return null;
                    foreach (var u in plan.Facilities)
                    {
                        if (RidgeStats.Mobile(u.Kind) || u.BuildTicks<=0 || overrun(u.X,u.Y) ||
                            ours.Any(c=>c.FoundationId==u.Id)) continue;
                        focus=(u.X,u.Y,u.Id,-1);
                        return u.Kind;
                    }
                    bool CanAdd(Hull kind)=>RidgeSiting.Count(view,kind)<view.Config.BuildingLimit(kind);
                    if (plan.Base==null && CanAdd(Hull.Base))
                    {
                        var crew=workers.OrderBy(c=>!Eligible(c)).ThenBy(c=>c.Id).First();
                        int id=seams.Where(i=>!IsRare(view.Layout.Site(i).Type))
                            .OrderBy(i=>Distance(crew,view.Layout.Site(i).X,view.Layout.Site(i).Y))
                            .DefaultIfEmpty(-1).First();
                        if (id>=0)
                        {
                            var p=view.Layout.Site(id);
                            focus=(p.X,p.Y,0,id);
                        }
                        else focus=(crew.X,crew.Y,0,-1);
                        return Hull.Base;
                    }
                    if (power && CanAdd(Hull.Tower) && (raid || threatened!=null || workers.Length>=7))
                    {
                        int reach=view.Config.Reach(Hull.Tower);
                        bool Guarded(Contact c)
                        {
                            if(!view.Layout.WorldScale) return plan.Facilities.Any(t=>t.Kind==Hull.Tower && Distance(t,c.X,c.Y)<=Squared(reach));
                            var defence=new RidgeDefence(view,c);
                            return !defence.Exposed || plan.Facilities.Any(t=>t.Kind==Hull.Tower && defence.Coverage(t)>0);
                        }
                        var defend=safe.Where(c=>!Guarded(c))
                            .OrderBy(c=>c!=threatened).ThenBy(Priority).ThenBy(c=>c.Id).FirstOrDefault();
                        if (defend!=null && (raid || threatened!=null || Mills>0))
                        {
                            focus=(defend.X,defend.Y,0,-1);
                            return Hull.Tower;
                        }
                    }

                    // Restore ordinary output and its first short freight
                    // routes before spending on specialist facilities.
                    if (Industry(workers, raid, out var sponsor) is Hull facility)
                    {
                        focus=(sponsor!.X,sponsor.Y,0,-1);
                        return facility;
                    }

                    // The first working mill enables research. Later sites must
                    // remove a long haul or provide a missing research resource.
                    if (!CanAdd(Hull.Depot) || workers.Length<4 && LocalAlloy &&
                        seams.Any(id=>haul[id].Direct<=local && !IsRare(view.Layout.Site(id).Type))) return null;
                    int served=seams.Count(id=>haul[id].Direct<=local && !IsRare(view.Layout.Site(id).Type));
                    bool needsRare=!seams.Any(id=>haul[id].Direct<=local && IsRare(view.Layout.Site(id).Type));
                    if (Mills>0 && served>0 && workers.Length<SlotCount+Mills+2 && !needsRare) return null;
                    int target=-1;
                    double best=double.PositiveInfinity;
                    foreach (int id in seams)
                    {
                        var p=view.Layout.Site(id);
                        bool rare=IsRare(p.Type);
                        if (haul[id].Direct<=local && (Mills>0 || !rare) || rare && !needsRare) continue;
                        double walk=Math.Sqrt(workers.Min(c=>Distance(c,p.X,p.Y)));
                        if (p.Seat!=view.BankOf(view.Seat) && LocalAlloy && walk>local) continue;
                        // A crew already at an exposed resource has a reason to
                        // build there, including across the river. Avoid paying
                        // for a tail of ore once research facilities exist.
                        int partner=Partner(id);
                        int fraction=0;
                        if (!rare && Mills>=2 && partner<0 && view.Config.Refine(false,view.Remaining[id],ref fraction)
                            < view.Config.Price(Hull.Depot)) continue;
                        double cost=walk+(rare?local:0)-(partner>=0?local:0)-
                            (view.Observed(id)?local:0);
                        if (cost>=best) continue;
                        best=cost; target=id;
                    }
                    if (target<0) return null;
                    var goal=view.Layout.Site(target);
                    focus=(goal.X,goal.Y,0,target);
                    return Hull.Depot;
                }

                private int Partner(int id)
                {
                    var a=view.Layout.Site(id);
                    int partner=-1;
                    long best=Squared(local);
                    foreach (int other in seams)
                    {
                        var b=view.Layout.Site(other);
                        if (a.Seat!=b.Seat || IsRare(a.Type)==IsRare(b.Type)) continue;
                        long d=Squared(a.X-b.X)+Squared(a.Y-b.Y);
                        if (d>=best) continue;
                        best=d; partner=other;
                    }
                    return partner;
                }

                // Defensive towers are axis aligned. Move the nearer edge just
                // past the closed worker wall in whole map millimetres.
                internal static (int X,int Y) BesideStand(RidgeSite tower,(int X,int Y) stand)
                {
                    int outside=tower.Scale.Wall(Hull.Worker)+1;
                    int x=stand.X+(tower.X<stand.X?-1:1)*(tower.HalfX+outside);
                    int y=stand.Y+(tower.Y<stand.Y?-1:1)*(tower.HalfY+outside);
                    return Math.Abs(x-tower.X)<=Math.Abs(y-tower.Y) ? (x,tower.Y) : (tower.X,y);
                }

                internal Contact? Dispatch(RidgeOpponent memory,Hull kind,(int X,int Y,int Resume,int Node) focus,
                    Contact[] workers, Func<int,Directive,bool> apply)
                {
                    var hands=workers.Where(Eligible).OrderBy(c=>c.State==Work.Gather)
                        .ThenBy(c=>Distance(c,focus.X,focus.Y)).ThenBy(c=>c.Id).ToArray();
                    if (hands.Length==0) return null;
                    if (focus.Resume!=0)
                    {
                        foreach (var hand in hands.Take(2))
                            if (RidgeSiting.ResumeProbe(view,hand.Id,focus.Resume).Length==0 &&
                                apply(view.Seat,new Directive(Maneuver.ResumeSite,hand.Id,focus.Resume))) return hand;
                        return null;
                    }

                    if (RidgeDesigns.Added(kind))
                        return Facility(memory,kind,focus.X,focus.Y,hands,apply);

                    var map=view.Layout;
                    int near=focus.Node>=0 ? Partner(focus.Node) : -1;
                    var shape=new RidgeSite(map.WorldScale,0,view.Seat,kind,0,0,scale:map.Scale,bank:view.BankOf(view.Seat));
                    var producer=kind==Hull.Tower && map.WorldScale ?
                        Array.Find(safe,c=>c.X==focus.X && c.Y==focus.Y) : null;
                    var defence=producer==null ? null : new RidgeDefence(view,producer);
                    int step=2*Clearance;
                    int cx=focus.X,cy=focus.Y;
                    if (focus.Node>=0)
                    {
                        var take=map.PickupAt(focus.Node,SlotCount/2);
                        int direction=Math.Sign(take.Y-cy);
                        cx=near>=0 ? (take.X+map.PickupAt(near,SlotCount/2).X)/2 : take.X;
                        cy=take.Y+direction*(shape.HalfY+RidgeSite.Access+step*2);
                    }
                    else
                    {
                        int facing=focus.X<OriginX ? 1 : -1;
                        int spacing=defence!=null ? defence.Producer.HalfX+shape.HalfX+2*step :
                            kind==Hull.Tower ? view.Config.Reach(kind)*3/4 : shape.HalfX+2*step;
                        cx+=facing*spacing;
                    }

                    // Cheap fit, working lanes, visibility and exits rank a
                    // bounded neighborhood. Only finalists ask for a path.
                    var choices=new List<(double Score,int X,int Y)>();
                    List<(int X,int Y)>? nearby=null;
                    void Consider(int x,int y,bool adjusted=false)
                    {
                        var site=new RidgeSite(map.WorldScale,0,view.Seat,kind,x,y,scale:map.Scale,bank:view.BankOf(view.Seat));
                        if (!map.Fits(site) || overrun(x,y)) return;
                        if (Occupied(site)) return;
                        if (!KeepsDoors(memory,site,out var stand))
                        {
                            if (!adjusted && defence!=null && stand.HasValue)
                                (nearby??=new()).Add(BesideStand(site,stand.Value));
                            return;
                        }
                        foreach (var wreck in view.Wrecks)
                            if (site.Contains(wreck.X,wreck.Y)) return;
                        int exits=0;
                        for (int i=0;i<RidgeSite.ExitCount;++i)
                        {
                            var exit=site.Exit(i);
                            if (!map.Blocked(exit.X,exit.Y)) exits++;
                        }
                        if (exits==0) return;
                        double score=Math.Sqrt(Squared(cx-x)+Squared(cy-y)) + (RidgeSite.ExitCount-exits)*Clearance;
                        if (!plan.Current(x,y)) score+=step;
                        if (focus.Node>=0)
                        {
                            // Keep the pickup and unloading rows distinct. A
                            // coincident lane is not a useful short return.
                            var pickup=map.PickupAt(focus.Node,SlotCount/2);
                            if (Math.Abs(pickup.Y-y)<shape.HalfY+RidgeSite.Access+step) return;
                            double leg=DeliveryLeg(focus.Node,site);
                            if (double.IsInfinity(leg)) return;
                            score+=2*leg;
                            if (near>=0) score+=Math.Min(local,DeliveryLeg(near,site));
                        }
                        if(defence!=null)
                        {
                            int reach=view.Config.Reach(kind);
                            if(view.Config.Fog) reach=Math.Min(reach,RidgeAdvance.Sight(view,kind));
                            var tower=new Contact{WorldScale=true,Scale=view.Layout.Scale,Seat=view.Seat,Kind=kind,X=x,Y=y,Reach=reach};
                            int coverage=defence.Coverage(tower);
                            if(coverage==0) return;
                            score-=coverage*step;
                        }
                        else if (kind==Hull.Tower && (Squared(x-focus.X)+Squared(y-focus.Y)>Squared(view.Config.Reach(kind)) ||
                            !map.FireLine(x,y,focus.X,focus.Y))) return;
                        choices.Add((score,x,y));
                    }
                    if(defence!=null)
                    {
                        // Search all four fronts. The centre of the producer
                        // can be far outside reach even for a good watch.
                        int dx=defence.Producer.HalfX+shape.HalfX;
                        int dy=defence.Producer.HalfY+shape.HalfY;
                        for(int i=-4;i<=4;i++)
                        for(int direction=-1;direction<=1;direction+=2)
                        for(int rank=1;rank<=3;rank++)
                        {
                            Consider(focus.X+direction*(dx+step*rank),focus.Y+i*step);
                            Consider(focus.X+i*step,focus.Y+direction*(dy+step*rank));
                        }
                    }
                    else for (int ring=0;ring<=4;++ring)
                    {
                        for (int i=-ring;i<=ring;++i)
                        {
                            Consider(cx+step*i,cy+step*ring);
                            if (ring>0) Consider(cx+step*i,cy-step*ring);
                            if (Math.Abs(i)==ring) continue;
                            Consider(cx+step*ring,cy+step*i);
                            Consider(cx-step*ring,cy+step*i);
                        }
                        if (ring>=2 && choices.Count>=4) break;
                    }
                    // The coarse grid can miss an entire usable front. Score
                    // at most one alternate per obstructed site, after the
                    // original samples, with the same checks and order limit.
                    if (nearby!=null)
                        foreach (var point in nearby)
                        {
                            if (choices.Exists(c=>c.X==point.X && c.Y==point.Y)) continue;
                            Consider(point.X,point.Y,adjusted:true);
                        }
                    // No location may be reused as a permission. The same
                    // player probe and order validator own every attempt.
                    foreach (var point in choices.OrderBy(p=>p.Score).Take(3))
                    foreach (var crew in hands.Take(2))
                    {
                        if (RidgeSiting.Probe(view,crew.Id,kind,point.X,point.Y).Length!=0) continue;
                        if(map.WorldScale)
                        {
                            var proposed=new RidgeSite(true,0,view.Seat,kind,point.X,point.Y,scale:view.Layout.Scale,bank:view.BankOf(view.Seat));
                            if(!proposed.WorkFrontage(map).Any(p=>map.Clear(crew.X,crew.Y,p.X,p.Y) ||
                                FieldRoute(crew.X,crew.Y,p.X,p.Y,map)!=null)) continue;
                        }
                        if (apply(view.Seat,new Directive(RidgeSiting.Action(kind),crew.Id,point.X,point.Y))) return crew;
                    }
                    return null;
                }
            }

            // Positions in this list are search goals only. An attack still
            // needs a present contact, even when this report is very recent.
            private sealed class Observation
            {
                internal readonly (int X,int Y) Point;
                internal readonly int BuildingId;
                internal int Last, RetryAfter;
                internal Observation(int x,int y,int id=0)
                { Point=(x,y); BuildingId=id; }
            }
            private readonly List<Observation> search = new List<Observation>();
            private bool sweeping;
            private int observedTick;

            private void ObserveTerrain(DuelView view, Contact[] seen,Decision? plan)
            {
                var map=view.Layout;
                observedTick=view.Tick;
                // The public roster can widen a terrain sweep. It never
                // supplies a start location or evidence of an occupied lot.
                int homeBank=view.BankOf(view.Seat);
                bool sharedBank=false;
                for (int owner=0;owner<view.SeatCount;++owner)
                    if (view.Hostile(owner) && view.BankOf(owner)==homeBank) { sharedBank=true; break; }
                // The neutral geology is public, including vacant basins.
                // Only an actual report can add an occupied coordinate.
                if (search.Count==0)
                {
                    for (int id=0;id<map.SiteTotal;++id)
                    {
                        if (map.WetNode(id)) continue;
                        var n=map.Site(id);
                        if (sharedBank || n.Seat!=homeBank) search.Add(new Observation(n.X,n.Y));
                    }
                }
                // Use exactly the geometry the player may remember. A last
                // sighting between decisions must not vanish, and a cleared
                // or retired report must not live on in a second AI cache.
                foreach (var building in map.Structures)
                {
                    if (!view.Hostile(building.Seat) || building.Kind==Hull.Dock) continue;
                    var report=search.Find(p=>p.BuildingId==building.Id);
                    if (report==null)
                    {
                        report=new Observation(building.X,building.Y,building.Id);
                        search.Add(report);
                    }
                    if (seen.Any(c=>c.Id==building.Id)) report.Last=view.Tick+1;
                }
                bool swept=true;
                for (int i=search.Count-1;i>=0;--i)
                {
                    var p=search[i];
                    if (p.BuildingId!=0)
                    {
                        if (!map.Structures.Any(c=>c.Id==p.BuildingId && view.Hostile(c.Seat))) search.RemoveAt(i);
                        continue;
                    }
                    if (plan?.Current(p.Point.X,p.Point.Y) ?? RidgeVision.Current(view,p.Point.X,p.Point.Y))
                        p.Last=view.Tick+1;
                    else if (p.Last==0) swept=false;
                }
                // A base no longer has to be next to ore. After the initial
                // resource sweep, include open land at scout sight spacing.
                if (!sweeping && swept)
                {
                    sweeping=true;
                    int pitch=Math.Max(2*LaneHalfWidth,view.Config.Sight(Hull.Scout));
                    for (int bank=0;bank<RidgeMap.Banks;++bank)
                    {
                        if (bank==homeBank && !sharedBank) continue;
                        int dir=bank==0 ? -1 : 1;
                        for (int x=Bank+pitch/2;x<map.Margin;x+=pitch)
                        for (int y=(map.Coast?.BaseY??map.Top)+pitch/2;y<map.Bottom;y+=pitch)
                        {
                            int px=OriginX+dir*x;
                            if (!map.Blocked(px,y)) search.Add(new Observation(px,y));
                        }
                    }
                }
            }

            private int ScoutTerrain(Contact? scout,HashSet<int>? claimed)
            {
                int best=-1, oldest=int.MaxValue;
                long nearest=long.MaxValue;
                for (int i=0;i<search.Count;++i)
                {
                    var area=search[i];
                    if (claimed?.Contains(i)==true || area.RetryAfter>=observedTick && area.RetryAfter>0) continue;
                    int priority=scout==null && area.BuildingId!=0 ? -1 : area.Last;
                    var p=area.Point;
                    long distance=scout==null ? Math.Abs(p.X-OriginX) : Distance(scout,p.X,p.Y);
                    if (priority>oldest || priority==oldest && distance>=nearest) continue;
                    best=i; nearest=distance; oldest=priority;
                }
                return best;
            }

            // One frozen seat report plus the guard marches accepted since
            // that report. A later guard can wrap onto the same station.
            private sealed class GuardBerths
            {
                private readonly DuelView view;
                private readonly bool priorSurvey;
                private readonly Dictionary<(Hull,int,int),(bool Occupied,int Reserved)> slots=new();
                private readonly List<(Hull Kind,int X,int Y)> claims=new();
                private readonly Dictionary<int,List<Contact>> nearby=new();
                private readonly int clearance;

                internal GuardBerths(DuelView view,bool priorSurvey,Columns? scratch)
                {
                    this.view=view;
                    this.priorSurvey=priorSurvey;
                    var scale=view.Layout.Scale;
                    if(scratch!=null && ReferenceEquals(scratch.BerthGap.Scale,scale))
                    {
                        clearance=scratch.BerthGap.Gap;
                        return;
                    }
                    // As in lane reservations, bound mixed pairs using
                    // the current game's spacing table.
                    for(Hull a=0;a<=RidgeDesigns.Last;a++)
                    {
                        if(!RidgeStats.Mobile(a) || RidgeStats.Marine(a)) continue;
                        for(Hull b=0;b<=a;b++)
                            if(RidgeStats.Mobile(b) && !RidgeStats.Marine(b))
                                clearance=Math.Max(clearance,scale.Gap(a,b));
                    }
                    if(scratch!=null) scratch.BerthGap=(scale,clearance);
                }

                private bool Overlaps(Hull kind,(int X,int Y) p,Hull other,int x,int y) =>
                    RidgeSpan(p.X,p.Y,x,y)<Squared(view.Layout.Scale.Gap(kind,other));

                // Keep only this survey's contacts. Bound all rotated
                // stations from the actual site, then test exact gaps
                // below. Only our own destinations are known.
                private List<Contact> Candidates(in RidgeSite site)
                {
                    if(nearby.TryGetValue(site.Id,out var rows)) return rows;
                    rows=new List<Contact>();
                    int x=site.X,y=site.Y;
                    long radius=0;
                    for(int i=0;i<BerthCount;i++)
                    {
                        var p=site.Muster(i);
                        radius=Math.Max(radius,Math.Max(Math.Abs((long)p.X-x),Math.Abs((long)p.Y-y)));
                    }
                    long bound=radius+clearance;
                    bool Near(int px,int py) => Math.Abs((long)px-x)<bound && Math.Abs((long)py-y)<bound;
                    foreach(var c in view.Units)
                    {
                        if(!RidgeStats.Mobile(c.Kind) || RidgeStats.Marine(c.Kind)) continue;
                        if(Near(c.X,c.Y) ||
                            c.Seat==view.Seat && c.State==Work.Move && Near(c.TargetX,c.TargetY))
                            rows.Add(c);
                    }
                    nearby.Add(site.Id,rows);
                    return rows;
                }

                private (bool Occupied,int Reserved) Inspect(in RidgeSite site,Hull kind,(int X,int Y) p)
                {
                    if(!RidgeConvoy.Fits(view.Layout,kind,p.X,p.Y)) return (true,-1);
                    bool occupied=false;
                    int reserved=0;
                    foreach(var c in Candidates(site))
                    {
                        bool here=Overlaps(kind,p,c.Kind,c.X,c.Y);
                        // A nearby shuttle is traffic, not a claim on a
                        // legal station. Give new substitutes full clearance
                        // from both it and its known destination. Only our
                        // own orders are known to this commander.
                        bool own=c.Seat==view.Seat;
                        bool marching=own && c.State==Work.Move;
                        bool passing=own && c.State is Work.Move or Work.Gather or Work.Return;
                        occupied|=here || marching && Overlaps(kind,p,c.Kind,c.TargetX,c.TargetY);
                        if(here && !passing || marching && p==(c.TargetX,c.TargetY))
                            reserved=reserved==0 ? c.Id : -1;
                    }
                    return (occupied,reserved);
                }

                private bool Available(in RidgeSite site,Contact guard,(int X,int Y) p,bool substitute)
                {
                    var key=(guard.Kind,p.X,p.Y);
                    if(!slots.TryGetValue(key,out var slot)) slots[key]=slot=Inspect(site,guard.Kind,p);
                    if(slot.Reserved!=0 && slot.Reserved!=guard.Id || substitute && slot.Occupied) return false;
                    foreach(var prior in claims)
                    {
                        if(!Overlaps(guard.Kind,p,prior.Kind,prior.X,prior.Y)) continue;
                        slots[key]=(true,-1);
                        return false;
                    }
                    return true;
                }

                private bool Find(Contact guard,Contact producer,int index,out (int X,int Y) point)
                {
                    var site=ReportedSite(view,producer);
                    bool substitute=false;
                    for(int slot=0;slot<BerthCount;slot++)
                    {
                        var p=site.Muster((slot+index)%BerthCount);
                        if(view.Layout.Blocked(p.X,p.Y)) continue;
                        // Keep the original first open centre when legal.
                        // Only new substitutes must avoid passing traffic.
                        if(!view.Layout.WorldScale || Available(site,guard,p,substitute))
                        {
                            point=p;
                            return true;
                        }
                        // Arrival clears Move. After the opening survey
                        // an idle guard exactly at a legal station of this
                        // same site can deploy there rather than turn back.
                        var current=(guard.TargetX,guard.TargetY);
                        bool settled=priorSurvey && guard.State==Work.Idle && (guard.X,guard.Y)==current;
                        if(!substitute && (settled || guard.State==Work.Move || guard.Detail.Deployed))
                        {
                            for(int i=0;i<BerthCount;i++)
                                if(site.Muster(i)==current && Available(site,guard,current,false))
                                {
                                    point=current;
                                    return true;
                                }
                        }
                        substitute=true;
                    }
                    point=default;
                    return false;
                }

                internal void Assign(Contact guard,Contact? producer,int index,Func<int,Directive,bool> apply)
                {
                    var point=(guard.X,guard.Y);
                    if(producer!=null && !Find(guard,producer,index,out point)) return;
                    if(guard.State==Work.Idle && guard.Kind is Hull.Patrol or Hull.Heavy &&
                        guard.TargetX==point.X && guard.TargetY==point.Y && !guard.Detail.Deployed)
                        Operate(view,guard,FieldOp.Deploy,0,apply);
                    if(!Reposition(view,guard,point.X,point.Y)) return;
                    if(apply(view.Seat,new Directive(Maneuver.March,guard.Id,point.X,point.Y)) && view.Layout.WorldScale)
                        claims.Add((guard.Kind,point.X,point.Y));
                }
            }
        }
    }
}
