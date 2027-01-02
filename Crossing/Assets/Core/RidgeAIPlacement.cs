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

        private readonly Func<int,int,bool>? observed;

        internal RidgeDefence(DuelView report,Contact producer,Func<int,int,bool>? observed=null)
        {
            view=report;
            this.observed=observed;
            Producer=new RidgeSite(producer);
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
            int x=enemy?.X??producer.X,y=enemy?.Y??producer.Y;
            if(enemy==null)
            {
                long distance=long.MaxValue;
                var map=view.Layout;
                for(int i=0;i<map.SpanCount;i++)
                {
                    if(!map.Open(i) || view.Passages[i].Warning>0) continue;
                    var p=map.BridgeAnchor(i,RidgeBridgePermit.EndOf(map,i,producer.X,producer.Y));
                    long dx=p.X-producer.X,dy=p.Y-producer.Y;
                    long gap=dx*dx+dy*dy;
                    if(gap>=distance) continue;
                    distance=gap;
                    (x,y)=p;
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

        // A spotter may disclose a lane beyond the tower's own optics.
        // Only the gun's surveyed shot can establish physical reach.
        internal static bool Covers(DuelView report,Contact tower,int x,int y,Func<int,int,bool>? observed=null)
        {
            if(!RidgeTargeting.Within(report,tower,x,y)) return false;
            if(!report.Config.Fog) return true;
            var eye=new RidgeVision.Source(tower.Id,tower.X,tower.Y,RidgeAdvance.Observe(report,tower));
            return eye.Covers(report,x,y) || (observed?.Invoke(x,y) ?? RidgeVision.Current(report,x,y));
        }

        internal int Coverage(Contact tower)
        {
            int total=0;
            var lot=new RidgeSite(tower);
            foreach(var p in lanes)
                if(!lot.Blocks(p.X,p.Y) && Covers(view,tower,p.X,p.Y,observed)) total+=p.Weight;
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
                var lane=new PickupSlot { Known=true, Closed=!RidgeConvoy.Fits(map,Hull.Worker,point.X,point.Y) };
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

            // Reserve the next shift only when this one will finish by the
            // next plan. A raid can still pre-book a replacement immediately.
            // A completed hull blocking the door cannot absorb another order.
            private static bool NextShift(Contact site,bool raid,int thinkTicks)
            {
                if (site.Queued==0) return true;
                if (site.Queued>1 || site.State==Work.Blocked || site.Jobs[0].Returning ||
                    !RidgeGrid.DrawsProduction(site.Queued,site.QueueTicks,site.DeployTicks)) return false;
                if (raid) return true;
                return site.GridHeld==0 && (site.QueueTicks>0 ?
                    site.QueueTicks+site.Jobs[0].DeployTicks : site.DeployTicks)<=thinkTicks;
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
                private readonly (int Node,int Lanes,int X,int Y) shared;

                private readonly PickupFrontage homeFrontage;

                // Visible workers influence the number of shifts, independently
                // of the physical frontage or its receiving apron. An allied
                // yard stays shared after our first payout even if its crew
                // is temporarily out of sight.
                private (int Node,int Lanes,int X,int Y) HomeTraffic()
                {
                    if(!homeFrontage.Shared) return default;
                    int node=HomeNode(view.HomePad);
                    if(!seams.Contains(node)) return default;
                    var deposit=view.Layout.Site(node);
                    uint neighbours=homeFrontage.Yards&~(1u<<view.Seat);
                    Span<int> hands=stackalloc int[RidgeCapacity.Participants];
                    hands.Clear();
                    if(view.Delivered!=0)
                        foreach(var body in view.Units)
                            if(body.Kind==Hull.Worker && (neighbours&(1u<<body.Seat))!=0 &&
                                Distance(body,deposit.X,deposit.Y)<=Squared(RidgeHomestead.Radius))
                                hands[body.Seat]++;
                    int lanes=SlotCount,share=0;
                    int allowance=(SlotCount+homeFrontage.YardCount-1)/homeFrontage.YardCount;
                    for(uint seats=neighbours;seats!=0;)
                    {
                        int other=RidgeBits.TakeBit(ref seats);
                        lanes-=Math.Min(view.Delivered==0 ? SlotCount : hands[other],allowance);
                    }
                    if(homeFrontage.YardCount<=SlotCount)
                        for(uint preferred=homeFrontage.Preferred;preferred!=0;preferred&=preferred-1) share++;
                    lanes=Math.Max(Math.Max(1,share),lanes);
                    var start=view.Layout.PickupAt(node,homeFrontage.ApproachSlot);
                    return (node,lanes,start.X,start.Y);
                }

                internal long DispatchOrder(Contact c,int x,int y)=>shared.Lanes>0 ?
                    -Distance(c,shared.X,shared.Y) : Distance(c,x,y);

                // A neighbouring yard can become visible after an entire
                // shift has left. Yield excess empty approaches entering
                // from its side. The slot at the end of a route does not
                // tell us which side an already dispatched worker is using.
                internal bool YieldApproach(Contact worker, int[] assigned)
                {
                    if(shared.Lanes==0 || worker.NodeId!=shared.Node ||
                        assigned[shared.Node]<=shared.Lanes || worker.State!=Work.Gather ||
                        worker.WorkTicks!=0 || worker.Cargo!=0 || worker.Duty!=Duty.Off) return false;
                    var centre=view.Layout.PickupAt(shared.Node,SlotCount/2);
                    long ownSide=(long)shared.X-centre.X;
                    if(ownSide!=0 && ((long)worker.X-centre.X)*ownSide>=0) return false;
                    long assignedSpan=RidgeSpan(worker.TargetX,worker.TargetY,shared.X,shared.Y);
                    int nearer=0;
                    for(int i=0;i<SlotCount;i++)
                    {
                        var q=view.Layout.PickupAt(shared.Node,i);
                        if(q==(worker.TargetX,worker.TargetY) && (homeFrontage.Preferred&(1u<<i))!=0) return false;
                        if(RidgeSpan(q.X,q.Y,shared.X,shared.Y)<assignedSpan) nearer++;
                    }
                    return nearer>=shared.Lanes &&
                        Distance(worker,worker.TargetX,worker.TargetY)>Squared(view.Layout.Scale.Wall(worker.Kind));
                }
                private readonly bool noReceiver,localRare;
                private readonly Func<int,int,bool> overrun;
                internal readonly Contact? Rear, Front;
                internal readonly bool LocalAlloy;
                internal readonly int Mills, Wanted;
                internal readonly (int X, int Y) Forward;
                internal int SharedHome => homeFrontage.Shared ? RidgeHomestead.InitialHQ(view.Seat,view.Paired) : 0;

                // One dispatch precedes all pickup surveys. Overlay its
                // confirmed destination on the frozen owner report without
                // changing shared rows, indexed fields or recorded memory.
                private Contact? builder;
                internal void ReserveBuilder(Contact worker) => builder=writer.Builder(view,worker);

                // Accepted gather orders still change assigned.
                internal bool HasPickup(RidgeOpponent memory,Contact worker,int node,int assigned)
                {
                    if(!view.KnownSeam(node) || !view.Layout.TrySite(node,out _)) return false;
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
                    int work=0,rare=0;
                    for (int id=0; id<view.Layout.DrySites; ++id)
                    {
                        // Only a measured, usable claim can enter ranking,
                        // industrial dispatch or physical frontage searches.
                        if (exhausted[id] || RidgeStanding.SupplyReason(view,id).Length!=0 ||
                            !view.Layout.TrySite(id,out var node)) continue;
                        if (overrun(node.X,node.Y)) continue;
                        seams.Add(id);
                        double distance=double.PositiveInfinity;
                        foreach (var receiver in safe)
                            distance=Math.Min(distance,DeliveryLeg(id,ReportedSite(view,receiver),view.Layout,Cut,out _));
                        haul[id]=new Delivery { Direct=distance, Estimate=distance };
                        if (distance<=local)
                        {
                            if (IsRare(node.Type)) rare++; else work++;
                        }
                    }
                    // Count only observed, usable short hauls. A rare carrier
                    // and a worker already committed to site work cannot also
                    // keep an alloy lane running. The opening still starts
                    // with one shift before the first depot is operational.
                    LocalAlloy=work>0;
                    localRare=rare>0;
                    homeFrontage=view.HomePad>=0 ? SharedPickupFrontage(view,HomeNode(view.HomePad)) : default;
                    shared=HomeTraffic();
                    int shifts=Math.Max(work,1)*SlotCount;
                    if(shared.Lanes>0 && haul[shared.Node].Direct<=local) shifts-=SlotCount-shared.Lanes;
                    int support=Mills==0 ? 0 : Math.Min(rare*SlotCount,Mills)+
                        ours.Count(c=>c.Kind==Hull.Worker && (c.Placement ||
                            c.State is Work.Build or Work.Repair or Work.Resupply or Work.Engineer));
                    Wanted = LocalAlloy ? shifts+support : seams.Count>0 ? 2 : 0;
                }

                // The receiver and pickup are taken from this cut's seat report.
                // Only an open endpoint and a checked worker route can establish
                // service. Traffic and final slot assignment belong to delivery.
                // Unknown is an unproved estimate beyond the short haul.
                // Deferred has unread or unfinished legs. Refused has no
                // usable endpoint, or a proven miss on every possible leg.
                private enum Bid { Unknown, Deferred, Refused, Accepted }
                partial void ServiceLeg(ref Battlefield.Leg leg);
                private int Cut => Math.Max(0,view.Tick-1)/view.Config.ThinkTicks;

                private static double EstimateLeg(int id,RidgeSite receiver,RidgeMap chart)
                {
                    var p=chart.PickupAt(id,SlotCount/2);
                    bool north=receiver.ToLocal(p.X,p.Y).Y<0;
                    var q=receiver.Delivery(ReceivingLane(receiver,p,north,SlotCount/2),north);
                    return Battlefield.Length(q.X-p.X,q.Y-p.Y);
                }

                private double DeliveryLeg(int id,RidgeSite receiver,RidgeMap chart,int pass,out Bid result)
                {
                    const int mid=SlotCount/2;
                    var centre=chart.PickupAt(id,mid);
                    bool upper=receiver.ToLocal(centre.X,centre.Y).Y<0;
                    var preferred=receiver.Delivery(ReceivingLane(receiver,centre,upper,mid),upper);
                    bool Free((int X,int Y) p)=>!chart.Blocked(p.X,p.Y) &&
                        RidgeConvoy.Fits(chart,Hull.Worker,p.X,p.Y);
                    bool Door((int X,int Y) p)=>Free(p) && chart.Visible(p.X,p.Y,receiver.X,receiver.Y);
                    bool Start((int X,int Y) p)=>!receiver.Blocks(p.X,p.Y,chart.Scale.Wall(Hull.Worker)) && Free(p);
                    double best=double.PositiveInfinity;
                    if(Start(centre) && Door(preferred) &&
                        RidgeConvoy.Clear(chart,Hull.Worker,centre.X,centre.Y,preferred.X,preferred.Y))
                    {
                        best=Battlefield.Length(preferred.X-centre.X,preferred.Y-centre.Y);
                        if(best<=local) { result=Bid.Accepted; return best; }
                    }

                    result=double.IsInfinity(best) ? Bid.Unknown : Bid.Accepted;
                    // Outside short-haul reach even at opposite edges. Leave
                    // an unproved long trip to ranking and the live pathfinder.
                    int reach=Math.Max(receiver.HalfX,receiver.HalfY)+receiver.ServiceOffset;
                    var edge=chart.PickupAt(id,0);
                    var far=chart.PickupAt(id,SlotCount-1);
                    int row=Math.Max(Math.Abs(edge.X-centre.X),Math.Abs(far.X-centre.X));
                    int lane=Math.Abs(RidgeMap.Lane(0,true));
                    if(Math.Abs(centre.X-receiver.X)>local+reach+row+lane ||
                        Math.Abs(centre.Y-receiver.Y)>local+reach+lane) return best;

                    var starts=new List<(int X,int Y)>(SlotCount);
                    var doors=new List<(int X,int Y)>(DeliveryDoors);
                    void Consider((int X,int Y) q) { if(!doors.Contains(q) && Door(q)) doors.Add(q); }
                    for(int i=0;i<SlotCount;i++)
                    {
                        var p=chart.PickupAt(id,(i+mid)%SlotCount);
                        if(Start(p)) starts.Add(p);
                        Consider(receiver.Delivery(i,upper));
                        Consider(receiver.Delivery(i,!upper));
                    }
                    for(int i=0;i<RidgeSite.Faces;i++) Consider(receiver.Approach(i));
                    if(starts.Count==0 || doors.Count==0) { result=Bid.Refused; return double.PositiveInfinity; }

                    var legs=new List<((int X,int Y) From,(int X,int Y) To,long Cost,bool Same)>();
                    bool unread=false,incomplete=false;
                    foreach(var p in starts)
                    foreach(var q in doors)
                    {
                        long cost=Squared(p.X-q.X)+Squared(p.Y-q.Y);
                        if(cost>Squared(local)) { unread=true; continue; }
                        if(RidgeConvoy.Clear(chart,Hull.Worker,p.X,p.Y,q.X,q.Y))
                        {
                            result=Bid.Accepted;
                            return Math.Sqrt(cost);
                        }
                        bool same=chart.TryRegion(p.X,p.Y,out var a) && chart.TryRegion(q.X,q.Y,out var b) && a.Equals(b);
                        legs.Add((p,q,cost,same));
                    }

                    // Try one pickup row's worth of graph requests per cut.
                    // Equal bounds prefer the same land region. Neither a
                    // district boundary nor a missing label rules out travel.
                    int offset=Page(legs.Count,SlotCount,pass);
                    foreach(var leg in legs.OrderBy(t=>t.Cost).ThenByDescending(t=>t.Same).Skip(offset).Take(SlotCount))
                    {
                        var p=leg.From; var q=leg.To;
                        var trip=FieldLeg(p.X,p.Y,q.X,q.Y,chart);
                        ServiceLeg(ref trip);
                        incomplete|=trip.Resolution==Battlefield.RouteResolution.Incomplete;
                        if(trip.Resolution!=Battlefield.RouteResolution.Found) continue;
                        double length=RidgeStanding.RouteLength(p.X,p.Y,trip.AsStack()!);
                        best=Math.Min(best,length);
                        if(best<=local) break;
                    }
                    if(!double.IsPositiveInfinity(best)) result=Bid.Accepted;
                    else if(incomplete || legs.Count>SlotCount) result=Bid.Deferred;
                    // A longer leg was never asked for, so it stays unproved.
                    else if(!unread) result=Bid.Refused;
                    return best;
                }

                private long FrontDistance(Contact site) => FrontDistance(site.X,site.Y);

                private long FrontDistance(int x,int y)
                {
                    long cost=long.MaxValue;
                    for (int i=0;i<view.Layout.SpanCount;++i)
                    {
                        if (!view.Layout.Open(i) || view.Passages[i].Warning>0) continue;
                        var p=view.Layout.BridgeAnchor(i,RidgeBridgePermit.EndOf(view.Layout,i,x,y));
                        cost=Math.Min(cost,Squared(x-p.X)+Squared(y-p.Y));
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

                private bool SeekRare(int oreHands,int rareHands) => oreHands>=3 && rareHands<Math.Max(1,Mills);

                // A continuing gather loop never enters Idle. A newly surveyed
                // short haul can otherwise lapse before another worker arrives.
                // Prefer idle hands and keep the normal alloy floor after a move.
                internal bool NeedsRareCrew(Contact[] workers,Contact? builder,Contact? engineer,int oreHands,int total)
                {
                    if(!localRare || total!=oreHands || !SeekRare(oreHands-1,0)) return false;
                    foreach(var w in workers)
                        if(w!=builder && w!=engineer && w.State is Work.Idle or Work.Move && Eligible(w)) return false;
                    return true;
                }

                internal bool SpareGatherer(Contact w,int[] assigned) =>
                    w.State==Work.Gather && w.NodeId>=0 && assigned[w.NodeId]>1 &&
                    (shared.Lanes==0 || w.NodeId!=shared.Node) && Eligible(w);

                internal bool NearbyRare(Contact w,int node)
                {
                    var site=view.Layout.Site(node);
                    return IsRare(site.Type) && Distance(w,site.X,site.Y)<=Squared(local);
                }

                internal int Rank(Contact worker,int[] assigned,int oreHands,int total,Span<SupplyRank> choices)
                {
                    if (worker.Placement || worker.AmmoPack!=0 || worker.Scrap!=0 || worker.Duty!=Duty.Off) return 0;
                    int rareHands=total-oreHands;
                    bool seekRare=SeekRare(oreHands,rareHands);
                    // Prefer a short walk and a clear return. SupplyReason
                    // has already checked whether a dated survey suffices.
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
                        if (worker.Cargo>0) return IsRare(n.Type)==(worker.CargoKind!=0);
                        if (id==shared.Node && shared.Lanes>0 && assigned[id]>=shared.Lanes) return false;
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
                    if (!CanAssign(workers)) return null;
                    foreach (var u in plan.Facilities)
                    {
                        if (RidgeStats.Mobile(u.Kind) || u.BuildTicks<=0 || overrun(u.X,u.Y) ||
                            ours.Any(c=>c.FoundationId==u.Id)) continue;
                        focus=(u.X,u.Y,u.Id,-1);
                        return u.Kind;
                    }
                    if (plan.Roster.SiteClaims>=plan.Roster.SiteLimit) return null;
                    // A worker en route already owns the paid objective. It
                    // does not own every other job in the settlement.
                    bool CanAdd(Hull kind)=>!ours.Any(c=>c.Placement && c.PlannedKind==kind) &&
                        RidgeSiting.Count(view,kind)<view.Config.BuildingLimit(kind);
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
                        bool Guarded(Contact c)
                        {
                            var defence=new RidgeDefence(view,c,plan.Current);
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

                    // Prefer new capacity at a working settlement when all
                    // safe trainers are busy or a project needs another source.
                    // Do this before less urgent specialist construction can
                    // consume the last site or the money for new production.
                    if (CanAdd(Hull.Depot) && Expansion(workers,raid) is Contact centre)
                    {
                        focus=(centre.X,centre.Y,0,-1);
                        return Hull.Depot;
                    }

                    // Restore ordinary output and its first short freight
                    // routes before spending on specialist facilities.
                    if (Industry(workers, raid, out var sponsor) is Hull facility && CanAdd(facility))
                    {
                        focus=(sponsor!.X,sponsor.Y,0,-1);
                        return facility;
                    }

                    // Other expansion must remove a long haul or provide a
                    // missing resource. Keep the current alloy shift staffed
                    // without requiring more workers than we intend to hire.
                    if (!CanAdd(Hull.Depot) || workers.Length<4 && LocalAlloy) return null;
                    if (Mills>0 && LocalAlloy && workers.Length<=SlotCount && localRare) return null;
                    int target=-1;
                    double best=double.PositiveInfinity;
                    foreach (int id in seams)
                    {
                        var p=view.Layout.Site(id);
                        bool rare=IsRare(p.Type);
                        if (haul[id].Direct<=local && (Mills>0 || !rare) || rare && localRare) continue;
                        double walk=Math.Sqrt(workers.Min(c=>Distance(c,p.X,p.Y)));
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
                    // A first study site is useful even if every local
                    // load already has a short trip to the headquarters.
                    // Never spend a district-length march on a distant
                    // lot while a working settlement still lacks one.
                    if (StudyHome is Contact home && LocalAlloy)
                    {
                        var nearby=target<0 ? default : view.Layout.Site(target);
                        if (target<0 || !workers.Any(c=>Distance(c,nearby.X,nearby.Y)<=Squared(local)))
                        {
                            focus=(home.X,home.Y,0,-1);
                            return Hull.Depot;
                        }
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
                        if (IsRare(a.Type)==IsRare(b.Type)) continue;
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

                private Contact? StudyHome => view.Config.Progression && plan.Depot==null &&
                    plan.Base is Contact home && Array.IndexOf(safe,home)>=0 &&
                    (!reconsider.TryGetValue(Hull.Depot,out int next) || next<=view.Tick) ? home : null;

                private Contact? Expansion(Contact[] workers,bool raid)
                {
                    if (raid || Mills==0 || !LocalAlloy || workers.Length<SlotCount ||
                        reconsider.TryGetValue(Hull.Depot,out int next) && next>view.Tick) return null;
                    var cfg=view.Config;
                    if (plan.Alloy<cfg.Price(Hull.Depot) || plan.Rare<cfg.RareCost(Hull.Depot)) return null;
                    bool supply=cfg.Progression && (!view.Siege || view.Fit==0 || !view.NetworkBuilt) &&
                        view.ComputeSupply<cfg.StudyCompute && RidgeAdvance.StudySetupIssue(cfg).Length==0;
                    if (!supply)
                    {
                        // A new trainer only helps when the current ones can
                        // turn their paid work into reinforcements and we can
                        // afford another round after the construction quote.
                        int round=safe.Length+1;
                        if (plan.Roster.MobileLimit-plan.Roster.Occupied<round ||
                            plan.Alloy-cfg.Price(Hull.Depot)<(long)round*cfg.Price(Hull.Patrol) ||
                            plan.Rare-cfg.RareCost(Hull.Depot)<(long)round*cfg.RareCost(Hull.Patrol) ||
                            view.PowerSupply+cfg.DepotPower<view.PowerUsed+cfg.TrainPower ||
                            view.ComputeSupply+cfg.DepotCompute<view.ComputeUsed+cfg.TrainCompute) return null;
                        foreach (var works in safe)
                            if (works.Lab.Id==0 && (works.GridHeld!=0 || works.State==Work.Blocked ||
                                !RidgeGrid.DrawsProduction(works.Queued,works.QueueTicks,works.DeployTicks)))
                                return null;
                    }
                    // The nearest staffed front is preferable to a cross-map
                    // dispatch. The final lot and the worker path still pass
                    // the ordinary sight, occupancy and door checks.
                    Contact? best=null;
                    long distance=Squared(local);
                    foreach (var worker in workers)
                    {
                        if (!Eligible(worker)) continue;
                        foreach (var site in safe)
                        {
                            long trip=Distance(worker,site.X,site.Y);
                            if (trip>=distance) continue;
                            distance=trip;
                            best=site;
                        }
                    }
                    return best;
                }

                // A site may have dozens of work faces. Check all direct
                // approaches before spending a world search on any one of
                // them. Keep only this decision's authorized chart and bids.
                private readonly struct ApproachBid
                {
                    internal readonly Contact Hand;
                    internal readonly RidgeSite Lot;
                    internal readonly (int X,int Y)[] Faces;
                    internal ApproachBid(Contact hand,RidgeSite lot,(int X,int Y)[] faces)
                    { Hand=hand; Lot=lot; Faces=faces; }
                }

                private bool DirectBid(Contact hand,RidgeSite lot,ref List<ApproachBid>? detours)
                {
                    var map=view.Layout;
                    var faces=RidgeSiting.WorkFaces(map,lot)
                        .Concat(RidgeSiting.InspectionFaces(new RuleQuery(view),map,lot)).Distinct().ToArray();
                    if(faces.Any(p=>RidgeConvoy.Clear(map,Hull.Worker,hand.X,hand.Y,p.X,p.Y))) return true;
                    if(faces.Length>0) (detours??=new()).Add(new ApproachBid(hand,lot,faces));
                    return false;
                }

                // Rotate the crew/lot first, then its faces. A missed or
                // incomplete quote does not close the lot or reserve stock.
                private Contact? TryDetour(List<ApproachBid>? detours,int pass,Func<int,Directive,bool> apply)
                {
                    if(detours==null) return null;
                    var bid=detours[pass%detours.Count];
                    var hand=bid.Hand;
                    var face=bid.Faces[pass/detours.Count%bid.Faces.Length];
                    var trip=RidgeConvoy.PlanLeg(null,view.Layout,Hull.Worker,hand.X,hand.Y,face.X,face.Y);
                    if(trip.Resolution!=Battlefield.RouteResolution.Found) return null;
                    var lot=bid.Lot;
                    return apply(view.Seat,new Directive(RidgeSiting.Action(lot.Kind),hand.Id,lot.X,lot.Y)) ? hand : null;
                }

                // Each pickup contributes at most one page per door.
                // For a fixed haul page, advance the approach independently
                // on successive sweeps. Lockstep rotation can miss a side
                // approach forever when only alternate hauls are legal.
                private const int DeliveryDoors=2*SlotCount+RidgeSite.Faces;
                private static (int Haul,int Approach) BidPages(int cut,bool needsHaul)
                {
                    if(!needsHaul) return (0,cut);
                    int page=cut%DeliveryDoors;
                    return (page,page+cut/DeliveryDoors);
                }

                private static int Page(int count,int width,int cut)=>
                    count<=width ? 0 : cut%((count+width-1)/width)*width;

                // Keep the best-ranked bids first. One rotating alternative
                // on each axis covers the remainder, including every pair.
                // Rebuild from the owner's latest claims and chart every cut.
                private const int CrewHead=2;
                private static IEnumerable<T> Finalists<T>(T[] rows,int head,int step)
                {
                    for(int i=0;i<Math.Min(rows.Length,head);i++) yield return rows[i];
                    if(rows.Length>head) yield return rows[head+step%(rows.Length-head)];
                }

                internal Contact? Dispatch(RidgeOpponent memory,Hull kind,(int X,int Y,int Resume,int Node) focus,
                    Contact[] workers, Func<int,Directive,bool> apply)
                {
                    const int LotHead=3;
                    var hands=workers.Where(Eligible).OrderBy(c=>c.State==Work.Gather)
                        .ThenBy(c=>Distance(c,focus.X,focus.Y)).ThenBy(c=>c.Id).ToArray();
                    if (hands.Length==0) return null;
                    if (focus.Resume!=0)
                    {
                        foreach (var hand in Finalists(hands,CrewHead,Cut))
                            if (RidgeSiting.ResumeProbe(view,hand.Id,focus.Resume).Length==0 &&
                                apply(view.Seat,new Directive(Maneuver.ResumeSite,hand.Id,focus.Resume))) return hand;
                        return null;
                    }

                    if (RidgeDesigns.Added(kind) || kind==Hull.Depot && focus.Node<0)
                        return Facility(memory,kind,focus.X,focus.Y,hands,apply);

                    var map=view.Layout;
                    // Only a known, usable deposit in this report can justify
                    // searching its physical frontage. An indication cannot.
                    if (focus.Node>=0 && !seams.Contains(focus.Node)) return null;
                    int near=focus.Node>=0 ? Partner(focus.Node) : -1;
                    var shape=new RidgeSite(0,view.Seat,kind,0,0,scale:map.Scale);
                    var producer=kind==Hull.Tower ?
                        Array.Find(safe,c=>c.X==focus.X && c.Y==focus.Y) : null;
                    var defence=producer==null ? null : new RidgeDefence(view,producer,plan.Current);
                    var profile=kind==Hull.Tower ? view.Config.Quote(view.FutureStats,view.Own,kind) : null;
                    int reach=profile?.Range(kind) ?? 0;
                    if(profile!=null && view.Config.Fog) reach=Math.Min(reach,RidgeAdvance.Sight(view,kind));
                    int step=2*Clearance;
                    int cx=focus.X,cy=focus.Y;
                    (int X,int Y) pickup=default;
                    if (focus.Node>=0)
                    {
                        pickup=map.PickupAt(focus.Node,SlotCount/2);
                        int direction=Math.Sign(pickup.Y-cy);
                        cx=near>=0 ? (pickup.X+map.PickupAt(near,SlotCount/2).X)/2 : pickup.X;
                        cy=pickup.Y+direction*(shape.HalfY+RidgeSite.Access+step*2);
                    }
                    else
                    {
                        int facing=hands[0].X<focus.X ? -1 : 1;
                        int spacing=defence!=null ? defence.Producer.HalfX+shape.HalfX+2*step :
                            kind==Hull.Tower ? view.Config.Reach(kind)*3/4 : shape.HalfX+2*step;
                        cx+=facing*spacing;
                    }

                    // Cheap fit, working lanes, visibility and exits rank a
                    // bounded neighborhood. Only finalists ask for a path.
                    var choices=new List<(double Score,int X,int Y,bool Short)>();
                    List<(int X,int Y)>? nearby=null;
                    bool extended=false,beside=false,crowdedDefence=false;
                    void Consider(int x,int y,bool adjusted=false)
                    {
                        // Keep the pickup and unloading rows distinct. Cull
                        // outlying lots before fitting the terrain and doors.
                        if (focus.Node>=0 && !beside && Math.Abs(pickup.Y-y)<shape.HalfY+RidgeSite.Access+step) return;
                        if (extended && (Math.Abs(x-pickup.X)>local ||
                            Math.Abs(y-pickup.Y)>local+shape.HalfY+shape.ServiceOffset)) return;
                        var site=new RidgeSite(0,view.Seat,kind,x,y,scale:map.Scale);
                        // One seat-safe chart for the foundation, its exits and haul.
                        // Route planning still respects remembered walls until observed.
                        var placement=RidgeSiting.ForPlacement(view,site);
                        if (!placement.Fits(site) || overrun(x,y)) return;
                        if (Occupied(site))
                        {
                            crowdedDefence|=defence!=null;
                            return;
                        }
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
                            if (!placement.Blocked(exit.X,exit.Y)) exits++;
                        }
                        if (exits==0) return;
                        double score=Math.Sqrt(Squared(cx-x)+Squared(cy-y)) + (RidgeSite.ExitCount-exits)*Clearance;
                        if (!plan.Current(x,y)) score+=step;
                        if (focus.Node>=0)
                        {
                            // Ranking only. A missed central lane cannot
                            // disqualify the site or prove a short return.
                            score+=2*EstimateLeg(focus.Node,site,placement);
                            if (near>=0) score+=Math.Min(local,EstimateLeg(near,site,placement));
                        }
                        if(profile!=null)
                        {
                            var tower=new Contact{Scale=map.Scale,Seat=view.Seat,Kind=kind,X=x,Y=y,
                                Reach=reach,ActorStats=profile};
                            if(defence!=null)
                            {
                                int coverage=defence.Coverage(tower);
                                if(coverage==0) return;
                                score-=coverage*step;
                            }
                            else if(!RidgeDefence.Covers(view,tower,focus.X,focus.Y,plan.Current)) return;
                        }
                        choices.Add((score,x,y,extended));
                    }
                    const int defenceRanks=3;
                    if(defence!=null)
                    {
                        // Search all four fronts. The centre of the producer
                        // can be far outside reach even for a good watch.
                        int dx=defence.Producer.HalfX+shape.HalfX;
                        int dy=defence.Producer.HalfY+shape.HalfY;
                        for(int i=-4;i<=4;i++)
                        for(int direction=-1;direction<=1;direction+=2)
                        for(int rank=1;rank<=defenceRanks;rank++)
                        {
                            Consider(focus.X+direction*(dx+step*rank),focus.Y+i*step);
                            Consider(focus.X+i*step,focus.Y+direction*(dy+step*rank));
                        }
                    }
                    else
                    {
                        // A ledge can put the first usable lot just past the
                        // usual square. Search once per bid, never per worker.
                        // Only extend a failed search, by at most one building
                        // width, and require an actual short unloading leg.
                        const int inner=4;
                        int last=focus.Node<0 ? inner : inner+Math.Min(inner,(2*shape.HalfX+step-1)/step);
                        for (int ring=0;ring<=last;++ring)
                        {
                            extended=ring>inner;
                            if (extended && choices.Count!=0) break;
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
                        // A narrow shelf can run along the pickup row. Try
                        // its ends only after the normal lots fail and keep
                        // the full working row clear of the foundation.
                        if (choices.Count==0 && kind==Hull.Depot && focus.Node>=0)
                        {
                            beside=true;
                            int phase=(cy-pickup.Y)%step;
                            int left=map.PickupAt(focus.Node,0).X;
                            int right=map.PickupAt(focus.Node,SlotCount-1).X;
                            int offset=shape.HalfX+map.Scale.Wall(Hull.Worker)+
                                Math.Max(Math.Abs(left-pickup.X),Math.Abs(right-pickup.X));
                            cx=pickup.X; cy=pickup.Y;
                            for(int x=(offset/step+1)*step;x<=last*step && choices.Count<4;x+=step)
                            for(int row=-2;row<=2;row++)
                            {
                                Consider(cx-x,cy+phase+row*Clearance);
                                Consider(cx+x,cy+phase+row*Clearance);
                            }
                        }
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
                    if(defence!=null && crowdedDefence && choices.Count==0)
                    {
                        // A muster can crowd every usable lot in the first strip.
                        // Check the next strip at half pitch, with the same limits
                        // along the four fronts and the same eligibility checks.
                        int dx=defence.Producer.HalfX+shape.HalfX;
                        int dy=defence.Producer.HalfY+shape.HalfY;
                        for(int lateral=-4*step;lateral<=4*step;lateral+=Clearance)
                        for(int direction=-1;direction<=1;direction+=2)
                        for(int outward=defenceRanks*step+Clearance;outward<=(defenceRanks+1)*step;outward+=Clearance)
                        {
                            Consider(focus.X+direction*(dx+outward),focus.Y+lateral,adjusted:true);
                            Consider(focus.X+lateral,focus.Y+direction*(dy+outward),adjusted:true);
                        }
                    }
                    // No location may be reused as a permission. The same
                    // player probe and order validator own every attempt.
                    var lots=choices.OrderBy(p=>p.Score).ToArray();
                    int lotCycle=Math.Max(1,lots.Length-LotHead);
                    // Each lot gets every crew and every detour page. Advancing
                    // all three by one on the same cut would skip combinations.
                    int crewCut=Cut/lotCycle;
                    int routeCut=crewCut/Math.Max(1,hands.Length-CrewHead);
                    var pages=BidPages(routeCut,focus.Node>=0);
                    var crews=Finalists(hands,CrewHead,crewCut).ToArray();
                    List<ApproachBid>? detours=null;
                    foreach (var point in Finalists(lots,LotHead,Cut))
                    {
                        var proposed=new RidgeSite(0,view.Seat,kind,point.X,point.Y,scale:map.Scale);
                        if (focus.Node>=0)
                        {
                            // Model the finished building, so a path through
                            // the proposed footprint cannot justify payment.
                            var chart=RidgeSiting.ForPlacement(view,proposed);
                            chart=chart.WithSites(chart.Structures.Append(proposed).ToArray(),chart.Supports);
                            double distance=DeliveryLeg(focus.Node,proposed,chart,pages.Haul,out var service);
                            if(service!=Bid.Accepted || point.Short && distance>local) continue;
                        }
                        foreach (var crew in crews)
                        {
                            if (RidgeSiting.Probe(view,crew.Id,kind,point.X,point.Y).Length!=0 ||
                                !DirectBid(crew,proposed,ref detours)) continue;
                            if (apply(view.Seat,new Directive(RidgeSiting.Action(kind),crew.Id,point.X,point.Y))) return crew;
                        }
                    }
                    if(TryDetour(detours,pages.Approach,apply) is Contact builder) return builder;
                    // A suitable ore seam can have no permissible frontage.
                    // Use the same paid, owner-visible industrial siting search
                    // around the working HQ rather than repeatedly bidding for
                    // an impossible haul on every decision.
                    if(kind==Hull.Depot && StudyHome is Contact home && LocalAlloy)
                        return Facility(memory,kind,home.X,home.Y,hands,apply);
                    return null;
                }
            }

            // A public indication is a square, never an exact ore target.
            // Sample the centre and each quarter on this seat's landscape.
            // A ship may need to try a different quarter after reaching one.
            private static bool SurveyGoal(DuelView view,int id,out (int X,int Y) point,Decision? plan=null)
            {
                var map=view.Layout;
                if(view.KnownSeam(id))
                {
                    if(!map.TrySite(id,out var site)) { point=default; return false; }
                    point=(site.X,site.Y);
                    return true;
                }
                if(!view.TryProspect(id,out var area)) { point=default; return false; }
                bool water=map.WetNode(id);
                int offset=DuelView.ProspectHalfWidth/2;
                for(int i=0;i<=4;i++)
                {
                    int x=area.X+(i==0 ? 0 : (i&1)==0 ? offset : -offset);
                    int y=area.Y+(i==0 ? 0 : i>2 ? offset : -offset);
                    if(!map.Contains(x,y) || (water ? !RidgeFleet.Navigable(map,x,y,view.Seat) :
                        !RidgeConvoy.Fits(map,Hull.Scout,x,y)) || plan?.Current(x,y)==true) continue;
                    point=(x,y);
                    return true;
                }
                point=default;
                return false;
            }

            // Positions in this list are search goals only. An attack still
            // needs a present contact, even when this report is very recent.
            private sealed class Observation
            {
                internal readonly (int X,int Y) Point;
                internal readonly int BuildingId;
                internal int Last, RetryAfter;
                internal bool Prospect; // Report-local, rebuilt in ObserveTerrain.
                internal Observation(int x,int y,int id=0)
                { Point=(x,y); BuildingId=id; }
            }
            private readonly List<Observation> search = new List<Observation>();
            // Derived for the current authorized report only. Observation
            // ages and rejected orders remain in the recorded search list.
            private readonly HashSet<(int X,int Y)> districts=new();
            // One scout may look for a second supply while the rest
            // investigate hostile districts. These are claims of this
            // report only, recomputed after restore. A public search tile
            // reveals neither the commodity nor an undiscovered position.
            private int prospector;
            private bool separateProspector;
            private readonly HashSet<(int X,int Y)> prospectTiles=new();
            private readonly HashSet<(int X,int Y)> inspections=new();

            private Contact? ChooseProspects(DuelView view,Decision? plan)
            {
                prospector=0;
                separateProspector=false;
                prospectTiles.Clear();
                inspections.Clear();
                if(!view.Config.Fog || plan==null || plan.Scouts.Length==0) return null;
                var map=view.Layout;
                bool alloy=true,rare=view.Config.Progression;
                for(int id=0;id<map.DrySites;id++)
                {
                    if(RidgeStanding.SupplyReason(view,id).Length!=0 || map.CoastNode(id) ||
                        !map.TrySite(id,out var s)) continue;
                    if(s.Type==0) continue;
                    if(IsRare(s.Type)) rare=false;
                    else alloy=false;
                }
                if(!alloy && !rare) return null;
                // Scout from the occupied settlement when possible. A district
                // name never proves a route or restricts a public search tile.
                var explorer=plan.Scouts[0];
                if(plan.Base is Contact home)
                    foreach(var scout in plan.Scouts)
                        if(Distance(scout,home.X,home.Y)<Distance(explorer,home.X,home.Y)) explorer=scout;
                prospector=explorer.Id;
                separateProspector=plan.Scouts.Length>1;
                for(int id=0;id<map.DrySites;id++)
                {
                    if(view.KnownSeam(id))
                    {
                        if(view.Remaining[id]>=0 || !map.TrySite(id,out var s)) continue;
                        // A founding seam belongs to the normal survey, not a separate expansion assignment.
                        if((!separateProspector || s.Type!=0) && (IsRare(s.Type) ? rare : alloy))
                            inspections.Add((s.X,s.Y));
                    }
                    else if(view.TryProspect(id,out var area))
                        prospectTiles.Add(area);
                }
                return explorer;
            }

            private bool sweeping;
            private int observedTick;

            private void ObserveTerrain(DuelView view, Contact[] seen,Decision? plan)
            {
                var map=view.Layout;
                observedTick=view.Tick;
                var explorer=ChooseProspects(view,plan);
                // A homeland is public search terrain, including unused lots.
                // The control path never reads a rival's deployment draw,
                // suggested building, starter seam or current occupancy.
                districts.Clear();
                bool opening=search.Count==0;
                foreach(int pad in map.Homelands)
                {
                    var p=map.Survey.Pad(pad);
                    var area=view.ProspectArea(p.X,p.Y);
                    if(districts.Add(area) && opening) search.Add(new Observation(area.X,area.Y));
                }
                if (opening)
                {
                    for (int id=0;id<map.DrySites;++id)
                    {
                        if (!view.TryProspect(id,out _) || !SurveyGoal(view,id,out var goal)) continue;
                        if (!search.Any(p=>p.Point==goal)) search.Add(new Observation(goal.X,goal.Y));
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
                    var q=p.Point;
                    // Seeing just the centre from the edge of sight does not
                    // inspect the far half of a public search area. Approach
                    // its accessible sample, then move on even if it was empty.
                    p.Prospect=explorer!=null && p.Last==0 &&
                        prospectTiles.Contains(view.ProspectArea(q.X,q.Y));
                    if ((plan?.Current(q.X,q.Y) ?? RidgeVision.Current(view,q.X,q.Y)) &&
                        (!p.Prospect || Distance(explorer!,q.X,q.Y)<=Squared(view.Config.CloseDetect) ||
                        !RidgeConvoy.Fits(map,Hull.Scout,q.X,q.Y)))
                        p.Last=view.Tick+1;
                    else if (p.Last==0) swept=false;
                }
                // Optical contact can identify a seam without judging its
                // stock. Keep the discovered point as a scout objective until
                // inspection, even if a distant observer still sees the site.
                for(int id=0;id<map.DrySites;id++)
                {
                    if (!view.KnownSeam(id) || view.Remaining[id]>=0 || !map.TrySite(id,out var seam)) continue;
                    var report=search.Find(p=>p.BuildingId==0 && p.Point==(seam.X,seam.Y));
                    if(report==null) search.Add(new Observation(seam.X,seam.Y));
                    else report.Last=0;
                }
                // A base no longer has to be next to ore. After the initial
                // resource sweep, include open land at scout sight spacing.
                if (!sweeping && swept)
                {
                    sweeping=true;
                    int pitch=Math.Max(2*LaneHalfWidth,view.Config.Sight(Hull.Scout));
                    for(int y=map.Top+pitch/2;y<map.Bottom;y+=pitch)
                    for(int x=OriginX-map.Margin+pitch/2;x<OriginX+map.Margin;x+=pitch)
                        if(RidgeConvoy.Fits(map,Hull.Scout,x,y)) search.Add(new Observation(x,y));
                }
            }

            private int ScoutTerrain(DuelView view,Contact? scout,HashSet<int>? claimed,HashSet<int>? unavailable,
                bool shareProspects)
            {
                int best=-1, oldest=int.MaxValue;
                long nearest=long.MaxValue;
                var sensor=scout==null ? null : RidgeAdvance.Observe(view,scout);
                for (int i=0;i<search.Count;++i)
                {
                    var area=search[i];
                    if (claimed?.Contains(i)==true || unavailable?.Contains(i)==true ||
                        area.RetryAfter>=observedTick && area.RetryAfter>0) continue;
                    var p=area.Point;
                    bool district=districts.Contains(p);
                    long distance=scout==null ? i : Distance(scout,p.X,p.Y);
                    int priority=area.Last;
                    if(scout==null)
                    {
                        if(area.BuildingId!=0) priority=-2;
                        else if(area.Last==0 && district) priority=-1;
                    }
                    else if(area.BuildingId!=0)
                    {
                        // A report from another observer does not finish the
                        // scout's approach. Keep a nearby, independent view
                        // worthwhile until this scout can see the position.
                        if(area.Last<=observedTick || sensor!=null &&
                            distance<=Squared(2*sensor.Range.Limit) &&
                            !new RidgeVision.Source(scout.Id,scout.X,scout.Y,sensor).Covers(view,p.X,p.Y))
                            priority=-3;
                    }
                    else if(area.Last==0)
                    {
                        bool inspection=inspections.Contains(p);
                        bool supplyScout=scout.Id==prospector;
                        // With another scout available, keep a district as the
                        // supply scout's fallback after closer contacts and ore.
                        if(district && !(supplyScout && separateProspector)) priority=-4;
                        else if(supplyScout && inspection) priority=-3;
                        else if(supplyScout && area.Prospect) priority=-2;
                        else if(district) priority=-1;
                        else if(!shareProspects && prospector!=0 && (inspection || area.Prospect)) continue;
                    }
                    if (priority>oldest || priority==oldest && distance>=nearest) continue;
                    best=i; nearest=distance; oldest=priority;
                }
                return best;
            }

            // One frozen seat report plus the guard marches accepted since
            // that report. A later guard can wrap onto the same station.
            internal sealed class GuardBerths
            {
                private readonly DuelView view;
                private readonly bool priorSurvey;
                private readonly int sharedHome;
                private readonly List<RidgeSite>? projects;
                private readonly Dictionary<(Hull,int,int),(bool Occupied,int Reserved)> slots=new();
                private readonly List<(Hull Kind,int X,int Y)> claims=new();
                private readonly Dictionary<int,List<Contact>> nearby=new();
                private ((int X,int Y) Door,(int X,int Y) End)[]? receiving;
                internal readonly int Clearance;

                internal GuardBerths(DuelView view,bool priorSurvey,int sharedHome=0)
                {
                    this.view=view;
                    this.priorSurvey=priorSurvey;
                    this.sharedHome=sharedHome;
                    projects=RidgeSiting.PlannedSites(view);
                    Clearance=view.Layout.Scale.MaximumLandGap;
                }

                private bool Overlaps(Hull kind,(int X,int Y) p,Hull other,int x,int y) =>
                    RidgeSpan(p.X,p.Y,x,y)<Squared(view.Layout.Scale.Gap(kind,other));

                private ((int X,int Y) Door,(int X,int Y) End)[] ReceivingApron(RidgeSite site)
                {
                    var map=view.Layout;
                    var pickup=map.PickupAt(HomeNode(view.HomePad),SlotCount/2);
                    bool north=site.ToLocal(pickup.X,pickup.Y).Y<0;
                    var front=site.Muster(north ? 3 : 2);
                    int end=Round(site.ToLocal(front.X,front.Y).Y);
                    var lanes=new List<((int X,int Y) Door,(int X,int Y) End)>(SlotCount);
                    for(int slot=0;slot<SlotCount;slot++)
                    {
                        var door=site.Delivery(slot,north);
                        var outer=site.ToWorld(RidgeMap.Lane(slot,north),end);
                        if(RidgeConvoy.Clear(map,Hull.Worker,door.X,door.Y,outer.X,outer.Y))
                            lanes.Add((door,outer));
                    }
                    return lanes.ToArray();
                }

                internal bool BlocksReceiving(RidgeSite site,Hull kind,(int X,int Y) p)
                {
                    if(sharedHome<=0 || site.Id!=sharedHome) return false;
                    var local=site.ToLocal(p.X,p.Y);
                    long gap=Squared(view.Layout.Scale.Gap(kind,Hull.Worker));
                    foreach(var lane in receiving??=ReceivingApron(site))
                    {
                        var door=site.ToLocal(lane.Door.X,lane.Door.Y);
                        var end=site.ToLocal(lane.End.X,lane.End.Y);
                        double x=local.X-door.X;
                        double y=local.Y-Math.Clamp(local.Y,Math.Min(door.Y,end.Y),Math.Max(door.Y,end.Y));
                        if(x*x+y*y<gap) return true;
                    }
                    return false;
                }

                internal bool SharedBerthApproach(RidgeSite site,Contact guard,(int X,int Y) p)
                {
                    if(sharedHome<=0 || site.Id!=sharedHome || (guard.X,guard.Y)==p) return true;
                    // An elective muster should not route a guard around
                    // the building through the loaded workers' approach.
                    if(!RidgeConvoy.Clear(view.Layout,guard.Kind,guard.X,guard.Y,p.X,p.Y))
                        return false;
                    var from=site.ToLocal(guard.X,guard.Y);
                    var to=site.ToLocal(p.X,p.Y);
                    double dx=to.X-from.X,dy=to.Y-from.Y;
                    int gap=view.Layout.Scale.Gap(guard.Kind,Hull.Worker);
                    foreach(var lane in receiving??=ReceivingApron(site))
                    {
                        var door=site.ToLocal(lane.Door.X,lane.Door.Y);
                        var end=site.ToLocal(lane.End.X,lane.End.Y);
                        double left=door.X-gap,right=door.X+gap;
                        double near=Math.Min(door.Y,end.Y)-gap,far=Math.Max(door.Y,end.Y)+gap;
                        double enter=0,leave=1;
                        if(!Battlefield.Clip(from.X,dx,left,right,ref enter,ref leave) ||
                            !Battlefield.Clip(from.Y,dy,near,far,ref enter,ref leave)) continue;
                        // An already parked guard can leave the lane on
                        // its own side, including from the lane centre.
                        if(enter==0 && (to.X<left && from.X<=door.X || to.X>right && from.X>=door.X ||
                            to.Y<near && from.Y<=Math.Min(door.Y,end.Y) ||
                            to.Y>far && from.Y>=Math.Max(door.Y,end.Y))) continue;
                        return false;
                    }
                    return true;
                }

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
                    long bound=radius+Clearance;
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
                    if(RidgeSiting.Claimed(projects,kind,p.X,p.Y) ||
                        !RidgeConvoy.Fits(view.Layout,kind,p.X,p.Y) || BlocksReceiving(site,kind,p)) return (true,-1);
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
                        // An active loading face must remain usable between
                        // trips too. Use our own committed work only. No ally
                        // orders, other settlements or private claims.
                        if(own && view.HomePad>=0 && c.Kind==Hull.Worker && c.NodeId>=0 &&
                            c.State is Work.Gather or Work.Return && c.NodeId==HomeNode(view.HomePad) &&
                            view.KnownSeam(c.NodeId))
                        {
                            for(int i=0;i<SlotCount;i++)
                            {
                                var q=view.Layout.PickupAt(c.NodeId,i);
                                if(Overlaps(kind,p,Hull.Worker,q.X,q.Y)) return (true,-1);
                            }
                        }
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
                    if(site.Id==sharedHome)
                    {
                        var here=(guard.X,guard.Y);
                        for(int i=0;i<BerthCount;i++)
                            if(site.Muster(i)==here && Available(site,guard,here,false))
                            {
                                point=here;
                                return true;
                            }
                    }
                    bool substitute=false;
                    for(int slot=0;slot<BerthCount;slot++)
                    {
                        var p=site.Muster((slot+index)%BerthCount);
                        if(view.Layout.Blocked(p.X,p.Y)) continue;
                        // Keep the original first open centre when legal.
                        // Only new substitutes must avoid passing traffic.
                        if(Available(site,guard,p,substitute) && SharedBerthApproach(site,guard,p))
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
                                if(site.Muster(i)==current && Available(site,guard,current,false) &&
                                    SharedBerthApproach(site,guard,current))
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

                // A crew may have arrived while the builder was still on
                // the road. Clear an idle body by a real short movement,
                // without recalling it across traffic or a hidden obstruction.
                internal bool YieldSite(Contact actor,RidgeSite site,Func<int,Directive,bool> apply)
                {
                    long best=long.MaxValue;
                    (int X,int Y) goal=default;
                    for(int i=0;i<BerthCount;i++)
                    {
                        var p=site.Muster(i);
                        long cost=Distance(actor,p.X,p.Y);
                        if(cost>=best || !Available(site,actor,p,true) ||
                            !RidgeConvoy.Clear(view.Layout,actor.Kind,actor.X,actor.Y,p.X,p.Y)) continue;
                        best=cost;
                        goal=p;
                    }
                    if(best==long.MaxValue || !apply(view.Seat,new Directive(Maneuver.March,actor.Id,goal.X,goal.Y)))
                        return false;
                    claims.Add((actor.Kind,goal.X,goal.Y));
                    return true;
                }

                internal void Assign(Contact guard,Contact? producer,int index,Func<int,Directive,bool> apply)
                {
                    var point=(guard.X,guard.Y);
                    if(producer!=null && !Find(guard,producer,index,out point)) return;
                    if(guard.State==Work.Idle && guard.Kind is Hull.Patrol or Hull.Heavy &&
                        guard.TargetX==point.X && guard.TargetY==point.Y && !guard.Detail.Deployed)
                        Operate(view,guard,FieldOp.Deploy,0,apply);
                    if(!Reposition(view,guard,point.X,point.Y)) return;
                    if(apply(view.Seat,new Directive(Maneuver.March,guard.Id,point.X,point.Y)))
                        claims.Add((guard.Kind,point.X,point.Y));
                }
            }
        }
    }
}
