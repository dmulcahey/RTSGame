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
                    sponsor=Rear;
                    var plant=civic ? Hull.Clinic : Hull.Radiator;
                    if (Want(plant)) return plant;
                    var service=civic ? Hull.Hall : Hull.Workshop;
                    if (Want(service)) return service;

                    var support=civic ? Hull.Substation : Hull.Crane;
                    if (!Want(support,2) || raid) return null;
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
                private int Doors(RidgeSite site,Hull kind,RidgeSite? addition=null)
                {
                    int count=0;
                    for(int i=0;i<RidgeSite.ExitCount;i++)
                    {
                        var p=RidgeConvoy.Door(site,kind,i);
                        if (RidgeConvoy.Fits(view.Layout,kind,p.X,p.Y) &&
                            (!addition.HasValue || !RidgeConvoy.Blocks(addition.Value,kind,p.X,p.Y))) count++;
                    }
                    return count;
                }

                private bool Launchable(Contact host,Hull kind)
                {
                    var site=new RidgeSite(host);
                    for (int i=0;i<RidgeSite.ExitCount;i++)
                    {
                        var p=RidgeConvoy.Door(site,kind,i);
                        if (!RidgeConvoy.Fits(view.Layout,kind,p.X,p.Y)) continue;
                        if (!view.Units.Any(c=>TargetOverlap(kind,p.X,p.Y,c.Kind,c.X,c.Y) ||
                            c.Seat==view.Seat && TargetOverlap(kind,p.X,p.Y,c.Kind,c.TargetX,c.TargetY)))
                            return true;
                    }
                    return false;
                }

                private bool KeepsDoors(RidgeSite lot)
                {
                    foreach (var u in ours)
                    {
                        if (u.Queued==0 && !RidgeDesigns.Added(u.Kind) || !RidgeDesigns.Building(u.Kind)) continue;
                        var site=new RidgeSite(u);
                        Hull? k=u.Queued>0 ? u.Next : LargestJob(u.Kind);
                        if (k is Hull job && RidgeConvoy.Large(job) &&
                            Doors(site,job,lot)==0 && Doors(site,job)>0) return false;
                    }
                    return true;
                }

                private static Hull? LargestJob(Hull producer)
                {
                    Hull? chosen=null;
                    foreach (var d in RidgeDesigns.All)
                        if (RidgeDesigns.CanProduce(producer,d.Kind) &&
                            (!chosen.HasValue || RidgeConvoy.Radius(chosen.Value)<RidgeConvoy.Radius(d.Kind)))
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
                    var chart=view.Layout;
                    var map=chart.WithSites(chart.Structures.Append(second).ToArray(),chart.Supports);
                    var drops=RidgeActions.DropSites(second,yard.Kind,yard.Id)
                        .Where(s=>map.Fits(s) && !RidgeActions.PadReserved(view,s)).ToArray();
                    if (drops.Length==0) return false;
                    var from=new RidgeSite(first);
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

                private Contact? Facility(Hull kind,int cx,int cy,Contact[] hands,Func<int,Directive,bool> apply)
                {
                    var map=view.Layout;
                    Hull job=LargestJob(kind) ?? Hull.Worker;
                    var shape=new RidgeSite(0,view.Seat,kind,0,0);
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
                        if ((cx<OriginX)!=(x<OriginX)) return;
                        if (lifting && !RidgeActions.LiftReach(cx,cy,x,y)) return;
                        if (prior!=null && Distance(prior,x,y)<Squared(RidgeActions.CraneReach*2)) return;
                        if (forward && FrontDistance(x,y)>=rear) return;
                        var lot=new RidgeSite(0,view.Seat,kind,x,y);
                        if (!map.Fits(lot) || overrun(x,y) || RidgeActions.PadReserved(view,lot)) return;
                        foreach(var c in view.Units)
                            if (RidgeStats.Mobile(c.Kind) && RidgeConvoy.Blocks(lot,c.Kind,c.X,c.Y)) return;
                        foreach(var w in view.Wrecks)
                            if (lot.Contains(w.X,w.Y)) return;
                        int doors=Doors(lot,job);
                        if (doors==0 || !KeepsDoors(lot)) return;
                        long cost=Squared(x-cx)+Squared(y-cy)+(RidgeSite.ExitCount-doors)*Squared(step);
                        if (forward) cost+=FrontDistance(x,y);
                        if (!RidgeVision.Current(view,x,y)) cost+=Squared(step);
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
                    foreach (var p in choices.OrderBy(p=>p.Cost).Take(8))
                    {
                        if (forward && !FreightLane(prior!,new RidgeSite(0,view.Seat,kind,p.X,p.Y))) continue;
                        foreach (var hand in hands.Take(3))
                        {
                            if (RidgeSiting.Probe(view,hand.Id,kind,p.X,p.Y).Length!=0) continue;
                            if (apply(view.Seat,new Directive(RidgeSiting.Action(kind),hand.Id,p.X,p.Y))) return hand;
                        }
                    }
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
                    else if (view.Layout.FreeBanks && view.Config.OuterLimit>0) yield return Hull.Shuttle;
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
                        foreach (var c in ours.Where(c=>c.Id!=lab && c.BuildTicks==0 && c.Queued==0 &&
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
                            if (RidgeDesigns.Eligible(view,c,kind).Length!=0 ||
                                !apply(view.Seat,new Directive(Maneuver.Train,c.Id,(int)kind))) continue;
                            source=c.Id;
                            return kind;
                        }
                    }
                    return null;
                }
            }

            // Only posture disclosed on a current contact may change the
            // target order. Never infer an unseen landmark or its operator.
            private static int PriorityTarget(Contact gun,Contact target,int ordinary)
            {
                if (target.BuildTicks!=0 || target.Detail.Offline) return ordinary;
                if (gun.Kind==Hull.Heavy && target.Kind is Hull.Substation or Hull.Crane)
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
