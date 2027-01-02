#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        private sealed partial class RidgeOpponent
        {
            // An occupied construction area should not freeze other work.
            // Reconsider the site after another facility could have opened.
            private readonly Dictionary<Hull,int> reconsider=new();

            // Industry and depots are the only roles sent to Facility.
            private static (Hull Plant,Hull Service,Hull Support) IndustryRoles(Side side) =>
                side==Side.Custodians ? (Hull.Clinic,Hull.Hall,Hull.Substation) :
                    (Hull.Radiator,Hull.Workshop,Hull.Crane);

            // The longest wait one plan can store: a refused lookout or a
            // facility that found no usable lot.
            internal static int DeferralReach(RidgeConfig rules,Side side)
            {
                var (plant,service,support)=IndustryRoles(side);
                return Math.Max(Math.Max(rules.ThinkTicks,rules.Duration(Hull.Depot)),
                    Math.Max(rules.Duration(plant),Math.Max(rules.Duration(service),rules.Duration(support))));
            }

            private sealed partial class SupplyMap
            {
                private readonly Dictionary<Hull,int> reconsider;

                private bool Established => Mills>0 && (Mills>1 || view.Doctrine!=0 ||
                    !view.Config.Progression || view.Config.BuildingLimit(Hull.Depot)<2);

                private Hull? Industry(Contact[] workers,bool raid,out Contact? sponsor)
                {
                    sponsor=null;
                    if (!Established || workers.Length<SlotCount || !LocalAlloy ||
                        raid && ours.Count(c=>c.Kind==Hull.Patrol)<3) return null;
                    bool Want(Hull kind,int count=1) =>
                        (!reconsider.TryGetValue(kind,out int next) || next<=view.Tick) &&
                        RidgeSiting.Count(view,kind)<count && view.Config.BuildingLimit(kind)>=count &&
                        view.Rare>=view.Config.RareCost(kind) && RidgeDesigns.Need(view,kind).Length==0;

                    bool civic=view.Own==Side.Custodians;
                    var (plant,service,support)=IndustryRoles(view.Own);
                    sponsor=Rear;
                    if (Want(plant)) return plant;
                    if (Want(service)) return service;

                    if (!Want(support,RidgeDesigns.LandmarkProducers) || raid) return null;
                    var yard=ours.FirstOrDefault(c=>c.Kind==service && c.BuildTicks==0);
                    if (yard==null)
                    {
                        // A loaded shop is still paid for. If its origin
                        // crane was lost, rebuild beside the reserved pad.
                        var freight=ours.FirstOrDefault(c=>c.Kind==Hull.Mover && c.Detail.Load>0);
                        if (freight==null || RidgeActions.CranePair(view,freight.Detail.OriginX,
                            freight.Detail.OriginY).Origin!=0) return null;
                        sponsor=freight;
                        return support;
                    }
                    bool first=RidgeSiting.Count(view,support)==0;
                    bool originMissing=!civic && RidgeActions.CranePair(view,yard.X,yard.Y).Origin==0;
                    sponsor=first || originMissing ? yard : Front;
                    return support;
                }

                // Test every actual egress, including the sweep of a full
                // vehicle. Existing terrain is the seat's own chart. A new
                // site may not seal the last working door of a paid job.
                private int Doors(RidgeMap chart,RidgeSite site,Hull kind,RidgeSite? addition=null)
                {
                    int count=0;
                    for(int i=0;i<RidgeSite.ExitCount;i++)
                    {
                        var p=RidgeConvoy.Door(site,kind,i);
                        if (RidgeConvoy.Fits(chart,kind,p.X,p.Y) &&
                            (!addition.HasValue || !RidgeConvoy.Blocks(addition.Value,kind,p.X,p.Y))) count++;
                    }
                    return count;
                }

                private bool Launchable(Contact host,Hull kind)
                {
                    var site=ReportedSite(view,host);
                    for (int i=0;i<RidgeSite.ExitCount;i++)
                    {
                        var p=RidgeConvoy.Door(site,kind,i);
                        if (!RidgeConvoy.Fits(view.Layout,kind,p.X,p.Y)) continue;
                        if (!view.Units.Any(c=>TargetOverlap(kind,p.X,p.Y,c.Kind,c.X,c.Y,view.Layout.Scale) ||
                            c.Seat==view.Seat && TargetOverlap(kind,p.X,p.Y,c.Kind,c.TargetX,c.TargetY,view.Layout.Scale)))
                            return true;
                    }
                    return false;
                }

                internal bool KeepsDoors(RidgeOpponent memory,RidgeSite lot,out (int X,int Y)? blocked)
                {
                    blocked=null;
                    foreach (var u in ours)
                    {
                        // A legal foundation can cover the movement clearance
                        // of a pickup before its owner arrives. Keep both ends
                        // of an observed return until that seat releases the job.
                        if (u.Kind==Hull.Worker && u.NodeId>=0 &&
                            u.State is Work.Gather or Work.Return)
                        {
                            if (RidgeConvoy.Blocks(lot,u.Kind,u.TargetX,u.TargetY))
                                blocked=(u.TargetX,u.TargetY);
                            else if (u.State==Work.Return && memory.pickups.TryGetValue(u.Id,out var claim) &&
                                RidgeConvoy.Blocks(lot,u.Kind,claim.Point.X,claim.Point.Y))
                                blocked=claim.Point;
                            if (blocked.HasValue) return false;
                            continue;
                        }
                        if (u.Queued==0 && !RidgeDesigns.Added(u.Kind) || !RidgeDesigns.Building(u.Kind)) continue;
                        var site=ReportedSite(view,u);
                        Hull? k=u.Queued>0 ? u.Next : LargestJob(u.Kind);
                        if (k is Hull job && RidgeConvoy.Large(job) &&
                            Doors(view.Layout,site,job,lot)==0 && Doors(view.Layout,site,job)>0) return false;
                    }
                    return true;
                }

                private Hull? LargestJob(Hull producer)
                {
                    Hull? chosen=null;
                    foreach (var d in RidgeDesigns.All)
                        if (RidgeDesigns.CanProduce(producer,d.Kind) &&
                            (!chosen.HasValue || view.Layout.Scale.Radius(chosen.Value)<view.Layout.Scale.Radius(d.Kind)))
                            chosen=d.Kind;
                    return chosen;
                }

                // The second crane needs a freight lane *and* a place to
                // put the workshop. Check only this seat's known geometry.
                // The actual approach and handoff are rechecked on arrival.
                private bool FreightLane(Contact first,RidgeSite second)
                {
                    var yard=ours.FirstOrDefault(c=>c.Kind==Hull.Workshop && c.BuildTicks==0);
                    if (yard==null) return false;
                    var chart=RidgeSiting.ForPlacement(view,second);
                    var map=chart.WithSites(chart.Structures.Append(second).ToArray(),chart.Supports);
                    var drops=RidgeActions.DropSites(second,yard.Kind,yard.Id)
                        .Where(s=>!s.Overlaps(second) && RidgeSiting.ForPlacement(view,s).Fits(s) &&
                            !RidgeFabrication.Reserved(view,s)).ToArray();
                    if (drops.Length==0) return false;
                    var from=ReportedSite(view,first);
                    for(int i=0;i<RidgeSite.ExitCount;i++)
                    {
                        var start=RidgeConvoy.Door(from,Hull.Mover,i);
                        if (!RidgeConvoy.Fits(map,Hull.Mover,start.X,start.Y)) continue;
                        for(int j=0;j<RidgeSite.ExitCount;j++)
                        {
                            var end=RidgeConvoy.Door(second,Hull.Mover,j);
                            if (!drops.Any(lot=>!RidgeConvoy.Blocks(lot,Hull.Mover,end.X,end.Y))) continue;
                            if (RidgeConvoy.Plan(map,Hull.Mover,start.X,start.Y,end.X,end.Y)!=null) return true;
                        }
                    }
                    return false;
                }

                // Prefer a passing gap beside a claimed unloading stand. Reorder
                // only the usual finalists within one footprint's squared diagonal
                // of the best score. Every narrow site remains eligible in order
                // if the other bids fail the ordinary door, crew or order checks.
                internal IEnumerable<(long Cost,int X,int Y)> FacilityOrder(RidgeSite shape,
                    IEnumerable<(long Cost,int X,int Y)> offers)
                {
                    var best=offers.OrderBy(p=>p.Cost).Take(8).ToArray();
                    if(best.Length<2) return best;
                    long spread=Squared(2L*shape.HalfX)+Squared(2L*shape.HalfY);
                    var scale=shape.Scale;
                    double room=(double)scale.Wall(Hull.Worker)+scale.Gap(Hull.Worker,Hull.Worker);
                    int RankLot((long Cost,int X,int Y) p)
                    {
                        if(p.Cost-best[0].Cost>spread) return 2;
                        var lot=new RidgeSite(0,shape.Seat,shape.Kind,p.X,p.Y,shape.Heading,scale);
                        foreach(var hand in plan.Workers)
                            if(hand.State==Work.Return && hand.Cargo>0 && hand.NodeId>=0 &&
                                lot.Distance(hand.TargetX,hand.TargetY)<=room) return 1;
                        return 0;
                    }
                    return best.OrderBy(RankLot);
                }

                private Contact? Facility(RidgeOpponent memory,Hull kind,int cx,int cy,Contact[] hands,Func<int,Directive,bool> apply)
                {
                    var map=view.Layout;
                    Hull job=LargestJob(kind) ?? Hull.Worker;
                    var shape=new RidgeSite(0,view.Seat,kind,0,0,scale:map.Scale);
                    int step=Math.Max(2*Clearance,Math.Min(shape.HalfX,shape.HalfY));
                    var prior=ours.FirstOrDefault(c=>c.Kind==kind);
                    bool lifting=false;
                    if (kind==Hull.Crane)
                    {
                        var freight=ours.FirstOrDefault(c=>c.Kind==Hull.Mover && c.Detail.Load>0);
                        if (freight!=null) (cx,cy)=(freight.Detail.OriginX,freight.Detail.OriginY);
                        lifting=prior==null || freight!=null || ours.Any(c=>c.Kind==Hull.Workshop && c.X==cx && c.Y==cy);
                    }
                    bool forward=kind==Hull.Crane && !lifting;
                    long rear=forward ? FrontDistance(prior!) : 0;
                    var choices=new List<(long Cost,int X,int Y)>();

                    void Offer(int x,int y)
                    {
                        if (lifting && !RidgeActions.LiftReach(cx,cy,x,y)) return;
                        if (kind==Hull.Crane && prior!=null && Distance(prior,x,y)<Squared(RidgeActions.CraneReach*2)) return;
                        if (forward && FrontDistance(x,y)>=rear) return;
                        var lot=new RidgeSite(0,view.Seat,kind,x,y,scale:map.Scale);
                        var placement=RidgeSiting.ForPlacement(view,lot);
                        if (!placement.Fits(lot) || overrun(x,y) || RidgeFabrication.Reserved(view,lot)) return;
                        if (Occupied(lot)) return;
                        foreach(var w in view.Wrecks)
                            if (lot.Contains(w.X,w.Y)) return;
                        int doors=Doors(placement,lot,job);
                        if (doors==0 || !KeepsDoors(memory,lot,out _)) return;
                        long cost=Squared(x-cx)+Squared(y-cy)+(RidgeSite.ExitCount-doors)*Squared(step);
                        if (forward) cost+=FrontDistance(x,y);
                        if (!plan.Current(x,y)) cost+=Squared(step);
                        choices.Add((cost,x,y));
                    }

                    // The first crane must actually reach a standing shop.
                    // The other crane extends service toward the front.
                    for(int ring=1;ring<=16;ring++)
                    {
                        if (lifting && ring*step>RidgeActions.CraneReach) break;
                        for(int i=-ring;i<=ring;i++)
                        {
                            Offer(cx+i*step,cy+ring*step);
                            Offer(cx+i*step,cy-ring*step);
                            if (Math.Abs(i)==ring) continue;
                            Offer(cx+ring*step,cy+i*step);
                            Offer(cx-ring*step,cy+i*step);
                        }
                        if (choices.Count>=8) break;
                    }
                    List<ApproachBid>? detours=null;
                    var crew=Finalists(hands,CrewHead,Cut).ToArray();
                    foreach (var p in FacilityOrder(shape,choices))
                    {
                        if (forward && !FreightLane(prior!,new RidgeSite(0,view.Seat,kind,p.X,p.Y,scale:map.Scale))) continue;
                        foreach (var hand in crew)
                        {
                            if (RidgeSiting.Probe(view,hand.Id,kind,p.X,p.Y).Length!=0) continue;
                            if (kind==Hull.Depot && !DirectBid(hand,new RidgeSite(0,view.Seat,kind,p.X,p.Y,
                                scale:map.Scale),ref detours)) continue;
                            if (apply(view.Seat,new Directive(RidgeSiting.Action(kind),hand.Id,p.X,p.Y))) return hand;
                        }
                    }
                    if(detours!=null) return TryDetour(detours,Cut/Math.Max(1,hands.Length-CrewHead),apply);
                    reconsider[kind]=view.Tick+view.Config.Duration(kind);
                    return null;
                }

                private bool Present(Hull kind) => ours.Any(c=>c.Kind==kind || c.Jobs.Any(j=>j.Kind==kind)) ||
                    view.Residents.Any(r=>r.Kind==kind);

                private bool Staffed(Hull kind)
                {
                    if (kind!=Hull.Thimble || !Present(Hull.Sifter)) return Present(kind);
                    // A walking supplier cannot be detached from a paid
                    // transfer. Keep a separate survey and haul operator.
                    return ours.Count(c=>c.Kind==kind)+ours.Sum(c=>c.Jobs.Count(j=>j.Kind==kind))+
                        view.Residents.Count(r=>r.Kind==kind)>=2;
                }

                private IEnumerable<Hull> Jobs(bool raid)
                {
                    bool civic=view.Own==Side.Custodians;
                    bool mine=seams.Any(i=>!IsRare(view.Layout.Site(i).Type));
                    if (raid)
                    {
                        yield return civic ? Hull.Bailiff : Hull.Eccentric;
                        yield return civic ? Hull.Ward : Hull.Parasol;
                        yield break;
                    }
                    if (mine)
                    {
                        if (civic) yield return Hull.Sluice;
                        else
                        {
                            yield return Hull.Thimble;
                            if (Present(Hull.Thimble)) yield return Hull.Sifter;
                        }
                    }
                    yield return civic ? Hull.Ward : Hull.Parasol;
                    yield return civic ? Hull.Cradle : Hull.Eccentric;
                    if (civic) yield return Hull.Bailiff;
                    else if (view.Layout.FreePlacement && view.Config.OuterLimit>0) yield return Hull.Shuttle;
                    yield return civic ? Hull.Procession : Hull.Mover;
                }

                // Reserve a shortfall only for a real, available producer and
                // a product with met prerequisites. The live Train command is
                // the only authority for payment, population and queue state.
                internal Hull? Specialist(int alloy,int rare,int lab,bool raid,bool income,
                    Func<int,Directive,bool> apply,out int source,out bool save)
                {
                    source=0;
                    save=false;
                    if (!Established) return null;
                    foreach (Hull kind in Jobs(raid))
                    {
                        if (Staffed(kind) || rare<view.Config.RareCost(kind) ||
                            RidgeDesigns.Need(view,kind).Length!=0) continue;
                        foreach (var c in plan.Facilities.Where(c=>c.Id!=lab && c.BuildTicks==0 && c.Queued==0 &&
                            !c.Detail.Offline && RidgeDesigns.CanProduce(c.Kind,kind))
                            .OrderBy(c=>c.Kind==Hull.Workshop ? -1 : Priority(c)).ThenBy(c=>c.Id))
                        {
                            if (overrun(c.X,c.Y) || RidgeDesigns.Prerequisite(view,c,kind).Length!=0 ||
                                !Launchable(c,kind)) continue;
                            if (view.Config.Price(kind)>alloy)
                            {
                                if (income && !raid) { save=true; return null; }
                                continue;
                            }
                            if (RidgeDesigns.Eligible(view,c,kind,plan.Quote(lab)).Length!=0 ||
                                !apply(view.Seat,new Directive(Maneuver.Train,c.Id,(int)kind))) continue;
                            source=c.Id;
                            return kind;
                        }
                    }
                    return null;
                }
            }

            // A seat can have only one paid landmark. Protect one accepted
            // march until it clears the launch, or a new order replaces it.
            private (int Host,int Actor,int X,int Y) bayMarch;

            private static Func<int,Directive,bool> ReserveMarch(int actor,Func<int,Directive,bool> apply) =>
                (seat,order)=>order.Unit!=actor && apply(seat,order);

            private Func<int,Directive,bool> ClearBlockedBays(Decision plan,Contact[] ours,
                Func<int,Directive,bool> apply)
            {
                var view=plan.View;
                var previous=bayMarch;
                bayMarch=default;
                foreach(var host in ours)
                {
                    if(host.Bay==0 || host.State!=Work.Blocked || host.Detail.Offline || host.GridHeld!=0 ||
                        RidgeDesigns.Need(view,host.Next).Length!=0) continue;
                    var lot=RidgeFabrication.Lot(host);
                    if(plan.UnderFire(lot.X,lot.Y)) continue;
                    foreach(var actor in ours)
                    {
                        if(!Duel.IndustryOverlap(lot,view,actor) ||
                            actor.Speed<=0 || actor.Duty!=Duty.Off || actor.Fire!=FirePolicy.Free ||
                            actor.Detail.Mode!=FieldOp.None || actor.Detail.Deployed || actor.Detail.Load!=0 ||
                            actor.EscortId!=0 || actor.BoardingId!=0 || actor.WorkTicks!=0 || actor.NodeId>=0 ||
                            actor.Cargo!=0 || actor.Scrap!=0 || actor.AmmoPack!=0 || actor.RouteHeld ||
                            actor.Detail.Partner!=0 || actor.Placement || actor.Capturing || actor.Jamming || actor.FiringAt>0 ||
                            plan.UnderFire(actor.X,actor.Y)) continue;
                        if(actor.State==Work.Move && previous==(host.Id,actor.Id,actor.TargetX,actor.TargetY))
                        {
                            bayMarch=previous;
                            return ReserveMarch(actor.Id,apply);
                        }
                        if(actor.State!=Work.Idle ||
                            ours.Any(c=>c.Detail.Target==actor.Id || c.ResupplyId==actor.Id)) continue;
                        long best=long.MaxValue;
                        (int X,int Y) goal=default;
                        for(int i=0;i<RidgeSite.ExitCount;i++)
                        {
                            var p=RidgeConvoy.Door(lot,actor.Kind,i);
                            long cost=Distance(actor,p.X,p.Y);
                            if(cost>=best || !BayPath(plan,actor,p.X,p.Y,cost)) continue;
                            best=cost;
                            goal=p;
                        }
                        if(best==long.MaxValue ||
                            !apply(view.Seat,new Directive(Maneuver.March,actor.Id,goal.X,goal.Y))) continue;
                        bayMarch=(host.Id,actor.Id,goal.X,goal.Y);
                        return ReserveMarch(actor.Id,apply);
                    }
                }
                return apply;
            }

            // Stay on a clear straight leg. Only friendly destinations are
            // disclosed. All currently visible bodies occupy real ground.
            private static bool BayPath(Decision plan,Contact actor,int x,int y,long distance)
            {
                var view=plan.View;
                int r=view.Layout.Scale.Radius(actor.Kind);
                if(!RidgeConvoy.Fits(view.Layout,actor.Kind,x,y) ||
                    !RidgeConvoy.Clear(view.Layout,actor.Kind,actor.X,actor.Y,x,y) ||
                    plan.UnderFire(x,y,(int)Math.Ceiling(Math.Sqrt(distance))) ||
                    RidgeFabrication.Reserved(view,new RidgeSite(actor.Id,actor.Seat,actor.Kind,x,y,r,r,scale:view.Layout.Scale))) return false;
                foreach(var c in view.Units)
                {
                    if(c==actor || !RidgeStats.Mobile(c.Kind) || RidgeStats.Marine(c.Kind)) continue;
                    if(RidgeFleet.Obstructs(c.X,c.Y,actor.X,actor.Y,x,y,Gap(actor.Kind,c.Kind,view.Layout.Scale))) return false;
                    if(c.Seat!=view.Seat) continue;
                    if(TargetOverlap(actor.Kind,x,y,c.Kind,c.TargetX,c.TargetY,view.Layout.Scale) ||
                        c.Placement && c.FoundationId==0 && RidgeConvoy.Blocks(
                            RidgeSiting.Site(view.Layout,c.Id,c.Seat,c.PlannedKind,c.PlannedX,c.PlannedY,c.PlannedHeading),
                            actor.Kind,x,y)) return false;
                }
                return true;
            }

            // Called only after the ordinary priority, firing line and
            // distance comparison. A lost sighting immediately restores ID order.
            private static bool WinsTargetTie(Contact candidate,Contact current,bool canFire)
            {
                if(canFire && candidate.Kind==current.Kind && RidgeFabrication.Product(candidate.Kind)!=default &&
                    candidate.BuildTicks==0 && current.BuildTicks==0 &&
                    !candidate.Detail.Offline && !current.Detail.Offline &&
                    (candidate.Bay!=0)!=(current.Bay!=0)) return candidate.Bay!=0;
                return candidate.Id<current.Id;
            }

            // Only posture disclosed on a current contact may change the
            // target order. Never infer an unseen landmark or its operator.
            private static int PriorityTarget(Hull gun,Contact target,int ordinary)
            {
                if (target.BuildTicks!=0 || target.Detail.Offline) return ordinary;
                if (gun==Hull.Heavy && target.Kind is Hull.Substation or Hull.Crane)
                    return -1;
                if (target.Kind is Hull.Eccentric or Hull.Bailiff && target.Detail.Mode!=FieldOp.None ||
                    target.Kind is Hull.Ward or Hull.Parasol && target.Detail.Deployed ||
                    target.Kind is Hull.Procession or Hull.Mover && target.Detail.Mode!=FieldOp.None)
                    return Math.Min(0,ordinary);
                if (target.Kind is Hull.Sluice or Hull.Sifter or Hull.Thimble ||
                    target.Kind==Hull.Clinic && target.Detail.Deployed)
                    return Math.Min(2,ordinary);
                return ordinary;
            }
        }
    }
}
